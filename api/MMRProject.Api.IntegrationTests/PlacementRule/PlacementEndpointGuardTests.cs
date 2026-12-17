using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MMRProject.Api.Data;
using MMRProject.Api.Data.Entities.V3;
using MMRProject.Api.DTOs.V3;
using MMRProject.Api.IntegrationTests.Fixtures;
using MMRProject.Api.Services.V3;

namespace MMRProject.Api.IntegrationTests.PlacementRule;

/// <summary>
/// Calls every v3 GET route, with every value its parameters can take here, as a member, the placing player, a
/// moderator and the owner, and fails if an answer contains one of the placing player's stored rating numbers.
/// Limit: it catches the stored numbers, not a value computed from them (an average, a win chance). New fields
/// are <see cref="PlacementResponseTypeGuardTests"/>' job.
/// </summary>
[Collection("Database")]
public partial class PlacementEndpointGuardTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    private const string FixHint =
        "Add test values for it in PlacementEndpointGuardTests, and build every rating the endpoint returns " +
        "through IPlacementService (Services/V3/PlacementService.cs).";

    // The placing player's league-player row.
    private const long XMmr = 424299;
    private const decimal XMu = 42.4299m;
    private const decimal XSigma = 4.2499m;

    // A placed player's numbers, which must be seen, or a scanner that sees nothing would pass.
    private const long P1Mmr = 515151;
    private const decimal P1Mu = 51.5151m;
    private const decimal P1Sigma = 5.1515m;
    private const long P1Delta = 5151;

    private static readonly (string Id, OrganizationRole Role)[] Callers =
    [
        ("p3", OrganizationRole.Member),
        ("x", OrganizationRole.Member),
        ("p2", OrganizationRole.Moderator),
        ("p1", OrganizationRole.Owner),
    ];

    private int _xMatchesPlayed;
    private readonly HashSet<decimal> _forbidden = [];
    private readonly List<string> _findings = [];
    private readonly HashSet<string> _answered = [];
    private readonly HashSet<(string Route, decimal Value)> _controlsSeen = [];

    [Fact]
    public async Task NoEndpointReturnsAPlacingPlayersRating()
    {
        var seed = await SeedAsync();
        var routes = GetRoutes();
        Assert.NotEmpty(routes);

        // Writes, each answer scanned. X ends on 4 + 3 matches in season two, still placing.
        AuthenticateAs("p2");
        var submitResponse = await Client.PostAsJsonAsync(
            $"{seed.LeaguePath}/matches",
            Match([seed.X, seed.P2], [seed.P3, seed.P4], 10, 7));
        Assert.Equal(HttpStatusCode.Created, submitResponse.StatusCode);
        var submitted = (await ReadJsonAsync<MatchResponse>(submitResponse))!;
        await ForbidAndRemarkXAsync(seed);
        await ScanAsync("POST matches", "p2", submitResponse);

        var updateResponse = await Client.PatchAsJsonAsync(
            $"{seed.LeaguePath}/matches/{submitted.Id}",
            Match([seed.X, seed.P2], [seed.P3, seed.P4], 10, 8));
        Assert.Equal(HttpStatusCode.OK, updateResponse.StatusCode);
        await ForbidAndRemarkXAsync(seed);
        await ScanAsync("PATCH matches/{matchId}", "p2", updateResponse);

        // A game on a foosball table, 10–0, claimed with X in it.
        var claimed = await ClaimTableGameAsync(seed);

        // A pending match: X, P1, P2 and P3 queue.
        foreach (var caller in new[] { "x", "p1", "p2", "p3" })
        {
            AuthenticateAs(caller);
            var queued = await Client.PostAsync($"{seed.LeaguePath}/queue", null);
            Assert.True(queued.IsSuccessStatusCode, $"Queueing {caller}: {queued.StatusCode}");
        }
        await RunMatchMakingCycleAsync();
        AuthenticateAs("x");
        var queueStatus = (await ReadJsonAsync<QueueStatusResponse>(await Client.GetAsync($"{seed.LeaguePath}/queue")))!;
        var pendingMatchId = Assert.IsType<PendingMatchResponse>(queueStatus.PendingMatch).Id;

        var values = RouteValues(seed, pendingMatchId, claimed);
        await WalkAsync(routes, values, "pending match");

        foreach (var caller in new[] { "x", "p1", "p2", "p3" })
        {
            AuthenticateAs(caller);
            var accepted = await Client.PostAsync($"{seed.LeaguePath}/pending-matches/{pendingMatchId}/accept", null);
            Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        }

        AuthenticateAs("x");
        var activeMatches = (await ReadJsonAsync<List<ActiveMatchResponse>>(
            await Client.GetAsync($"{seed.LeaguePath}/active-matches")))!;
        var activeMatchId = Assert.Single(activeMatches).Id;
        // On the table too, so its scoreboard shows X.
        var linkResponse = await Client.PostAsJsonAsync($"{seed.LeaguePath}/active-matches/{activeMatchId}/link-table",
            new LinkTableRequest { TableId = seed.TableId });
        Assert.Equal(HttpStatusCode.OK, linkResponse.StatusCode);
        await ScanAsync("POST active-matches/{activeMatchId}/link-table", "x", linkResponse);

        await WalkAsync(routes, values, "active match");

        AuthenticateAs("x");
        var resultResponse = await Client.PostAsJsonAsync(
            $"{seed.LeaguePath}/active-matches/{activeMatchId}/submit",
            new SubmitActiveMatchResultRequest
            {
                Teams =
                [
                    new ActiveMatchTeamScoreRequest { TeamIndex = 0, Score = 10 },
                    new ActiveMatchTeamScoreRequest { TeamIndex = 1, Score = 4 },
                ],
            });
        Assert.True(resultResponse.IsSuccessStatusCode, $"Submitting the active match: {resultResponse.StatusCode}");
        await ForbidAndRemarkXAsync(seed);
        await ScanAsync("POST active-matches/{activeMatchId}/submit", "x", resultResponse);

        // A new member joins the league: no matches, so no rating.
        await SeedOrgMember(seed.OrgId, "n1", "n1@test.com");
        AuthenticateAs("n1");
        var joinResponse = await Client.PostAsync($"{seed.LeaguePath}/players", null);
        Assert.Equal(HttpStatusCode.Created, joinResponse.StatusCode);
        var joined = (await ReadJsonAsync<LeaguePlayerResponse>(joinResponse))!;
        if (joined.Mmr != null)
            _findings.Add($"POST players as n1: a player without matches got mmr {joined.Mmr}");

        await WalkAsync(routes, values, "after the writes");

        Assert.True(_findings.Count == 0,
            $"A placing player's rating left the API ({_findings.Count} times):{Environment.NewLine}" +
            string.Join(Environment.NewLine, _findings.Take(50)));

        var neverAnswered = routes.Select(r => r.Template).Where(t => !_answered.Contains(t)).ToList();
        Assert.True(neverAnswered.Count == 0,
            "These routes never answered 2xx, so they were not checked. Extend the seed or add a caller: " +
            string.Join(", ", neverAnswered));

        await AssertForbiddenSetIsUniqueToXAsync(seed);
        AssertControlSeen(P1Mmr, "/players");
        AssertControlSeen(P1Mmr, "/leaderboard");
        AssertControlSeen(P1Mmr, "/rating-history/{leaguePlayerId:guid}");
        AssertControlSeen(P1Delta, "/matches");
    }

    [Fact]
    public void Scanner_FindsAForbiddenNumberAsANumberAsAStringAndInAnArray()
    {
        using var document = JsonDocument.Parse("""
            {
              "id": "424201-not-a-number",
              "mmr": 424201,
              "label": "42.4202",
              "nested": [[1, { "delta": 77703 }]],
              "safe": [424, "77", 4.24]
            }
            """);

        var found = FindNumbers(document.RootElement, [424201m, 42.4202m, 77703m]);

        Assert.Equal(["$.mmr", "$.label", "$.nested[0][1].delta"], found.Select(f => f.Path));
    }

    private void AssertControlSeen(decimal value, string routeSuffix) =>
        Assert.True(_controlsSeen.Any(c => c.Value == value && c.Route.EndsWith(routeSuffix, StringComparison.Ordinal)),
            $"The placed player's {value} was never seen in a GET route ending in {routeSuffix}: the scan sees nothing.");

    private sealed record Seed(
        Guid OrgId, Guid LeagueId, string LeaguePath,
        Guid X, Guid P1, Guid P2, Guid P3, Guid P4,
        Guid SeasonOne, Guid SeasonTwo,
        Guid SeasonOneXMatch, Guid SeasonTwoXMatch,
        Guid FlagId, string InviteCode,
        Guid TableId, string TableCode);

    private const string ScoreboardId = "fb-0000000000aa";
    private const string GoalCounterId = "fb-0000000000bb";
    private static readonly string DeviceSecret = new('a', 64);

    private static HttpRequestMessage DeviceRequest(HttpMethod method, string path, string deviceId, string? token = null)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Add("X-Device-Id", deviceId);
        request.Headers.TryAddWithoutValidation("Authorization", $"Device {DeviceSecret}");
        if (token != null)
            request.Headers.Add("X-Enrolment-Token", token);
        return request;
    }

    /// <summary>A foosball table with a scoreboard at end A and a goal counter in end A's goal.</summary>
    private async Task<TableResponse> SeedTableAsync(Guid orgId, Guid leagueId)
    {
        AuthenticateAs("p1");
        var admin = $"api/v3/organizations/{orgId}/admin";
        var token = (await ReadJsonAsync<EnrolmentTokenResponse>(
            await Client.PostAsync($"{admin}/device-enrolment-token", null)))!.Token;
        var created = await Client.PostAsJsonAsync($"{admin}/tables",
            new UpsertTableRequest { Name = "Table 1", LeagueId = leagueId });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var table = (await ReadJsonAsync<TableResponse>(created))!;

        foreach (var (id, role) in new[] { (ScoreboardId, DeviceRole.Scoreboard), (GoalCounterId, DeviceRole.Goal) })
        {
            // The first request enrols the device.
            await Client.SendAsync(DeviceRequest(HttpMethod.Get, $"api/v3/hardware/devices/{id}/config", id, token));
            var assigned = await Client.PutAsJsonAsync($"{admin}/devices/{id}",
                new AssignDeviceRequest { Role = role, TableId = table.Id, End = TableEnd.A });
            Assert.Equal(HttpStatusCode.OK, assigned.StatusCode);
        }
        return table;
    }

    private async Task<(Guid TableMatchId, Guid MatchId)> ClaimTableGameAsync(Seed seed)
    {
        for (var seq = 1; seq <= 10; seq++)
        {
            var goal = DeviceRequest(HttpMethod.Post, "api/v3/hardware/goal-events", GoalCounterId);
            goal.Content = JsonContent.Create(new
            {
                event_id = $"{GoalCounterId}-0000beef-{seq}",
                device_id = GoalCounterId,
                seq,
                occurred_at = DateTimeOffset.UtcNow,
                uptime_ms = 1000 * seq,
                table_id = seed.TableId.ToString(),
                goal = "A",
                battery_mv = 3900,
                firmware_version = "0.1.0",
            });
            Assert.Equal(HttpStatusCode.Created, (await Client.SendAsync(goal)).StatusCode);
        }

        AuthenticateAs("p2");
        var waiting = (await ReadJsonAsync<List<TableMatchResponse>>(
            await Client.GetAsync($"api/v3/organizations/{seed.OrgId}/table-matches")))!;
        var tableMatchId = Assert.Single(waiting).Id;
        var response = await Client.PostAsJsonAsync($"{seed.LeaguePath}/table-matches/{tableMatchId}/claim",
            new ClaimTableMatchRequest
            {
                Teams =
                [
                    new ClaimTableMatchTeamRequest { End = TableEnd.A, Players = [seed.X, seed.P3] },
                    new ClaimTableMatchTeamRequest { End = TableEnd.B, Players = [seed.P2, seed.P4] },
                ],
            });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await ForbidAndRemarkXAsync(seed);
        await ScanAsync("POST table-matches/{tableMatchId}/claim", "p2", response);
        return (tableMatchId, (await ReadJsonAsync<MatchResponse>(response))!.Id);
    }

    private async Task<Seed> SeedAsync()
    {
        var org = await CreateOrganization();
        var league = await CreateLeague(org.Id);
        var (_, _, p1) = await SeedTestUser(org.Id, league.Id, "p1", "p1@test.com", OrganizationRole.Owner);
        var (_, _, p2) = await SeedTestUser(org.Id, league.Id, "p2", "p2@test.com", OrganizationRole.Moderator);
        var (_, _, p3) = await SeedTestUser(org.Id, league.Id, "p3", "p3@test.com");
        var (_, _, p4) = await SeedTestUser(org.Id, league.Id, "p4", "p4@test.com");
        var (_, _, x) = await SeedTestUser(org.Id, league.Id, "x", "x@test.com");
        var placed = new[] { p1, p2, p3, p4 };
        var leaguePath = $"api/v3/organizations/{org.Id}/leagues/{league.Id}";

        AuthenticateAs("p1");
        var seasonOne = await CreateSeason(org.Id, league.Id, DateTimeOffset.UtcNow.AddDays(-10));
        await PlayMatchesAsync(org.Id, league.Id, placed, PlacementService.MatchCount);
        var seasonOneXMatches = await PlayWithXAsync(leaguePath, x.Id, placed, 3);

        var seasonTwo = await CreateSeason(org.Id, league.Id, DateTimeOffset.UtcNow);
        await PlayMatchesAsync(org.Id, league.Id, placed, PlacementService.MatchCount);
        var seasonTwoXMatches = await PlayWithXAsync(leaguePath, x.Id, placed, 4);

        AuthenticateAs("x");
        var flagResponse = await Client.PostAsJsonAsync($"{leaguePath}/match-flags",
            new CreateMatchFlagRequest { MatchId = seasonTwoXMatches[0], Reason = "Wrong score" });
        Assert.Equal(HttpStatusCode.Created, flagResponse.StatusCode);
        var flag = (await ReadJsonAsync<MatchFlagResponse>(flagResponse))!;

        AuthenticateAs("p1");
        var inviteResponse = await Client.PostAsJsonAsync(
            $"api/v3/organizations/{org.Id}/invite-links", new CreateInviteLinkRequest());
        Assert.True(inviteResponse.IsSuccessStatusCode, $"Creating the invite link: {inviteResponse.StatusCode}");
        var invite = (await ReadJsonAsync<InviteLinkResponse>(inviteResponse))!;

        await MarkRatingsAsync(x.Id, p1.Id, seasonTwo.Id);
        var table = await SeedTableAsync(org.Id, league.Id);

        return new Seed(
            org.Id, league.Id, leaguePath,
            x.Id, p1.Id, p2.Id, p3.Id, p4.Id,
            seasonOne.Id, seasonTwo.Id,
            seasonOneXMatches[0], seasonTwoXMatches[0],
            flag.Id, invite.Code,
            table.Id, table.ShortCode);
    }

    // Each with a different teammate or score, or the duplicate-submission guard rejects it.
    private async Task<List<Guid>> PlayWithXAsync(string leaguePath, Guid x, LeaguePlayer[] placed, int count)
    {
        var ids = new List<Guid>();
        for (var n = 0; n < count; n++)
        {
            var i = _xMatchesPlayed++;
            var mate = placed[i % placed.Length].Id;
            var opponents = placed.Where(p => p.Id != mate).Take(2).Select(p => p.Id).ToList();
            var response = await Client.PostAsJsonAsync($"{leaguePath}/matches",
                Match([x, mate], opponents, i % 2 == 0 ? 10 : i, i % 2 == 0 ? i : 10));
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            ids.Add((await ReadJsonAsync<MatchResponse>(response))!.Id);
        }
        return ids;
    }

    private static SubmitMatchRequest Match(List<Guid> teamOne, List<Guid> teamTwo, int scoreOne, int scoreTwo) => new()
    {
        Teams =
        [
            new SubmitMatchTeamRequest { Players = [.. teamOne.Select(id => (SubmitMatchPlayerRequest)id)], Score = scoreOne },
            new SubmitMatchTeamRequest { Players = [.. teamTwo.Select(id => (SubmitMatchPlayerRequest)id)], Score = scoreTwo },
        ],
    };

    /// <summary>
    /// Overwrites X's stored numbers with values nothing else can have, and P1's latest with the control values.
    /// </summary>
    private async Task MarkRatingsAsync(Guid x, Guid p1, Guid seasonTwo)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApiDbContext>();

        var xRows = await db.RatingHistories
            .Where(rh => rh.LeaguePlayerId == x)
            .OrderBy(rh => rh.Match.Season.StartsAt)
            .ThenBy(rh => rh.Match.PlayedAt)
            .ThenBy(rh => rh.Match.RecordedAt)
            .ToListAsync();
        Assert.Equal(7, xRows.Count);
        for (var i = 1; i <= xRows.Count; i++)
        {
            var row = xRows[i - 1];
            row.Mmr = 424200 + i;
            row.Mu = 42.4200m + i / 10000m;
            row.Sigma = 4.2400m + i / 10000m;
            row.Delta = 77700 + i;
            _forbidden.UnionWith([row.Mmr, row.Mu, row.Sigma, row.Delta]);
        }

        var xPlayer = await db.LeaguePlayers.SingleAsync(lp => lp.Id == x);
        (xPlayer.Mmr, xPlayer.Mu, xPlayer.Sigma) = (XMmr, XMu, XSigma);
        _forbidden.UnionWith([XMmr, XMu, XSigma]);

        var p1Player = await db.LeaguePlayers.SingleAsync(lp => lp.Id == p1);
        (p1Player.Mmr, p1Player.Mu, p1Player.Sigma) = (P1Mmr, P1Mu, P1Sigma);
        var p1Last = await db.RatingHistories
            .Where(rh => rh.LeaguePlayerId == p1 && rh.Match.SeasonId == seasonTwo)
            .OrderByDescending(rh => rh.Match.PlayedAt)
            .ThenByDescending(rh => rh.Match.RecordedAt)
            .ThenByDescending(rh => rh.Match.CreatedAt)
            .ThenByDescending(rh => rh.Match.Id)
            .FirstAsync();
        (p1Last.Mmr, p1Last.Mu, p1Last.Sigma, p1Last.Delta) = (P1Mmr, P1Mu, P1Sigma, P1Delta);

        await db.SaveChangesAsync();
    }

    /// <summary>
    /// After a write: X's new rows from the stand-in calculator become forbidden too, and X's live rating goes
    /// back to its marker so the next calculation cannot produce an ordinary-looking change such as ±25.
    /// </summary>
    private async Task ForbidAndRemarkXAsync(Seed seed)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApiDbContext>();

        foreach (var row in await db.RatingHistories.Where(rh => rh.LeaguePlayerId == seed.X).ToListAsync())
        {
            _forbidden.UnionWith([row.Mmr, row.Mu, row.Sigma]);
            if (row.Delta != 0)
                _forbidden.Add(row.Delta);
        }

        var xPlayer = await db.LeaguePlayers.SingleAsync(lp => lp.Id == seed.X);
        _forbidden.UnionWith([xPlayer.Mmr, xPlayer.Mu, xPlayer.Sigma]);
        (xPlayer.Mmr, xPlayer.Mu, xPlayer.Sigma) = (XMmr, XMu, XSigma);
        await db.SaveChangesAsync();
    }

    private async Task AssertForbiddenSetIsUniqueToXAsync(Seed seed)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApiDbContext>();

        var others = new HashSet<decimal>();
        foreach (var lp in await db.LeaguePlayers.Where(lp => lp.LeagueId == seed.LeagueId && lp.Id != seed.X).ToListAsync())
            others.UnionWith([lp.Mmr, lp.Mu, lp.Sigma]);
        foreach (var rh in await db.RatingHistories.Where(rh => rh.LeaguePlayerId != seed.X).ToListAsync())
            others.UnionWith([rh.Mmr, rh.Mu, rh.Sigma, rh.Delta]);

        var shared = _forbidden.Intersect(others).ToList();
        Assert.True(shared.Count == 0,
            $"The placing player's markers are not unique, so the scan proves nothing: {string.Join(", ", shared)}");
    }

    private sealed record Route(string Template, IReadOnlyList<string> RouteParameters, IReadOnlyList<string> QueryParameters);

    private List<Route> GetRoutes()
    {
        var routes = new List<Route>();
        var unknown = new List<string>();

        var endpoints = Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<ControllerActionDescriptor>()?.ControllerTypeInfo.Namespace
                        == "MMRProject.Api.Controllers.V3")
            .Where(e => e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains(HttpMethods.Get) == true);

        foreach (var endpoint in endpoints)
        {
            var template = endpoint.RoutePattern.RawText!;
            var descriptor = endpoint.Metadata.GetMetadata<ControllerActionDescriptor>()!;
            var routeParameters = endpoint.RoutePattern.Parameters.Select(p => p.Name).ToList();
            var queryParameters = new List<string>();

            foreach (var parameter in descriptor.Parameters)
            {
                var source = parameter.BindingInfo?.BindingSource;
                if (source == BindingSource.Services || source == BindingSource.Special)
                    continue;
                if (routeParameters.Contains(parameter.Name, StringComparer.OrdinalIgnoreCase))
                    continue;
                if (source == BindingSource.Query)
                    queryParameters.Add(parameter.Name);
                else
                    unknown.Add($"{template}: parameter '{parameter.Name}' bound from {source?.DisplayName ?? "nowhere"}");
            }

            routes.Add(new Route(template, routeParameters, queryParameters));
        }

        Assert.True(unknown.Count == 0,
            $"GET parameters this test cannot fill: {string.Join("; ", unknown)}. {FixHint}");
        return routes;
    }

    private sealed record Values(
        Dictionary<string, string[]> Route,
        Dictionary<string, string?[]> Query);

    private static Values RouteValues(
        Seed seed, Guid pendingMatchId, (Guid TableMatchId, Guid MatchId) claimed) => new(
        new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["orgId"] = [seed.OrgId.ToString()],
            ["leagueId"] = [seed.LeagueId.ToString()],
            ["playerId"] = [seed.X.ToString(), seed.P1.ToString()],
            ["leaguePlayerId"] = [seed.X.ToString(), seed.P1.ToString()],
            ["matchId"] = [seed.SeasonTwoXMatch.ToString(), seed.SeasonOneXMatch.ToString(), claimed.MatchId.ToString()],
            ["pendingMatchId"] = [pendingMatchId.ToString()],
            ["flagId"] = [seed.FlagId.ToString()],
            ["code"] = [seed.InviteCode, seed.TableCode],
            ["tableId"] = [seed.TableId.ToString()],
            ["tableMatchId"] = [claimed.TableMatchId.ToString()],
            ["deviceId"] = [ScoreboardId, GoalCounterId],
        },
        new Dictionary<string, string?[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["seasonId"] = [null, seed.SeasonOne.ToString(), seed.SeasonTwo.ToString()],
            ["leaguePlayerId"] = [null, seed.X.ToString()],
            ["limit"] = [null, "1000"],
            ["offset"] = [null],
            ["status"] = [null],
            ["tableId"] = [null, seed.TableId.ToString()],
            ["membershipId"] = [null],
            ["since"] = [null],
            ["wait"] = [null],
            ["from"] = [null],
            ["to"] = [null],
            ["tz"] = [null],
        });

    private async Task WalkAsync(List<Route> routes, Values values, string state)
    {
        foreach (var route in routes)
        {
            foreach (var path in Paths(route, values))
            {
                foreach (var (caller, _) in Callers)
                {
                    AuthenticateAs(caller);
                    // The devices' own endpoints answer the device, whoever the caller is.
                    var device = DeviceId().Match(path);
                    var response = device.Success
                        ? await Client.SendAsync(DeviceRequest(HttpMethod.Get, path, device.Groups[1].Value))
                        : await Client.GetAsync(path);
                    if (!response.IsSuccessStatusCode)
                        continue;

                    _answered.Add(route.Template);
                    await ScanAsync($"GET {path} ({state})", caller, response, route.Template);
                }
            }
        }
    }

    private static IEnumerable<string> Paths(Route route, Values values)
    {
        IEnumerable<string> paths = [route.Template];
        foreach (var name in route.RouteParameters)
        {
            Assert.True(values.Route.TryGetValue(name, out var options),
                $"Route parameter '{name}' of {route.Template} has no test values. {FixHint}");
            paths = paths.SelectMany(p => options!.Select(o => RouteToken(name).Replace(p, o)));
        }

        IEnumerable<List<string>> queries = [[]];
        foreach (var name in route.QueryParameters)
        {
            Assert.True(values.Query.TryGetValue(name, out var options),
                $"Query parameter '{name}' of {route.Template} has no test values. {FixHint}");
            queries = queries.SelectMany(q => options!.Select(o => o == null ? q : [.. q, $"{name}={o}"]));
        }

        var queryList = queries.ToList();
        return paths.SelectMany(p => queryList.Select(q => q.Count == 0 ? p : $"{p}?{string.Join('&', q)}"));
    }

    [GeneratedRegex("^/?api/v3/hardware/devices/([^/]+)/")]
    private static partial Regex DeviceId();

    private static Regex RouteToken(string name) =>
        new($@"\{{{Regex.Escape(name)}(:[^}}]*)?\}}", RegexOptions.IgnoreCase);

    private async Task ScanAsync(string request, string caller, HttpResponseMessage response, string? getTemplate = null)
    {
        var body = await response.Content.ReadAsStringAsync();
        if (string.IsNullOrWhiteSpace(body))
            return;

        using var document = JsonDocument.Parse(body);
        foreach (var (path, value) in FindNumbers(document.RootElement, _forbidden))
            _findings.Add($"{request} as {caller}: {path} = {value}");

        if (getTemplate == null)
            return;
        foreach (var (_, value) in FindNumbers(document.RootElement, [P1Mmr, P1Delta]))
            _controlsSeen.Add((getTemplate, value));
    }

    /// <summary>Every JSON number, or string that parses as a number, equal to one of <paramref name="values"/>.</summary>
    private static List<(string Path, decimal Value)> FindNumbers(JsonElement element, HashSet<decimal> values)
    {
        var found = new List<(string, decimal)>();
        Visit(element, "$");
        return found;

        void Visit(JsonElement e, string path)
        {
            switch (e.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach (var property in e.EnumerateObject())
                        Visit(property.Value, $"{path}.{property.Name}");
                    break;
                case JsonValueKind.Array:
                    var i = 0;
                    foreach (var item in e.EnumerateArray())
                        Visit(item, $"{path}[{i++}]");
                    break;
                case JsonValueKind.Number when e.TryGetDecimal(out var number) && values.Contains(number):
                    found.Add((path, number));
                    break;
                case JsonValueKind.String when decimal.TryParse(
                    e.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && values.Contains(parsed):
                    found.Add((path, parsed));
                    break;
            }
        }
    }
}
