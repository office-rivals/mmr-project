using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MMRProject.Api.Data;
using MMRProject.Api.Data.Entities.V3;
using MMRProject.Api.DTOs.V3;
using MMRProject.Api.IntegrationTests.Fixtures;
using MMRProject.Api.Services.V3;
using Npgsql;
using Respawn;
using Respawn.Graph;
using Xunit;

namespace MMRProject.Api.IntegrationTests;

[Collection("Database")]
public abstract class IntegrationTestBase : IAsyncLifetime
{
    private readonly PostgresFixture _postgresFixture;
    private Respawner _respawner = null!;

    protected static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    protected IntegrationTestFactory Factory { get; }
    protected PostgresFixture PostgresFixture => _postgresFixture;
    protected HttpClient Client { get; private set; } = null!;

    protected IntegrationTestBase(PostgresFixture postgresFixture)
    {
        _postgresFixture = postgresFixture;
        Factory = new IntegrationTestFactory(postgresFixture);
    }

    public async Task InitializeAsync()
    {
        await Factory.EnsureMigratedAsync();
        Client = Factory.CreateClient();

        await using var connection = new NpgsqlConnection(_postgresFixture.GetConnectionString());
        await connection.OpenAsync();

        _respawner = await Respawner.CreateAsync(connection, new RespawnerOptions
        {
            DbAdapter = DbAdapter.Postgres,
            SchemasToInclude = ["public"],
            TablesToIgnore = [new Table("__EFMigrationsHistory")],
        });

        await ResetDatabaseAsync();
    }

    public async Task DisposeAsync()
    {
        Client.Dispose();
        await Factory.DisposeAsync();
    }

    protected async Task ResetDatabaseAsync()
    {
        await using var connection = new NpgsqlConnection(_postgresFixture.GetConnectionString());
        await connection.OpenAsync();
        await _respawner.ResetAsync(connection);
    }

    protected async Task<Organization> CreateOrganization(string name = "Test Org", string slug = "test-org")
    {
        using var scope = Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ApiDbContext>();

        var org = new Organization { Name = name, Slug = slug };
        dbContext.Organizations.Add(org);
        await dbContext.SaveChangesAsync();

        return org;
    }

    protected async Task<League> CreateLeague(Guid organizationId, string name = "Test League",
        string slug = "test-league", int teamSize = 2, int? winningScore = 10)
    {
        using var scope = Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ApiDbContext>();

        var league = new League
        {
            OrganizationId = organizationId,
            Name = name,
            Slug = slug,
            TeamSize = teamSize,
            WinningScore = winningScore,
        };
        dbContext.Leagues.Add(league);
        await dbContext.SaveChangesAsync();

        return league;
    }

    protected async Task<(User User, OrganizationMembership Membership, LeaguePlayer LeaguePlayer)> SeedTestUser(
        Guid organizationId,
        Guid leagueId,
        string identityUserId = "test-user-id",
        string email = "test@example.com",
        OrganizationRole role = OrganizationRole.Member,
        string? displayName = null,
        string? username = null)
    {
        using var scope = Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ApiDbContext>();

        var user = new User
        {
            IdentityUserId = identityUserId,
            Email = email,
            DisplayName = displayName,
            Username = username,
        };
        dbContext.V3Users.Add(user);
        await dbContext.SaveChangesAsync();

        var membership = new OrganizationMembership
        {
            OrganizationId = organizationId,
            UserId = user.Id,
            Role = role,
            Status = MembershipStatus.Active,
        };
        dbContext.OrganizationMemberships.Add(membership);
        await dbContext.SaveChangesAsync();

        var leaguePlayer = new LeaguePlayer
        {
            OrganizationId = organizationId,
            LeagueId = leagueId,
            OrganizationMembershipId = membership.Id,
            Mmr = 1000,
            Mu = 25m,
            Sigma = 8.333m,
        };
        dbContext.LeaguePlayers.Add(leaguePlayer);
        await dbContext.SaveChangesAsync();

        return (user, membership, leaguePlayer);
    }

    protected async Task<(User User, OrganizationMembership Membership)> SeedOrgMember(
        Guid organizationId,
        string identityUserId = "test-user-id",
        string email = "test@example.com",
        OrganizationRole role = OrganizationRole.Member)
    {
        using var scope = Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ApiDbContext>();

        var user = new User
        {
            IdentityUserId = identityUserId,
            Email = email,
        };
        dbContext.V3Users.Add(user);
        await dbContext.SaveChangesAsync();

        var membership = new OrganizationMembership
        {
            OrganizationId = organizationId,
            UserId = user.Id,
            Role = role,
            Status = MembershipStatus.Active,
        };
        dbContext.OrganizationMemberships.Add(membership);
        await dbContext.SaveChangesAsync();

        return (user, membership);
    }

    protected async Task<OrganizationMembership> SeedExistingUserMembership(
        Guid organizationId,
        Guid userId,
        OrganizationRole role = OrganizationRole.Member)
    {
        using var scope = Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ApiDbContext>();

        var membership = new OrganizationMembership
        {
            OrganizationId = organizationId,
            UserId = userId,
            Role = role,
            Status = MembershipStatus.Active,
        };
        dbContext.OrganizationMemberships.Add(membership);
        await dbContext.SaveChangesAsync();

        return membership;
    }

    protected async Task<User> SeedUser(
        string identityUserId = "test-user-id",
        string email = "test@example.com")
    {
        using var scope = Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ApiDbContext>();

        var user = new User
        {
            IdentityUserId = identityUserId,
            Email = email,
        };
        dbContext.V3Users.Add(user);
        await dbContext.SaveChangesAsync();

        return user;
    }

    protected void AuthenticateAs(
        string identityUserId,
        OrganizationRole? orgRole = null,
        string? email = null,
        bool emailVerified = false)
    {
        Factory.ClaimsProvider.SetUser(identityUserId, email ?? $"{identityUserId}@test.com");
        if (emailVerified)
        {
            Factory.ClaimsProvider.AddClaim("email_verified", "true");
        }
        if (orgRole.HasValue)
        {
            Factory.ClaimsProvider.AddClaim("org_role", orgRole.Value.ToString());
        }
    }

    protected void AuthenticateAsPat(
        string identityUserId,
        string scope,
        Guid? organizationId = null,
        Guid? leagueId = null,
        string? email = null)
    {
        Factory.ClaimsProvider.SetUser(identityUserId, email ?? $"{identityUserId}@test.com");
        Factory.ClaimsProvider.AddClaim("auth_method", "pat");
        Factory.ClaimsProvider.AddClaim("pat_id", Guid.NewGuid().ToString());
        Factory.ClaimsProvider.AddClaim("pat_scope", scope);

        if (organizationId.HasValue)
        {
            Factory.ClaimsProvider.AddClaim("pat_org_id", organizationId.Value.ToString());
        }

        if (leagueId.HasValue)
        {
            Factory.ClaimsProvider.AddClaim("pat_league_id", leagueId.Value.ToString());
        }
    }

    protected static async Task<T?> ReadJsonAsync<T>(HttpResponseMessage response)
    {
        return await response.Content.ReadFromJsonAsync<T>(JsonOptions);
    }

    protected async Task<V3Season> CreateSeason(Guid organizationId, Guid leagueId,
        DateTimeOffset? startsAt = null)
    {
        using var scope = Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ApiDbContext>();

        var season = new V3Season
        {
            OrganizationId = organizationId,
            LeagueId = leagueId,
            StartsAt = startsAt ?? DateTimeOffset.UtcNow,
        };
        dbContext.V3Seasons.Add(season);
        await dbContext.SaveChangesAsync();

        return season;
    }

    protected async Task RunMatchMakingCycleAsync()
    {
        using var scope = Factory.Services.CreateScope();
        var coordinator = scope.ServiceProvider.GetRequiredService<IV3PendingMatchCoordinator>();
        await coordinator.ProcessOnceAsync();
    }

    private int _matchesPlayed;

    /// <summary>
    /// Submits <paramref name="count"/> 2v2 matches between the same four players,
    /// oldest first. Every result in a test differs from the others, or the
    /// duplicate-submission guard would reject it.
    /// </summary>
    protected async Task<List<MatchResponse>> PlayMatchesAsync(
        Guid orgId, Guid leagueId, IReadOnlyList<LeaguePlayer> players, int count)
    {
        var (a, b, c, d) = (players[0].Id, players[1].Id, players[2].Id, players[3].Id);
        var matches = new List<MatchResponse>();
        for (var i = 0; i < count; i++, _matchesPlayed++)
        {
            List<Guid>[] pairing = (_matchesPlayed / 20 % 3) switch
            {
                0 => [[a, b], [c, d]],
                1 => [[a, c], [b, d]],
                _ => [[a, d], [b, c]],
            };
            var winners = pairing[_matchesPlayed / 10 % 2];
            var losers = pairing[1 - _matchesPlayed / 10 % 2];

            var response = await Client.PostAsJsonAsync(
                $"api/v3/organizations/{orgId}/leagues/{leagueId}/matches",
                new SubmitMatchRequest
                {
                    Teams =
                    [
                        new SubmitMatchTeamRequest { Players = [winners[0], winners[1]], Score = 10 },
                        new SubmitMatchTeamRequest { Players = [losers[0], losers[1]], Score = _matchesPlayed % 10 },
                    ],
                });
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            matches.Add((await ReadJsonAsync<MatchResponse>(response))!);
        }
        return matches;
    }

    // Whole seconds, so the value reads back unchanged: Postgres keeps microseconds,
    // .NET on Linux has 100 ns ticks.
    protected async Task<DateTimeOffset> SetPlayedAtAsync(Guid matchId, DateTimeOffset playedAt)
    {
        playedAt = playedAt.AddTicks(-(playedAt.Ticks % TimeSpan.TicksPerSecond));
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApiDbContext>();
        await db.V3Matches
            .Where(m => m.Id == matchId)
            .ExecuteUpdateAsync(u => u.SetProperty(m => m.PlayedAt, playedAt));
        return playedAt;
    }
}
