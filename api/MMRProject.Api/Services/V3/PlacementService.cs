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
    /// </summary>
    Task<PlacementView> LoadAsync(Guid orgId, Guid leagueId, IReadOnlyCollection<Guid>? playerIds = null);
}

public class PlacementService(ApiDbContext dbContext) : IPlacementService
{
    public const int MatchCount = 10;

    public async Task<PlacementView> LoadAsync(
        Guid orgId, Guid leagueId, IReadOnlyCollection<Guid>? playerIds = null)
    {
        if (playerIds is { Count: 0 })
            return new PlacementView([]);

        var query = dbContext.MatchTeamPlayers
            .AsNoTracking()
            .Where(p => p.MatchTeam.Match.OrganizationId == orgId && p.MatchTeam.Match.LeagueId == leagueId);
        if (playerIds is not null)
            query = query.Where(p => playerIds.Contains(p.LeaguePlayerId));

        var counts = await query
            .GroupBy(p => new { p.LeaguePlayerId, p.MatchTeam.Match.SeasonId, p.MatchTeam.Match.Season.StartsAt })
            .Select(g => new PlacementView.SeasonCount(g.Key.LeaguePlayerId, g.Key.SeasonId, g.Key.StartsAt, g.Count()))
            .ToListAsync();

        return new PlacementView(counts);
    }
}

public sealed class PlacementView
{
    internal sealed record SeasonCount(Guid LeaguePlayerId, Guid SeasonId, DateTimeOffset StartsAt, int Count);

    private readonly Dictionary<(Guid LeaguePlayerId, Guid SeasonId), int> _counts;
    private readonly Dictionary<Guid, Guid> _latestSeasonByPlayer;

    internal PlacementView(IReadOnlyCollection<SeasonCount> counts)
    {
        _counts = counts.ToDictionary(c => (c.LeaguePlayerId, c.SeasonId), c => c.Count);
        _latestSeasonByPlayer = counts
            .GroupBy(c => c.LeaguePlayerId)
            .ToDictionary(g => g.Key, g => g.MaxBy(c => c.StartsAt)!.SeasonId);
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
