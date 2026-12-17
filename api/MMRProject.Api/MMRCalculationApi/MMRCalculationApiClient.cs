using MMRProject.Api.MMRCalculationApi.Models;

namespace MMRProject.Api.MMRCalculationApi;

public interface IMMRCalculationApiClient
{
    Task<MMRCalculationResponse> CalculateMMRAsync(MMRCalculationRequest request);
    Task<List<MMRCalculationResponse>> CalculateMMRBatchAsync(List<MMRCalculationRequest> requests);
}

public class MMRCalculationApiClient(HttpClient httpClient) : IMMRCalculationApiClient
{
    // A submit holds row locks across this call (for a table match, the lock its goals and board wait on),
    // so it gives up well inside their 30 s command timeout instead of HttpClient's default 100 s.
    private static readonly TimeSpan CalculateTimeout = TimeSpan.FromSeconds(15);

    public async Task<MMRCalculationResponse> CalculateMMRAsync(MMRCalculationRequest request)
    {
        using var timeout = new CancellationTokenSource(CalculateTimeout);
        var response = await httpClient.PostAsJsonAsync("api/v1/mmr-calculation", request, timeout.Token);
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<MMRCalculationResponse>(timeout.Token);
        if (result == null)
        {
            // TODO: Better exception
            throw new Exception("Failed to deserialize response");
        }

        return result;
    }

    public async Task<List<MMRCalculationResponse>> CalculateMMRBatchAsync(List<MMRCalculationRequest> requests)
    {
        var response = await httpClient.PostAsJsonAsync("api/v1/mmr-calculation/batch", requests);
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<List<MMRCalculationResponse>>();
        if (result == null)
        {
            // TODO: Better exception
            throw new Exception("Failed to deserialize response");
        }

        return result;
    }
}