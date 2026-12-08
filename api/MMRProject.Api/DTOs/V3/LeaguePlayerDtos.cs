using System.ComponentModel.DataAnnotations;

namespace MMRProject.Api.DTOs.V3;

public record LeaguePlayerResponse
{
    [Required] public required Guid Id { get; init; }
    [Required] public required Guid OrganizationMembershipId { get; init; }
    public string? DisplayName { get; init; }
    public string? Username { get; init; }
    /// <summary>
    /// The current rating. Null until the player has placed in the latest season they have a match in, and for a
    /// player without matches.
    /// </summary>
    public long? Mmr { get; init; }
    [Required] public required DateTimeOffset CreatedAt { get; init; }
}

public record JoinLeagueRequest;
