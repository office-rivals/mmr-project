using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MMRProject.Api.Data;
using MMRProject.Api.Data.Entities.V3;
using MMRProject.Api.DTOs.V3;
using MMRProject.Api.IntegrationTests.Fixtures;
using MMRProject.Api.Services.V3;

namespace MMRProject.Api.IntegrationTests.PlacementRule;

/// <summary>
/// A rating number belongs to one player and one season, and nobody sees it until that player has played
/// <see cref="PlacementService.MatchCount"/> matches in that season: not as a match's rating change, a rating history
/// entry, a leaderboard rating or a current rating.
/// </summary>
[Collection("Database")]
public class PlacementTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    [Fact]
    public async Task RatingHistory_IsEmptyUntilTheTenthMatch_ThenShowsTheWholeSeason()
    {
        var (org, league, players) = await SetupAsync();
        var season = await CreateSeason(org.Id, league.Id);

        var matches = await PlayMatchesAsync(org.Id, league.Id, players, PlacementService.MatchCount - 1);

        foreach (var query in new[] { "", $"?seasonId={season.Id}" })
        {
            Assert.Empty(await GetPlayerHistoryAsync(org.Id, league.Id, players[0].Id, query));
            Assert.Empty(await GetLeagueHistoryAsync(org.Id, league.Id, query));
        }

        matches.AddRange(await PlayMatchesAsync(org.Id, league.Id, players, 1));
        var matchIds = matches.Select(m => m.Id).ToList();

        foreach (var query in new[] { "", $"?seasonId={season.Id}" })
        {
            Assert.Equal(matchIds, await GetPlayerHistoryAsync(org.Id, league.Id, players[0].Id, query));
            var leagueHistory = await GetLeagueHistoryAsync(org.Id, league.Id, query);
            Assert.All(players, p => Assert.Equal(matchIds, leagueHistory[p.Id]));
        }
    }

    [Fact]
    public async Task RatingHistory_PlacementStartsOverEachSeason()
    {
        var (org, league, players) = await SetupAsync();
        var seasonOne = await CreateSeason(org.Id, league.Id, DateTimeOffset.UtcNow.AddDays(-10));
        var seasonOneMatches = await PlayMatchesAsync(org.Id, league.Id, players, PlacementService.MatchCount + 1);
        var seasonTwo = await CreateSeason(org.Id, league.Id, DateTimeOffset.UtcNow);
        await PlayMatchesAsync(org.Id, league.Id, players, 3);

        var p1 = players[0].Id;
        var seasonOneIds = seasonOneMatches.Select(m => m.Id).ToList();

        Assert.Equal(seasonOneIds, await GetPlayerHistoryAsync(org.Id, league.Id, p1, ""));
        Assert.Equal(seasonOneIds, await GetPlayerHistoryAsync(org.Id, league.Id, p1, $"?seasonId={seasonOne.Id}"));
        Assert.Empty(await GetPlayerHistoryAsync(org.Id, league.Id, p1, $"?seasonId={seasonTwo.Id}"));

        Assert.Equal(seasonOneIds, (await GetLeagueHistoryAsync(org.Id, league.Id, ""))[p1]);
        Assert.Equal(seasonOneIds, (await GetLeagueHistoryAsync(org.Id, league.Id, $"?seasonId={seasonOne.Id}"))[p1]);
        Assert.Empty(await GetLeagueHistoryAsync(org.Id, league.Id, $"?seasonId={seasonTwo.Id}"));
    }

    [Fact]
    public async Task LeagueRatingHistory_WithoutSeason_CountsPlacementPerSeason()
    {
        var (org, league, players) = await SetupAsync();
        await CreateSeason(org.Id, league.Id, DateTimeOffset.UtcNow.AddDays(-10));
        await PlayMatchesAsync(org.Id, league.Id, players, PlacementService.MatchCount / 2);
        await CreateSeason(org.Id, league.Id, DateTimeOffset.UtcNow);
        await PlayMatchesAsync(org.Id, league.Id, players, PlacementService.MatchCount / 2);

        // Ten matches overall, but every one of them placed the player in its season.
        Assert.Empty(await GetLeagueHistoryAsync(org.Id, league.Id, ""));
    }

    [Fact]
    public async Task Placement_IsCountedPerSeasonNotByOrder()
    {
        var (org, league, players) = await SetupAsync();
        await CreateSeason(org.Id, league.Id, DateTimeOffset.UtcNow.AddDays(-1));
        var matches = await PlayMatchesAsync(org.Id, league.Id, players, PlacementService.MatchCount);

        var moved = matches[^1];
        await SetPlayedAtAsync(moved.Id, matches[0].PlayedAt.AddMinutes(-1));

        Assert.Equal(
            matches.SkipLast(1).Select(m => m.Id).Prepend(moved.Id),
            await GetPlayerHistoryAsync(org.Id, league.Id, players[0].Id, ""));
        foreach (var match in matches)
        {
            Assert.All(AllDeltas(await GetMatchAsync(org.Id, league.Id, match.Id)), d => Assert.NotNull(d));
        }
    }

    [Fact]
    public async Task MatchResponses_HideTheRatingChangeOfPlayersStillPlacing()
    {
        var (org, league, players) = await SetupAsync();
        await CreateSeason(org.Id, league.Id);
        var placementMatches = await PlayMatchesAsync(org.Id, league.Id, players, PlacementService.MatchCount);
        var (_, _, newcomer) = await SeedTestUser(org.Id, league.Id, "p5", "p5@test.com");

        // Three placed players and one on their first match.
        var submitted = await SubmitAsync(org.Id, league.Id,
            [players[0].Id, players[1].Id], [players[2].Id, newcomer.Id], 3);

        void AssertMixed(MatchResponse match)
        {
            var deltas = Deltas(match);
            Assert.Null(deltas[newcomer.Id]);
            Assert.NotNull(deltas[players[0].Id]);
            Assert.NotNull(deltas[players[1].Id]);
            Assert.NotNull(deltas[players[2].Id]);
        }

        AssertMixed(submitted);
        AssertMixed(await GetMatchAsync(org.Id, league.Id, submitted.Id));

        var listed = await GetMatchesAsync(org.Id, league.Id, "");
        AssertMixed(listed.Single(m => m.Id == submitted.Id));

        // The placed players' own placement matches show again now that they have placed.
        var earlier = listed.Where(m => placementMatches.Any(p => p.Id == m.Id)).ToList();
        Assert.Equal(PlacementService.MatchCount, earlier.Count);
        Assert.All(earlier.SelectMany(AllDeltas), d => Assert.NotNull(d));

        var newcomerMatch = Assert.Single(await GetMatchesAsync(org.Id, league.Id, $"?leaguePlayerId={newcomer.Id}"));
        AssertMixed(newcomerMatch);
    }

    [Fact]
    public async Task MatchResponses_HideANewSeasonUntilItsTenthMatch()
    {
        var (org, league, players) = await SetupAsync();
        var seasonOne = await CreateSeason(org.Id, league.Id, DateTimeOffset.UtcNow.AddDays(-10));
        await PlayMatchesAsync(org.Id, league.Id, players, PlacementService.MatchCount + 1);
        var seasonTwo = await CreateSeason(org.Id, league.Id, DateTimeOffset.UtcNow);
        await PlayMatchesAsync(org.Id, league.Id, players, PlacementService.MatchCount - 1);

        var seasonOneListed = await GetMatchesAsync(org.Id, league.Id, $"?seasonId={seasonOne.Id}");
        Assert.Equal(PlacementService.MatchCount + 1, seasonOneListed.Count);
        Assert.All(seasonOneListed.SelectMany(AllDeltas), d => Assert.NotNull(d));

        var seasonTwoListed = await GetMatchesAsync(org.Id, league.Id, $"?seasonId={seasonTwo.Id}");
        Assert.Equal(PlacementService.MatchCount - 1, seasonTwoListed.Count);
        Assert.All(seasonTwoListed.SelectMany(AllDeltas), d => Assert.Null(d));

        // A list across both seasons answers each match by its own season.
        var bothListed = await GetMatchesAsync(org.Id, league.Id, "");
        var bySeason = bothListed.ToLookup(m => m.SeasonId);
        Assert.Equal(PlacementService.MatchCount + 1, bySeason[seasonOne.Id].Count());
        Assert.Equal(PlacementService.MatchCount - 1, bySeason[seasonTwo.Id].Count());
        Assert.All(bySeason[seasonOne.Id].SelectMany(AllDeltas), d => Assert.NotNull(d));
        Assert.All(bySeason[seasonTwo.Id].SelectMany(AllDeltas), d => Assert.Null(d));

        await PlayMatchesAsync(org.Id, league.Id, players, 1);

        seasonTwoListed = await GetMatchesAsync(org.Id, league.Id, $"?seasonId={seasonTwo.Id}");
        Assert.Equal(PlacementService.MatchCount, seasonTwoListed.Count);
        Assert.All(seasonTwoListed.SelectMany(AllDeltas), d => Assert.NotNull(d));
    }

    [Fact]
    public async Task MatchNeighbours_HideTheRatingChangeOfPlayersStillPlacing()
    {
        var (org, league, players) = await SetupAsync();
        await CreateSeason(org.Id, league.Id);
        await PlayMatchesAsync(org.Id, league.Id, players, PlacementService.MatchCount);
        var (_, _, newcomer) = await SeedTestUser(org.Id, league.Id, "p5", "p5@test.com");

        var before = await SubmitAsync(org.Id, league.Id, [players[0].Id, players[1].Id], [players[2].Id, newcomer.Id], 1);
        var middle = await SubmitAsync(org.Id, league.Id, [players[0].Id, players[1].Id], [players[2].Id, newcomer.Id], 2);
        var after = await SubmitAsync(org.Id, league.Id, [players[0].Id, players[1].Id], [players[2].Id, newcomer.Id], 3);

        var neighbours = await GetAsync<MatchNeighboursResponse>(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches/{middle.Id}/neighbours");

        Assert.Equal(before.Id, neighbours.Before?.Id);
        Assert.Equal(after.Id, neighbours.After?.Id);
        foreach (var match in new[] { neighbours.Before!, neighbours.After! })
        {
            var deltas = Deltas(match);
            Assert.Null(deltas[newcomer.Id]);
            Assert.NotNull(deltas[players[0].Id]);
            Assert.NotNull(deltas[players[1].Id]);
            Assert.NotNull(deltas[players[2].Id]);
        }
    }

    [Fact]
    public async Task Leaderboard_HidesTheRatingOfPlayersStillPlacing()
    {
        var (org, league, players) = await SetupAsync();
        var seasonOne = await CreateSeason(org.Id, league.Id, DateTimeOffset.UtcNow.AddDays(-10));
        var seasonOneMatches = await PlayMatchesAsync(org.Id, league.Id, players, PlacementService.MatchCount);
        var seasonTwo = await CreateSeason(org.Id, league.Id, DateTimeOffset.UtcNow);
        await PlayMatchesAsync(org.Id, league.Id, players, 1);
        var p1 = players[0].Id;

        // A past season shows the rating the player ended it on, not today's.
        var seasonOneEnd = await LoadRatingAsync(p1, seasonOneMatches[^1].Id);
        var pastEntry = await GetLeaderboardEntryAsync(org.Id, league.Id, p1, $"?seasonId={seasonOne.Id}");
        Assert.Equal(seasonOneEnd, pastEntry.Mmr);

        // Placing this season: hidden there, and across seasons despite 11 matches overall.
        foreach (var query in new[] { $"?seasonId={seasonTwo.Id}", "" })
        {
            var entry = await GetLeaderboardEntryAsync(org.Id, league.Id, p1, query);
            Assert.Null(entry.Mmr);
            Assert.Equal(0, entry.Rank);
        }

        await PlayMatchesAsync(org.Id, league.Id, players, PlacementService.MatchCount - 1);

        var current = await LoadCurrentRatingAsync(p1);
        foreach (var query in new[] { $"?seasonId={seasonTwo.Id}", "" })
        {
            var entry = await GetLeaderboardEntryAsync(org.Id, league.Id, p1, query);
            Assert.Equal(current, entry.Mmr);
        }
    }

    [Fact]
    public async Task LeaguePlayers_HideTheRatingUntilPlaced()
    {
        var (org, league, players) = await SetupAsync();
        await CreateSeason(org.Id, league.Id, DateTimeOffset.UtcNow.AddDays(-10));
        var p1 = players[0].Id;

        // Never played: no season to have placed in.
        await AssertPlayerRatingHiddenAsync(org.Id, league.Id, p1);

        await PlayMatchesAsync(org.Id, league.Id, players, 1);
        await AssertPlayerRatingHiddenAsync(org.Id, league.Id, p1);

        await PlayMatchesAsync(org.Id, league.Id, players, PlacementService.MatchCount - 1);
        await AssertPlayerRatingShownAsync(org.Id, league.Id, p1);

        // A new season keeps last season's rating until its first match.
        await CreateSeason(org.Id, league.Id, DateTimeOffset.UtcNow);
        await AssertPlayerRatingShownAsync(org.Id, league.Id, p1);

        await PlayMatchesAsync(org.Id, league.Id, players, 1);
        await AssertPlayerRatingHiddenAsync(org.Id, league.Id, p1);
    }

    [Fact]
    public async Task EditingAMatch_ThatDropsAPlayerUnderTen_HidesTheirSeasonAgain()
    {
        var (org, league, players) = await SetupAsync();
        var season = await CreateSeason(org.Id, league.Id);
        var matches = await PlayMatchesAsync(org.Id, league.Id, players, PlacementService.MatchCount);
        var (_, _, substitute) = await SeedTestUser(org.Id, league.Id, "p5", "p5@test.com");
        var dropped = players[3].Id;

        Assert.Equal(PlacementService.MatchCount, (await GetPlayerHistoryAsync(org.Id, league.Id, dropped, "")).Count);

        var edited = matches[0];
        var teams = edited.Teams.OrderBy(t => t.Index).ToList();
        AuthenticateAs("p2");
        var response = await Client.PatchAsJsonAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches/{edited.Id}",
            new SubmitMatchRequest
            {
                Teams = teams.Select(t => new SubmitMatchTeamRequest
                {
                    Players = t.Players.OrderBy(p => p.Index)
                        .Select(p => (SubmitMatchPlayerRequest)(p.LeaguePlayerId == dropped ? substitute.Id : p.LeaguePlayerId))
                        .ToList(),
                    Score = t.Score,
                }).ToList(),
            });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        AuthenticateAs("p1");

        foreach (var query in new[] { "", $"?seasonId={season.Id}" })
        {
            Assert.Empty(await GetPlayerHistoryAsync(org.Id, league.Id, dropped, query));
        }

        var theirMatches = await GetMatchesAsync(org.Id, league.Id, $"?leaguePlayerId={dropped}");
        Assert.Equal(PlacementService.MatchCount - 1, theirMatches.Count);
        Assert.All(theirMatches, m => Assert.Null(Deltas(m)[dropped]));
    }

    private async Task AssertPlayerRatingShownAsync(Guid orgId, Guid leagueId, Guid leaguePlayerId)
    {
        var current = await LoadCurrentRatingAsync(leaguePlayerId);
        foreach (var player in await GetLeaguePlayerViewsAsync(orgId, leagueId, leaguePlayerId))
        {
            Assert.Equal(current, player.Mmr);
        }
    }

    private async Task AssertPlayerRatingHiddenAsync(Guid orgId, Guid leagueId, Guid leaguePlayerId)
    {
        foreach (var player in await GetLeaguePlayerViewsAsync(orgId, leagueId, leaguePlayerId))
        {
            Assert.Null(player.Mmr);
        }
    }

    // The signed-in player as the list, the lookup by id and "me" each return them.
    private async Task<List<LeaguePlayerResponse>> GetLeaguePlayerViewsAsync(
        Guid orgId, Guid leagueId, Guid me)
    {
        var basePath = $"api/v3/organizations/{orgId}/leagues/{leagueId}/players";
        var list = await GetAsync<List<LeaguePlayerResponse>>(basePath);
        return
        [
            list.Single(p => p.Id == me),
            await GetAsync<LeaguePlayerResponse>($"{basePath}/{me}"),
            await GetAsync<LeaguePlayerResponse>($"{basePath}/me"),
        ];
    }

    // Four league players; p1 owns the organization and makes every request, p2 moderates it.
    private async Task<(Organization Org, League League, LeaguePlayer[] Players)> SetupAsync()
    {
        var org = await CreateOrganization();
        var league = await CreateLeague(org.Id);
        var players = new LeaguePlayer[4];
        for (var i = 0; i < players.Length; i++)
        {
            var id = $"p{i + 1}";
            var role = i switch
            {
                0 => OrganizationRole.Owner,
                1 => OrganizationRole.Moderator,
                _ => OrganizationRole.Member,
            };
            (_, _, players[i]) = await SeedTestUser(org.Id, league.Id, id, $"{id}@test.com", role);
        }
        AuthenticateAs("p1");
        return (org, league, players);
    }

    private async Task<MatchResponse> SubmitAsync(
        Guid orgId, Guid leagueId, List<Guid> winners, List<Guid> losers, int loserScore)
    {
        var response = await Client.PostAsJsonAsync(
            $"api/v3/organizations/{orgId}/leagues/{leagueId}/matches",
            new SubmitMatchRequest
            {
                Teams =
                [
                    new SubmitMatchTeamRequest { Players = [.. winners.Select(id => (SubmitMatchPlayerRequest)id)], Score = 10 },
                    new SubmitMatchTeamRequest { Players = [.. losers.Select(id => (SubmitMatchPlayerRequest)id)], Score = loserScore },
                ],
            });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await ReadJsonAsync<MatchResponse>(response))!;
    }

    private async Task<T> GetAsync<T>(string path)
    {
        var response = await Client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await ReadJsonAsync<T>(response))!;
    }

    private async Task<List<Guid>> GetPlayerHistoryAsync(Guid orgId, Guid leagueId, Guid leaguePlayerId, string query)
    {
        var history = await GetAsync<RatingHistoryResponse>(
            $"api/v3/organizations/{orgId}/leagues/{leagueId}/rating-history/{leaguePlayerId}{query}");
        return history.Entries.Select(e => e.MatchId).ToList();
    }

    /// <summary>Each charted player's match ids, in chart order.</summary>
    private async Task<Dictionary<Guid, List<Guid>>> GetLeagueHistoryAsync(Guid orgId, Guid leagueId, string query)
    {
        var history = await GetAsync<LeagueRatingHistoryResponse>(
            $"api/v3/organizations/{orgId}/leagues/{leagueId}/rating-history{query}");
        return history.Entries
            .GroupBy(e => e.LeaguePlayerId)
            .ToDictionary(g => g.Key, g => g.Select(e => e.MatchId).ToList());
    }

    private Task<MatchResponse> GetMatchAsync(Guid orgId, Guid leagueId, Guid matchId) =>
        GetAsync<MatchResponse>($"api/v3/organizations/{orgId}/leagues/{leagueId}/matches/{matchId}");

    private Task<List<MatchResponse>> GetMatchesAsync(Guid orgId, Guid leagueId, string query) =>
        GetAsync<List<MatchResponse>>($"api/v3/organizations/{orgId}/leagues/{leagueId}/matches{query}");

    private async Task<LeaderboardEntryResponse> GetLeaderboardEntryAsync(
        Guid orgId, Guid leagueId, Guid leaguePlayerId, string query)
    {
        var leaderboard = await GetAsync<LeaderboardResponse>(
            $"api/v3/organizations/{orgId}/leagues/{leagueId}/leaderboard{query}");
        return leaderboard.Entries.Single(e => e.LeaguePlayerId == leaguePlayerId);
    }

    private static Dictionary<Guid, long?> Deltas(MatchResponse match) =>
        match.Teams.SelectMany(t => t.Players).ToDictionary(p => p.LeaguePlayerId, p => p.RatingDelta);

    private static IEnumerable<long?> AllDeltas(MatchResponse match) => Deltas(match).Values;

    private async Task<long> LoadRatingAsync(Guid leaguePlayerId, Guid matchId)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApiDbContext>();
        var rating = await db.RatingHistories.SingleAsync(rh => rh.LeaguePlayerId == leaguePlayerId && rh.MatchId == matchId);
        return rating.Mmr;
    }

    private async Task<long> LoadCurrentRatingAsync(Guid leaguePlayerId)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApiDbContext>();
        var player = await db.LeaguePlayers.SingleAsync(lp => lp.Id == leaguePlayerId);
        return player.Mmr;
    }
}
