using System.Collections;
using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using MMRProject.Api.DTOs.V3;
using MMRProject.Api.IntegrationTests.Fixtures;

namespace MMRProject.Api.IntegrationTests.PlacementRule;

/// <summary>
/// Every response field that looks like a rating has been reviewed against the placement rule. A new one fails
/// here until it is built through <c>IPlacementService</c> and covered in <see cref="PlacementTests"/>.
/// </summary>
[Collection("Database")]
public partial class PlacementResponseTypeGuardTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    private enum Hiding
    {
        NullWhenPlacing,
        ZeroWhenPlacing,
        EntryLeftOutWhenPlacing,
    }

    private static readonly Dictionary<(Type Type, string Property), Hiding> Reviewed = new()
    {
        [(typeof(LeaguePlayerResponse), nameof(LeaguePlayerResponse.Mmr))] = Hiding.NullWhenPlacing,
        [(typeof(LeaderboardEntryResponse), nameof(LeaderboardEntryResponse.Mmr))] = Hiding.NullWhenPlacing,
        [(typeof(LeaderboardEntryResponse), nameof(LeaderboardEntryResponse.Rank))] = Hiding.ZeroWhenPlacing,
        [(typeof(MatchTeamPlayerResponse), nameof(MatchTeamPlayerResponse.RatingDelta))] = Hiding.NullWhenPlacing,
        [(typeof(RatingHistoryEntryResponse), nameof(RatingHistoryEntryResponse.Mmr))] = Hiding.EntryLeftOutWhenPlacing,
        [(typeof(RatingHistoryEntryResponse), nameof(RatingHistoryEntryResponse.Delta))] = Hiding.EntryLeftOutWhenPlacing,
        [(typeof(LeagueRatingHistoryEntry), nameof(LeagueRatingHistoryEntry.Mmr))] = Hiding.EntryLeftOutWhenPlacing,
    };

    // The writes whose answers PlacementEndpointGuardTests scans.
    private static readonly HashSet<string> WalkedWrites = ["SubmitMatch", "UpdateMatch", "SubmitResult", "JoinLeague", "Claim"];

    // Internal to the rating calculator: no v3 response carries them, placing or not.
    private static readonly HashSet<string> InternalWords = ["Mu", "Sigma"];

    // Not a rating: a setting of the goal counter's light beam, in µA.
    private static readonly HashSet<(Type Type, string Property)> NotRatings =
        [(typeof(BeamConfig), nameof(BeamConfig.DeadDeltaUa))];

    private static readonly HashSet<string> RatingWords =
    [
        "Mmr", "Mu", "Sigma", "Delta", "Rating", "Rank", "Elo", "Skill",
        "Chance", "Odds", "Probability", "Expected", "Predicted",
    ];

    [Fact]
    public void EveryRatingFieldInAResponseIsReviewed()
    {
        var failures = new List<string>();
        var responseTypes = ResponseTypes(V3Actions());
        foreach (var type in responseTypes)
        {
            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (Words(property.Name).Any(InternalWords.Contains))
                {
                    failures.Add(
                        $"`{type.Name}.{property.Name}` exposes mu or sigma. They are internal to the rating " +
                        "calculator and no v3 response returns them; return the MMR, built through `IPlacementService`.");
                    continue;
                }

                if (!LooksLikeARating(property.Name) || NotRatings.Contains((type, property.Name)))
                    continue;

                if (!Reviewed.TryGetValue((type, property.Name), out var hiding))
                {
                    failures.Add(
                        $"`{type.Name}.{property.Name}` looks like a rating. A placing player's rating must not leave " +
                        "the API: build it through `IPlacementService` (`Services/V3/PlacementService.cs`), cover it in " +
                        "`PlacementTests`, then add it to this list.");
                    continue;
                }

                if (hiding == Hiding.NullWhenPlacing && !IsNullable(property))
                    failures.Add($"`{type.Name}.{property.Name}` is null for a placing player, so its type must be nullable.");
            }
        }

        // An entry that no longer exists would let the list rot.
        var properties = responseTypes
            .SelectMany(t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(p => (t, p.Name)))
            .ToHashSet();
        failures.AddRange(Reviewed.Keys
            .Where(key => !properties.Contains(key))
            .Select(key => $"`{key.Type.Name}.{key.Property}` is reviewed but in no v3 response any more: remove it from the list."));

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public void EveryGetActionDeclaresItsResponseType()
    {
        var untyped = V3Actions()
            .Where(a => a.Methods.Contains(HttpMethods.Get))
            .Where(a =>
            {
                var type = UnwrapTask(a.Descriptor.MethodInfo.ReturnType);
                return type == typeof(IActionResult) || type == typeof(ActionResult);
            })
            .Select(a => $"{a.Descriptor.ControllerName}.{a.Descriptor.ActionName}")
            .ToList();

        Assert.True(untyped.Count == 0,
            "These v3 GET actions return a bare IActionResult, so the rating-field check cannot see their response: " +
            string.Join(", ", untyped));
    }

    [Fact]
    public void EveryWriteThatReturnsARatingIsWalked()
    {
        var unwalked = V3Actions()
            .Where(a => !a.Methods.Contains(HttpMethods.Get))
            .Where(a => ResponseTypes([a]).Any(t => Reviewed.Keys.Any(k => k.Type == t)))
            .Select(a => a.Descriptor.ActionName)
            .Where(name => !WalkedWrites.Contains(name))
            .Distinct()
            .ToList();

        Assert.True(unwalked.Count == 0,
            $"These v3 writes return a rating field but PlacementEndpointGuardTests does not scan their answer: " +
            $"{string.Join(", ", unwalked)}. Scan the write there, then add it to {nameof(WalkedWrites)}.");
    }

    private static IEnumerable<string> Words(string propertyName) =>
        CapitalisedWord().Matches(propertyName).Select(m => m.Value);

    private static bool LooksLikeARating(string propertyName) => Words(propertyName).Any(RatingWords.Contains);

    private static bool IsNullable(PropertyInfo property) =>
        !property.PropertyType.IsValueType || Nullable.GetUnderlyingType(property.PropertyType) != null;

    private sealed record V3Action(ControllerActionDescriptor Descriptor, IReadOnlyList<string> Methods);

    private List<V3Action> V3Actions() =>
        Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Select(e => (Endpoint: e, Descriptor: e.Metadata.GetMetadata<ControllerActionDescriptor>()))
            .Where(x => x.Descriptor?.ControllerTypeInfo.Namespace == "MMRProject.Api.Controllers.V3")
            .Select(x => new V3Action(
                x.Descriptor!,
                x.Endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? []))
            .ToList();

    /// <summary>Every API type reachable through public properties from the actions' declared return types.</summary>
    private static HashSet<Type> ResponseTypes(IEnumerable<V3Action> actions)
    {
        var apiAssembly = typeof(LeaguePlayerResponse).Assembly;
        var seen = new HashSet<Type>();
        var pending = new Stack<Type>(actions.Select(a => a.Descriptor.MethodInfo.ReturnType));

        while (pending.TryPop(out var type))
        {
            foreach (var inner in Unwrap(type))
            {
                if (inner.Assembly != apiAssembly || inner.IsEnum || !seen.Add(inner))
                    continue;
                foreach (var property in inner.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                    pending.Push(property.PropertyType);
            }
        }

        return seen;
    }

    // Task<>, ActionResult<>, Nullable<> and collections down to the types they carry.
    private static IEnumerable<Type> Unwrap(Type type)
    {
        if (type.IsArray)
            return Unwrap(type.GetElementType()!);

        if (!type.IsGenericType)
            return [type];

        var definition = type.GetGenericTypeDefinition();
        if (definition == typeof(Task<>) || definition == typeof(ValueTask<>)
            || definition == typeof(ActionResult<>) || definition == typeof(Nullable<>)
            || typeof(IEnumerable).IsAssignableFrom(type))
        {
            return type.GetGenericArguments().SelectMany(Unwrap);
        }

        return [type];
    }

    private static Type UnwrapTask(Type type) =>
        type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Task<>)
            ? type.GetGenericArguments()[0]
            : type;

    [GeneratedRegex("[A-Z][a-z0-9]*")]
    private static partial Regex CapitalisedWord();
}
