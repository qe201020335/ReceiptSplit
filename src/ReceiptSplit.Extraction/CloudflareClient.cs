using System.Net.Http.Json;

namespace ReceiptSplit.Extraction;

/// <summary>
/// Calls a model on Cloudflare Workers AI. Its chat completions are OpenAI's, but it has no OpenAI model list (405),
/// so models are looked up with Cloudflare's own search, which uses up none of the daily quota.
/// </summary>
internal sealed class CloudflareClient(HttpClient http, string name, string model) : OpenAiClient(http, name, model)
{
    public static Uri BaseAddress(string accountId) =>
        new($"https://api.cloudflare.com/client/v4/accounts/{Uri.EscapeDataString(accountId)}/ai/");

    public override async Task<IReadOnlyList<string>> FindModelsAsync(CancellationToken cancellationToken)
    {
        using var response = await Http.GetAsync(
            $"models/search?search={Uri.EscapeDataString(Model)}", cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);

        var found = await response.Content.ReadFromJsonAsync<SearchResponse>(cancellationToken);
        return (found?.Result ?? []).Select(m => m.Name).OfType<string>().ToList();
    }

    private sealed record SearchResponse(List<FoundModel>? Result);

    private sealed record FoundModel(string? Name);
}
