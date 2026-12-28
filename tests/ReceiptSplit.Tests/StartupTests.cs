using System.Net;
using Microsoft.AspNetCore.Hosting;
using ReceiptSplit.Testing;
using ReceiptSplit.Tests.Support;

namespace ReceiptSplit.Tests;

public class StartupTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_app_doesnt_start_when_the_model_isnt_offered()
    {
        await using var factory = new ReceiptApiFactory();
        factory.Llm.Models.Clear();

        Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
    }

    [Fact]
    public async Task The_app_doesnt_start_when_the_model_server_rejects_the_api_key()
    {
        await using var factory = new ReceiptApiFactory();
        factory.Llm.ListFailure = new HttpRequestException(
            "llama-server returned 401: Invalid API Key", null, HttpStatusCode.Unauthorized);

        Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
    }

    [Theory]
    [InlineData("Llm:Providers:0:BaseUrl", "not a url")]
    [InlineData("Llm:Providers:0:Type", "OpenIA")]
    [InlineData("Llm:Providers:1:Type", "OpenIA")]
    [InlineData("Llm:BaseUrl", "http://llm.test")]
    public async Task The_app_doesnt_start_with_a_mistake_in_the_provider_settings(string setting, string value)
    {
        await using var factory = new ReceiptApiFactory();
        await using var mistaken = factory.WithWebHostBuilder(b => b.UseSetting(setting, value));

        Assert.Throws<InvalidOperationException>(() => mistaken.CreateClient());
        Assert.Equal(0, factory.Llm.ListCalls);
    }

    [Fact]
    public async Task The_app_doesnt_start_when_every_provider_is_misconfigured()
    {
        await using var factory = new ReceiptApiFactory();
        factory.Llm.Models.Clear();
        factory.SecondLlm = new FakeLlmClient { Name = "second", Model = "not-offered" };

        Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_app_starts_with_one_provider_misconfigured_while_the_other_is_not(bool otherIsDown)
    {
        await using var factory = new ReceiptApiFactory();
        factory.Llm.Models.Clear();
        factory.SecondLlm = new FakeLlmClient
        {
            Name = "second",
            ListFailure = otherIsDown
                ? new HttpRequestException(HttpRequestError.ConnectionError, "Connection refused")
                : null,
        };
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/receipts", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task The_app_starts_while_the_model_server_is_down()
    {
        await using var factory = new ReceiptApiFactory();
        factory.Llm.ListFailure = new HttpRequestException(HttpRequestError.ConnectionError, "Connection refused");
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/receipts", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task The_app_starts_while_the_model_server_loads_a_model()
    {
        await using var factory = new ReceiptApiFactory();
        factory.Llm.ListFailure = new HttpRequestException(
            "llama-server returned 503: Loading model", null, HttpStatusCode.ServiceUnavailable);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/receipts", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
