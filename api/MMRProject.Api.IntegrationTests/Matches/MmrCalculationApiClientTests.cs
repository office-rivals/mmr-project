using System.Diagnostics;
using MMRProject.Api.MMRCalculationApi;
using MMRProject.Api.MMRCalculationApi.Models;

namespace MMRProject.Api.IntegrationTests.Matches;

/// <summary>
/// The real client (the other tests replace it with a stub). Not in the Database collection, so it runs
/// beside those tests and its 15 s wait adds nothing to the suite.
/// </summary>
public class MmrCalculationApiClientTests
{
    private sealed class NeverAnswers : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new UnreachableException();
        }
    }

    [Fact]
    public async Task Calculate_GivesUpAfter15Seconds_OnAnMmrApiThatHangs()
    {
        // HttpClient's own timeout stays at its default 100 s, as in the app.
        var client = new MMRCalculationApiClient(
            new HttpClient(new NeverAnswers()) { BaseAddress = new Uri("http://mmr-api.invalid/") });
        var team = new MMRCalculationTeam { Score = 10, Players = [new MMRCalculationPlayerRating { Id = 1 }] };

        var stopwatch = Stopwatch.StartNew();
        // The 30 s only ends the test early when the client no longer gives up by itself.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client
            .CalculateMMRAsync(new MMRCalculationRequest { Team1 = team, Team2 = team with { Score = 0 } })
            .WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.InRange(stopwatch.Elapsed.TotalSeconds, 14, 25);
    }
}
