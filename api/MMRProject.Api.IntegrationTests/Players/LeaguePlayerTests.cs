using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MMRProject.Api.Data;
using MMRProject.Api.Data.Entities.V3;
using MMRProject.Api.DTOs.V3;
using MMRProject.Api.IntegrationTests.Fixtures;

namespace MMRProject.Api.IntegrationTests.Players;

[Collection("Database")]
public class LeaguePlayerTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    [Fact]
    public async Task JoinLeague_CreatesPlayerWithAHiddenRating()
    {
        var org = await CreateOrganization();
        var league = await CreateLeague(org.Id);
        await SeedOrgMember(org.Id, "player-1", "player@test.com");
        AuthenticateAs("player-1");

        var response = await Client.PostAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/players", null);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var player = await ReadJsonAsync<LeaguePlayerResponse>(response);
        Assert.NotNull(player);
        Assert.Null(player.Mmr);
        Assert.Null(player.Mu);
        Assert.Null(player.Sigma);

        using var scope = Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ApiDbContext>();
        var stored = await dbContext.LeaguePlayers.SingleAsync(lp => lp.Id == player.Id);
        Assert.Equal(1500, stored.Mmr);
        Assert.Equal(25.0m, stored.Mu);
        Assert.Equal(8.333m, stored.Sigma);
    }

    [Fact]
    public async Task JoinLeague_Duplicate_Fails()
    {
        var org = await CreateOrganization();
        var league = await CreateLeague(org.Id);
        await SeedOrgMember(org.Id, "player-1", "player@test.com");
        AuthenticateAs("player-1");

        var first = await Client.PostAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/players", null);
        first.EnsureSuccessStatusCode();

        var second = await Client.PostAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/players", null);

        Assert.True(second.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task GetPlayer_ReturnsCorrectData()
    {
        var org = await CreateOrganization();
        var league = await CreateLeague(org.Id);
        var (_, _, seededPlayer) = await SeedTestUser(org.Id, league.Id, "player-1", "player@test.com");
        AuthenticateAs("player-1");

        var response = await Client.GetAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/players/{seededPlayer.Id}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var player = await ReadJsonAsync<LeaguePlayerResponse>(response);
        Assert.NotNull(player);
        Assert.Equal(seededPlayer.Id, player.Id);
    }

    [Fact]
    public async Task GetMe_ReturnsCurrentUsersPlayer()
    {
        var org = await CreateOrganization();
        var league = await CreateLeague(org.Id);
        var (_, _, seededPlayer) = await SeedTestUser(org.Id, league.Id, "player-1", "player@test.com");
        AuthenticateAs("player-1");

        var response = await Client.GetAsync(
            $"api/v3/organizations/{org.Id}/leagues/{league.Id}/players/me");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var player = await ReadJsonAsync<LeaguePlayerResponse>(response);
        Assert.NotNull(player);
        Assert.Equal(seededPlayer.Id, player.Id);
    }
}
