using Microsoft.EntityFrameworkCore;
using MMRProject.Api.Data;
using MMRProject.Api.Data.Entities.V3;
using MMRProject.Api.DTOs.V3;
using MMRProject.Api.Exceptions;

namespace MMRProject.Api.Services.V3;

public interface IV3RatingHistoryService
{
    Task<RatingHistoryResponse> GetPlayerHistoryAsync(Guid orgId, Guid leagueId, Guid leaguePlayerId, Guid? seasonId);
    Task<LeagueRatingHistoryResponse> GetLeagueHistoryAsync(Guid orgId, Guid leagueId, Guid? seasonId);
}

public class V3RatingHistoryService(ApiDbContext dbContext, IPlacementService placement) : IV3RatingHistoryService
{
    public async Task<RatingHistoryResponse> GetPlayerHistoryAsync(Guid orgId, Guid leagueId, Guid leaguePlayerId, Guid? seasonId)
    {
        var playerExists = await dbContext.Set<LeaguePlayer>()
            .AnyAsync(lp => lp.OrganizationId == orgId && lp.LeagueId == leagueId && lp.Id == leaguePlayerId);

        if (!playerExists)
            throw new NotFoundException("League player not found");

        var query = dbContext.Set<RatingHistory>()
            .Include(rh => rh.Match)
            .Where(rh => rh.OrganizationId == orgId && rh.LeaguePlayerId == leaguePlayerId);

        if (seasonId.HasValue)
            query = query.Where(rh => rh.Match.SeasonId == seasonId.Value);

        var rows = await OrderByMatch(query)
            .Select(rh => new
            {
                rh.Match.SeasonId,
                Entry = new RatingHistoryEntryResponse
                {
                    MatchId = rh.MatchId,
                    Mmr = rh.Mmr,
                    Delta = rh.Delta,
                    PlayedAt = rh.Match.PlayedAt,
                    RecordedAt = rh.Match.RecordedAt,
                },
            })
            .ToListAsync();

        var view = await placement.LoadAsync(orgId, leagueId, [leaguePlayerId], SeasonScope(seasonId));
        var histories = rows
            .Where(r => view.ShowsMatchRating(leaguePlayerId, r.SeasonId, r.Entry.MatchId))
            .Select(r => r.Entry)
            .ToList();

        return new RatingHistoryResponse { Entries = histories };
    }

    public async Task<LeagueRatingHistoryResponse> GetLeagueHistoryAsync(Guid orgId, Guid leagueId, Guid? seasonId)
    {
        var query = dbContext.Set<RatingHistory>()
            .AsNoTracking()
            .Include(rh => rh.Match)
            .Include(rh => rh.LeaguePlayer)
            .Where(rh => rh.OrganizationId == orgId && rh.LeaguePlayer.LeagueId == leagueId);

        if (seasonId.HasValue)
            query = query.Where(rh => rh.Match.SeasonId == seasonId.Value);

        var rows = await OrderByMatch(query)
            .Select(rh => new
            {
                rh.LeaguePlayerId,
                rh.MatchId,
                rh.Match.SeasonId,
                rh.Mmr,
                rh.Match.PlayedAt,
                rh.Match.RecordedAt,
            })
            .ToListAsync();

        var view = await placement.LoadAsync(orgId, leagueId, seasonIds: SeasonScope(seasonId));
        var entries = rows
            .Where(r => view.ShowsMatchRating(r.LeaguePlayerId, r.SeasonId, r.MatchId))
            .Select(r => new LeagueRatingHistoryEntry
            {
                LeaguePlayerId = r.LeaguePlayerId,
                MatchId = r.MatchId,
                Mmr = r.Mmr,
                PlayedAt = r.PlayedAt,
                RecordedAt = r.RecordedAt,
            })
            .ToList();

        return new LeagueRatingHistoryResponse { Entries = entries };
    }

    private static Guid[]? SeasonScope(Guid? seasonId) => seasonId is { } id ? [id] : null;

    // Rating order: a season seeds from the one before it, so season start comes first.
    // A match moved into a backdated season's overlap still lists after the earlier season.
    private static IOrderedQueryable<RatingHistory> OrderByMatch(IQueryable<RatingHistory> query) =>
        query.OrderBy(rh => rh.Match.Season.StartsAt)
            .ThenBy(rh => rh.Match.PlayedAt)
            .ThenBy(rh => rh.Match.RecordedAt)
            .ThenBy(rh => rh.Match.CreatedAt)
            .ThenBy(rh => rh.Match.Id);
}
