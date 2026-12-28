using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace ReceiptSplit.Extraction;

/// <summary>Calls a server with OpenAI's chat completions API, such as llama-server.</summary>
internal class OpenAiClient(HttpClient http, string name, string model) : ILlmClient
{
    public string Name => name;

    public string Model => model;

    protected HttpClient Http => http;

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

        var completion = await response.Content.ReadFromJsonAsync<ChatCompletionResponse>(cancellationToken);
        stopwatch.Stop();
        var choice = completion?.Choices?.FirstOrDefault()
            ?? throw new HttpRequestException("The model server returned no completion choices.");

        return new LlmCompletion(
            choice.Message?.Content ?? "",
            completion.Model,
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

        var list = await response.Content.ReadFromJsonAsync<ModelList>(cancellationToken);
        // In router mode llama-server also accepts a model's aliases in place of its id.
        return (list?.Data ?? [])
            .SelectMany(m => (m.Aliases ?? []).Prepend(m.Id))
            .OfType<string>()
            .Distinct()
            .ToList();
    }

    protected static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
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
