using System.ComponentModel.DataAnnotations;

namespace MMRProject.Api.DTOs.V3;

public record LeaderboardResponse
{
    [Required] public required List<LeaderboardEntryResponse> Entries { get; init; }
}

public record LeaderboardEntryResponse
{
    [Required] public required Guid LeaguePlayerId { get; init; }
    public string? DisplayName { get; init; }
    public string? Username { get; init; }
    /// <summary>
    /// Null, like <see cref="Mu"/> and <see cref="Sigma"/>, until the player has placed in the season (without a
    /// season: in the latest season they have a match in).
    /// </summary>
    public long? Mmr { get; init; }
    public decimal? Mu { get; init; }
    public decimal? Sigma { get; init; }
    /// <summary>0 while the player has not placed.</summary>
    [Required] public required int Rank { get; init; }
    [Required] public required int Wins { get; init; }
    [Required] public required int Losses { get; init; }
    [Required] public required int WinningStreak { get; init; }
    [Required] public required int LosingStreak { get; init; }
}
