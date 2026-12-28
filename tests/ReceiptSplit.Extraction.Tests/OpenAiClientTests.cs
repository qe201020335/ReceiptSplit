using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using MsOptions = Microsoft.Extensions.Options.Options;

namespace ReceiptSplit.Extraction.Tests;

public class OpenAiClientTests
{
    private const string Answer = """
        {"model": "served-model", "choices": [{"message": {"content": "text"}, "finish_reason": "stop"}],
         "usage": {"prompt_tokens": 12, "completion_tokens": 3}}
        """;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_receipt_is_sent_with_the_settings_validated_on_real_receipts()
    {
        var handler = new StubHandler(Answer);
        using var http = Http(handler);
        var reader = new ReceiptReader(
            [new OpenAiClient(http, "llama", "my-model")],
            MsOptions.Create(new LlmOptions { MaxOutputTokens = 77 }),
            NullLogger<ReceiptReader>.Instance);

        await reader.ReadAsync(new PreparedImage([1, 2, 3], "image/png", 10, 10, Converted: false), Ct);

        var (method, uri, sent) = Assert.Single(handler.Requests);
        Assert.Equal((HttpMethod.Post, "http://llama.test/v1/chat/completions"), (method, uri?.ToString()));
        var expected = new JsonObject
        {
            ["model"] = "my-model",
            ["temperature"] = 0,
            ["max_tokens"] = 77,
            ["chat_template_kwargs"] = new JsonObject { ["enable_thinking"] = false },
            ["messages"] = new JsonArray(
                new JsonObject { ["role"] = "system", ["content"] = ExtractionPrompt.System },
                new JsonObject
                {
                    ["role"] = "user",
                    ["content"] = new JsonArray(
                        new JsonObject
                        {
                            ["type"] = "image_url",
                            ["image_url"] = new JsonObject { ["url"] = "data:image/png;base64,AQID" },
                        },
                        new JsonObject { ["type"] = "text", ["text"] = ExtractionPrompt.User }),
                }),
        };
        Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(sent!)), sent);
    }

    [Fact]
    public async Task The_answer_carries_the_model_that_gave_it_and_its_usage()
    {
        using var http = Http(new StubHandler(Answer));

        var completion = await new OpenAiClient(http, "llama", "my-model").CompleteAsync(TextRequest, Ct);

        Assert.Equal(
            ("text", "served-model", "stop", 12, 3),
            (completion.Content, completion.Model, completion.FinishReason, completion.PromptTokens,
                completion.CompletionTokens));
    }

    [Fact]
    public async Task A_failing_answer_throws_with_its_status_and_body()
    {
        using var http = Http(new StubHandler("no quota left", status: HttpStatusCode.TooManyRequests));

        var failure = await Assert.ThrowsAsync<HttpRequestException>(
            () => new OpenAiClient(http, "llama", "my-model").CompleteAsync(TextRequest, Ct));

        Assert.Equal(HttpStatusCode.TooManyRequests, failure.StatusCode);
        Assert.Contains("no quota left", failure.Message);
    }

    private static LlmRequest TextRequest => new("system", "user", Image: null, 10, Temperature: 0, Thinking: false);

    private static HttpClient Http(HttpMessageHandler handler) => new(handler) { BaseAddress = new("http://llama.test/") };
}
