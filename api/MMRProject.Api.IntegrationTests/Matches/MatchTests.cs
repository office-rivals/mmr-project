using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MMRProject.Api.Data;
using MMRProject.Api.Data.Entities.V3;
using MMRProject.Api.DTOs.V3;
using MMRProject.Api.IntegrationTests.Fixtures;
using MMRProject.Api.Services.V3;
using Npgsql;

namespace MMRProject.Api.IntegrationTests.Matches;

[Collection("Database")]
public class MatchTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    [Fact]
    public async Task SubmitMatch_CreatesTeamsAndRatingHistory()
    {
        var org = await CreateOrganization();
        var league = await CreateLeague(org.Id);
        await CreateSeason(org.Id, league.Id);

        var (_, _, player1) = await SeedTestUser(org.Id, league.Id, "p1", "p1@test.com",
            OrganizationRole.Owner);
        var (_, _, player2) = await SeedTestUser(org.Id, league.Id, "p2", "p2@test.com");
        var (_, _, player3) = await SeedTestUser(org.Id, league.Id, "p3", "p3@test.com");
        var (_, _, player4) = await SeedTestUser(org.Id, league.Id, "p4", "p4@test.com");

        AuthenticateAs("p1");

        var response = await Client.PostAsJsonAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches",
            new SubmitMatchRequest
            {
                Teams =
                [
                    new SubmitMatchTeamRequest
                        { Players = [player1.Id, player2.Id], Score = 10 },
                    new SubmitMatchTeamRequest
                        { Players = [player3.Id, player4.Id], Score = 5 }
                ]
            });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var match = await ReadJsonAsync<MatchResponse>(response);
        Assert.NotNull(match);
        Assert.Equal(2, match.Teams.Count);
        Assert.Equal(MatchSource.Manual, match.Source);

        var winnerTeam = match.Teams.First(t => t.Score == 10);
        Assert.True(winnerTeam.IsWinner);
    }

    [Fact]
    public async Task SubmitMatch_1v1League_CreatesSinglePlayerTeams()
    {
        var org = await CreateOrganization();
        var league = await CreateLeague(org.Id, teamSize: 1);
        await CreateSeason(org.Id, league.Id);

        var (_, _, player1) = await SeedTestUser(org.Id, league.Id, "p1", "p1@test.com",
            OrganizationRole.Owner);
        var (_, _, player2) = await SeedTestUser(org.Id, league.Id, "p2", "p2@test.com");

        AuthenticateAs("p1");

        var response = await Client.PostAsJsonAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches",
            new SubmitMatchRequest
            {
                Teams =
                [
                    new SubmitMatchTeamRequest { Players = [player1.Id], Score = 10 },
                    new SubmitMatchTeamRequest { Players = [player2.Id], Score = 5 }
                ]
            });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var match = await ReadJsonAsync<MatchResponse>(response);
        Assert.NotNull(match);
        Assert.Equal(2, match.Teams.Count);
        Assert.All(match.Teams, t => Assert.Single(t.Players));
        Assert.True(match.Teams.First(t => t.Score == 10).IsWinner);
    }

    [Fact]
    public async Task SubmitMatch_MismatchedTeamSizes_ReturnsBadRequest()
    {
        var org = await CreateOrganization();
        var league = await CreateLeague(org.Id);
        await CreateSeason(org.Id, league.Id);

        var (_, _, p1) = await SeedTestUser(org.Id, league.Id, "p1", "p1@test.com",
            OrganizationRole.Owner);
        var (_, _, p2) = await SeedTestUser(org.Id, league.Id, "p2", "p2@test.com");
        var (_, _, p3) = await SeedTestUser(org.Id, league.Id, "p3", "p3@test.com");

        AuthenticateAs("p1");

        var response = await Client.PostAsJsonAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches",
            new SubmitMatchRequest
            {
                Teams =
                [
                    new SubmitMatchTeamRequest { Players = [p1.Id], Score = 10 },
                    new SubmitMatchTeamRequest { Players = [p2.Id, p3.Id], Score = 5 }
                ]
            });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task SubmitMatch_TeamSizeDoesNotMatchLeague_ReturnsBadRequest()
    {
        var org = await CreateOrganization();
        var league = await CreateLeague(org.Id, teamSize: 1);
        await CreateSeason(org.Id, league.Id);

        var (_, _, p1) = await SeedTestUser(org.Id, league.Id, "p1", "p1@test.com",
            OrganizationRole.Owner);
        var (_, _, p2) = await SeedTestUser(org.Id, league.Id, "p2", "p2@test.com");
        var (_, _, p3) = await SeedTestUser(org.Id, league.Id, "p3", "p3@test.com");
        var (_, _, p4) = await SeedTestUser(org.Id, league.Id, "p4", "p4@test.com");

        AuthenticateAs("p1");

        // 2v2 submission in a 1v1 league.
        var response = await Client.PostAsJsonAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches",
            new SubmitMatchRequest
            {
                Teams =
                [
                    new SubmitMatchTeamRequest { Players = [p1.Id, p2.Id], Score = 10 },
                    new SubmitMatchTeamRequest { Players = [p3.Id, p4.Id], Score = 5 }
                ]
            });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task SubmitMatch_WinnerScoreLessThanWinningScore_ReturnsBadRequest()
    {
        var org = await CreateOrganization();
        var league = await CreateLeague(org.Id, teamSize: 1, winningScore: 10);
        await CreateSeason(org.Id, league.Id);

        var (_, _, p1) = await SeedTestUser(org.Id, league.Id, "p1", "p1@test.com",
            OrganizationRole.Owner);
        var (_, _, p2) = await SeedTestUser(org.Id, league.Id, "p2", "p2@test.com");

        AuthenticateAs("p1");

        // Higher score is 9, not the required 10 → reject.
        var response = await Client.PostAsJsonAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches",
            new SubmitMatchRequest
            {
                Teams =
                [
                    new SubmitMatchTeamRequest { Players = [p1.Id], Score = 9 },
                    new SubmitMatchTeamRequest { Players = [p2.Id], Score = 5 }
                ]
            });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task SubmitMatch_FreeFormLeague_AcceptsAnyDistinctScores()
    {
        var org = await CreateOrganization();
        var league = await CreateLeague(org.Id, teamSize: 1, winningScore: null);
        await CreateSeason(org.Id, league.Id);

        var (_, _, p1) = await SeedTestUser(org.Id, league.Id, "p1", "p1@test.com",
            OrganizationRole.Owner);
        var (_, _, p2) = await SeedTestUser(org.Id, league.Id, "p2", "p2@test.com");

        AuthenticateAs("p1");

        // 21-19 table-tennis style — higher wins, no fixed target.
        var response = await Client.PostAsJsonAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches",
            new SubmitMatchRequest
            {
                Teams =
                [
                    new SubmitMatchTeamRequest { Players = [p1.Id], Score = 21 },
                    new SubmitMatchTeamRequest { Players = [p2.Id], Score = 19 }
                ]
            });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        // Free-form derives the winner from score magnitude — 21 beats 19.
        var match = await ReadJsonAsync<MatchResponse>(response);
        Assert.NotNull(match);
        var winner = Assert.Single(match!.Teams.Where(t => t.IsWinner));
        Assert.Equal(21, winner.Score);
    }

    [Fact]
    public async Task SubmitMatch_FreeFormScoreAboveCap_ReturnsBadRequest()
    {
        var org = await CreateOrganization();
        var league = await CreateLeague(org.Id, teamSize: 1, winningScore: null);
        await CreateSeason(org.Id, league.Id);

        var (_, _, p1) = await SeedTestUser(org.Id, league.Id, "p1", "p1@test.com",
            OrganizationRole.Owner);
        var (_, _, p2) = await SeedTestUser(org.Id, league.Id, "p2", "p2@test.com");

        AuthenticateAs("p1");

        // Free-form scores share the 255 sanity ceiling from league config.
        var response = await Client.PostAsJsonAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches",
            new SubmitMatchRequest
            {
                Teams =
                [
                    new SubmitMatchTeamRequest { Players = [p1.Id], Score = 999999 },
                    new SubmitMatchTeamRequest { Players = [p2.Id], Score = 19 }
                ]
            });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task SubmitMatch_TiedScores_ReturnsBadRequest()
    {
        var org = await CreateOrganization();
        var league = await CreateLeague(org.Id, teamSize: 1, winningScore: null);
        await CreateSeason(org.Id, league.Id);

        var (_, _, p1) = await SeedTestUser(org.Id, league.Id, "p1", "p1@test.com",
            OrganizationRole.Owner);
        var (_, _, p2) = await SeedTestUser(org.Id, league.Id, "p2", "p2@test.com");

        AuthenticateAs("p1");

        var response = await Client.PostAsJsonAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches",
            new SubmitMatchRequest
            {
                Teams =
                [
                    new SubmitMatchTeamRequest { Players = [p1.Id], Score = 11 },
                    new SubmitMatchTeamRequest { Players = [p2.Id], Score = 11 }
                ]
            });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task GetMatches_FilterByLeaguePlayerId_ReturnsOnlyParticipantMatches()
    {
        var org = await CreateOrganization();
        var league = await CreateLeague(org.Id);
        await CreateSeason(org.Id, league.Id);

        var (_, _, p1) = await SeedTestUser(org.Id, league.Id, "p1", "p1@test.com",
            OrganizationRole.Owner);
        var (_, _, p2) = await SeedTestUser(org.Id, league.Id, "p2", "p2@test.com");
        var (_, _, p3) = await SeedTestUser(org.Id, league.Id, "p3", "p3@test.com");
        var (_, _, p4) = await SeedTestUser(org.Id, league.Id, "p4", "p4@test.com");
        var (_, _, p5) = await SeedTestUser(org.Id, league.Id, "p5", "p5@test.com");
        var (_, _, p6) = await SeedTestUser(org.Id, league.Id, "p6", "p6@test.com");

        AuthenticateAs("p1");

        // Match A: p1 + p2 vs p3 + p4
        await Client.PostAsJsonAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches",
            new SubmitMatchRequest
            {
                Teams =
                [
                    new SubmitMatchTeamRequest { Players = [p1.Id, p2.Id], Score = 10 },
                    new SubmitMatchTeamRequest { Players = [p3.Id, p4.Id], Score = 5 }
                ]
            });

        // Match B: p3 + p4 vs p5 + p6 (no p1)
        await Client.PostAsJsonAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches",
            new SubmitMatchRequest
            {
                Teams =
                [
                    new SubmitMatchTeamRequest { Players = [p3.Id, p4.Id], Score = 10 },
                    new SubmitMatchTeamRequest { Players = [p5.Id, p6.Id], Score = 7 }
                ]
            });

        // Match C: p1 + p5 vs p2 + p6
        await Client.PostAsJsonAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches",
            new SubmitMatchRequest
            {
                Teams =
                [
                    new SubmitMatchTeamRequest { Players = [p1.Id, p5.Id], Score = 10 },
                    new SubmitMatchTeamRequest { Players = [p2.Id, p6.Id], Score = 8 }
                ]
            });

        var p1Resp = await Client.GetAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches?leaguePlayerId={p1.Id}");
        var p1Matches = await ReadJsonAsync<List<MatchResponse>>(p1Resp);
        Assert.NotNull(p1Matches);
        Assert.Equal(2, p1Matches.Count);
        Assert.All(p1Matches, m => Assert.Contains(m.Teams,
            t => t.Players.Any(pl => pl.LeaguePlayerId == p1.Id)));

        var p3Resp = await Client.GetAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches?leaguePlayerId={p3.Id}");
        var p3Matches = await ReadJsonAsync<List<MatchResponse>>(p3Resp);
        Assert.NotNull(p3Matches);
        Assert.Equal(2, p3Matches.Count);
    }

    [Fact]
    public async Task GetMatches_ReturnsLeagueScopedResults()
    {
        var org = await CreateOrganization();
        var league1 = await CreateLeague(org.Id, "League 1", "league-1");
        var league2 = await CreateLeague(org.Id, "League 2", "league-2");
        await CreateSeason(org.Id, league1.Id);
        await CreateSeason(org.Id, league2.Id);

        var (_, _, p1L1) = await SeedTestUser(org.Id, league1.Id, "p1", "p1@test.com",
            OrganizationRole.Owner);
        var (_, _, p2L1) = await SeedTestUser(org.Id, league1.Id, "p2", "p2@test.com");
        var (_, _, p3L1) = await SeedTestUser(org.Id, league1.Id, "p3", "p3@test.com");
        var (_, _, p4L1) = await SeedTestUser(org.Id, league1.Id, "p4", "p4@test.com");

        AuthenticateAs("p1");

        await Client.PostAsJsonAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league1.Id}/matches",
            new SubmitMatchRequest
            {
                Teams =
                [
                    new SubmitMatchTeamRequest { Players = [p1L1.Id, p2L1.Id], Score = 10 },
                    new SubmitMatchTeamRequest { Players = [p3L1.Id, p4L1.Id], Score = 5 }
                ]
            });

        var response = await Client.GetAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league1.Id}/matches");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var matches = await ReadJsonAsync<List<MatchResponse>>(response);
        Assert.NotNull(matches);
        Assert.Single(matches);
        Assert.Equal(league1.Id, matches[0].LeagueId);

        var emptyResponse = await Client.GetAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league2.Id}/matches");
        var emptyMatches = await ReadJsonAsync<List<MatchResponse>>(emptyResponse);
        Assert.NotNull(emptyMatches);
        Assert.Empty(emptyMatches);
    }

    [Fact]
    public async Task DeleteMatch_AsModerator_Succeeds()
    {
        var org = await CreateOrganization();
        var league = await CreateLeague(org.Id);
        await CreateSeason(org.Id, league.Id);

        var (_, _, player1) = await SeedTestUser(org.Id, league.Id, "p1", "p1@test.com",
            OrganizationRole.Moderator);
        var (_, _, player2) = await SeedTestUser(org.Id, league.Id, "p2", "p2@test.com");
        var (_, _, player3) = await SeedTestUser(org.Id, league.Id, "p3", "p3@test.com");
        var (_, _, player4) = await SeedTestUser(org.Id, league.Id, "p4", "p4@test.com");

        AuthenticateAs("p1");

        var submitResponse = await Client.PostAsJsonAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches",
            new SubmitMatchRequest
            {
                Teams =
                [
                    new SubmitMatchTeamRequest { Players = [player1.Id, player2.Id], Score = 10 },
                    new SubmitMatchTeamRequest { Players = [player3.Id, player4.Id], Score = 5 }
                ]
            });
        submitResponse.EnsureSuccessStatusCode();
        var match = await ReadJsonAsync<MatchResponse>(submitResponse);

        var deleteResponse = await Client.DeleteAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches/{match!.Id}");

        Assert.Equal(HttpStatusCode.NoContent, deleteResponse.StatusCode);

        var getResponse = await Client.GetAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches/{match.Id}");
        Assert.Equal(HttpStatusCode.NotFound, getResponse.StatusCode);
    }

    [Fact]
    public async Task DeleteMatch_WithFlag_RemovesMatchAndFlag()
    {
        // A flag references the match via a restricted FK (fk_match_flags_match).
        // Deleting a flagged match must clean up the flag first, otherwise the
        // delete fails with a foreign key violation.
        var org = await CreateOrganization();
        var league = await CreateLeague(org.Id);
        await CreateSeason(org.Id, league.Id);

        var (_, _, player1) = await SeedTestUser(org.Id, league.Id, "p1", "p1@test.com",
            OrganizationRole.Moderator);
        var (_, _, player2) = await SeedTestUser(org.Id, league.Id, "p2", "p2@test.com");
        var (_, _, player3) = await SeedTestUser(org.Id, league.Id, "p3", "p3@test.com");
        var (_, _, player4) = await SeedTestUser(org.Id, league.Id, "p4", "p4@test.com");

        AuthenticateAs("p1");

        var submitResponse = await Client.PostAsJsonAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches",
            new SubmitMatchRequest
            {
                Teams =
                [
                    new SubmitMatchTeamRequest { Players = [player1.Id, player2.Id], Score = 10 },
                    new SubmitMatchTeamRequest { Players = [player3.Id, player4.Id], Score = 5 }
                ]
            });
        submitResponse.EnsureSuccessStatusCode();
        var match = await ReadJsonAsync<MatchResponse>(submitResponse);

        var flagResponse = await Client.PostAsJsonAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/match-flags",
            new CreateMatchFlagRequest { MatchId = match!.Id, Reason = "Wrong score" });
        flagResponse.EnsureSuccessStatusCode();

        var deleteResponse = await Client.DeleteAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches/{match.Id}");

        Assert.Equal(HttpStatusCode.NoContent, deleteResponse.StatusCode);

        using var scope = Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ApiDbContext>();
        Assert.Null(await dbContext.V3Matches.FirstOrDefaultAsync(m => m.Id == match.Id));
        Assert.False(await dbContext.V3MatchFlags.AnyAsync(f => f.MatchId == match.Id));
    }

    [Fact]
    public async Task DeleteMatch_MostRecentMatch_RestoresPreviousRatings()
    {
        var org = await CreateOrganization();
        var league = await CreateLeague(org.Id);
        await CreateSeason(org.Id, league.Id);

        var (_, _, player1) = await SeedTestUser(org.Id, league.Id, "p1", "p1@test.com",
            OrganizationRole.Moderator);
        var (_, _, player2) = await SeedTestUser(org.Id, league.Id, "p2", "p2@test.com");
        var (_, _, player3) = await SeedTestUser(org.Id, league.Id, "p3", "p3@test.com");
        var (_, _, player4) = await SeedTestUser(org.Id, league.Id, "p4", "p4@test.com");

        AuthenticateAs("p1");

        var firstMatchResponse = await Client.PostAsJsonAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches",
            new SubmitMatchRequest
            {
                Teams =
                [
                    new SubmitMatchTeamRequest { Players = [player1.Id, player2.Id], Score = 10 },
                    new SubmitMatchTeamRequest { Players = [player3.Id, player4.Id], Score = 5 }
                ]
            });
        firstMatchResponse.EnsureSuccessStatusCode();

        var secondMatchResponse = await Client.PostAsJsonAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches",
            new SubmitMatchRequest
            {
                Teams =
                [
                    new SubmitMatchTeamRequest { Players = [player1.Id, player2.Id], Score = 5 },
                    new SubmitMatchTeamRequest { Players = [player3.Id, player4.Id], Score = 10 }
                ]
            });
        secondMatchResponse.EnsureSuccessStatusCode();
        var secondMatch = await ReadJsonAsync<MatchResponse>(secondMatchResponse);

        using (var scope = Factory.Services.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<ApiDbContext>();
            var playerBeforeDelete = await dbContext.LeaguePlayers.FindAsync(player1.Id);
            Assert.NotNull(playerBeforeDelete);
            Assert.Equal(1000, playerBeforeDelete.Mmr);
        }

        var deleteResponse = await Client.DeleteAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches/{secondMatch!.Id}");

        Assert.Equal(HttpStatusCode.NoContent, deleteResponse.StatusCode);

        using (var scope = Factory.Services.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<ApiDbContext>();
            var restoredPlayer = await dbContext.LeaguePlayers.FindAsync(player1.Id);
            Assert.NotNull(restoredPlayer);
            Assert.Equal(1025, restoredPlayer.Mmr);
        }
    }

    [Fact]
    public async Task DeleteMatch_OlderMatch_RemovesMatchAndItsRatingHistory()
    {
        // Older matches can be deleted; ratings for downstream matches go stale
        // until the caller invokes the recalc endpoint. This test verifies the
        // mechanical delete; the recalc test below verifies ratings can be fixed.
        var org = await CreateOrganization();
        var league = await CreateLeague(org.Id);
        await CreateSeason(org.Id, league.Id);

        var (_, _, player1) = await SeedTestUser(org.Id, league.Id, "p1", "p1@test.com",
            OrganizationRole.Moderator);
        var (_, _, player2) = await SeedTestUser(org.Id, league.Id, "p2", "p2@test.com");
        var (_, _, player3) = await SeedTestUser(org.Id, league.Id, "p3", "p3@test.com");
        var (_, _, player4) = await SeedTestUser(org.Id, league.Id, "p4", "p4@test.com");

        AuthenticateAs("p1");

        var firstMatchResponse = await Client.PostAsJsonAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches",
            new SubmitMatchRequest
            {
                Teams =
                [
                    new SubmitMatchTeamRequest { Players = [player1.Id, player2.Id], Score = 10 },
                    new SubmitMatchTeamRequest { Players = [player3.Id, player4.Id], Score = 5 }
                ]
            });
        firstMatchResponse.EnsureSuccessStatusCode();
        var firstMatch = await ReadJsonAsync<MatchResponse>(firstMatchResponse);

        var secondMatchResponse = await Client.PostAsJsonAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches",
            new SubmitMatchRequest
            {
                Teams =
                [
                    new SubmitMatchTeamRequest { Players = [player1.Id, player2.Id], Score = 5 },
                    new SubmitMatchTeamRequest { Players = [player3.Id, player4.Id], Score = 10 }
                ]
            });
        secondMatchResponse.EnsureSuccessStatusCode();

        var deleteResponse = await Client.DeleteAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches/{firstMatch!.Id}");

        Assert.Equal(HttpStatusCode.NoContent, deleteResponse.StatusCode);

        using var scope = Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ApiDbContext>();
        var deletedMatch = await dbContext.Set<V3Match>()
            .FirstOrDefaultAsync(m => m.Id == firstMatch.Id);
        Assert.Null(deletedMatch);

        var orphanedHistories = await dbContext.RatingHistories
            .Where(rh => rh.MatchId == firstMatch.Id)
            .CountAsync();
        Assert.Equal(0, orphanedHistories);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeleteMatch_OlderMatch_PutsPlayersWithNoLaterMatchBackToTheirRatingBefore(
        bool recalcFromNextMatch)
    {
        var org = await CreateOrganization();
        var league = await CreateLeague(org.Id);
        await CreateSeason(org.Id, league.Id);

        var (_, _, p1) = await SeedTestUser(org.Id, league.Id, "p1", "p1@test.com",
            OrganizationRole.Moderator);
        var (_, _, p2) = await SeedTestUser(org.Id, league.Id, "p2", "p2@test.com");
        var (_, _, p3) = await SeedTestUser(org.Id, league.Id, "p3", "p3@test.com");
        var (_, _, p4) = await SeedTestUser(org.Id, league.Id, "p4", "p4@test.com");
        var (_, _, p5) = await SeedTestUser(org.Id, league.Id, "p5", "p5@test.com");
        var (_, _, p6) = await SeedTestUser(org.Id, league.Id, "p6", "p6@test.com");
        var (_, _, p7) = await SeedTestUser(org.Id, league.Id, "p7", "p7@test.com");
        var all = new[] { p1, p2, p3, p4, p5, p6, p7 }.Select(p => p.Id).ToList();

        AuthenticateAs("p1");
        var matchesUrl = $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches";
        async Task<MatchResponse> Submit(Guid[] winners, Guid[] losers)
        {
            var response = await Client.PostAsJsonAsync(matchesUrl, new SubmitMatchRequest
            {
                Teams =
                [
                    new SubmitMatchTeamRequest { Players = [.. winners], Score = 10 },
                    new SubmitMatchTeamRequest { Players = [.. losers], Score = 5 }
                ]
            });
            response.EnsureSuccessStatusCode();
            return (await ReadJsonAsync<MatchResponse>(response))!;
        }

        var earlier = await Submit([p5.Id, p6.Id], [p3.Id, p4.Id]);
        // p7's only match, and p5's last; p1 and p2 play again after it.
        var deleted = await Submit([p5.Id, p7.Id], [p1.Id, p2.Id]);
        var next = await Submit([p1.Id, p2.Id], [p3.Id, p4.Id]);

        MMRProject.Api.Data.Entities.V3.RatingHistory p5AfterEarlier;
        LeaguePlayer p1BeforeDelete;
        using (var scope = Factory.Services.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<ApiDbContext>();
            p5AfterEarlier = await dbContext.RatingHistories
                .SingleAsync(rh => rh.MatchId == earlier.Id && rh.LeaguePlayerId == p5.Id);
            p1BeforeDelete = (await dbContext.LeaguePlayers.FindAsync(p1.Id))!;
            var p7BeforeDelete = (await dbContext.LeaguePlayers.FindAsync(p7.Id))!;
            Assert.NotEqual(1500, p7BeforeDelete.Mmr);
        }

        var deleteResponse = await Client.DeleteAsync($"{matchesUrl}/{deleted.Id}");
        Assert.Equal(HttpStatusCode.NoContent, deleteResponse.StatusCode);

        using (var scope = Factory.Services.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<ApiDbContext>();

            // No match left at all: back to the defaults.
            var p7Now = (await dbContext.LeaguePlayers.FindAsync(p7.Id))!;
            Assert.Equal((1500L, 25.0m, 8.333m), (p7Now.Mmr, p7Now.Mu, p7Now.Sigma));

            // An earlier match only: back to the rating it left them with.
            var p5Now = (await dbContext.LeaguePlayers.FindAsync(p5.Id))!;
            Assert.Equal((p5AfterEarlier.Mmr, p5AfterEarlier.Mu, p5AfterEarlier.Sigma),
                (p5Now.Mmr, p5Now.Mu, p5Now.Sigma));

            // A later match: left for the recalc that replays it.
            var p1Now = (await dbContext.LeaguePlayers.FindAsync(p1.Id))!;
            Assert.Equal((p1BeforeDelete.Mmr, p1BeforeDelete.Mu, p1BeforeDelete.Sigma),
                (p1Now.Mmr, p1Now.Mu, p1Now.Sigma));
        }

        var recalcResponse = await Client.PostAsync(recalcFromNextMatch
            ? $"{matchesUrl}/recalculate?fromMatchId={next.Id}"
            : $"{matchesUrl}/recalculate", null);
        Assert.Equal(HttpStatusCode.OK, recalcResponse.StatusCode);

        // After either recalc every player's rating is the one their last
        // remaining match gave them, or the defaults with none.
        using (var scope = Factory.Services.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<ApiDbContext>();
            foreach (var playerId in all)
            {
                var player = (await dbContext.LeaguePlayers.FindAsync(playerId))!;
                var last = await dbContext.RatingHistories
                    .Where(rh => rh.LeaguePlayerId == playerId)
                    .Join(dbContext.Set<V3Match>(), rh => rh.MatchId, m => m.Id, (rh, m) => new { rh, m })
                    .OrderByDescending(x => x.m.PlayedAt)
                    .ThenByDescending(x => x.m.RecordedAt)
                    .ThenByDescending(x => x.m.CreatedAt)
                    .Select(x => x.rh)
                    .FirstOrDefaultAsync();
                var expected = last is null
                    ? (1500L, 25.0m, 8.333m)
                    : (last.Mmr, last.Mu, last.Sigma);
                Assert.Equal(expected, (player.Mmr, player.Mu, player.Sigma));
            }
        }
    }

    [Fact]
    public async Task DeleteMatch_AfterAnEditTookAPlayerOut_PutsThatPlayerBackToo()
    {
        var org = await CreateOrganization();
        var league = await CreateLeague(org.Id);
        await CreateSeason(org.Id, league.Id);

        var (_, _, p1) = await SeedTestUser(org.Id, league.Id, "p1", "p1@test.com",
            OrganizationRole.Moderator);
        var (_, _, p2) = await SeedTestUser(org.Id, league.Id, "p2", "p2@test.com");
        var (_, _, p3) = await SeedTestUser(org.Id, league.Id, "p3", "p3@test.com");
        var (_, _, p4) = await SeedTestUser(org.Id, league.Id, "p4", "p4@test.com");
        var (_, _, p5) = await SeedTestUser(org.Id, league.Id, "p5", "p5@test.com");

        AuthenticateAs("p1");
        var matchesUrl = $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches";
        SubmitMatchRequest Teams(Guid[] winners, Guid[] losers) => new()
        {
            Teams =
            [
                new SubmitMatchTeamRequest { Players = [.. winners], Score = 10 },
                new SubmitMatchTeamRequest { Players = [.. losers], Score = 5 }
            ]
        };

        var response = await Client.PostAsJsonAsync(matchesUrl, Teams([p1.Id, p2.Id], [p3.Id, p4.Id]));
        response.EnsureSuccessStatusCode();
        var match = (await ReadJsonAsync<MatchResponse>(response))!;
        (await Client.PostAsJsonAsync(matchesUrl, Teams([p1.Id, p3.Id], [p4.Id, p5.Id])))
            .EnsureSuccessStatusCode();

        // "I never played this one": p2 is swapped for p5, with no recalc, and
        // the match is then deleted as a duplicate. It was p2's only match.
        (await Client.PatchAsJsonAsync($"{matchesUrl}/{match.Id}", Teams([p1.Id, p5.Id], [p3.Id, p4.Id])))
            .EnsureSuccessStatusCode();
        var deleteResponse = await Client.DeleteAsync($"{matchesUrl}/{match.Id}");
        Assert.Equal(HttpStatusCode.NoContent, deleteResponse.StatusCode);

        using var scope = Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ApiDbContext>();
        var p2Now = (await dbContext.LeaguePlayers.FindAsync(p2.Id))!;
        Assert.Equal((1500L, 25.0m, 8.333m), (p2Now.Mmr, p2Now.Mu, p2Now.Sigma));
    }

    [Fact]
    public async Task GetSingleMatch_ReturnsCorrectData()
    {
        var org = await CreateOrganization();
        var league = await CreateLeague(org.Id);
        var season = await CreateSeason(org.Id, league.Id);

        var (_, _, player1) = await SeedTestUser(org.Id, league.Id, "p1", "p1@test.com",
            OrganizationRole.Owner);
        var (_, _, player2) = await SeedTestUser(org.Id, league.Id, "p2", "p2@test.com");
        var (_, _, player3) = await SeedTestUser(org.Id, league.Id, "p3", "p3@test.com");
        var (_, _, player4) = await SeedTestUser(org.Id, league.Id, "p4", "p4@test.com");

        AuthenticateAs("p1");

        var submitResponse = await Client.PostAsJsonAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches",
            new SubmitMatchRequest
            {
                Teams =
                [
                    new SubmitMatchTeamRequest { Players = [player1.Id, player2.Id], Score = 10 },
                    new SubmitMatchTeamRequest { Players = [player3.Id, player4.Id], Score = 5 }
                ]
            });
        var created = await ReadJsonAsync<MatchResponse>(submitResponse);

        var response = await Client.GetAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches/{created!.Id}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var match = await ReadJsonAsync<MatchResponse>(response);
        Assert.NotNull(match);
        Assert.Equal(created.Id, match.Id);
        Assert.Equal(league.Id, match.LeagueId);
        Assert.Equal(season.Id, match.SeasonId);
        Assert.Equal(MatchSource.Manual, match.Source);
        Assert.Equal(2, match.Teams.Count);
        Assert.All(match.Teams, t => Assert.Equal(2, t.Players.Count));
    }

    [Fact]
    public async Task SubmitMatch_WithoutSeason_Fails()
    {
        var org = await CreateOrganization();
        var league = await CreateLeague(org.Id);
        // No season created

        var (_, _, player1) = await SeedTestUser(org.Id, league.Id, "p1", "p1@test.com",
            OrganizationRole.Owner);
        var (_, _, player2) = await SeedTestUser(org.Id, league.Id, "p2", "p2@test.com");
        var (_, _, player3) = await SeedTestUser(org.Id, league.Id, "p3", "p3@test.com");
        var (_, _, player4) = await SeedTestUser(org.Id, league.Id, "p4", "p4@test.com");

        AuthenticateAs("p1");

        var response = await Client.PostAsJsonAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches",
            new SubmitMatchRequest
            {
                Teams =
                [
                    new SubmitMatchTeamRequest { Players = [player1.Id, player2.Id], Score = 10 },
                    new SubmitMatchTeamRequest { Players = [player3.Id, player4.Id], Score = 5 }
                ]
            });

        Assert.True(response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound,
            $"Expected 400 or 404 but got {response.StatusCode}");
    }

    [Fact]
    public async Task SubmitMatch_WithInvalidPlayers_Fails()
    {
        var org = await CreateOrganization();
        var league = await CreateLeague(org.Id);
        await CreateSeason(org.Id, league.Id);

        var (_, _, player1) = await SeedTestUser(org.Id, league.Id, "p1", "p1@test.com",
            OrganizationRole.Owner);

        AuthenticateAs("p1");

        var fakeId1 = Guid.NewGuid();
        var fakeId2 = Guid.NewGuid();
        var fakeId3 = Guid.NewGuid();

        var response = await Client.PostAsJsonAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches",
            new SubmitMatchRequest
            {
                Teams =
                [
                    new SubmitMatchTeamRequest { Players = [player1.Id, fakeId1], Score = 10 },
                    new SubmitMatchTeamRequest { Players = [fakeId2, fakeId3], Score = 5 }
                ]
            });

        Assert.True(response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound,
            $"Expected 400 or 404 but got {response.StatusCode}");
    }

    [Fact]
    public async Task SubmitMatch_WithOrgMemberNotInLeague_AddsThemToLeague()
    {
        var org = await CreateOrganization();
        var league = await CreateLeague(org.Id);
        await CreateSeason(org.Id, league.Id);

        var (_, _, player1) = await SeedTestUser(org.Id, league.Id, "p1", "p1@test.com",
            OrganizationRole.Owner);
        var (_, _, player2) = await SeedTestUser(org.Id, league.Id, "p2", "p2@test.com");
        var (_, member3) = await SeedOrgMember(org.Id, "p3", "p3@test.com");
        var (_, _, player4) = await SeedTestUser(org.Id, league.Id, "p4", "p4@test.com");

        AuthenticateAs("p1");

        var response = await Client.PostAsJsonAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches",
            new
            {
                teams = new object[]
                {
                    new
                    {
                        players = new object[]
                        {
                            new { leaguePlayerId = player1.Id },
                            new { leaguePlayerId = player2.Id }
                        },
                        score = 10
                    },
                    new
                    {
                        players = new object[]
                        {
                            new { organizationMembershipId = member3.Id },
                            new { leaguePlayerId = player4.Id }
                        },
                        score = 5
                    }
                }
            });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        using var scope = Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ApiDbContext>();
        var addedPlayer = dbContext.LeaguePlayers.SingleOrDefault(lp =>
            lp.OrganizationId == org.Id
            && lp.LeagueId == league.Id
            && lp.OrganizationMembershipId == member3.Id);

        Assert.NotNull(addedPlayer);
    }

    [Fact]
    public async Task SubmitMatch_WithNewPlayer_CreatesProvisionalMembershipAndLeaguePlayer()
    {
        var org = await CreateOrganization();
        var league = await CreateLeague(org.Id);
        await CreateSeason(org.Id, league.Id);

        var (_, _, player1) = await SeedTestUser(org.Id, league.Id, "p1", "p1@test.com",
            OrganizationRole.Owner);
        var (_, _, player2) = await SeedTestUser(org.Id, league.Id, "p2", "p2@test.com");
        var (_, _, player3) = await SeedTestUser(org.Id, league.Id, "p3", "p3@test.com");

        AuthenticateAs("p1");

        var response = await Client.PostAsJsonAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches",
            new
            {
                teams = new object[]
                {
                    new
                    {
                        players = new object[]
                        {
                            new { leaguePlayerId = player1.Id },
                            new { leaguePlayerId = player2.Id }
                        },
                        score = 10
                    },
                    new
                    {
                        players = new object[]
                        {
                            new { leaguePlayerId = player3.Id },
                            new
                            {
                                newPlayer = new
                                {
                                    displayName = "New Recruit",
                                    username = "newr",
                                    email = "new-recruit@test.com"
                                }
                            }
                        },
                        score = 5
                    }
                }
            });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        using var scope = Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ApiDbContext>();
        var membership = dbContext.OrganizationMemberships.SingleOrDefault(m =>
            m.OrganizationId == org.Id && m.InviteEmail == "new-recruit@test.com");
        Assert.NotNull(membership);
        Assert.Equal(MembershipStatus.Invited, membership.Status);
        Assert.Equal("New Recruit", membership.DisplayName);
        Assert.Equal("newr", membership.Username);

        var leaguePlayer = dbContext.LeaguePlayers.SingleOrDefault(lp =>
            lp.OrganizationId == org.Id
            && lp.LeagueId == league.Id
            && lp.OrganizationMembershipId == membership.Id);
        Assert.NotNull(leaguePlayer);
    }

    [Fact]
    public async Task SubmitMatch_RatingHistoryCreated()
    {
        var org = await CreateOrganization();
        var league = await CreateLeague(org.Id);
        await CreateSeason(org.Id, league.Id);

        var (_, _, player1) = await SeedTestUser(org.Id, league.Id, "p1", "p1@test.com",
            OrganizationRole.Owner);
        var (_, _, player2) = await SeedTestUser(org.Id, league.Id, "p2", "p2@test.com");
        var (_, _, player3) = await SeedTestUser(org.Id, league.Id, "p3", "p3@test.com");
        var (_, _, player4) = await SeedTestUser(org.Id, league.Id, "p4", "p4@test.com");

        AuthenticateAs("p1");

        var response = await Client.PostAsJsonAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches",
            new SubmitMatchRequest
            {
                Teams =
                [
                    new SubmitMatchTeamRequest { Players = [player1.Id, player2.Id], Score = 10 },
                    new SubmitMatchTeamRequest { Players = [player3.Id, player4.Id], Score = 5 }
                ]
            });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var match = await ReadJsonAsync<MatchResponse>(response);

        // The rows exist; the API hides them while the players are placing.
        using var scope = Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ApiDbContext>();
        var historyPlayerIds = await dbContext.RatingHistories
            .Where(rh => rh.MatchId == match!.Id)
            .Select(rh => rh.LeaguePlayerId)
            .ToListAsync();
        Assert.Equivalent(new[] { player1.Id, player2.Id, player3.Id, player4.Id }, historyPlayerIds);
    }

    [Fact]
    public async Task SubmitMatch_WhenMmrCalculationFails_RollsBackPersistedMatch()
    {
        var org = await CreateOrganization();
        var league = await CreateLeague(org.Id);
        await CreateSeason(org.Id, league.Id);

        var (_, _, player1) = await SeedTestUser(org.Id, league.Id, "p1", "p1@test.com",
            OrganizationRole.Owner);
        var (_, _, player2) = await SeedTestUser(org.Id, league.Id, "p2", "p2@test.com");
        var (_, _, player3) = await SeedTestUser(org.Id, league.Id, "p3", "p3@test.com");
        var (_, _, player4) = await SeedTestUser(org.Id, league.Id, "p4", "p4@test.com");

        Factory.StubMmrCalculationApiClient.ThrowOnCalculate = true;
        AuthenticateAs("p1");

        var response = await Client.PostAsJsonAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches",
            new SubmitMatchRequest
            {
                Teams =
                [
                    new SubmitMatchTeamRequest { Players = [player1.Id, player2.Id], Score = 10 },
                    new SubmitMatchTeamRequest { Players = [player3.Id, player4.Id], Score = 5 }
                ]
            });

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);

        using var scope = Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ApiDbContext>();
        Assert.False(await dbContext.V3Matches.AnyAsync());
        Assert.False(await dbContext.RatingHistories.AnyAsync());
    }

    [Fact]
    public async Task GetMatches_FilterBySeasonId()
    {
        var org = await CreateOrganization();
        var league = await CreateLeague(org.Id);
        var season1 = await CreateSeason(org.Id, league.Id, DateTimeOffset.UtcNow.AddDays(-10));
        var season2 = await CreateSeason(org.Id, league.Id, DateTimeOffset.UtcNow);

        var (_, _, player1) = await SeedTestUser(org.Id, league.Id, "p1", "p1@test.com",
            OrganizationRole.Owner);
        var (_, _, player2) = await SeedTestUser(org.Id, league.Id, "p2", "p2@test.com");
        var (_, _, player3) = await SeedTestUser(org.Id, league.Id, "p3", "p3@test.com");
        var (_, _, player4) = await SeedTestUser(org.Id, league.Id, "p4", "p4@test.com");

        AuthenticateAs("p1");

        // Submit a match (lands in latest season = season2)
        await Client.PostAsJsonAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches",
            new SubmitMatchRequest
            {
                Teams =
                [
                    new SubmitMatchTeamRequest { Players = [player1.Id, player2.Id], Score = 10 },
                    new SubmitMatchTeamRequest { Players = [player3.Id, player4.Id], Score = 5 }
                ]
            });

        // Filter by season2 - should have the match
        var response1 = await Client.GetAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches?seasonId={season2.Id}");
        var matches1 = await ReadJsonAsync<List<MatchResponse>>(response1);
        Assert.NotNull(matches1);
        Assert.Single(matches1);

        // Filter by season1 - should be empty
        var response2 = await Client.GetAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches?seasonId={season1.Id}");
        var matches2 = await ReadJsonAsync<List<MatchResponse>>(response2);
        Assert.NotNull(matches2);
        Assert.Empty(matches2);
    }

    [Fact]
    public async Task GetMatches_Pagination()
    {
        var org = await CreateOrganization();
        var league = await CreateLeague(org.Id);
        await CreateSeason(org.Id, league.Id);

        var (_, _, player1) = await SeedTestUser(org.Id, league.Id, "p1", "p1@test.com",
            OrganizationRole.Owner);
        var (_, _, player2) = await SeedTestUser(org.Id, league.Id, "p2", "p2@test.com");
        var (_, _, player3) = await SeedTestUser(org.Id, league.Id, "p3", "p3@test.com");
        var (_, _, player4) = await SeedTestUser(org.Id, league.Id, "p4", "p4@test.com");

        AuthenticateAs("p1");

        // Submit 3 matches
        for (var i = 0; i < 3; i++)
        {
            await Client.PostAsJsonAsync(
                $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches",
                new SubmitMatchRequest
                {
                    Teams =
                    [
                        new SubmitMatchTeamRequest { Players = [player1.Id, player2.Id], Score = 10 },
                        new SubmitMatchTeamRequest { Players = [player3.Id, player4.Id], Score = 5 + i }
                    ]
                });
        }

        var response = await Client.GetAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches?limit=2");
        var matches = await ReadJsonAsync<List<MatchResponse>>(response);
        Assert.NotNull(matches);
        Assert.Equal(2, matches.Count);
    }

    [Fact]
    public async Task UpdateMatch_AsModerator_ReplacesTeamsAndScore()
    {
        var org = await CreateOrganization();
        var league = await CreateLeague(org.Id);
        await CreateSeason(org.Id, league.Id);

        var (_, _, player1) = await SeedTestUser(org.Id, league.Id, "p1", "p1@test.com",
            OrganizationRole.Moderator);
        var (_, _, player2) = await SeedTestUser(org.Id, league.Id, "p2", "p2@test.com");
        var (_, _, player3) = await SeedTestUser(org.Id, league.Id, "p3", "p3@test.com");
        var (_, _, player4) = await SeedTestUser(org.Id, league.Id, "p4", "p4@test.com");
        var (_, _, player5) = await SeedTestUser(org.Id, league.Id, "p5", "p5@test.com");

        AuthenticateAs("p1");

        var submitResponse = await Client.PostAsJsonAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches",
            new SubmitMatchRequest
            {
                Teams =
                [
                    new SubmitMatchTeamRequest { Players = [player1.Id, player2.Id], Score = 10 },
                    new SubmitMatchTeamRequest { Players = [player3.Id, player4.Id], Score = 5 }
                ]
            });
        var match = await ReadJsonAsync<MatchResponse>(submitResponse);
        Assert.NotNull(match);

        var updateResponse = await Client.PatchAsJsonAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches/{match.Id}",
            new SubmitMatchRequest
            {
                Teams =
                [
                    new SubmitMatchTeamRequest { Players = [player1.Id, player5.Id], Score = 7 },
                    new SubmitMatchTeamRequest { Players = [player3.Id, player4.Id], Score = 10 }
                ]
            });

        Assert.Equal(HttpStatusCode.OK, updateResponse.StatusCode);
        var updated = await ReadJsonAsync<MatchResponse>(updateResponse);
        Assert.NotNull(updated);

        var team1 = updated.Teams.OrderBy(t => t.Index).First();
        Assert.Equal(7, team1.Score);
        Assert.Contains(team1.Players, p => p.LeaguePlayerId == player5.Id);
        Assert.DoesNotContain(team1.Players, p => p.LeaguePlayerId == player2.Id);

        var team2 = updated.Teams.OrderBy(t => t.Index).Last();
        Assert.Equal(10, team2.Score);
        Assert.True(team2.IsWinner);
        Assert.False(team1.IsWinner);
    }

    [Fact]
    public async Task UpdateMatch_DuplicatePlayer_Returns400()
    {
        var org = await CreateOrganization();
        var league = await CreateLeague(org.Id);
        await CreateSeason(org.Id, league.Id);

        var (_, _, player1) = await SeedTestUser(org.Id, league.Id, "p1", "p1@test.com",
            OrganizationRole.Moderator);
        var (_, _, player2) = await SeedTestUser(org.Id, league.Id, "p2", "p2@test.com");
        var (_, _, player3) = await SeedTestUser(org.Id, league.Id, "p3", "p3@test.com");
        var (_, _, player4) = await SeedTestUser(org.Id, league.Id, "p4", "p4@test.com");

        AuthenticateAs("p1");

        var submitResponse = await Client.PostAsJsonAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches",
            new SubmitMatchRequest
            {
                Teams =
                [
                    new SubmitMatchTeamRequest { Players = [player1.Id, player2.Id], Score = 10 },
                    new SubmitMatchTeamRequest { Players = [player3.Id, player4.Id], Score = 5 }
                ]
            });
        var match = await ReadJsonAsync<MatchResponse>(submitResponse);

        var updateResponse = await Client.PatchAsJsonAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches/{match!.Id}",
            new SubmitMatchRequest
            {
                Teams =
                [
                    new SubmitMatchTeamRequest { Players = [player1.Id, player1.Id], Score = 10 },
                    new SubmitMatchTeamRequest { Players = [player3.Id, player4.Id], Score = 5 }
                ]
            });

        Assert.Equal(HttpStatusCode.BadRequest, updateResponse.StatusCode);
    }

    [Fact]
    public async Task UpdateMatch_MatchFromAnotherOrg_Returns404()
    {
        var orgA = await CreateOrganization("Org A", "org-a");
        var leagueA = await CreateLeague(orgA.Id, "League A", "league-a");
        await CreateSeason(orgA.Id, leagueA.Id);

        var (_, _, a1) = await SeedTestUser(orgA.Id, leagueA.Id, "a1", "a1@test.com",
            OrganizationRole.Moderator);
        var (_, _, a2) = await SeedTestUser(orgA.Id, leagueA.Id, "a2", "a2@test.com");
        var (_, _, a3) = await SeedTestUser(orgA.Id, leagueA.Id, "a3", "a3@test.com");
        var (_, _, a4) = await SeedTestUser(orgA.Id, leagueA.Id, "a4", "a4@test.com");

        AuthenticateAs("a1");
        var submitResponse = await Client.PostAsJsonAsync(
            $"api/v3/organizations/{orgA.Id}/leagues/{leagueA.Id}/matches",
            new SubmitMatchRequest
            {
                Teams =
                [
                    new SubmitMatchTeamRequest { Players = [a1.Id, a2.Id], Score = 10 },
                    new SubmitMatchTeamRequest { Players = [a3.Id, a4.Id], Score = 5 }
                ]
            });
        var match = await ReadJsonAsync<MatchResponse>(submitResponse);
        Assert.NotNull(match);

        var orgB = await CreateOrganization("Org B", "org-b");
        var leagueB = await CreateLeague(orgB.Id, "League B", "league-b");
        await CreateSeason(orgB.Id, leagueB.Id);

        var (_, _, b1) = await SeedTestUser(orgB.Id, leagueB.Id, "b1", "b1@test.com",
            OrganizationRole.Moderator);
        var (_, _, b2) = await SeedTestUser(orgB.Id, leagueB.Id, "b2", "b2@test.com");
        var (_, _, b3) = await SeedTestUser(orgB.Id, leagueB.Id, "b3", "b3@test.com");
        var (_, _, b4) = await SeedTestUser(orgB.Id, leagueB.Id, "b4", "b4@test.com");

        // Moderator of B is authorized for B's route, but the match id belongs
        // to A — the lookup must be scoped by org/league, not by id alone.
        AuthenticateAs("b1");
        var updateResponse = await Client.PatchAsJsonAsync(
            $"api/v3/organizations/{orgB.Id}/leagues/{leagueB.Id}/matches/{match.Id}",
            new SubmitMatchRequest
            {
                Teams =
                [
                    new SubmitMatchTeamRequest { Players = [b1.Id, b2.Id], Score = 10 },
                    new SubmitMatchTeamRequest { Players = [b3.Id, b4.Id], Score = 0 }
                ]
            });

        Assert.Equal(HttpStatusCode.NotFound, updateResponse.StatusCode);

        using var scope = Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ApiDbContext>();
        // Counted first: a regression that wiped A's rows without rebuilding
        // them would leave this empty, and Assert.All passes on empty.
        var teams = await dbContext.Set<MatchTeam>()
            .Where(t => t.MatchId == match.Id)
            .ToListAsync();
        Assert.Equal(2, teams.Count);
        Assert.All(teams, t => Assert.Equal(leagueA.Id, t.LeagueId));
        Assert.Equal([5, 10], teams.Select(t => t.Score).Order());
    }

    [Fact]
    public async Task UpdateMatch_OverlappingEdits_AllSucceedAndLeaveMatchIntact()
    {
        var org = await CreateOrganization();
        var league = await CreateLeague(org.Id);
        await CreateSeason(org.Id, league.Id);

        var (_, _, player1) = await SeedTestUser(org.Id, league.Id, "p1", "p1@test.com",
            OrganizationRole.Moderator);
        var (_, _, player2) = await SeedTestUser(org.Id, league.Id, "p2", "p2@test.com");
        var (_, _, player3) = await SeedTestUser(org.Id, league.Id, "p3", "p3@test.com");
        var (_, _, player4) = await SeedTestUser(org.Id, league.Id, "p4", "p4@test.com");

        AuthenticateAs("p1");

        var submitResponse = await Client.PostAsJsonAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches",
            new SubmitMatchRequest
            {
                Teams =
                [
                    new SubmitMatchTeamRequest { Players = [player1.Id, player2.Id], Score = 10 },
                    new SubmitMatchTeamRequest { Players = [player3.Id, player4.Id], Score = 5 }
                ]
            });
        var match = await ReadJsonAsync<MatchResponse>(submitResponse);
        Assert.NotNull(match);

        var url = $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches/{match.Id}";

        // Two PATCHes for one match must serialize rather than rebuild the team
        // rows the other is deleting.
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var first = Client.PatchAsJsonAsync(url, new SubmitMatchRequest
            {
                Teams =
                [
                    new SubmitMatchTeamRequest { Players = [player1.Id, player2.Id], Score = 10 },
                    new SubmitMatchTeamRequest { Players = [player3.Id, player4.Id], Score = 4 }
                ]
            });
            var second = Client.PatchAsJsonAsync(url, new SubmitMatchRequest
            {
                Teams =
                [
                    new SubmitMatchTeamRequest { Players = [player1.Id, player2.Id], Score = 6 },
                    new SubmitMatchTeamRequest { Players = [player3.Id, player4.Id], Score = 10 }
                ]
            });

            var responses = await Task.WhenAll(first, second);

            Assert.All(responses, r =>
                Assert.True(r.StatusCode == HttpStatusCode.OK,
                    $"attempt {attempt}: concurrent edit returned {(int)r.StatusCode}"));

            // Each response must describe its own edit as one coherent match.
            // Mapping the reply after the commit would let the other edit's
            // write arrive instead, or alongside this request's still-tracked
            // teams. That only shows when the other edit commits in the gap, so
            // this can miss such a regression on a given run.
            (int Team0, int Team1)[] expectedScores = [(10, 4), (6, 10)];
            for (var i = 0; i < responses.Length; i++)
            {
                var body = await ReadJsonAsync<MatchResponse>(responses[i]);
                Assert.NotNull(body);
                Assert.Equal(2, body.Teams.Count);
                Assert.Equal([0, 1], body.Teams.Select(t => t.Index).Order());
                Assert.All(body.Teams, t => Assert.Equal(2, t.Players.Count));
                Assert.Equal(expectedScores[i],
                    (body.Teams.Single(t => t.Index == 0).Score, body.Teams.Single(t => t.Index == 1).Score));
            }
        }

        using var scope = Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ApiDbContext>();

        var teams = await dbContext.Set<MatchTeam>()
            .Include(t => t.Players)
            .Where(t => t.MatchId == match.Id)
            .ToListAsync();

        Assert.Equal(2, teams.Count);
        Assert.All(teams, t => Assert.Equal(2, t.Players.Count));

        // One edit must have won wholesale — a mix of both would also leave two
        // teams of two, so the scores are what pin it. The edits differ on both
        // teams for that reason.
        var team0 = teams.Single(t => t.Index == 0);
        var team1 = teams.Single(t => t.Index == 1);
        Assert.Contains((team0.Score, team1.Score), new[] { (10, 4), (6, 10) });
        Assert.Equal(team0.Score > team1.Score, team0.IsWinner);
        Assert.Equal(team1.Score > team0.Score, team1.IsWinner);
    }

    [Fact]
    public async Task UpdateMatch_OverlappingEditsAddingOneNewPlayer_CreateItOnce()
    {
        var org = await CreateOrganization();
        var league = await CreateLeague(org.Id);
        await CreateSeason(org.Id, league.Id);

        var (_, _, player1) = await SeedTestUser(org.Id, league.Id, "p1", "p1@test.com",
            OrganizationRole.Moderator);
        var (_, _, player2) = await SeedTestUser(org.Id, league.Id, "p2", "p2@test.com");
        var (_, _, player3) = await SeedTestUser(org.Id, league.Id, "p3", "p3@test.com");
        var (_, _, player4) = await SeedTestUser(org.Id, league.Id, "p4", "p4@test.com");

        AuthenticateAs("p1");

        var submitResponse = await Client.PostAsJsonAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches",
            new SubmitMatchRequest
            {
                Teams =
                [
                    new SubmitMatchTeamRequest { Players = [player1.Id, player2.Id], Score = 10 },
                    new SubmitMatchTeamRequest { Players = [player3.Id, player4.Id], Score = 5 }
                ]
            });
        var match = await ReadJsonAsync<MatchResponse>(submitResponse);
        Assert.NotNull(match);

        var url = $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches/{match.Id}";

        // Each attempt names a guest nobody has recorded yet. The queued edit
        // must find the guest the other one created, not insert it again.
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var email = $"late-guest-{attempt}@test.com";
            SubmitMatchRequest Edit(int score) => new()
            {
                Teams =
                [
                    new SubmitMatchTeamRequest { Players = [player1.Id, player2.Id], Score = 10 },
                    new SubmitMatchTeamRequest
                    {
                        Players =
                        [
                            player3.Id,
                            new SubmitMatchPlayerRequest
                            {
                                NewPlayer = new CreateMatchPlayerRequest
                                {
                                    DisplayName = "Late Guest",
                                    Email = email,
                                },
                            },
                        ],
                        Score = score,
                    },
                ]
            };

            var responses = await Task.WhenAll(
                Client.PatchAsJsonAsync(url, Edit(4)),
                Client.PatchAsJsonAsync(url, Edit(6)));

            Assert.All(responses, r =>
                Assert.True(r.StatusCode == HttpStatusCode.OK,
                    $"attempt {attempt}: concurrent edit returned {(int)r.StatusCode}"));

            using var scope = Factory.Services.CreateScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<ApiDbContext>();
            Assert.Equal(1, await dbContext.OrganizationMemberships
                .CountAsync(m => m.OrganizationId == org.Id && m.InviteEmail == email));
        }
    }

    [Fact]
    public async Task UpdateAndDeleteSameMatchConcurrently_NeitherFailsWithServerError()
    {
        var org = await CreateOrganization();
        var league = await CreateLeague(org.Id);
        await CreateSeason(org.Id, league.Id);

        var (_, _, player1) = await SeedTestUser(org.Id, league.Id, "p1", "p1@test.com",
            OrganizationRole.Moderator);
        var (_, _, player2) = await SeedTestUser(org.Id, league.Id, "p2", "p2@test.com");
        var (_, _, player3) = await SeedTestUser(org.Id, league.Id, "p3", "p3@test.com");
        var (_, _, player4) = await SeedTestUser(org.Id, league.Id, "p4", "p4@test.com");

        AuthenticateAs("p1");

        // An edit and a delete of the same match touch the match row and its
        // child rows in opposite orders unless both take the match row lock
        // first, which deadlocks one of them into a 500.
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var submitResponse = await Client.PostAsJsonAsync(
                $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches",
                new SubmitMatchRequest
                {
                    Teams =
                    [
                        new SubmitMatchTeamRequest { Players = [player1.Id, player2.Id], Score = 10 },
                        new SubmitMatchTeamRequest { Players = [player3.Id, player4.Id], Score = 5 }
                    ]
                });
            var match = await ReadJsonAsync<MatchResponse>(submitResponse);
            Assert.NotNull(match);

            var url = $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches/{match.Id}";

            var update = Client.PatchAsJsonAsync(url, new SubmitMatchRequest
            {
                Teams =
                [
                    new SubmitMatchTeamRequest { Players = [player1.Id, player2.Id], Score = 10 },
                    new SubmitMatchTeamRequest { Players = [player3.Id, player4.Id], Score = 8 }
                ]
            });
            var delete = Client.DeleteAsync(url);

            await Task.WhenAll(update, delete);

            // Whichever loses may 404 — it may not blow up. A PostgreSQL
            // deadlock (40P01) surfaces here as a 500.
            Assert.True(update.Result.StatusCode != HttpStatusCode.InternalServerError,
                $"attempt {attempt}: concurrent update returned 500");
            Assert.True(delete.Result.StatusCode != HttpStatusCode.InternalServerError,
                $"attempt {attempt}: concurrent delete returned 500");
        }
    }

    [Fact]
    public async Task UpdateMatch_DoesNotQueueBehindAKeyShareLockOnTheMatch()
    {
        var org = await CreateOrganization();
        var league = await CreateLeague(org.Id);
        await CreateSeason(org.Id, league.Id);

        var (_, _, player1) = await SeedTestUser(org.Id, league.Id, "p1", "p1@test.com",
            OrganizationRole.Moderator);
        var (_, _, player2) = await SeedTestUser(org.Id, league.Id, "p2", "p2@test.com");
        var (_, _, player3) = await SeedTestUser(org.Id, league.Id, "p3", "p3@test.com");
        var (_, _, player4) = await SeedTestUser(org.Id, league.Id, "p4", "p4@test.com");

        AuthenticateAs("p1");

        var submitResponse = await Client.PostAsJsonAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches",
            new SubmitMatchRequest
            {
                Teams =
                [
                    new SubmitMatchTeamRequest { Players = [player1.Id, player2.Id], Score = 10 },
                    new SubmitMatchTeamRequest { Players = [player3.Id, player4.Id], Score = 5 }
                ]
            });
        var match = await ReadJsonAsync<MatchResponse>(submitResponse);
        Assert.NotNull(match);

        // Inserting anything that references a match — a flag, a rating history
        // row from a recalc — holds FOR KEY SHARE on the match row for the life
        // of that transaction. An edit must not wait for it; only other edits
        // and deletes should. Fails if the lock is widened to FOR UPDATE.
        await using var connection = new NpgsqlConnection(postgres.GetConnectionString());
        await connection.OpenAsync();
        await using var keyShare = await connection.BeginTransactionAsync();
        await using (var command = new NpgsqlCommand(
            "SELECT id FROM matches WHERE id = @id FOR KEY SHARE", connection, keyShare))
        {
            command.Parameters.AddWithValue("id", match.Id);
            await command.ExecuteNonQueryAsync();
        }

        var update = Client.PatchAsJsonAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches/{match.Id}",
            new SubmitMatchRequest
            {
                Teams =
                [
                    new SubmitMatchTeamRequest { Players = [player1.Id, player2.Id], Score = 10 },
                    new SubmitMatchTeamRequest { Players = [player3.Id, player4.Id], Score = 7 }
                ]
            });

        var finished = await Task.WhenAny(update, Task.Delay(TimeSpan.FromSeconds(5)));

        Assert.True(finished == update, "the edit blocked behind a key-share lock on the match row");
        Assert.Equal(HttpStatusCode.OK, update.Result.StatusCode);

        await keyShare.RollbackAsync();
    }

    [Fact]
    public async Task GetMatch_WithStaleTrackedTeams_ReturnsOnlyThePersistedRows()
    {
        var org = await CreateOrganization();
        var league = await CreateLeague(org.Id);
        await CreateSeason(org.Id, league.Id);

        var (_, _, player1) = await SeedTestUser(org.Id, league.Id, "p1", "p1@test.com",
            OrganizationRole.Moderator);
        var (_, _, player2) = await SeedTestUser(org.Id, league.Id, "p2", "p2@test.com");
        var (_, _, player3) = await SeedTestUser(org.Id, league.Id, "p3", "p3@test.com");
        var (_, _, player4) = await SeedTestUser(org.Id, league.Id, "p4", "p4@test.com");

        AuthenticateAs("p1");

        var submitResponse = await Client.PostAsJsonAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches",
            new SubmitMatchRequest
            {
                Teams =
                [
                    new SubmitMatchTeamRequest { Players = [player1.Id, player2.Id], Score = 10 },
                    new SubmitMatchTeamRequest { Players = [player3.Id, player4.Id], Score = 5 }
                ]
            });
        var match = await ReadJsonAsync<MatchResponse>(submitResponse);
        Assert.NotNull(match);

        using var scope = Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ApiDbContext>();
        var matchesService = scope.ServiceProvider.GetRequiredService<IV3MatchesService>();

        // The state UpdateMatchAsync is in after rebuilding a match: team
        // entities tracked in this DbContext whose rows another transaction has
        // since replaced. A tracked read splices them into match.Teams next to
        // the rows actually in the table, and the caller gets four teams.
        foreach (var index in new[] { 0, 1 })
        {
            dbContext.Set<MatchTeam>().Attach(new MatchTeam
            {
                Id = Guid.NewGuid(),
                OrganizationId = org.Id,
                LeagueId = league.Id,
                MatchId = match.Id,
                Index = index,
                Score = 99,
            });
        }

        var response = await matchesService.GetMatchAsync(org.Id, league.Id, match.Id);

        Assert.Equal(2, response.Teams.Count);
        Assert.DoesNotContain(response.Teams, t => t.Score == 99);
        Assert.Equal([0, 1], response.Teams.Select(t => t.Index).Order());
    }

    [Fact]
    public async Task RecalculateMatches_RebuildsRatingHistoryFromMatch()
    {
        var org = await CreateOrganization();
        var league = await CreateLeague(org.Id);
        await CreateSeason(org.Id, league.Id);

        var (_, _, player1) = await SeedTestUser(org.Id, league.Id, "p1", "p1@test.com",
            OrganizationRole.Moderator);
        var (_, _, player2) = await SeedTestUser(org.Id, league.Id, "p2", "p2@test.com");
        var (_, _, player3) = await SeedTestUser(org.Id, league.Id, "p3", "p3@test.com");
        var (_, _, player4) = await SeedTestUser(org.Id, league.Id, "p4", "p4@test.com");

        AuthenticateAs("p1");

        // First match: p1+p2 win 10-5
        var firstResponse = await Client.PostAsJsonAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches",
            new SubmitMatchRequest
            {
                Teams =
                [
                    new SubmitMatchTeamRequest { Players = [player1.Id, player2.Id], Score = 10 },
                    new SubmitMatchTeamRequest { Players = [player3.Id, player4.Id], Score = 5 }
                ]
            });
        var firstMatch = await ReadJsonAsync<MatchResponse>(firstResponse);

        // Second match: p1+p2 win again 10-5
        var secondResponse = await Client.PostAsJsonAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches",
            new SubmitMatchRequest
            {
                Teams =
                [
                    new SubmitMatchTeamRequest { Players = [player1.Id, player2.Id], Score = 10 },
                    new SubmitMatchTeamRequest { Players = [player3.Id, player4.Id], Score = 6 }
                ]
            });
        secondResponse.EnsureSuccessStatusCode();

        long mmrAfterTwoWins;
        using (var scope = Factory.Services.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<ApiDbContext>();
            var p1Reload = await dbContext.LeaguePlayers.FindAsync(player1.Id);
            mmrAfterTwoWins = p1Reload!.Mmr;
        }

        // Edit the first match: p3+p4 win instead. Without recalc, the rating
        // history is now wrong for both matches.
        var updateResponse = await Client.PatchAsJsonAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches/{firstMatch!.Id}",
            new SubmitMatchRequest
            {
                Teams =
                [
                    new SubmitMatchTeamRequest { Players = [player1.Id, player2.Id], Score = 5 },
                    new SubmitMatchTeamRequest { Players = [player3.Id, player4.Id], Score = 10 }
                ]
            });
        updateResponse.EnsureSuccessStatusCode();

        // Recalc from the edited match onwards.
        var recalcResponse = await Client.PostAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches/recalculate?fromMatchId={firstMatch.Id}",
            null);

        Assert.Equal(HttpStatusCode.OK, recalcResponse.StatusCode);
        var recalc = await ReadJsonAsync<RecalculateMatchesResponse>(recalcResponse);
        Assert.NotNull(recalc);
        Assert.Equal(2, recalc.MatchCount);
        Assert.Equal(firstMatch.Id, recalc.FromMatchId);

        using (var scope = Factory.Services.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<ApiDbContext>();

            // After recalc, p1 has lost twice. New MMR must be lower than after
            // two wins.
            var p1Reload = await dbContext.LeaguePlayers.FindAsync(player1.Id);
            Assert.NotNull(p1Reload);
            Assert.True(p1Reload.Mmr < mmrAfterTwoWins,
                $"Expected p1 MMR after two losses ({p1Reload.Mmr}) to be less than after two wins ({mmrAfterTwoWins})");

            // Exactly two RatingHistory rows per affected player (one per match).
            var historyCount = await dbContext.RatingHistories
                .Where(rh => rh.LeaguePlayerId == player1.Id)
                .CountAsync();
            Assert.Equal(2, historyCount);
        }
    }

    [Fact]
    public async Task RecalculateMatches_WithoutFromMatchId_ReplaysWholeSeason()
    {
        var org = await CreateOrganization();
        var league = await CreateLeague(org.Id);
        await CreateSeason(org.Id, league.Id);

        var (_, _, player1) = await SeedTestUser(org.Id, league.Id, "p1", "p1@test.com",
            OrganizationRole.Moderator);
        var (_, _, player2) = await SeedTestUser(org.Id, league.Id, "p2", "p2@test.com");
        var (_, _, player3) = await SeedTestUser(org.Id, league.Id, "p3", "p3@test.com");
        var (_, _, player4) = await SeedTestUser(org.Id, league.Id, "p4", "p4@test.com");

        AuthenticateAs("p1");

        for (var i = 0; i < 3; i++)
        {
            var response = await Client.PostAsJsonAsync(
                $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches",
                new SubmitMatchRequest
                {
                    Teams =
                    [
                        new SubmitMatchTeamRequest { Players = [player1.Id, player2.Id], Score = 10 },
                        new SubmitMatchTeamRequest { Players = [player3.Id, player4.Id], Score = 5 + i }
                    ]
                });
            response.EnsureSuccessStatusCode();
        }

        var recalcResponse = await Client.PostAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches/recalculate",
            null);

        Assert.Equal(HttpStatusCode.OK, recalcResponse.StatusCode);
        var recalc = await ReadJsonAsync<RecalculateMatchesResponse>(recalcResponse);
        Assert.NotNull(recalc);
        Assert.Equal(3, recalc.MatchCount);
        Assert.Null(recalc.FromMatchId);

        using var scope = Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ApiDbContext>();
        var historyCount = await dbContext.RatingHistories
            .Where(rh => rh.LeaguePlayerId == player1.Id)
            .CountAsync();
        Assert.Equal(3, historyCount);
    }

    [Fact]
    public async Task SubmitMatch_FirstMatchOfNewSeason_FlagsPreviousSeasonAndRecordsZeroDelta()
    {
        var org = await CreateOrganization();
        var league = await CreateLeague(org.Id);
        await CreateSeason(org.Id, league.Id, DateTimeOffset.UtcNow.AddDays(-90));

        var (_, _, p1) = await SeedTestUser(org.Id, league.Id, "p1", "p1@test.com",
            OrganizationRole.Owner);
        var (_, _, p2) = await SeedTestUser(org.Id, league.Id, "p2", "p2@test.com");
        var (_, _, p3) = await SeedTestUser(org.Id, league.Id, "p3", "p3@test.com");
        var (_, _, p4) = await SeedTestUser(org.Id, league.Id, "p4", "p4@test.com");
        Guid[] playerIds = [p1.Id, p2.Id, p3.Id, p4.Id];

        AuthenticateAs("p1");

        // One past-season match so each player has a prior rating row.
        var pastResponse = await Client.PostAsJsonAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches",
            new SubmitMatchRequest
            {
                Teams =
                [
                    new SubmitMatchTeamRequest { Players = [p1.Id, p2.Id], Score = 10 },
                    new SubmitMatchTeamRequest { Players = [p3.Id, p4.Id], Score = 5 }
                ]
            });
        pastResponse.EnsureSuccessStatusCode();

        // The lp values right now represent the end of the past season — what we
        // expect the service to forward verbatim on the first new-season match.
        Dictionary<Guid, (decimal Mu, decimal Sigma)> endOfPastSeasonByPlayer;
        using (var scope = Factory.Services.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<ApiDbContext>();
            endOfPastSeasonByPlayer = (await dbContext.LeaguePlayers
                .Where(lp => playerIds.Contains(lp.Id))
                .ToListAsync())
                .ToDictionary(lp => lp.Id, lp => (lp.Mu, lp.Sigma));
        }

        await CreateSeason(org.Id, league.Id, DateTimeOffset.UtcNow);
        Factory.StubMmrCalculationApiClient.ResetRequests();

        var firstResponse = await Client.PostAsJsonAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches",
            new SubmitMatchRequest
            {
                Teams =
                [
                    new SubmitMatchTeamRequest { Players = [p1.Id, p2.Id], Score = 10 },
                    new SubmitMatchTeamRequest { Players = [p3.Id, p4.Id], Score = 6 }
                ]
            });
        firstResponse.EnsureSuccessStatusCode();
        var firstMatch = await ReadJsonAsync<MatchResponse>(firstResponse);
        Assert.NotNull(firstMatch);

        // Exactly one calc request was sent — the new-season match.
        Assert.Single(Factory.StubMmrCalculationApiClient.Requests);
        var firstRequest = Factory.StubMmrCalculationApiClient.Requests[0];
        var firstRequestPlayers = firstRequest.Team1.Players.Concat(firstRequest.Team2.Players).ToList();

        // Every player was flagged as bringing a previous-season rating.
        Assert.Equal(4, firstRequestPlayers.Count);
        Assert.All(firstRequestPlayers, p => Assert.True(p.IsPreviousSeasonRating));

        // The mu/sigma the service sent are the end-of-past-season state, not
        // defaults — i.e. previous-season skill is carried forward to the calc.
        var expectedMu = endOfPastSeasonByPlayer.Values.Select(v => v.Mu).OrderBy(x => x).ToArray();
        var expectedSigma = endOfPastSeasonByPlayer.Values.Select(v => v.Sigma).OrderBy(x => x).ToArray();
        var actualMu = firstRequestPlayers.Select(p => p.Mu!.Value).OrderBy(x => x).ToArray();
        var actualSigma = firstRequestPlayers.Select(p => p.Sigma!.Value).OrderBy(x => x).ToArray();
        Assert.Equal(expectedMu, actualMu);
        Assert.Equal(expectedSigma, actualSigma);

        // Recorded delta is 0 for the first-of-season match.
        using (var scope = Factory.Services.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<ApiDbContext>();
            var firstHistories = await dbContext.RatingHistories
                .Where(rh => rh.MatchId == firstMatch!.Id)
                .ToListAsync();
            Assert.Equal(4, firstHistories.Count);
            Assert.All(firstHistories, rh => Assert.Equal(0, rh.Delta));
        }

        // A second match in the new season: the players now have current-season
        // history, so the flag is no longer set and the recorded delta is non-zero.
        Factory.StubMmrCalculationApiClient.ResetRequests();
        var secondResponse = await Client.PostAsJsonAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches",
            new SubmitMatchRequest
            {
                Teams =
                [
                    new SubmitMatchTeamRequest { Players = [p1.Id, p2.Id], Score = 10 },
                    new SubmitMatchTeamRequest { Players = [p3.Id, p4.Id], Score = 7 }
                ]
            });
        secondResponse.EnsureSuccessStatusCode();
        var secondMatch = await ReadJsonAsync<MatchResponse>(secondResponse);

        Assert.Single(Factory.StubMmrCalculationApiClient.Requests);
        var secondRequest = Factory.StubMmrCalculationApiClient.Requests[0];
        Assert.All(secondRequest.Team1.Players.Concat(secondRequest.Team2.Players),
            p => Assert.False(p.IsPreviousSeasonRating ?? false));

        using (var scope = Factory.Services.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<ApiDbContext>();
            var secondHistories = await dbContext.RatingHistories
                .Where(rh => rh.MatchId == secondMatch!.Id)
                .ToListAsync();
            Assert.Equal(4, secondHistories.Count);
            Assert.All(secondHistories, rh => Assert.NotEqual(0, rh.Delta));
        }
    }

    [Fact]
    public async Task RecalculateMatches_WholeSeasonReplay_FlagsFirstMatchOfNewSeason()
    {
        var org = await CreateOrganization();
        var league = await CreateLeague(org.Id);
        await CreateSeason(org.Id, league.Id, DateTimeOffset.UtcNow.AddDays(-90));

        var (_, _, p1) = await SeedTestUser(org.Id, league.Id, "p1", "p1@test.com",
            OrganizationRole.Moderator);
        var (_, _, p2) = await SeedTestUser(org.Id, league.Id, "p2", "p2@test.com");
        var (_, _, p3) = await SeedTestUser(org.Id, league.Id, "p3", "p3@test.com");
        var (_, _, p4) = await SeedTestUser(org.Id, league.Id, "p4", "p4@test.com");
        Guid[] playerIds = [p1.Id, p2.Id, p3.Id, p4.Id];

        AuthenticateAs("p1");

        // One past-season match.
        var pastResponse = await Client.PostAsJsonAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches",
            new SubmitMatchRequest
            {
                Teams =
                [
                    new SubmitMatchTeamRequest { Players = [p1.Id, p2.Id], Score = 10 },
                    new SubmitMatchTeamRequest { Players = [p3.Id, p4.Id], Score = 5 }
                ]
            });
        pastResponse.EnsureSuccessStatusCode();

        // Snapshot each player's last past-season rating row — what the recalc
        // reset should restore them to before the new-season replay starts.
        Dictionary<Guid, (decimal Mu, decimal Sigma)> lastPastSeasonRating;
        using (var scope = Factory.Services.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<ApiDbContext>();
            lastPastSeasonRating = (await dbContext.LeaguePlayers
                .Where(lp => playerIds.Contains(lp.Id))
                .ToListAsync())
                .ToDictionary(lp => lp.Id, lp => (lp.Mu, lp.Sigma));
        }

        await CreateSeason(org.Id, league.Id, DateTimeOffset.UtcNow);

        // Two new-season matches.
        for (var i = 0; i < 2; i++)
        {
            var response = await Client.PostAsJsonAsync(
                $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches",
                new SubmitMatchRequest
                {
                    Teams =
                    [
                        new SubmitMatchTeamRequest { Players = [p1.Id, p2.Id], Score = 10 },
                        new SubmitMatchTeamRequest { Players = [p3.Id, p4.Id], Score = 6 + i }
                    ]
                });
            response.EnsureSuccessStatusCode();
        }

        Factory.StubMmrCalculationApiClient.ResetRequests();

        // Whole-season recalc replays only the new-season matches.
        var recalcResponse = await Client.PostAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches/recalculate",
            null);
        Assert.Equal(HttpStatusCode.OK, recalcResponse.StatusCode);

        Assert.Equal(2, Factory.StubMmrCalculationApiClient.Requests.Count);

        var firstReplay = Factory.StubMmrCalculationApiClient.Requests[0];
        var firstReplayPlayers = firstReplay.Team1.Players.Concat(firstReplay.Team2.Players).ToList();

        // First replayed match (the new season's first) was flagged, with input
        // mu/sigma matching the players' end-of-past-season rating row — proves
        // the reset carried previous-season skill forward instead of defaulting.
        Assert.Equal(4, firstReplayPlayers.Count);
        Assert.All(firstReplayPlayers, p => Assert.True(p.IsPreviousSeasonRating));

        var expectedMu = lastPastSeasonRating.Values.Select(v => v.Mu).OrderBy(x => x).ToArray();
        var expectedSigma = lastPastSeasonRating.Values.Select(v => v.Sigma).OrderBy(x => x).ToArray();
        var actualMu = firstReplayPlayers.Select(p => p.Mu!.Value).OrderBy(x => x).ToArray();
        var actualSigma = firstReplayPlayers.Select(p => p.Sigma!.Value).OrderBy(x => x).ToArray();
        Assert.Equal(expectedMu, actualMu);
        Assert.Equal(expectedSigma, actualSigma);

        // Second replayed match: not flagged anymore.
        var secondReplay = Factory.StubMmrCalculationApiClient.Requests[1];
        Assert.All(secondReplay.Team1.Players.Concat(secondReplay.Team2.Players),
            p => Assert.False(p.IsPreviousSeasonRating ?? false));

        // First-of-season replay produces a delta=0 rating_histories row.
        using (var scope = Factory.Services.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<ApiDbContext>();
            var newSeasonHistories = await dbContext.RatingHistories
                .Join(dbContext.Set<V3Match>(), rh => rh.MatchId, m => m.Id, (rh, m) => new { rh, m })
                .Where(x => x.m.LeagueId == league.Id)
                .OrderBy(x => x.m.PlayedAt).ThenBy(x => x.m.RecordedAt).ThenBy(x => x.m.CreatedAt)
                .Where(x => x.rh.LeaguePlayerId == p1.Id)
                .Select(x => x.rh.Delta)
                .ToListAsync();

            // Past-season match (delta=0 because also first-ever match for p1) +
            // two new-season matches. The first new-season delta must also be 0.
            Assert.Equal(3, newSeasonHistories.Count);
            Assert.Equal(0, newSeasonHistories[1]);
            Assert.NotEqual(0, newSeasonHistories[2]);
        }
    }

    [Fact]
    public async Task RecalculateMatches_UsesBatchEndpoint()
    {
        var org = await CreateOrganization();
        var league = await CreateLeague(org.Id);
        await CreateSeason(org.Id, league.Id);

        var (_, _, player1) = await SeedTestUser(org.Id, league.Id, "p1", "p1@test.com",
            OrganizationRole.Moderator);
        var (_, _, player2) = await SeedTestUser(org.Id, league.Id, "p2", "p2@test.com");
        var (_, _, player3) = await SeedTestUser(org.Id, league.Id, "p3", "p3@test.com");
        var (_, _, player4) = await SeedTestUser(org.Id, league.Id, "p4", "p4@test.com");

        AuthenticateAs("p1");

        const int matchCount = 5;
        for (var i = 0; i < matchCount; i++)
        {
            var response = await Client.PostAsJsonAsync(
                $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches",
                new SubmitMatchRequest
                {
                    Teams =
                    [
                        new SubmitMatchTeamRequest { Players = [player1.Id, player2.Id], Score = 10 },
                        new SubmitMatchTeamRequest { Players = [player3.Id, player4.Id], Score = 5 + i }
                    ]
                });
            response.EnsureSuccessStatusCode();
        }

        // Match submissions use the single endpoint; counters track recalc only.
        Factory.StubMmrCalculationApiClient.ResetCallCounters();

        var recalcResponse = await Client.PostAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches/recalculate",
            null);
        recalcResponse.EnsureSuccessStatusCode();

        Assert.Equal(0, Factory.StubMmrCalculationApiClient.SingleCallCount);
        Assert.Equal(1, Factory.StubMmrCalculationApiClient.BatchCallCount);
        Assert.Equal([matchCount], Factory.StubMmrCalculationApiClient.BatchSizes);
    }

    [Fact]
    public async Task RecalculateMatches_AbortsWhenBatchResponseCountMismatches()
    {
        var org = await CreateOrganization();
        var league = await CreateLeague(org.Id);
        await CreateSeason(org.Id, league.Id);

        var (_, _, player1) = await SeedTestUser(org.Id, league.Id, "p1", "p1@test.com",
            OrganizationRole.Moderator);
        var (_, _, player2) = await SeedTestUser(org.Id, league.Id, "p2", "p2@test.com");
        var (_, _, player3) = await SeedTestUser(org.Id, league.Id, "p3", "p3@test.com");
        var (_, _, player4) = await SeedTestUser(org.Id, league.Id, "p4", "p4@test.com");

        AuthenticateAs("p1");

        var submitResponse = await Client.PostAsJsonAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches",
            new SubmitMatchRequest
            {
                Teams =
                [
                    new SubmitMatchTeamRequest { Players = [player1.Id, player2.Id], Score = 10 },
                    new SubmitMatchTeamRequest { Players = [player3.Id, player4.Id], Score = 5 }
                ]
            });
        submitResponse.EnsureSuccessStatusCode();

        Factory.StubMmrCalculationApiClient.ResetCallCounters();
        Factory.StubMmrCalculationApiClient.BatchResponseCountOverride = 0;
        try
        {
            var recalcResponse = await Client.PostAsync(
                $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches/recalculate",
                null);

            // Surfaces as 500 — preferable to a silent 200 that leaves the DB
            // half-recalculated and the next batch starting from stale state.
            Assert.Equal(HttpStatusCode.InternalServerError, recalcResponse.StatusCode);
            Assert.Equal(1, Factory.StubMmrCalculationApiClient.BatchCallCount);
        }
        finally
        {
            Factory.StubMmrCalculationApiClient.BatchResponseCountOverride = null;
            Factory.StubMmrCalculationApiClient.ResetCallCounters();
        }
    }

    [Fact]
    public async Task RecalculateMatches_AsMember_Returns403()
    {
        var org = await CreateOrganization();
        var league = await CreateLeague(org.Id);
        await CreateSeason(org.Id, league.Id);

        await SeedTestUser(org.Id, league.Id, "owner", "owner@test.com",
            OrganizationRole.Owner);
        await SeedTestUser(org.Id, league.Id, "member", "member@test.com",
            OrganizationRole.Member);

        AuthenticateAs("member");

        var response = await Client.PostAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/matches/recalculate",
            null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
}
