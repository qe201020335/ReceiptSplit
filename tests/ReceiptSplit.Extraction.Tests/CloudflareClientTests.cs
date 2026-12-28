using System.Net;

namespace ReceiptSplit.Extraction.Tests;

public class CloudflareClientTests
{
    private const string Model = "@cf/qwen/qwen3.8-27b";

    private const string Api = "https://api.cloudflare.com/client/v4/accounts/my-account/ai/";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Receipts_go_to_the_accounts_chat_completions()
    {
        var handler = new StubHandler("""{"choices": [{"message": {"content": "text"}}]}""");

        await Client(handler).CompleteAsync(new("system", "user", null, 10, Temperature: 0, Thinking: false), Ct);

        Assert.Equal(Api + "v1/chat/completions", Assert.Single(handler.Requests).Uri?.AbsoluteUri);
    }

    [Fact]
    public async Task The_model_is_looked_up_by_its_name()
    {
        // Trimmed from Cloudflare's answer to the same search.
        var handler = new StubHandler(
            """{"success": true, "errors": [], "result": [{"id": "1f6d", "source": 1, "name": "@cf/qwen/qwen3.8-27b"}]}""");

        var result = await ModelServerCheck.RunAsync(Client(handler), Ct);

        Assert.Equal(ModelServerStatus.Available, result.Status);
        Assert.Equal(
            Api + "models/search?search=%40cf%2Fqwen%2Fqwen3.8-27b", Assert.Single(handler.Requests).Uri?.AbsoluteUri);
    }

    [Theory]
    [InlineData("""{"success": true, "result": []}""")]
    [InlineData("""{"success": true, "result": [{"name": "@cf/qwen/qwen3.8-27b-fast"}]}""")]
    public async Task A_search_that_doesnt_find_the_model_itself_is_a_wrong_setting(string answer)
    {
        var result = await ModelServerCheck.RunAsync(Client(new StubHandler(answer)), Ct);

        Assert.Equal(ModelServerStatus.Misconfigured, result.Status);
        Assert.Contains(Model, result.Reason);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, "Misconfigured")] // What it answers for a wrong token.
    [InlineData(HttpStatusCode.TooManyRequests, "Unavailable")]
    public async Task Failing_answers_are_sorted_like_any_model_servers(HttpStatusCode status, string expected)
    {
        var handler = new StubHandler("""{"success": false, "result": null}""", status: status);

        var result = await ModelServerCheck.RunAsync(Client(handler), Ct);

        Assert.Equal(Enum.Parse<ModelServerStatus>(expected), result.Status);
    }

    private static CloudflareClient Client(HttpMessageHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = CloudflareClient.BaseAddress("my-account") }, "cloudflare", Model);
}
