using Microsoft.EntityFrameworkCore;
using MMRProject.Api.Data;
using MMRProject.Api.Data.Entities.V3;
using MMRProject.Api.DTOs.V3;
using MMRProject.Api.Exceptions;
using MMRProject.Api.Extensions;
using MMRProject.Api.UserContext;

namespace MMRProject.Api.Services.V3;

public interface IOrganizationService
{
    Task<OrganizationResponse> CreateOrganizationAsync(CreateOrganizationRequest request);
    Task<OrganizationResponse> GetOrganizationAsync(Guid orgId);
    Task<OrganizationResponse?> GetOrganizationBySlugAsync(string slug);
    Task<OrganizationResponse> UpdateOrganizationAsync(Guid orgId, UpdateOrganizationRequest request);
    Task<List<OrganizationMemberResponse>> ListMembersAsync(Guid orgId);
    Task<OrganizationMemberResponse> InviteMemberAsync(Guid orgId, InviteMemberRequest request);
    Task<OrganizationMemberResponse> UpdateMemberRoleAsync(Guid orgId, Guid membershipId, UpdateMemberRoleRequest request);
    Task<OrganizationMemberResponse> UpdateMemberProfileAsync(Guid orgId, Guid membershipId, UpdateMemberProfileRequest request);
    Task RemoveMemberAsync(Guid orgId, Guid membershipId);
    Task<OrganizationMembership?> GetMembershipForCurrentUserAsync(Guid orgId);
    Task<Guid> GetCurrentMembershipIdAsync(Guid orgId);
}

public class OrganizationService(
    ApiDbContext dbContext,
    IUserContextResolver userContextResolver,
    IV3UserService userService) : IOrganizationService
{
    private static readonly HashSet<string> ReservedSlugs = new(StringComparer.OrdinalIgnoreCase)
    {
        "submit", "player", "admin", "statistics", "matchmaking",
        "random", "profile", "login", "api", "new-player", "active-match",
        "join", "settings", "claim", "t", "cards"
    };

    public async Task<OrganizationResponse> CreateOrganizationAsync(CreateOrganizationRequest request)
    {
        ValidateSlug(request.Slug);

        var existingOrg = await dbContext.Organizations
            .FirstOrDefaultAsync(o => o.Slug == request.Slug);
        if (existingOrg != null)
            throw new InvalidArgumentException($"An organization with slug '{request.Slug}' already exists");

        var identityUserId = userContextResolver.GetIdentityUserId();
        var email = userContextResolver.GetEmail()
                    ?? throw new InvalidArgumentException("Email claim is required");
        var user = await userService.EnsureUserAsync(identityUserId, email, null, null);

        var org = new Organization
        {
            Name = request.Name,
            Slug = request.Slug
        };
        dbContext.Organizations.Add(org);

        var membership = new OrganizationMembership
        {
            OrganizationId = org.Id,
            UserId = user.Id,
            DisplayName = user.DisplayName,
            Username = user.Username,
            Role = OrganizationRole.Owner,
            Status = MembershipStatus.Active,
            ClaimedAt = DateTimeOffset.UtcNow
        };
        dbContext.OrganizationMemberships.Add(membership);

        await dbContext.SaveChangesAsync();

        return MapToResponse(org);
    }

    public async Task<OrganizationResponse> GetOrganizationAsync(Guid orgId)
    {
        var org = await dbContext.Organizations.FindAsync(orgId)
                  ?? throw new NotFoundException($"Organization with ID '{orgId}' not found");

        return MapToResponse(org);
    }

    public async Task<OrganizationResponse?> GetOrganizationBySlugAsync(string slug)
    {
        var org = await dbContext.Organizations
            .FirstOrDefaultAsync(o => o.Slug == slug);

        return org == null ? null : MapToResponse(org);
    }

    public async Task<OrganizationResponse> UpdateOrganizationAsync(Guid orgId, UpdateOrganizationRequest request)
    {
        var org = await dbContext.Organizations.FindAsync(orgId)
                  ?? throw new NotFoundException($"Organization with ID '{orgId}' not found");

        if (request.Name != null)
        {
            if (string.IsNullOrWhiteSpace(request.Name))
                throw new InvalidArgumentException("Name cannot be empty");
            org.Name = request.Name;
        }

        if (request.Slug != null)
        {
            ValidateSlug(request.Slug);

            var existingOrg = await dbContext.Organizations
                .FirstOrDefaultAsync(o => o.Slug == request.Slug && o.Id != orgId);
            if (existingOrg != null)
                throw new InvalidArgumentException($"An organization with slug '{request.Slug}' already exists");

            org.Slug = request.Slug;
        }

        await dbContext.SaveChangesAsync();

        return MapToResponse(org);
    }

    public async Task<List<OrganizationMemberResponse>> ListMembersAsync(Guid orgId)
    {
        var members = await dbContext.OrganizationMemberships
            .AsNoTracking()
            .Include(m => m.User)
            .Where(m => m.OrganizationId == orgId && m.Status != MembershipStatus.Removed)
            .ToListAsync();

        return members.Select(MapToMemberResponse).ToList();
    }

    public async Task<OrganizationMemberResponse> InviteMemberAsync(Guid orgId, InviteMemberRequest request)
    {
        var currentUserMembership = await GetMembershipForCurrentUserAsync(orgId)
            ?? throw new ForbiddenException("You are not a member of this organization");

        if (request.Role < currentUserMembership.Role)
            throw new ForbiddenException("You can only invite members at your role level or below");

        var existing = await dbContext.OrganizationMemberships
            .Include(m => m.User)
            .FirstOrDefaultAsync(m => m.OrganizationId == orgId
                                      && m.InviteEmail == request.Email
                                      && m.Status != MembershipStatus.Removed);

        if (existing != null)
            throw new InvalidArgumentException($"A member with email '{request.Email}' has already been invited");

        var existingByUser = await dbContext.OrganizationMemberships
            .Include(m => m.User)
            .FirstOrDefaultAsync(m => m.OrganizationId == orgId
                                      && m.User != null
                                      && m.User.Email == request.Email
                                      && m.Status != MembershipStatus.Removed);

        if (existingByUser != null)
            throw new InvalidArgumentException($"A member with email '{request.Email}' already exists in this organization");

        // A removed member keeps their row, and the (organization, user) key means it is the
        // only one their account can be linked to again, so match it whatever the casing.
        var removedMembership = await dbContext.OrganizationMemberships
            .Include(m => m.User)
            .Where(m => m.OrganizationId == orgId
                        && m.Status == MembershipStatus.Removed
                        && ((m.InviteEmail != null && m.InviteEmail.ToLower() == request.Email.ToLower())
                            || (m.User != null && m.User.Email.ToLower() == request.Email.ToLower())))
            .OrderByDescending(m => m.UserId != null)
            .FirstOrDefaultAsync();

        var displayName = string.IsNullOrWhiteSpace(request.DisplayName)
            ? null
            : request.DisplayName.Trim();
        var username = string.IsNullOrWhiteSpace(request.Username)
            ? null
            : request.Username.Trim();

        if (removedMembership != null)
        {
            // An older removed invitation may still hold this address, and the invite-email
            // index covers removed rows; the reused row takes it over.
            await dbContext.OrganizationMemberships
                .Where(m => m.OrganizationId == orgId
                            && m.Status == MembershipStatus.Removed
                            && m.Id != removedMembership.Id
                            && m.InviteEmail != null
                            && m.InviteEmail.ToLower() == request.Email.ToLower())
                .ExecuteUpdateAsync(setters => setters.SetProperty(m => m.InviteEmail, (string?)null));

            removedMembership.InviteEmail = request.Email;
            removedMembership.Role = request.Role;
            removedMembership.Status = MembershipStatus.Invited;
            removedMembership.ClaimedAt = null;
            if (displayName != null) removedMembership.DisplayName = displayName;
            if (username != null) removedMembership.Username = username;

            await dbContext.SaveChangesAsync();

            return MapToMemberResponse(removedMembership);
        }

        var membership = new OrganizationMembership
        {
            OrganizationId = orgId,
            InviteEmail = request.Email,
            Role = request.Role,
            Status = MembershipStatus.Invited,
            DisplayName = displayName,
            Username = username,
        };

        dbContext.OrganizationMemberships.Add(membership);
        await dbContext.SaveChangesAsync();

        return MapToMemberResponse(membership);
    }

    public async Task<OrganizationMemberResponse> UpdateMemberRoleAsync(
        Guid orgId, Guid membershipId, UpdateMemberRoleRequest request)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync();
        await dbContext.LockOrganizationClaimsAsync(orgId);
        var membership = await dbContext.OrganizationMemberships
            .Include(m => m.User)
            .FirstOrDefaultAsync(m => m.Id == membershipId
                                      && m.OrganizationId == orgId
                                      && m.Status != MembershipStatus.Removed)
            ?? throw new NotFoundException($"Membership with ID '{membershipId}' not found");

        var currentUserMembership = await RequireCurrentOwnerAsync(orgId);

        if (membership.Role == OrganizationRole.Owner && request.Role != OrganizationRole.Owner)
        {
            if (!await HasOtherSignedInOwnerAsync(orgId, membershipId))
                throw new InvalidArgumentException("Cannot remove the last owner of the organization");
        }

        membership.Role = request.Role;
        membership.RoleAssignedByMembershipId = currentUserMembership.Id;
        membership.RoleAssignedAt = DateTimeOffset.UtcNow;

        await dbContext.SaveChangesAsync();
        await transaction.CommitAsync();

        return MapToMemberResponse(membership);
    }

    public async Task<OrganizationMemberResponse> UpdateMemberProfileAsync(
        Guid orgId, Guid membershipId, UpdateMemberProfileRequest request)
    {
        var membership = await dbContext.OrganizationMemberships
            .Include(m => m.User)
            .FirstOrDefaultAsync(m => m.Id == membershipId
                                      && m.OrganizationId == orgId
                                      && m.Status != MembershipStatus.Removed)
            ?? throw new NotFoundException($"Membership with ID '{membershipId}' not found");

        var currentUserMembership = await GetMembershipForCurrentUserAsync(orgId)
            ?? throw new ForbiddenException("You are not a member of this organization");

        if (membership.Role < currentUserMembership.Role)
            throw new ForbiddenException("You cannot update a member who outranks you");

        if (request.DisplayName != null)
        {
            var trimmed = request.DisplayName.Trim();
            membership.DisplayName = trimmed.Length == 0 ? null : trimmed;
        }

        if (request.Username != null)
        {
            var trimmed = request.Username.Trim();
            membership.Username = trimmed.Length == 0 ? null : trimmed;
        }

        if (request.Email != null)
        {
            if (membership.UserId != null)
            {
                throw new InvalidArgumentException(
                    "Cannot change email of a claimed membership; the user owns their account email");
            }

            var trimmed = request.Email.Trim();
            membership.InviteEmail = trimmed.Length == 0 ? null : trimmed;
            membership.Status = membership.InviteEmail == null
                ? MembershipStatus.Active
                : MembershipStatus.Invited;
        }

        await dbContext.SaveChangesAsync();

        return MapToMemberResponse(membership);
    }

    public async Task RemoveMemberAsync(Guid orgId, Guid membershipId)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync();
        await dbContext.LockOrganizationClaimsAsync(orgId);
        await RequireCurrentOwnerAsync(orgId);
        var membership = await dbContext.OrganizationMemberships
            .FirstOrDefaultAsync(m => m.Id == membershipId
                                      && m.OrganizationId == orgId
                                      && m.Status != MembershipStatus.Removed)
            ?? throw new NotFoundException($"Membership with ID '{membershipId}' not found");

        if (membership.Role == OrganizationRole.Owner)
        {
            if (!await HasOtherSignedInOwnerAsync(orgId, membershipId))
                throw new InvalidArgumentException("Cannot remove the last owner of the organization");
        }

        membership.Status = MembershipStatus.Removed;

        await dbContext.MembershipClaimRequests
            .Where(c => c.OrganizationId == orgId
                        && c.Status == MembershipClaimStatus.Pending
                        && (c.OrganizationMembershipId == membership.Id
                            || (membership.UserId != null && c.UserId == membership.UserId)))
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(c => c.Status, MembershipClaimStatus.Cancelled));

        // Removed members keep their history, but not their cards (privacy: delete what's no longer needed).
        await dbContext.PlayerCards.Where(c => c.OrganizationMembershipId == membershipId).ExecuteDeleteAsync();
        await dbContext.TableRosterEntries.Where(e => e.LeaguePlayer.OrganizationMembershipId == membershipId)
            .ExecuteDeleteAsync();
        await dbContext.SaveChangesAsync();
        await transaction.CommitAsync();
    }

    public async Task<OrganizationMembership?> GetMembershipForCurrentUserAsync(Guid orgId)
    {
        var identityUserId = userContextResolver.GetIdentityUserId();
        return await dbContext.OrganizationMemberships
            .FirstOrDefaultAsync(m => m.OrganizationId == orgId
                                      && m.User != null && m.User.IdentityUserId == identityUserId
                                      && m.Status == MembershipStatus.Active);
    }

    // The owner policy runs before the request waits for the organization lock, so a
    // demotion committed in the meantime is only visible here.
    private async Task<OrganizationMembership> RequireCurrentOwnerAsync(Guid orgId)
    {
        var membership = await GetMembershipForCurrentUserAsync(orgId)
            ?? throw new ForbiddenException("You are not a member of this organization");
        if (membership.Role != OrganizationRole.Owner)
            throw new ForbiddenException("Only owners can change roles or remove members");
        return membership;
    }

    public async Task<Guid> GetCurrentMembershipIdAsync(Guid orgId)
    {
        var membership = await GetMembershipForCurrentUserAsync(orgId)
            ?? throw new NotFoundException("You are not a member of this organization");
        return membership.Id;
    }

    // An Active Owner row without an account (an invitation whose email was cleared, or a
    // promoted placeholder) can't sign in, so it doesn't keep the organization administrable.
    private Task<bool> HasOtherSignedInOwnerAsync(Guid orgId, Guid membershipId) =>
        dbContext.OrganizationMemberships
            .AnyAsync(m => m.OrganizationId == orgId
                           && m.Status == MembershipStatus.Active
                           && m.Role == OrganizationRole.Owner
                           && m.UserId != null
                           && m.Id != membershipId);

    private static void ValidateSlug(string slug)
    {
        if (string.IsNullOrWhiteSpace(slug))
            throw new InvalidArgumentException("Slug cannot be empty");

        if (ReservedSlugs.Contains(slug))
            throw new InvalidArgumentException($"The slug '{slug}' is reserved and cannot be used");
    }

    internal static bool IsReservedSlug(string slug) => ReservedSlugs.Contains(slug);

    private static OrganizationResponse MapToResponse(Organization org)
    {
        return new OrganizationResponse
        {
            Id = org.Id,
            Name = org.Name,
            Slug = org.Slug,
            CreatedAt = org.CreatedAt
        };
    }

    private static OrganizationMemberResponse MapToMemberResponse(OrganizationMembership membership)
    {
        return new OrganizationMemberResponse
        {
            Id = membership.Id,
            UserId = membership.UserId,
            Email = membership.User?.Email ?? membership.InviteEmail,
            DisplayName = membership.GetDisplayName(),
            Username = membership.GetUsername(),
            Role = membership.Role,
            Status = membership.Status,
            ClaimedAt = membership.ClaimedAt,
            CreatedAt = membership.CreatedAt
        };
    }
}
