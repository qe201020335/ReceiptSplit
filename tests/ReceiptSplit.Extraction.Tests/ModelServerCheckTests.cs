using System.Net;
using System.Text.Json;
using ReceiptSplit.Testing;

namespace ReceiptSplit.Extraction.Tests;

public class ModelServerCheckTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Passes_when_the_server_offers_the_configured_model()
    {
        var llama = new FakeLlmClient { Model = "qwen3.8-27b-q4-mtp", Models = { "qwen3.8-27b-q4-mtp" } };

        var result = await CheckAsync(llama);

        Assert.Equal(ModelServerStatus.Available, result.Status);
    }

    [Fact]
    public async Task A_model_the_server_doesnt_offer_is_a_wrong_setting()
    {
        var llama = new FakeLlmClient { Model = "qwen3.8-27b-q4-mtp", Models = { "qwen3.8-27b" } };

        var result = await CheckAsync(llama);

        Assert.Equal(ModelServerStatus.Misconfigured, result.Status);
        Assert.Contains("qwen3.8-27b", result.Reason);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    [InlineData(HttpStatusCode.RequestTimeout)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task Answers_that_come_and_go_mean_the_server_is_unavailable(HttpStatusCode status)
    {
        var result = await CheckAsync(FailingWith(Returned(status)));

        Assert.Equal(ModelServerStatus.Unavailable, result.Status);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.MethodNotAllowed)]
    [InlineData(HttpStatusCode.BadRequest)]
    public async Task Other_failing_answers_are_wrong_settings(HttpStatusCode status)
    {
        var result = await CheckAsync(FailingWith(Returned(status)));

        Assert.Equal(ModelServerStatus.Misconfigured, result.Status);
    }

    [Theory]
    [InlineData(HttpRequestError.ConnectionError)]
    [InlineData(HttpRequestError.NameResolutionError)]
    [InlineData(HttpRequestError.ResponseEnded)]
    [InlineData(HttpRequestError.Unknown)]
    [InlineData(HttpRequestError.ProxyTunnelError)]
    public async Task Network_errors_mean_the_server_is_unavailable(HttpRequestError error)
    {
        var result = await CheckAsync(FailingWith(new HttpRequestException(error, "network error")));

        Assert.Equal(ModelServerStatus.Unavailable, result.Status);
    }

    [Theory]
    [InlineData(HttpRequestError.SecureConnectionError)]
    [InlineData(HttpRequestError.HttpProtocolError)]
    [InlineData(HttpRequestError.InvalidResponse)]
    public async Task Tls_failures_and_answers_that_arent_http_are_wrong_settings(HttpRequestError error)
    {
        var result = await CheckAsync(FailingWith(new HttpRequestException(error, "not http")));

        Assert.Equal(ModelServerStatus.Misconfigured, result.Status);
    }

    [Fact]
    public async Task No_answer_in_time_means_the_server_is_unavailable()
    {
        var result = await CheckAsync(FailingWith(new TaskCanceledException()));

        Assert.Equal(ModelServerStatus.Unavailable, result.Status);
    }

    [Fact]
    public async Task Giving_up_on_connecting_means_the_server_is_unavailable_and_says_so()
    {
        // What HttpClient throws when the connect timeout runs out.
        var result = await CheckAsync(FailingWith(new TaskCanceledException(
            "The operation was canceled.", new TimeoutException("A connection could not be established"))));

        Assert.Equal(ModelServerStatus.Unavailable, result.Status);
        Assert.Contains("A connection could not be established", result.Reason);
    }

    [Fact]
    public async Task An_answer_that_isnt_a_model_list_is_a_wrong_setting()
    {
        var result = await CheckAsync(FailingWith(new JsonException()));

        Assert.Equal(ModelServerStatus.Misconfigured, result.Status);
    }

    [Fact]
    public async Task A_web_page_in_place_of_the_model_list_is_a_wrong_setting()
    {
        using var http = new HttpClient(new StubHandler("<html><body>Router login</body></html>", "text/html"))
        {
            BaseAddress = new Uri("http://llama.test/"),
        };

        var result = await CheckAsync(new OpenAiClient(http, "llama", FakeLlmClient.ModelName));

        Assert.Equal(ModelServerStatus.Misconfigured, result.Status);
    }

    [Fact]
    public async Task Lists_each_models_id_and_aliases_from_a_router_mode_server()
    {
        // Trimmed from llama-server's /v1/models in router mode.
        const string body = """
            {"object": "list", "data": [
              {"id": "unsloth/Qwen3.8-27B-GGUF:Q4_0", "aliases": [], "status": {"value": "unloaded"}},
              {"id": "qwen3.8-27b-q4-mtp", "aliases": ["qwen3.8-27b-q4-mtp", "receipts"]}
            ]}
            """;
        var handler = new StubHandler(body);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://llama.test/") };
        var client = new OpenAiClient(http, "llama", FakeLlmClient.ModelName);

        var models = await client.FindModelsAsync(Ct);

        Assert.Equal(["unsloth/Qwen3.8-27B-GGUF:Q4_0", "qwen3.8-27b-q4-mtp", "receipts"], models);
        Assert.Equal("/v1/models", Assert.Single(handler.Requests).Uri?.AbsolutePath);
    }

    private static FakeLlmClient FailingWith(Exception failure) => new() { ListFailure = failure };

    /// <summary>What <see cref="OpenAiClient"/> throws for a failing answer.</summary>
    private static HttpRequestException Returned(HttpStatusCode status) =>
        new($"The model server returned {(int)status}: error", null, status);

    private static Task<ModelServerCheckResult> CheckAsync(ILlmClient client) => ModelServerCheck.RunAsync(client, Ct);
}
