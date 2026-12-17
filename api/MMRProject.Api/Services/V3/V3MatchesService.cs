using Microsoft.EntityFrameworkCore;
using MMRProject.Api.Data;
using MMRProject.Api.Data.Entities.V3;
using MMRProject.Api.DTOs.V3;
using MMRProject.Api.Exceptions;
using MMRProject.Api.Extensions;
using MMRProject.Api.MMRCalculationApi;
using MMRProject.Api.MMRCalculationApi.Models;
using Npgsql;


namespace MMRProject.Api.Services.V3;

public interface IV3MatchesService
{
    /// <param name="claimedGameOverAt">
    /// A game claimed from a table: when it was over. Players may have typed it in since, so an identical
    /// match recorded after that refuses the claim.
    /// </param>
    Task<MatchResponse> SubmitMatchAsync(Guid orgId, Guid leagueId, SubmitMatchRequest request,
        MatchSource source = MatchSource.Manual, Guid? createdByMembershipId = null,
        DateTimeOffset? claimedGameOverAt = null);
    Task<List<MatchResponse>> GetMatchesAsync(Guid orgId, Guid leagueId, Guid? seasonId, Guid? leaguePlayerId = null, int limit = 50, int offset = 0);
    Task<MatchResponse> GetMatchAsync(Guid orgId, Guid leagueId, Guid matchId);
    Task<MatchNeighboursResponse> GetMatchNeighboursAsync(Guid orgId, Guid leagueId, Guid matchId);
    Task<MatchResponse> UpdateMatchAsync(Guid orgId, Guid leagueId, Guid matchId, SubmitMatchRequest request);
    Task DeleteMatchAsync(Guid orgId, Guid leagueId, Guid matchId);
    Task<RecalculateMatchesResponse> RecalculateCurrentSeasonAsync(Guid orgId, Guid leagueId, Guid? fromMatchId);
    /// <summary>The member's player in the league, added (not saved) when they have none yet.</summary>
    Task<LeaguePlayer> GetOrCreateLeaguePlayerAsync(Guid orgId, Guid leagueId, OrganizationMembership membership);
}

public class V3MatchesService(
    ApiDbContext dbContext,
    IMMRCalculationApiClient mmrCalculationApiClient,
    IOrganizationService organizationService,
    IV3SeasonService seasonService,
    IPlacementService placement,
    ILogger<V3MatchesService> logger) : IV3MatchesService
{
    private const long DefaultMmr = 1500;
    private const decimal DefaultMu = 25.0m;
    private const decimal DefaultSigma = 8.333m;

    public async Task<MatchResponse> SubmitMatchAsync(Guid orgId, Guid leagueId, SubmitMatchRequest request,
        MatchSource source = MatchSource.Manual, Guid? createdByMembershipId = null,
        DateTimeOffset? claimedGameOverAt = null)
    {
        // Join the caller's transaction when there is one (table matches submit under a table lock).
        await using var transaction = dbContext.Database.CurrentTransaction is null
            ? await dbContext.Database.BeginTransactionAsync()
            : null;

        var currentSeason = await seasonService.GetCurrentSeasonAsync(orgId, leagueId)
            ?? throw new InvalidArgumentException("No active season found for this league");

        var membershipId = createdByMembershipId ?? await organizationService.GetCurrentMembershipIdAsync(orgId);

        // Only manual entry and a claimed table game can double-submit; matchmade results are tied to one
        // active match. Lock before player resolution so concurrent enrolments
        // cannot assign different player IDs to the same member and bypass detection.
        var canDoubleSubmit = source == MatchSource.Manual || claimedGameOverAt is not null;
        if (canDoubleSubmit)
        {
            await dbContext.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtext({leagueId.ToString()}))");
        }

        var resolvedTeams = await ResolveAndValidateTeamsAsync(orgId, leagueId, request);
        var leaguePlayers = resolvedTeams.SelectMany(t => t)
            .GroupBy(lp => lp.Id)
            .Select(g => g.First())
            .ToList();

        var now = DateTimeOffset.UtcNow;

        if (canDoubleSubmit)
        {
            await EnsureNotRecentlySubmittedAsync(leagueId, request, resolvedTeams, now, claimedGameOverAt);
        }

        var match = new V3Match
        {
            OrganizationId = orgId,
            LeagueId = leagueId,
            SeasonId = currentSeason.Id,
            Source = source,
            CreatedByMembershipId = membershipId,
            PlayedAt = now,
            RecordedAt = now,
        };

        foreach (var team in BuildMatchTeams(orgId, leagueId, request, resolvedTeams))
        {
            match.Teams.Add(team);
        }

        dbContext.Set<V3Match>().Add(match);
        await SaveMatchChangesAsync();

        await CalculateAndApplyMmr(orgId, match, leaguePlayers);
        if (transaction is not null)
        {
            await transaction.CommitAsync();
        }

        return await LoadAndMapMatch(orgId, leagueId, match.Id);
    }

    private static readonly TimeSpan DuplicateSubmissionWindow = TimeSpan.FromMinutes(10);

    private async Task EnsureNotRecentlySubmittedAsync(
        Guid leagueId,
        SubmitMatchRequest request,
        List<List<LeaguePlayer>> resolvedTeams,
        DateTimeOffset now,
        DateTimeOffset? claimedGameOverAt)
    {
        var submittedTeams = resolvedTeams
            .Select((players, i) => TeamKey(players.Select(p => p.Id), request.Teams[i].Score))
            .ToHashSet();

        var since = now - DuplicateSubmissionWindow;
        if (claimedGameOverAt < since)
        {
            since = claimedGameOverAt.Value;
        }

        // A match rated from another table game is that game, however alike the two are.
        var isClaim = claimedGameOverAt is not null;
        var recentMatches = await dbContext.V3Matches
            .AsNoTracking()
            .Where(m => m.LeagueId == leagueId && m.RecordedAt >= since)
            .Where(m => !isClaim || !dbContext.TableMatches.Any(t => t.MatchId == m.Id))
            .Select(m => m.Teams.Select(t => new
            {
                t.Score,
                PlayerIds = t.Players.Select(p => p.LeaguePlayerId).ToList(),
            }).ToList())
            .ToListAsync();

        var isDuplicate = recentMatches.Any(teams =>
            teams.Count == submittedTeams.Count
            && teams.Select(t => TeamKey(t.PlayerIds, t.Score)).ToHashSet().SetEquals(submittedTeams));

        if (isDuplicate)
        {
            throw new ConflictException(isClaim
                ? "This game is already recorded: someone submitted the same players and score after it was played."
                : "An identical match was submitted less than 10 minutes ago. If this is a genuine rematch, wait before submitting it again.");
        }
    }

    private static string TeamKey(IEnumerable<Guid> playerIds, int score) =>
        $"{score}:{string.Join(",", playerIds.Order())}";

    private async Task<List<List<LeaguePlayer>>> ResolveAndValidateTeamsAsync(
        Guid orgId, Guid leagueId, SubmitMatchRequest request)
    {
        if (request.Teams.Count != 2)
            throw new InvalidArgumentException("A match must have exactly two teams");

        var leagueConfig = await dbContext.Leagues
            .Where(l => l.Id == leagueId && l.OrganizationId == orgId)
            .Select(l => new { l.TeamSize, l.WinningScore })
            .FirstOrDefaultAsync()
            ?? throw new NotFoundException($"League with ID '{leagueId}' not found");

        ValidateScores(request.Teams[0].Score, request.Teams[1].Score, leagueConfig.WinningScore);

        // Shape checks first so a malformed payload short-circuits before any
        // per-player resolution (which can each hit the DB).
        foreach (var team in request.Teams)
        {
            if (team.Players.Count != leagueConfig.TeamSize)
                throw new InvalidArgumentException(
                    $"Each team must have exactly {leagueConfig.TeamSize} {(leagueConfig.TeamSize == 1 ? "player" : "players")} for this league");
        }

        var playerRequests = request.Teams.SelectMany(team => team.Players).ToList();
        var referencedMembershipIds = await FindReferencedMembershipIdsAsync(
            orgId, playerRequests);
        var lockedMemberships = await dbContext.LockMembershipsInOrderAsync(
            orgId, referencedMembershipIds.OfType<Guid>());

        var resolvedTeams = new List<List<LeaguePlayer>>();
        var playerIndex = 0;
        foreach (var team in request.Teams)
        {
            var resolvedPlayers = new List<LeaguePlayer>();
            foreach (var player in team.Players)
            {
                var membershipId = referencedMembershipIds[playerIndex++];
                OrganizationMembership? membership = null;
                if (membershipId.HasValue)
                    lockedMemberships.TryGetValue(membershipId.Value, out membership);
                resolvedPlayers.Add(await ResolveLeaguePlayerAsync(
                    orgId, leagueId, player, membership));
            }

            resolvedTeams.Add(resolvedPlayers);
        }

        var allPlayerIds = resolvedTeams.SelectMany(t => t).Select(lp => lp.Id).ToList();
        if (new HashSet<Guid>(allPlayerIds).Count != allPlayerIds.Count)
            throw new InvalidArgumentException("Players must be unique across all teams");

        return resolvedTeams;
    }

    private async Task<List<Guid?>> FindReferencedMembershipIdsAsync(
        Guid orgId,
        IReadOnlyCollection<SubmitMatchPlayerRequest> playerRequests)
    {
        var requestedEmails = playerRequests
            .Where(player => player.NewPlayer is not null
                             && !string.IsNullOrWhiteSpace(player.NewPlayer.Email))
            .Select(player => player.NewPlayer!.Email!.Trim())
            .ToList();
        var comparisonEmails = requestedEmails
            .Select(email => email.ToLowerInvariant())
            .Distinct()
            .ToList();
        List<OrganizationMembership> emailMatches = comparisonEmails.Count == 0
            ? []
            : await dbContext.OrganizationMemberships
                .AsNoTracking()
                .Include(membership => membership.User)
                .Where(membership => membership.OrganizationId == orgId
                                     && membership.Status != MembershipStatus.Removed
                                     && ((membership.InviteEmail != null
                                          && comparisonEmails.Contains(membership.InviteEmail.ToLower()))
                                         || (membership.User != null
                                             && comparisonEmails.Contains(membership.User.Email.ToLower()))))
                .ToListAsync();

        return playerRequests.Select(player =>
        {
            if (player.LeaguePlayerId.HasValue)
                return null;
            if (player.OrganizationMembershipId.HasValue)
                return player.OrganizationMembershipId;

            var email = string.IsNullOrWhiteSpace(player.NewPlayer?.Email)
                ? null
                : player.NewPlayer.Email.Trim();
            return email == null
                ? null
                : SelectEmailMembershipMatch(
                    emailMatches.Where(membership =>
                            string.Equals(membership.InviteEmail, email, StringComparison.OrdinalIgnoreCase)
                            || string.Equals(membership.User?.Email, email, StringComparison.OrdinalIgnoreCase))
                        .ToList(),
                    email)?.Id;
        }).ToList();
    }

    private static void ValidateScores(int team1Score, int team2Score, int? winningScore)
    {
        if (team1Score < 0 || team2Score < 0)
            throw new InvalidArgumentException("Scores must be non-negative");

        // Fixed-target leagues are implicitly bounded by winning_score below;
        // this keeps free-form scores within the same sanity ceiling.
        if (team1Score > LeagueService.MaxWinningScore || team2Score > LeagueService.MaxWinningScore)
            throw new InvalidArgumentException($"Scores must be at most {LeagueService.MaxWinningScore}");

        if (team1Score == team2Score)
            throw new InvalidArgumentException("A match must have a clear winner — scores cannot be equal");

        if (winningScore is null) return; // Free-form league.

        var higher = Math.Max(team1Score, team2Score);
        var lower = Math.Min(team1Score, team2Score);

        if (higher != winningScore.Value)
            throw new InvalidArgumentException(
                $"The winning team must score exactly {winningScore.Value} in this league");

        if (lower >= winningScore.Value)
            throw new InvalidArgumentException(
                $"The losing team's score must be less than {winningScore.Value}");
    }

    private static IEnumerable<MatchTeam> BuildMatchTeams(
        Guid orgId,
        Guid leagueId,
        SubmitMatchRequest request,
        List<List<LeaguePlayer>> resolvedTeams,
        Guid? matchId = null)
    {
        var maxScore = request.Teams.Max(t => t.Score);
        var winnerCount = request.Teams.Count(t => t.Score == maxScore);

        for (var teamIndex = 0; teamIndex < request.Teams.Count; teamIndex++)
        {
            var teamRequest = request.Teams[teamIndex];
            var resolvedPlayers = resolvedTeams[teamIndex];

            var matchTeam = new MatchTeam
            {
                OrganizationId = orgId,
                LeagueId = leagueId,
                Index = teamIndex,
                Score = teamRequest.Score,
                IsWinner = winnerCount == 1 && teamRequest.Score == maxScore,
            };
            if (matchId.HasValue) matchTeam.MatchId = matchId.Value;

            for (var playerIndex = 0; playerIndex < resolvedPlayers.Count; playerIndex++)
            {
                matchTeam.Players.Add(new MatchTeamPlayer
                {
                    OrganizationId = orgId,
                    LeagueId = leagueId,
                    LeaguePlayerId = resolvedPlayers[playerIndex].Id,
                    Index = playerIndex,
                });
            }

            yield return matchTeam;
        }
    }

    private async Task<LeaguePlayer> ResolveLeaguePlayerAsync(
        Guid orgId,
        Guid leagueId,
        SubmitMatchPlayerRequest playerRequest,
        OrganizationMembership? referencedMembership)
    {
        var populatedReferenceCount =
            (playerRequest.LeaguePlayerId.HasValue ? 1 : 0)
            + (playerRequest.OrganizationMembershipId.HasValue ? 1 : 0)
            + (playerRequest.NewPlayer is not null ? 1 : 0);

        if (populatedReferenceCount != 1)
        {
            throw new InvalidArgumentException(
                "Each submitted player must specify exactly one of leaguePlayerId, organizationMembershipId, or newPlayer");
        }

        if (playerRequest.LeaguePlayerId.HasValue)
        {
            return await dbContext.LeaguePlayers
                .FirstOrDefaultAsync(lp => lp.Id == playerRequest.LeaguePlayerId.Value
                                           && lp.OrganizationId == orgId
                                           && lp.LeagueId == leagueId)
                ?? throw new InvalidArgumentException("Not all players were found in this league");
        }

        if (playerRequest.OrganizationMembershipId.HasValue)
        {
            var membership = referencedMembership;
            if (membership == null
                || membership.Id != playerRequest.OrganizationMembershipId.Value
                || membership.OrganizationId != orgId
                || membership.Status == MembershipStatus.Removed)
            {
                throw new InvalidArgumentException("Organization member was not found");
            }

            return await GetOrCreateLeaguePlayerAsync(orgId, leagueId, membership);
        }

        return await ResolveNewPlayerAsync(
            orgId, leagueId, playerRequest.NewPlayer!, referencedMembership);
    }

    private async Task<LeaguePlayer> ResolveNewPlayerAsync(
        Guid orgId,
        Guid leagueId,
        CreateMatchPlayerRequest newPlayer,
        OrganizationMembership? membership)
    {
        if (string.IsNullOrWhiteSpace(newPlayer.DisplayName))
        {
            throw new InvalidArgumentException("Display name is required for new players");
        }

        var normalizedEmail = string.IsNullOrWhiteSpace(newPlayer.Email)
            ? null
            : newPlayer.Email.Trim();

        var normalizedUsername = string.IsNullOrWhiteSpace(newPlayer.Username)
            ? null
            : newPlayer.Username.Trim();

        if (membership == null)
        {
            User? existingUser = null;
            if (normalizedEmail != null)
            {
                existingUser = await dbContext.V3Users
                    .FirstOrDefaultAsync(u => u.Email == normalizedEmail);
            }

            membership = new OrganizationMembership
            {
                OrganizationId = orgId,
                UserId = existingUser?.Id,
                InviteEmail = existingUser == null ? normalizedEmail : null,
                DisplayName = existingUser?.DisplayName ?? newPlayer.DisplayName.Trim(),
                Username = existingUser?.Username ?? normalizedUsername,
                Role = OrganizationRole.Member,
                Status = existingUser != null
                    ? MembershipStatus.Active
                    : normalizedEmail != null
                        ? MembershipStatus.Invited
                        : MembershipStatus.Active,
                ClaimedAt = existingUser != null ? DateTimeOffset.UtcNow : null,
            };
            dbContext.OrganizationMemberships.Add(membership);
        }

        var leaguePlayer = await GetOrCreateLeaguePlayerAsync(orgId, leagueId, membership);

        if (string.IsNullOrWhiteSpace(membership.DisplayName))
        {
            membership.DisplayName = newPlayer.DisplayName.Trim();
        }
        if (string.IsNullOrWhiteSpace(membership.Username) && normalizedUsername != null)
        {
            membership.Username = normalizedUsername;
        }

        return leaguePlayer;
    }

    private static OrganizationMembership? SelectEmailMembershipMatch(
        IReadOnlyCollection<OrganizationMembership> matches,
        string email)
    {
        if (matches.Count == 0)
            return null;

        var exactMatches = matches
            .Where(m => string.Equals(m.InviteEmail, email, StringComparison.Ordinal)
                        || string.Equals(m.User?.Email, email, StringComparison.Ordinal))
            .ToList();
        if (exactMatches.Count == 1)
            return exactMatches[0];
        if (exactMatches.Count == 0 && matches.Count == 1)
            return matches.First();

        throw new InvalidArgumentException(
            "Multiple organization members match this email. Select an existing player instead.");
    }

    public async Task<LeaguePlayer> GetOrCreateLeaguePlayerAsync(
        Guid orgId,
        Guid leagueId,
        OrganizationMembership membership)
    {
        if (membership.OrganizationId != orgId || membership.Status == MembershipStatus.Removed)
            throw new InvalidArgumentException("Organization member is no longer available");

        var existingPlayer = await dbContext.LeaguePlayers
            .FirstOrDefaultAsync(lp => lp.OrganizationId == orgId
                                       && lp.LeagueId == leagueId
                                       && lp.OrganizationMembershipId == membership.Id);

        if (existingPlayer != null)
        {
            return existingPlayer;
        }

        var leaguePlayer = new LeaguePlayer
        {
            OrganizationId = orgId,
            LeagueId = leagueId,
            OrganizationMembershipId = membership.Id,
            Mmr = DefaultMmr,
            Mu = DefaultMu,
            Sigma = DefaultSigma,
        };

        dbContext.LeaguePlayers.Add(leaguePlayer);
        return leaguePlayer;
    }

    public async Task<List<MatchResponse>> GetMatchesAsync(Guid orgId, Guid leagueId, Guid? seasonId, Guid? leaguePlayerId = null, int limit = 50, int offset = 0)
    {
        var query = MatchesWithPlayers(orgId, leagueId);

        if (seasonId.HasValue)
            query = query.Where(m => m.SeasonId == seasonId.Value);

        if (leaguePlayerId.HasValue)
            query = query.Where(m => m.Teams.Any(t => t.Players.Any(p => p.LeaguePlayerId == leaguePlayerId.Value)));

        var matches = await query
            .OrderByDescending(m => m.PlayedAt)
            .ThenByDescending(m => m.RecordedAt)
            .Skip(offset)
            .Take(limit)
            .ToListAsync();

        return await MapToResponsesAsync(orgId, leagueId, matches);
    }

    public async Task<MatchResponse> GetMatchAsync(Guid orgId, Guid leagueId, Guid matchId)
    {
        return await LoadAndMapMatch(orgId, leagueId, matchId);
    }

    public async Task<MatchNeighboursResponse> GetMatchNeighboursAsync(Guid orgId, Guid leagueId, Guid matchId)
    {
        var match = await dbContext.V3Matches
            .AsNoTracking()
            .Where(m => m.OrganizationId == orgId && m.LeagueId == leagueId && m.Id == matchId)
            .Select(m => new { m.SeasonId, m.PlayedAt, m.RecordedAt })
            .FirstOrDefaultAsync()
            ?? throw new NotFoundException("Match not found");

        // Within the match's own season, in the match list's order.
        var others = dbContext.V3Matches
            .AsNoTracking()
            .Where(m => m.OrganizationId == orgId && m.LeagueId == leagueId
                        && m.SeasonId == match.SeasonId && m.Id != matchId);

        var beforeId = await others
            .Where(m => m.PlayedAt < match.PlayedAt
                || (m.PlayedAt == match.PlayedAt && m.RecordedAt < match.RecordedAt))
            .OrderByDescending(m => m.PlayedAt)
            .ThenByDescending(m => m.RecordedAt)
            .Select(m => (Guid?)m.Id)
            .FirstOrDefaultAsync();

        var afterId = await others
            .Where(m => m.PlayedAt > match.PlayedAt
                || (m.PlayedAt == match.PlayedAt && m.RecordedAt > match.RecordedAt))
            .OrderBy(m => m.PlayedAt)
            .ThenBy(m => m.RecordedAt)
            .Select(m => (Guid?)m.Id)
            .FirstOrDefaultAsync();

        List<Guid> neighbourIds = [.. new[] { beforeId, afterId }.OfType<Guid>()];
        if (neighbourIds.Count == 0)
            return new MatchNeighboursResponse();

        var neighbours = await MapToResponsesAsync(orgId, leagueId,
            await MatchesWithPlayers(orgId, leagueId).Where(m => neighbourIds.Contains(m.Id)).ToListAsync());

        return new MatchNeighboursResponse
        {
            Before = neighbours.SingleOrDefault(m => m.Id == beforeId),
            After = neighbours.SingleOrDefault(m => m.Id == afterId),
        };
    }

    public async Task<MatchResponse> UpdateMatchAsync(Guid orgId, Guid leagueId, Guid matchId, SubmitMatchRequest request)
    {
        var match = await dbContext.Set<V3Match>()
            .AsNoTracking()
            .FirstOrDefaultAsync(m => m.OrganizationId == orgId && m.LeagueId == leagueId && m.Id == matchId)
            ?? throw new NotFoundException("Match not found");

        var currentSeason = await seasonService.GetCurrentSeasonAsync(orgId, leagueId)
            ?? throw new InvalidArgumentException("No active season found for this league");

        if (match.SeasonId != currentSeason.Id)
            throw new InvalidArgumentException("Only matches in the current season can be edited");

        await using var transaction = await dbContext.Database.BeginTransactionAsync();

        // Overlapping edits of one match must not interleave: each rebuilds the
        // team rows the other is deleting.
        var lockedMatch = await LockMatchForUpdateAsync(orgId, leagueId, matchId)
            ?? throw new NotFoundException("Match not found");

        // Re-checked against the row we actually hold, which the check above
        // could not — it ran before the lock was granted.
        if (lockedMatch.SeasonId != currentSeason.Id)
            throw new InvalidArgumentException("Only matches in the current season can be edited");

        // Resolved under the match lock, so an edit queued behind another finds
        // the players that edit created instead of creating them again. The
        // membership locks this takes only hold inside the transaction.
        var resolvedTeams = await ResolveAndValidateTeamsAsync(orgId, leagueId, request);

        // Both deletes key off the match rather than a list of team ids read
        // earlier, so they cannot disagree about which teams they are clearing.
        // Rating history is intentionally left alone — the caller recalcs after.
        await dbContext.Set<MatchTeamPlayer>()
            .Where(p => p.MatchTeam.MatchId == matchId)
            .ExecuteDeleteAsync();
        await dbContext.Set<MatchTeam>()
            .Where(t => t.MatchId == matchId)
            .ExecuteDeleteAsync();

        foreach (var team in BuildMatchTeams(orgId, leagueId, request, resolvedTeams, matchId))
        {
            dbContext.Set<MatchTeam>().Add(team);
        }

        // Read after the lock was granted, so the surviving edit cannot end up
        // with an earlier timestamp than the one it superseded. RecordedAt
        // orders both the match list and the recalc replay bound.
        lockedMatch.RecordedAt = DateTimeOffset.UtcNow;

        await SaveMatchChangesAsync();

        // Mapped under the lock so a PATCH always returns its own write rather
        // than whatever the next queued edit replaced it with.
        var response = await LoadAndMapMatch(orgId, leagueId, matchId);

        await transaction.CommitAsync();

        return response;
    }

    /// <summary>
    /// Locks and returns the match row, or null when it does not exist.
    /// <see cref="UpdateMatchAsync"/> and <see cref="DeleteMatchAsync"/> both
    /// take this <em>before</em> the match's child rows; the other order
    /// deadlocks them against each other.
    /// </summary>
    /// <remarks>
    /// FOR NO KEY UPDATE rather than the FOR UPDATE used elsewhere in this
    /// namespace: it excludes other edits and deletes just the same, but not
    /// the FOR KEY SHARE that inserting a row referencing this match takes, so
    /// flagging a match or writing its rating history does not queue behind an
    /// edit.
    /// </remarks>
    private Task<V3Match?> LockMatchForUpdateAsync(Guid orgId, Guid leagueId, Guid matchId) =>
        dbContext.Set<V3Match>()
            .FromSqlInterpolated(
                $"SELECT * FROM matches WHERE id = {matchId} AND organization_id = {orgId} AND league_id = {leagueId} FOR NO KEY UPDATE")
            .AsTracking()
            .FirstOrDefaultAsync();

    private async Task SaveMatchChangesAsync()
    {
        try
        {
            await dbContext.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
                                           { SqlState: PostgresErrorCodes.ForeignKeyViolation })
        {
            throw new ConflictException("A player changed while the match was being saved. Reload and retry.");
        }
    }

    public async Task DeleteMatchAsync(Guid orgId, Guid leagueId, Guid matchId)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync();

        // Before the child rows, to match the order UpdateMatchAsync locks in.
        if (await LockMatchForUpdateAsync(orgId, leagueId, matchId) is null)
            throw new NotFoundException("Match not found");

        var match = await dbContext.Set<V3Match>()
            .Include(m => m.Teams)
                .ThenInclude(t => t.Players)
            .FirstOrDefaultAsync(m => m.OrganizationId == orgId && m.LeagueId == leagueId && m.Id == matchId);

        if (match == null)
            throw new NotFoundException("Match not found");

        var currentSeason = await seasonService.GetCurrentSeasonAsync(orgId, leagueId)
            ?? throw new InvalidArgumentException("No active season found for this league");

        if (match.SeasonId != currentSeason.Id)
            throw new InvalidArgumentException("Only matches in the current season can be deleted");

        var ratingHistories = await dbContext.RatingHistories
            .Where(rh => rh.MatchId == matchId)
            .ToListAsync();

        // A player whose last match this was would keep the rating it gave
        // them, and a recalc never reaches a player with no match left to
        // replay, so they go back to their rating from before it. Players with
        // a later match are fixed by the recalc the caller runs next. An edit
        // keeps the history of players it took out, so they count too.
        var playerIds = match.Teams
            .SelectMany(t => t.Players)
            .Select(p => p.LeaguePlayerId)
            .Concat(ratingHistories.Select(rh => rh.LeaguePlayerId))
            .Distinct()
            .ToList();
        var playersWithLaterMatch = await dbContext.Set<MatchTeamPlayer>()
            .Where(p => playerIds.Contains(p.LeaguePlayerId)
                        && p.MatchTeam.Match.OrganizationId == orgId
                        && p.MatchTeam.Match.LeagueId == leagueId
                        && p.MatchTeam.MatchId != match.Id
                        && (p.MatchTeam.Match.PlayedAt > match.PlayedAt
                            || (p.MatchTeam.Match.PlayedAt == match.PlayedAt
                                && p.MatchTeam.Match.RecordedAt > match.RecordedAt)
                            || (p.MatchTeam.Match.PlayedAt == match.PlayedAt
                                && p.MatchTeam.Match.RecordedAt == match.RecordedAt
                                && p.MatchTeam.Match.CreatedAt > match.CreatedAt)))
            .Select(p => p.LeaguePlayerId)
            .Distinct()
            .ToListAsync();
        await RestoreRatingsFromBefore(match, playerIds.Except(playersWithLaterMatch).ToList());

        dbContext.RatingHistories.RemoveRange(ratingHistories);

        // Flags reference the match with a restricted FK, so they must go before
        // the match itself or Postgres rejects the delete (fk_match_flags_match).
        var matchFlags = await dbContext.V3MatchFlags
            .Where(f => f.MatchId == matchId)
            .ToListAsync();
        dbContext.V3MatchFlags.RemoveRange(matchFlags);

        foreach (var team in match.Teams)
        {
            dbContext.Set<MatchTeamPlayer>().RemoveRange(team.Players);
        }
        dbContext.Set<MatchTeam>().RemoveRange(match.Teams);
        dbContext.Set<V3Match>().Remove(match);
        await dbContext.SaveChangesAsync();
        await transaction.CommitAsync();
    }

    public async Task<RecalculateMatchesResponse> RecalculateCurrentSeasonAsync(
        Guid orgId, Guid leagueId, Guid? fromMatchId)
    {
        var currentSeason = await seasonService.GetCurrentSeasonAsync(orgId, leagueId)
            ?? throw new InvalidArgumentException("No active season found for this league");

        // Determine the chronological lower bound. If a fromMatchId is given,
        // verify it belongs to this league + current season and use its
        // (PlayedAt, RecordedAt, CreatedAt) tuple; otherwise replay the entire
        // season.
        DateTimeOffset? boundPlayedAt = null;
        DateTimeOffset? boundRecordedAt = null;
        DateTimeOffset? boundCreatedAt = null;

        if (fromMatchId.HasValue)
        {
            var fromMatch = await dbContext.Set<V3Match>()
                .AsNoTracking()
                .FirstOrDefaultAsync(m => m.OrganizationId == orgId
                                          && m.LeagueId == leagueId
                                          && m.Id == fromMatchId.Value)
                ?? throw new InvalidArgumentException("Starting match not found in this league");

            if (fromMatch.SeasonId != currentSeason.Id)
                throw new InvalidArgumentException("Starting match must be in the current season");

            boundPlayedAt = fromMatch.PlayedAt;
            boundRecordedAt = fromMatch.RecordedAt;
            boundCreatedAt = fromMatch.CreatedAt;
        }

        var matchesQuery = dbContext.Set<V3Match>()
            .Where(m => m.OrganizationId == orgId
                        && m.LeagueId == leagueId
                        && m.SeasonId == currentSeason.Id);

        if (boundPlayedAt.HasValue)
        {
            matchesQuery = matchesQuery.Where(m =>
                m.PlayedAt > boundPlayedAt.Value
                || (m.PlayedAt == boundPlayedAt.Value && m.RecordedAt > boundRecordedAt!.Value)
                || (m.PlayedAt == boundPlayedAt.Value
                    && m.RecordedAt == boundRecordedAt!.Value
                    && m.CreatedAt >= boundCreatedAt!.Value));
        }

        var matchesToReplay = await matchesQuery
            .Include(m => m.Teams)
                .ThenInclude(t => t.Players)
            .OrderBy(m => m.PlayedAt)
                .ThenBy(m => m.RecordedAt)
                .ThenBy(m => m.CreatedAt)
            .ToListAsync();

        if (matchesToReplay.Count == 0)
        {
            return new RecalculateMatchesResponse
            {
                MatchCount = 0,
                FromMatchId = fromMatchId,
                StartedAt = DateTimeOffset.UtcNow,
                CompletedAt = DateTimeOffset.UtcNow,
            };
        }

        var startedAt = DateTimeOffset.UtcNow;

        // Clear rating history rows for all matches we are about to replay.
        var matchIds = matchesToReplay.Select(m => m.Id).ToList();
        var historiesToClear = await dbContext.RatingHistories
            .Where(rh => matchIds.Contains(rh.MatchId))
            .ToListAsync();
        dbContext.RatingHistories.RemoveRange(historiesToClear);

        // Reset every player who appears in the affected matches back to the
        // latest rating snapshot from BEFORE the bound; default if none.
        var affectedPlayerIds = matchesToReplay
            .SelectMany(m => m.Teams)
            .SelectMany(t => t.Players)
            .Select(p => p.LeaguePlayerId)
            .Distinct()
            .ToList();

        var leaguePlayers = await dbContext.LeaguePlayers
            .Where(lp => affectedPlayerIds.Contains(lp.Id))
            .ToListAsync();

        if (boundPlayedAt.HasValue)
        {
            // Snapshot per player: most recent RatingHistory whose match ordering tuple
            // is strictly before the bound.
            var previousRatings = await dbContext.RatingHistories
                .Where(rh => affectedPlayerIds.Contains(rh.LeaguePlayerId))
                .Join(
                    dbContext.Set<V3Match>(),
                    rh => rh.MatchId,
                    m => m.Id,
                    (rh, m) => new
                    {
                        rh.LeaguePlayerId,
                        rh.Mmr,
                        rh.Mu,
                        rh.Sigma,
                        m.PlayedAt,
                        m.RecordedAt,
                        m.CreatedAt,
                    })
                .Where(x => x.PlayedAt < boundPlayedAt.Value
                            || (x.PlayedAt == boundPlayedAt.Value && x.RecordedAt < boundRecordedAt!.Value)
                            || (x.PlayedAt == boundPlayedAt.Value
                                && x.RecordedAt == boundRecordedAt!.Value
                                && x.CreatedAt < boundCreatedAt!.Value))
                .GroupBy(x => x.LeaguePlayerId)
                .Select(g => g.OrderByDescending(x => x.PlayedAt)
                              .ThenByDescending(x => x.RecordedAt)
                              .ThenByDescending(x => x.CreatedAt)
                              .First())
                .ToDictionaryAsync(x => x.LeaguePlayerId);

            foreach (var lp in leaguePlayers)
            {
                if (previousRatings.TryGetValue(lp.Id, out var snapshot))
                {
                    lp.Mmr = snapshot.Mmr;
                    lp.Mu = snapshot.Mu;
                    lp.Sigma = snapshot.Sigma;
                }
                else
                {
                    lp.Mmr = DefaultMmr;
                    lp.Mu = DefaultMu;
                    lp.Sigma = DefaultSigma;
                }
            }
        }
        else
        {
            // Whole-season replay — snap every affected player to their most
            // recent prior-season rating snapshot (or defaults if none). The
            // calculator decides what to do with previous-season inputs; this
            // service only carries them forward.
            var preSeasonRatings = await dbContext.RatingHistories
                .Where(rh => affectedPlayerIds.Contains(rh.LeaguePlayerId))
                .Join(
                    dbContext.Set<V3Match>(),
                    rh => rh.MatchId,
                    m => m.Id,
                    (rh, m) => new
                    {
                        rh.LeaguePlayerId,
                        rh.Mmr,
                        rh.Mu,
                        rh.Sigma,
                        m.SeasonId,
                        m.PlayedAt,
                        m.RecordedAt,
                        m.CreatedAt,
                    })
                .Where(x => x.SeasonId != currentSeason.Id)
                .GroupBy(x => x.LeaguePlayerId)
                .Select(g => g.OrderByDescending(x => x.PlayedAt)
                              .ThenByDescending(x => x.RecordedAt)
                              .ThenByDescending(x => x.CreatedAt)
                              .First())
                .ToDictionaryAsync(x => x.LeaguePlayerId);

            foreach (var lp in leaguePlayers)
            {
                if (preSeasonRatings.TryGetValue(lp.Id, out var snapshot))
                {
                    lp.Mmr = snapshot.Mmr;
                    lp.Mu = snapshot.Mu;
                    lp.Sigma = snapshot.Sigma;
                }
                else
                {
                    lp.Mmr = DefaultMmr;
                    lp.Mu = DefaultMu;
                    lp.Sigma = DefaultSigma;
                }
            }
        }

        await dbContext.SaveChangesAsync();

        // Drives the IsPreviousSeasonRating flag on each replayed match: a
        // player not in this set when their match runs is treated as making
        // their first appearance of the season.
        var playersWithCurrentSeasonHistory = await LoadPlayersWithSeasonHistoryAsync(
            currentSeason.Id, affectedPlayerIds);

        // Replay in batches of 200 (matches v1 chunking) for fewer round trips
        // to the MMR calculation API.
        var leaguePlayerLookup = leaguePlayers.ToDictionary(lp => lp.Id);
        const int batchSize = 200;
        for (var i = 0; i < matchesToReplay.Count; i += batchSize)
        {
            var batch = matchesToReplay.GetRange(i, Math.Min(batchSize, matchesToReplay.Count - i));
            await CalculateAndApplyMmrBatch(orgId, batch, leaguePlayerLookup, playersWithCurrentSeasonHistory);
        }

        return new RecalculateMatchesResponse
        {
            MatchCount = matchesToReplay.Count,
            FromMatchId = fromMatchId,
            StartedAt = startedAt,
            CompletedAt = DateTimeOffset.UtcNow,
        };
    }

    private async Task CalculateAndApplyMmrBatch(
        Guid orgId,
        List<V3Match> matches,
        Dictionary<Guid, LeaguePlayer> leaguePlayerLookup,
        HashSet<Guid> playersWithCurrentSeasonHistory)
    {
        // Each match must be evaluated against the *previous* match's updated
        // ratings. The MMR API's batch endpoint preserves that carry-forward
        // semantic via its internal player map keyed on player.Id, so we send
        // the entire chunk as a single request to cut HTTP round-trips.
        // The MMR API is keyed on long IDs, so we assign a stable long per
        // LeaguePlayer for the duration of the batch — the API then ignores
        // mu/sigma/IsPreviousSeasonRating on subsequent appearances and uses
        // the carried-forward state instead.
        var guidToId = new Dictionary<Guid, long>();
        var idToGuid = new Dictionary<long, Guid>();
        long nextId = 1;

        // playersWithCurrentSeasonHistory captures the state at batch start; it
        // only gets mutated when we apply responses below. To set
        // IsPreviousSeasonRating correctly per-match while building requests up
        // front, virtually track in-batch first appearances here.
        var seenInBatch = new HashSet<Guid>(playersWithCurrentSeasonHistory);

        var batchItems = new List<(V3Match Match, MMRCalculationRequest Request)>(matches.Count);

        foreach (var match in matches)
        {
            var teams = match.Teams.OrderBy(t => t.Index).ToList();
            if (teams.Count != 2)
            {
                logger.LogWarning("Match {MatchId} has {TeamCount} teams, skipping during recalc", match.Id, teams.Count);
                continue;
            }

            foreach (var team in teams)
            {
                foreach (var player in team.Players.OrderBy(p => p.Index))
                {
                    if (guidToId.ContainsKey(player.LeaguePlayerId)) continue;
                    guidToId[player.LeaguePlayerId] = nextId;
                    idToGuid[nextId] = player.LeaguePlayerId;
                    nextId++;
                }
            }

            batchItems.Add((match, new MMRCalculationRequest
            {
                Team1 = BuildTeam(teams[0], guidToId, leaguePlayerLookup, seenInBatch),
                Team2 = BuildTeam(teams[1], guidToId, leaguePlayerLookup, seenInBatch),
            }));

            foreach (var team in teams)
            {
                foreach (var player in team.Players)
                {
                    seenInBatch.Add(player.LeaguePlayerId);
                }
            }
        }

        if (batchItems.Count == 0)
        {
            return;
        }

        var requests = batchItems.Select(b => b.Request).ToList();
        var responses = await mmrCalculationApiClient.CalculateMMRBatchAsync(requests);
        if (responses.Count != batchItems.Count)
        {
            logger.LogError(
                "MMR batch returned {ResponseCount} responses for {RequestCount} requests; aborting recalc",
                responses.Count, batchItems.Count);
            // Subsequent batches in the recalc loop reuse leaguePlayerLookup and
            // playersWithCurrentSeasonHistory; if we skip applying this batch
            // silently the next batch starts from stale state and the recalc
            // ends up half-applied. Throwing aborts the whole operation before
            // any SaveChangesAsync runs.
            throw new InvalidOperationException(
                $"MMR batch returned {responses.Count} responses for {batchItems.Count} requests");
        }

        for (var i = 0; i < responses.Count; i++)
        {
            var match = batchItems[i].Match;
            var response = responses[i];

            foreach (var result in response.Team1.Players.Concat(response.Team2.Players))
            {
                var leaguePlayerId = idToGuid[result.Id];
                var lp = leaguePlayerLookup[leaguePlayerId];
                var isFirstMatchOfSeason = !playersWithCurrentSeasonHistory.Contains(leaguePlayerId);
                var delta = isFirstMatchOfSeason ? 0 : result.MMR - lp.Mmr;

                dbContext.Set<RatingHistory>().Add(new RatingHistory
                {
                    OrganizationId = orgId,
                    LeaguePlayerId = leaguePlayerId,
                    MatchId = match.Id,
                    Mmr = result.MMR,
                    Mu = result.Mu,
                    Sigma = result.Sigma,
                    Delta = delta,
                });

                lp.Mmr = result.MMR;
                lp.Mu = result.Mu;
                lp.Sigma = result.Sigma;

                playersWithCurrentSeasonHistory.Add(leaguePlayerId);
            }
        }

        await dbContext.SaveChangesAsync();
    }

    private static MMRCalculationTeam BuildTeam(
        MatchTeam team,
        Dictionary<Guid, long> guidToIndex,
        Dictionary<Guid, LeaguePlayer> leaguePlayerLookup,
        HashSet<Guid> playersWithCurrentSeasonHistory)
    {
        return new MMRCalculationTeam
        {
            Score = team.Score,
            Players = team.Players.OrderBy(p => p.Index).Select(p =>
            {
                var lp = leaguePlayerLookup[p.LeaguePlayerId];
                return new MMRCalculationPlayerRating
                {
                    Id = guidToIndex[p.LeaguePlayerId],
                    Mu = lp.Mu,
                    Sigma = lp.Sigma,
                    IsPreviousSeasonRating = !playersWithCurrentSeasonHistory.Contains(p.LeaguePlayerId),
                };
            }).ToList(),
        };
    }

    private async Task<HashSet<Guid>> LoadPlayersWithSeasonHistoryAsync(
        Guid seasonId,
        IReadOnlyCollection<Guid> playerIds)
    {
        if (playerIds.Count == 0) return [];

        var seasonedIds = await dbContext.RatingHistories
            .Where(rh => playerIds.Contains(rh.LeaguePlayerId))
            .Join(
                dbContext.Set<V3Match>(),
                rh => rh.MatchId,
                m => m.Id,
                (rh, m) => new { rh.LeaguePlayerId, m.SeasonId })
            .Where(x => x.SeasonId == seasonId)
            .Select(x => x.LeaguePlayerId)
            .Distinct()
            .ToListAsync();

        return [.. seasonedIds];
    }

    private async Task<MatchResponse> LoadAndMapMatch(Guid orgId, Guid leagueId, Guid matchId)
    {
        var match = await MatchesWithPlayers(orgId, leagueId).FirstOrDefaultAsync(m => m.Id == matchId)
            ?? throw new NotFoundException("Match not found");

        return (await MapToResponsesAsync(orgId, leagueId, [match])).Single();
    }

    // AsNoTracking so the graph comes purely from the query: a tracked read
    // would let EF splice a caller's own just-replaced team entities back
    // into Teams alongside the rows actually in the table.
    private IQueryable<V3Match> MatchesWithPlayers(Guid orgId, Guid leagueId) =>
        dbContext.Set<V3Match>()
            .AsNoTracking()
            .Include(m => m.Teams)
                .ThenInclude(t => t.Players)
                    .ThenInclude(p => p.LeaguePlayer)
                        .ThenInclude(lp => lp.OrganizationMembership)
                            .ThenInclude(om => om.User)
            .Where(m => m.OrganizationId == orgId && m.LeagueId == leagueId);

    /// <summary>
    /// Loads the rating changes of <paramref name="matches"/> and maps them, with one placement view for every
    /// player and season in them.
    /// </summary>
    private async Task<List<MatchResponse>> MapToResponsesAsync(Guid orgId, Guid leagueId, List<V3Match> matches)
    {
        if (matches.Count == 0)
            return [];

        var matchIds = matches.Select(m => m.Id).ToList();
        var ratingHistoryByMatch = (await dbContext.Set<RatingHistory>()
                .Where(rh => matchIds.Contains(rh.MatchId))
                .ToListAsync())
            .GroupBy(rh => rh.MatchId)
            .ToDictionary(g => g.Key, g => g.ToDictionary(rh => rh.LeaguePlayerId));

        var playerIds = matches
            .SelectMany(m => m.Teams.SelectMany(t => t.Players.Select(p => p.LeaguePlayerId)))
            .Distinct()
            .ToList();
        var seasonIds = matches.Select(m => m.SeasonId).Distinct().ToList();
        var view = await placement.LoadAsync(orgId, leagueId, playerIds, seasonIds);

        return matches.Select(m => MapToResponse(m, ratingHistoryByMatch.GetValueOrDefault(m.Id), view)).ToList();
    }

    private async Task CalculateAndApplyMmr(Guid orgId, V3Match match, List<LeaguePlayer> leaguePlayers)
    {
        var teams = match.Teams.OrderBy(t => t.Index).ToList();
        if (teams.Count != 2)
        {
            logger.LogWarning("Match {MatchId} has {TeamCount} teams, skipping MMR calculation (requires exactly 2)", match.Id, teams.Count);
            return;
        }

        var leaguePlayerLookup = leaguePlayers.ToDictionary(lp => lp.Id);
        var playerIds = leaguePlayers.Select(lp => lp.Id).ToList();
        var playersWithCurrentSeasonHistory = await LoadPlayersWithSeasonHistoryAsync(
            match.SeasonId, playerIds);

        var guidToIndex = new Dictionary<Guid, long>();
        var indexToGuid = new Dictionary<long, Guid>();
        long index = 1;
        foreach (var team in teams)
        {
            foreach (var player in team.Players.OrderBy(p => p.Index))
            {
                guidToIndex[player.LeaguePlayerId] = index;
                indexToGuid[index] = player.LeaguePlayerId;
                index++;
            }
        }

        var mmrRequest = new MMRCalculationRequest
        {
            Team1 = BuildTeam(teams[0], guidToIndex, leaguePlayerLookup, playersWithCurrentSeasonHistory),
            Team2 = BuildTeam(teams[1], guidToIndex, leaguePlayerLookup, playersWithCurrentSeasonHistory),
        };

        MMRCalculationResponse mmrResponse;
        try
        {
            mmrResponse = await mmrCalculationApiClient.CalculateMMRAsync(mmrRequest);
        }
        catch (Exception e)
        {
            logger.LogCritical(e, "Failed to calculate MMR for match {MatchId}", match.Id);
            throw;
        }

        var playerResults = mmrResponse.Team1.Players
            .Concat(mmrResponse.Team2.Players)
            .ToDictionary(r => indexToGuid[r.Id]);

        foreach (var (leaguePlayerId, result) in playerResults)
        {
            var leaguePlayer = leaguePlayerLookup[leaguePlayerId];
            var isFirstMatchOfSeason = !playersWithCurrentSeasonHistory.Contains(leaguePlayerId);
            var delta = isFirstMatchOfSeason ? 0 : result.MMR - leaguePlayer.Mmr;

            var ratingHistory = new RatingHistory
            {
                OrganizationId = orgId,
                LeaguePlayerId = leaguePlayerId,
                MatchId = match.Id,
                Mmr = result.MMR,
                Mu = result.Mu,
                Sigma = result.Sigma,
                Delta = delta,
            };
            dbContext.Set<RatingHistory>().Add(ratingHistory);

            leaguePlayer.Mmr = result.MMR;
            leaguePlayer.Mu = result.Mu;
            leaguePlayer.Sigma = result.Sigma;
        }

        await dbContext.SaveChangesAsync();
    }

    /// <summary>
    /// Sets each player to their last rating before <paramref name="match"/>,
    /// or the defaults when they have none.
    /// </summary>
    private async Task RestoreRatingsFromBefore(V3Match match, List<Guid> impactedPlayerIds)
    {
        if (impactedPlayerIds.Count == 0)
            return;

        var leaguePlayers = await dbContext.LeaguePlayers
            .Where(lp => impactedPlayerIds.Contains(lp.Id))
            .ToDictionaryAsync(lp => lp.Id);

        var previousRatings = await dbContext.RatingHistories
            .Where(rh => impactedPlayerIds.Contains(rh.LeaguePlayerId) && rh.MatchId != match.Id)
            .Join(
                dbContext.Set<V3Match>(),
                rh => rh.MatchId,
                m => m.Id,
                (rh, m) => new
                {
                    rh.LeaguePlayerId,
                    rh.Mmr,
                    rh.Mu,
                    rh.Sigma,
                    m.PlayedAt,
                    m.RecordedAt,
                    m.CreatedAt,
                })
            .Where(x => x.PlayedAt < match.PlayedAt
                        || (x.PlayedAt == match.PlayedAt && x.RecordedAt < match.RecordedAt)
                        || (x.PlayedAt == match.PlayedAt && x.RecordedAt == match.RecordedAt
                            && x.CreatedAt < match.CreatedAt))
            .GroupBy(x => x.LeaguePlayerId)
            .Select(g => g
                .OrderByDescending(x => x.PlayedAt)
                .ThenByDescending(x => x.RecordedAt)
                .ThenByDescending(x => x.CreatedAt)
                .First())
            .ToDictionaryAsync(x => x.LeaguePlayerId);

        foreach (var playerId in impactedPlayerIds)
        {
            var leaguePlayer = leaguePlayers[playerId];
            if (previousRatings.TryGetValue(playerId, out var previous))
            {
                leaguePlayer.Mmr = previous.Mmr;
                leaguePlayer.Mu = previous.Mu;
                leaguePlayer.Sigma = previous.Sigma;
                continue;
            }

            leaguePlayer.Mmr = DefaultMmr;
            leaguePlayer.Mu = DefaultMu;
            leaguePlayer.Sigma = DefaultSigma;
        }
    }

    private static MatchResponse MapToResponse(
        V3Match match, Dictionary<Guid, RatingHistory>? ratingHistories, PlacementView view)
    {
        return new MatchResponse
        {
            Id = match.Id,
            LeagueId = match.LeagueId,
            SeasonId = match.SeasonId,
            Source = match.Source,
            PlayedAt = match.PlayedAt,
            RecordedAt = match.RecordedAt,
            CreatedAt = match.CreatedAt,
            Teams = match.Teams.OrderBy(t => t.Index).Select(t => new MatchTeamResponse
            {
                Id = t.Id,
                Index = t.Index,
                Score = t.Score,
                IsWinner = t.IsWinner,
                Players = t.Players.OrderBy(p => p.Index).Select(p => new MatchTeamPlayerResponse
                {
                    Id = p.Id,
                    LeaguePlayerId = p.LeaguePlayerId,
                    DisplayName = p.LeaguePlayer?.OrganizationMembership?.GetDisplayName(),
                    Username = p.LeaguePlayer?.OrganizationMembership?.GetUsername(),
                    Index = p.Index,
                    RatingDelta = view.ShowsMatchRating(p.LeaguePlayerId, match.SeasonId, match.Id)
                        ? ratingHistories?.GetValueOrDefault(p.LeaguePlayerId)?.Delta
                        : null,
                }).ToList(),
            }).ToList(),
        };
    }
}
