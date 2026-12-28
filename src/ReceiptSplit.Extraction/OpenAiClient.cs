using System.Diagnostics;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Serialization;

namespace ReceiptSplit.Extraction;

/// <summary>Calls a server with OpenAI's chat completions API, such as llama-server.</summary>
internal class OpenAiClient(HttpClient http, string name, string model) : ILlmClient
{
    public string Name => name;

    public string Model => model;

    internal HttpClient Http => http;

    public async Task<LlmCompletion> CompleteAsync(LlmRequest request, CancellationToken cancellationToken)
    {
        var userContent = new List<object>();
        if (request.Image is { } image)
        {
            userContent.Add(new
            {
                type = "image_url",
                image_url = new { url = $"data:{image.MimeType};base64,{Convert.ToBase64String(image.Data)}" },
            });
        }

        userContent.Add(new { type = "text", text = request.User });
        var body = new
        {
            model,
            temperature = request.Temperature,
            max_tokens = request.MaxOutputTokens,
            // Not part of OpenAI's API, but what llama-server and vLLM read to turn thinking on or off.
            chat_template_kwargs = new { enable_thinking = request.Thinking },
            messages = new object[]
            {
                new { role = "system", content = request.System },
                new { role = "user", content = userContent },
            },
        };

        var stopwatch = Stopwatch.StartNew();
        using var response = await http.PostAsJsonAsync("v1/chat/completions", body, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);

        var completion = await ReadJsonAsync<ChatCompletionResponse>(response, cancellationToken);
        stopwatch.Stop();
        var choice = completion?.Choices?.FirstOrDefault()
            ?? throw new HttpRequestException("The model server returned no completion choices.");

        return new LlmCompletion(
            choice.Message?.Content ?? "",
            completion.Model ?? model,
            choice.FinishReason,
            completion.Usage?.PromptTokens,
            completion.Usage?.CompletionTokens,
            stopwatch.Elapsed);
    }

    /// <summary>Every model the server lists, by id and aliases.</summary>
    public virtual async Task<IReadOnlyList<string>> FindModelsAsync(CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync("v1/models", cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);

        var list = await ReadJsonAsync<ModelList>(response, cancellationToken);
        // In router mode llama-server also accepts a model's aliases in place of its id.
        return (list?.Data ?? [])
            .SelectMany(m => (m.Aliases ?? []).Prepend(m.Id))
            .OfType<string>()
            .Distinct()
            .ToList();
    }

    /// <exception cref="HttpRequestException">The response names a character set .NET doesn't know.</exception>
    protected static async Task<T?> ReadJsonAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<T>(cancellationToken);
        }
        catch (InvalidOperationException ex)
        {
            throw new HttpRequestException(HttpRequestError.InvalidResponse, ex.Message, ex);
        }
    }

    protected static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (!response.IsSuccessStatusCode)
        {
            // Not as a string: that throws when a proxy's error page names a character set .NET doesn't know.
            var body = Encoding.UTF8.GetString(await response.Content.ReadAsByteArrayAsync(cancellationToken));
            throw new HttpRequestException(
                $"The model server returned {(int)response.StatusCode}: {body[..Math.Min(body.Length, 500)]}",
                inner: null,
                response.StatusCode);
        }
    }

    private sealed record ModelList(List<ModelEntry>? Data);

    private sealed record ModelEntry(string? Id, List<string>? Aliases);

    private sealed record ChatCompletionResponse(string? Model, List<ChatChoice>? Choices, ChatUsage? Usage);

    private sealed record ChatChoice(
        ChatMessage? Message,
        [property: JsonPropertyName("finish_reason")] string? FinishReason);

    private sealed record ChatMessage(string? Content);

    private sealed record ChatUsage(
        [property: JsonPropertyName("prompt_tokens")] int PromptTokens,
        [property: JsonPropertyName("completion_tokens")] int CompletionTokens);
}
