using MMRProject.Api.Data.Entities.V3;
using MMRProject.Api.Services.V3;

namespace MMRProject.Api.IntegrationTests.MatchMaking;

public class TeamBalancerTests
{
    private const int SeedCount = 200;

    private static List<LeaguePlayer> Players(params long[] ratings) =>
        ratings.Select(mmr => new LeaguePlayer { Id = Guid.NewGuid(), Mmr = mmr }).ToList();

    [Fact]
    public void Balance_KeepsTheStrongestAndWeakestTogether()
    {
        var players = Players(1200, 1800, 1000, 1500);
        var strongest = players[1];
        var second = players[3];
        var third = players[0];
        var weakest = players[2];

        for (var seed = 0; seed < SeedCount; seed++)
        {
            var teams = TeamBalancer.Balance(players, new Random(seed));

            Assert.Equal(2, teams.Count);
            var outer = Assert.Single(teams, t => t.Contains(strongest));
            Assert.Contains(weakest, outer);
            Assert.Equal(2, outer.Count);
            var middle = Assert.Single(teams, t => t != outer);
            Assert.Equal(2, middle.Count);
            Assert.Contains(second, middle);
            Assert.Contains(third, middle);
        }
    }

    [Fact]
    public void Balance_PutsEveryPlayerInEveryPosition()
    {
        var players = Players(1800, 1500, 1200, 1000);
        var seen = new HashSet<(Guid PlayerId, int TeamIndex, int PlayerIndex)>();

        for (var seed = 0; seed < SeedCount; seed++)
        {
            var teams = TeamBalancer.Balance(players, new Random(seed));
            for (var teamIndex = 0; teamIndex < teams.Count; teamIndex++)
            {
                for (var playerIndex = 0; playerIndex < teams[teamIndex].Count; playerIndex++)
                {
                    seen.Add((teams[teamIndex][playerIndex].Id, teamIndex, playerIndex));
                }
            }
        }

        foreach (var player in players)
        {
            for (var teamIndex = 0; teamIndex < 2; teamIndex++)
            {
                for (var playerIndex = 0; playerIndex < 2; playerIndex++)
                {
                    Assert.Contains((player.Id, teamIndex, playerIndex), seen);
                }
            }
        }
    }

    [Fact]
    public void Balance_OneAgainstOne_DoesNotListTheStrongerFirst()
    {
        var players = Players(1800, 1000);
        var stronger = players[0];
        var strongerOnTeam = new HashSet<int>();

        for (var seed = 0; seed < SeedCount; seed++)
        {
            var teams = TeamBalancer.Balance(players, new Random(seed));

            Assert.Equal(2, teams.Count);
            Assert.All(teams, t => Assert.Single(t));
            strongerOnTeam.Add(teams.FindIndex(t => t.Contains(stronger)));
        }

        Assert.Equal(new HashSet<int> { 0, 1 }, strongerOnTeam);
    }

    [Fact]
    public void Balance_IsRepeatableForASeed()
    {
        var players = Players(1800, 1500, 1200, 1000);

        var first = TeamBalancer.Balance(players, new Random(42));
        var second = TeamBalancer.Balance(players, new Random(42));

        Assert.Equal(
            first.Select(t => t.Select(p => p.Id).ToList()).ToList(),
            second.Select(t => t.Select(p => p.Id).ToList()).ToList());
    }
}
