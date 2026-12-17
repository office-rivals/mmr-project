using System.Runtime.InteropServices;
using MMRProject.Api.Data.Entities.V3;

namespace MMRProject.Api.Services.V3;

/// <summary>Splits players into two teams by MMR (snake draft), for matchmaking and table rosters.</summary>
public static class TeamBalancer
{
    private const int TeamCount = 2;

    /// <summary>
    /// Snake draft by MMR: the same players always get the same teams. The teams, and the players in them, are
    /// listed in random order, so the order says nothing about anyone's rating.
    /// </summary>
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

    /// <summary>A uniform random split into two equal halves.</summary>
    public static List<List<LeaguePlayer>> RandomSplit(List<LeaguePlayer> players)
    {
        var shuffled = players.ToArray();
        Random.Shared.Shuffle(shuffled);
        return [shuffled[..(shuffled.Length / 2)].ToList(), shuffled[(shuffled.Length / 2)..].ToList()];
    }

    public static List<PendingMatchTeam> ToPendingMatchTeams(List<List<Guid>> teams, Guid orgId, Guid leagueId) =>
        teams.Select((players, index) => new PendingMatchTeam
        {
            OrganizationId = orgId,
            LeagueId = leagueId,
            Index = index,
            Players = players.Select((leaguePlayerId, playerIndex) => new PendingMatchTeamPlayer
            {
                LeaguePlayerId = leaguePlayerId,
                Index = playerIndex
            }).ToList()
        }).ToList();
}
