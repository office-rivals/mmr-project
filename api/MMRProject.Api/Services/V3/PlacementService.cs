using Microsoft.EntityFrameworkCore;
using MMRProject.Api.Data;

namespace MMRProject.Api.Services.V3;

/// <summary>
/// Every rating number belongs to one player and one season, and the API returns it only once that player has
/// played <see cref="PlacementService.MatchCount"/> matches in that season. The answer is the same for every
/// caller, so every response that carries a rating is built through a <see cref="PlacementView"/> from here.
/// </summary>
public interface IPlacementService
{
    /// <summary>
    /// Loads the match count per player and season in the league, with each season's start, in one query.
    /// <paramref name="playerIds"/> narrows it when the response is about a few players; null loads the whole league.
    /// <paramref name="seasonIds"/> narrows it to the seasons a response's ratings belong to; the view then answers
    /// only for those seasons and, like <see cref="ForSeason"/>, hides the current rating.
    /// </summary>
    Task<PlacementView> LoadAsync(
        Guid orgId, Guid leagueId, IReadOnlyCollection<Guid>? playerIds = null,
        IReadOnlyCollection<Guid>? seasonIds = null);

    /// <summary>
    /// For a response about one season when the caller has already counted each player's matches in it, so no
    /// query runs. The view answers <see cref="PlacementView.ShowsSeasonRating"/> for that season and hides every
    /// other rating.
    /// </summary>
    PlacementView ForSeason(Guid seasonId, IReadOnlyDictionary<Guid, int> matchCountByPlayer);

    /// <summary>For a player who has just joined and so has no match yet. No query runs.</summary>
    PlacementView ForNewPlayer();
}

public class PlacementService(ApiDbContext dbContext) : IPlacementService
{
    public const int MatchCount = 10;

    public async Task<PlacementView> LoadAsync(
        Guid orgId, Guid leagueId, IReadOnlyCollection<Guid>? playerIds = null,
        IReadOnlyCollection<Guid>? seasonIds = null)
    {
        if (playerIds is { Count: 0 } || seasonIds is { Count: 0 })
            return new PlacementView([], []);

        var query = dbContext.MatchTeamPlayers
            .AsNoTracking()
            .Where(p => p.MatchTeam.Match.OrganizationId == orgId && p.MatchTeam.Match.LeagueId == leagueId);
        if (playerIds is not null)
            query = query.Where(p => playerIds.Contains(p.LeaguePlayerId));
        if (seasonIds is not null)
            query = query.Where(p => seasonIds.Contains(p.MatchTeam.Match.SeasonId));

        var counts = await query
            .GroupBy(p => new { p.LeaguePlayerId, p.MatchTeam.Match.SeasonId, p.MatchTeam.Match.Season.StartsAt })
            .Select(g => new SeasonCount(g.Key.LeaguePlayerId, g.Key.SeasonId, g.Key.StartsAt, g.Count()))
            .ToListAsync();

        // Narrowed to some seasons, the latest of them need not be the player's latest season.
        return new PlacementView(
            counts.ToDictionary(c => (c.LeaguePlayerId, c.SeasonId), c => c.Count),
            seasonIds is not null
                ? []
                : counts
                    .GroupBy(c => c.LeaguePlayerId)
                    .ToDictionary(g => g.Key, g => g.MaxBy(c => c.StartsAt)!.SeasonId));
    }

    public PlacementView ForSeason(Guid seasonId, IReadOnlyDictionary<Guid, int> matchCountByPlayer) =>
        new(matchCountByPlayer.ToDictionary(c => (c.Key, seasonId), c => c.Value), []);

    public PlacementView ForNewPlayer() => new([], []);

    private sealed record SeasonCount(Guid LeaguePlayerId, Guid SeasonId, DateTimeOffset StartsAt, int Count);
}

public sealed class PlacementView
{
    private readonly Dictionary<(Guid LeaguePlayerId, Guid SeasonId), int> _counts;
    private readonly Dictionary<Guid, Guid> _latestSeasonByPlayer;

    internal PlacementView(
        Dictionary<(Guid LeaguePlayerId, Guid SeasonId), int> counts, Dictionary<Guid, Guid> latestSeasonByPlayer)
    {
        _counts = counts;
        _latestSeasonByPlayer = latestSeasonByPlayer;
    }

    /// <summary>A number one match produced: a rating-history entry, a match's rating delta.</summary>
    public bool ShowsMatchRating(Guid leaguePlayerId, Guid seasonId, Guid matchId) =>
        ShowsSeasonRating(leaguePlayerId, seasonId);

    /// <summary>The player's standing in one season: a season leaderboard's mmr and rank.</summary>
    public bool ShowsSeasonRating(Guid leaguePlayerId, Guid seasonId) =>
        _counts.GetValueOrDefault((leaguePlayerId, seasonId)) >= PlacementService.MatchCount;

    /// <summary>
    /// The live rating on the league player: it belongs to the latest-starting season the player has a match in.
    /// A player without matches has no shown rating.
    /// </summary>
    public bool ShowsCurrentRating(Guid leaguePlayerId) =>
        _latestSeasonByPlayer.TryGetValue(leaguePlayerId, out var seasonId)
        && ShowsSeasonRating(leaguePlayerId, seasonId);
}
