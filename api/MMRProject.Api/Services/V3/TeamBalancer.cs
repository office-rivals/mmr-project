using System.Runtime.InteropServices;
using MMRProject.Api.Data.Entities.V3;

namespace MMRProject.Api.Services.V3;

public static class TeamBalancer
{
    private const int TeamCount = 2;

    public static List<List<LeaguePlayer>> Balance(IReadOnlyList<LeaguePlayer> players, Random random)
    {
        var sorted = players.OrderByDescending(p => p.Mmr).ToList();
        var teams = new List<List<LeaguePlayer>>();
        for (var i = 0; i < TeamCount; i++)
        {
            teams.Add(new List<LeaguePlayer>());
        }

        for (var i = 0; i < sorted.Count; i++)
        {
            var round = i / TeamCount;
            var posInRound = i % TeamCount;
            var teamIndex = round % 2 == 0 ? posInRound : TeamCount - 1 - posInRound;
            teams[teamIndex].Add(sorted[i]);
        }

        foreach (var team in teams)
        {
            random.Shuffle(CollectionsMarshal.AsSpan(team));
        }

        random.Shuffle(CollectionsMarshal.AsSpan(teams));
        return teams;
    }
}
