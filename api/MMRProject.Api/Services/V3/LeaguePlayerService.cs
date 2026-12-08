using Microsoft.EntityFrameworkCore;
using MMRProject.Api.Data;
using MMRProject.Api.Data.Entities.V3;
using MMRProject.Api.DTOs.V3;
using MMRProject.Api.Exceptions;
using MMRProject.Api.Extensions;
using MMRProject.Api.UserContext;

namespace MMRProject.Api.Services.V3;

public interface ILeaguePlayerService
{
    Task<LeaguePlayerResponse> JoinLeagueAsync(Guid orgId, Guid leagueId);
    Task<List<LeaguePlayerResponse>> GetLeaguePlayersAsync(Guid orgId, Guid leagueId);
    Task<LeaguePlayerResponse> GetLeaguePlayerAsync(Guid orgId, Guid leagueId, Guid playerId);
    Task<LeaguePlayerResponse?> GetMeAsync(Guid orgId, Guid leagueId);
}

public class LeaguePlayerService(
    ApiDbContext dbContext,
    IUserContextResolver userContextResolver,
    Placement placement) : ILeaguePlayerService
{
    public async Task<LeaguePlayerResponse> JoinLeagueAsync(Guid orgId, Guid leagueId)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync();
        var league = await dbContext.Leagues
            .FirstOrDefaultAsync(l => l.Id == leagueId && l.OrganizationId == orgId)
            ?? throw new NotFoundException($"League with ID '{leagueId}' not found");

        var identityUserId = userContextResolver.GetIdentityUserId();
        var user = await dbContext.V3Users
            .FirstOrDefaultAsync(u => u.IdentityUserId == identityUserId)
            ?? throw new NotFoundException("User not found");

        var membership = await dbContext.OrganizationMemberships
            .FromSqlInterpolated(
                $"SELECT *, xmin FROM organization_memberships WHERE organization_id = {orgId} AND user_id = {user.Id} FOR UPDATE")
            .AsTracking()
            .FirstOrDefaultAsync();

        if (membership == null
            || membership.OrganizationId != orgId
            || membership.UserId != user.Id
            || membership.Status != MembershipStatus.Active)
        {
            throw new ForbiddenException("You are not an active member of this organization");
        }

        var existingPlayer = await dbContext.LeaguePlayers
            .FirstOrDefaultAsync(lp => lp.LeagueId == leagueId
                                       && lp.OrganizationMembershipId == membership.Id);

        if (existingPlayer != null)
            throw new InvalidArgumentException("You have already joined this league");

        var leaguePlayer = new LeaguePlayer
        {
            OrganizationId = orgId,
            LeagueId = leagueId,
            OrganizationMembershipId = membership.Id,
            Mmr = 1500,
            Mu = 25.0m,
            Sigma = 8.333m
        };

        dbContext.LeaguePlayers.Add(leaguePlayer);
        await dbContext.SaveChangesAsync();
        await transaction.CommitAsync();

        var view = await placement.LoadAsync(orgId, leagueId, [leaguePlayer.Id]);
        return MapToResponse(leaguePlayer, membership, view);
    }

    public async Task<List<LeaguePlayerResponse>> GetLeaguePlayersAsync(Guid orgId, Guid leagueId)
    {
        var players = await dbContext.LeaguePlayers
            .AsNoTracking()
            .Include(lp => lp.OrganizationMembership)
            .ThenInclude(m => m.User)
            .Where(lp => lp.LeagueId == leagueId && lp.OrganizationId == orgId)
            .ToListAsync();

        var view = await placement.LoadAsync(orgId, leagueId);
        return players.Select(lp => MapToResponse(lp, lp.OrganizationMembership, view)).ToList();
    }

    public async Task<LeaguePlayerResponse> GetLeaguePlayerAsync(Guid orgId, Guid leagueId, Guid playerId)
    {
        var player = await dbContext.LeaguePlayers
            .Include(lp => lp.OrganizationMembership)
            .ThenInclude(m => m.User)
            .FirstOrDefaultAsync(lp => lp.Id == playerId
                                       && lp.LeagueId == leagueId
                                       && lp.OrganizationId == orgId)
            ?? throw new NotFoundException($"League player with ID '{playerId}' not found");

        var view = await placement.LoadAsync(orgId, leagueId, [player.Id]);
        return MapToResponse(player, player.OrganizationMembership, view);
    }

    public async Task<LeaguePlayerResponse?> GetMeAsync(Guid orgId, Guid leagueId)
    {
        var identityUserId = userContextResolver.GetIdentityUserId();

        var player = await dbContext.LeaguePlayers
            .Include(lp => lp.OrganizationMembership)
                .ThenInclude(m => m.User)
            .FirstOrDefaultAsync(lp => lp.OrganizationId == orgId
                                       && lp.LeagueId == leagueId
                                       && lp.OrganizationMembership.User!.IdentityUserId == identityUserId
                                       && lp.OrganizationMembership.Status == MembershipStatus.Active);

        if (player == null)
            return null;

        var view = await placement.LoadAsync(orgId, leagueId, [player.Id]);
        return MapToResponse(player, player.OrganizationMembership, view);
    }

    private static LeaguePlayerResponse MapToResponse(
        LeaguePlayer player, OrganizationMembership membership, PlacementView view)
    {
        var shown = view.ShowsCurrentRating(player.Id);
        return new LeaguePlayerResponse
        {
            Id = player.Id,
            OrganizationMembershipId = player.OrganizationMembershipId,
            DisplayName = membership.GetDisplayName(),
            Username = membership.GetUsername(),
            Mmr = shown ? player.Mmr : null,
            Mu = shown ? player.Mu : null,
            Sigma = shown ? player.Sigma : null,
            CreatedAt = player.CreatedAt
        };
    }
}
