using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ReceiptSplit.Testing;

namespace ReceiptSplit.Extraction.Tests;

public class ExtractionExtensionsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void Each_provider_gets_a_client_with_its_own_settings_in_order()
    {
        using var host = BuildHost(new()
        {
            ["Llm:Providers:0:Name"] = "first",
            ["Llm:Providers:0:Type"] = "OpenAI",
            ["Llm:Providers:0:BaseUrl"] = "http://first.test/llama/",
            ["Llm:Providers:0:ApiKey"] = "first-key",
            ["Llm:Providers:0:Model"] = "first-model",
            ["Llm:Providers:0:Timeout"] = "00:02:00",
            ["Llm:Providers:1:Name"] = "second",
            ["Llm:Providers:1:Type"] = "OpenAI",
            ["Llm:Providers:1:BaseUrl"] = "http://second.test:8000 ",
            ["Llm:Providers:1:Model"] = "second-model",
        });

        var clients = host.Services.GetRequiredService<IReadOnlyList<ILlmClient>>().Cast<OpenAiClient>()
            .Select(c => (c.Name, c.Model, c.Http.BaseAddress?.ToString(), c.Http.Timeout,
                c.Http.DefaultRequestHeaders.Authorization?.ToString()));

        Assert.Equal(
            [
                ("first", "first-model", "http://first.test/llama/", TimeSpan.FromMinutes(2), "Bearer first-key"),
                ("second", "second-model", "http://second.test:8000/", TimeSpan.FromMinutes(10), null),
            ],
            clients);
    }

    [Fact]
    public void A_cloudflare_provider_is_called_at_its_accounts_url()
    {
        using var host = BuildHost(new()
        {
            ["Llm:Providers:0:Name"] = "cloudflare",
            ["Llm:Providers:0:Type"] = "Cloudflare",
            ["Llm:Providers:0:AccountId"] = "my-account",
            ["Llm:Providers:0:ApiKey"] = "key",
            ["Llm:Providers:0:Model"] = "@cf/qwen/qwen3.8-27b",
        });

        var client = Assert.IsType<CloudflareClient>(
            Assert.Single(host.Services.GetRequiredService<IReadOnlyList<ILlmClient>>()));

        Assert.Equal("https://api.cloudflare.com/client/v4/accounts/my-account/ai/", client.Http.BaseAddress?.ToString());
        Assert.Equal("Bearer key", client.Http.DefaultRequestHeaders.Authorization?.ToString());
    }

    [Fact]
    public void Connecting_is_given_up_long_before_the_request_times_out()
    {
        using var host = BuildHost([]);

        var handler = host.Services.GetRequiredService<IHttpMessageHandlerFactory>()
            .CreateHandler(ExtractionExtensions.HttpClientName);
        while (handler is DelegatingHandler { InnerHandler: { } inner })
        {
            handler = inner;
        }

        Assert.Equal(TimeSpan.FromSeconds(10), Assert.IsType<SocketsHttpHandler>(handler).ConnectTimeout);
    }

    [Theory]
    [InlineData(false, true, LogLevel.Error)]
    [InlineData(true, false, LogLevel.Critical)]
    public async Task A_misconfigured_provider_is_logged_by_whether_it_stops_the_start(
        bool bothMisconfigured, bool starts, LogLevel level)
    {
        var logger = new ListLogger<ModelServerState>();
        var first = new FakeLlmClient { Name = "first" };
        first.ListFailure = new HttpRequestException("returned 401", null, HttpStatusCode.Unauthorized);
        var second = new FakeLlmClient { Name = "second", Model = bothMisconfigured ? "other" : FakeLlmClient.ModelName };
        using var host = BuildHost(
            new()
            {
                ["Llm:Providers:0:Name"] = "first",
                ["Llm:Providers:0:Type"] = "OpenAI",
                ["Llm:Providers:0:BaseUrl"] = "http://first.test",
                ["Llm:Providers:0:Model"] = "model",
            },
            services =>
            {
                services.AddSingleton<IReadOnlyList<ILlmClient>>([first, second]);
                services.AddSingleton<ILoggerFactory>(new SingleLoggerFactory(logger));
            });

        Assert.Equal(starts, await host.Services.CheckModelServerAsync(Ct));

        var entry = Assert.Single(logger.Entries, e => e.Message.Contains("first"));
        Assert.Equal(level, entry.Level);
        Assert.Contains("returned 401", entry.Message);
    }

    private static IHost BuildHost(Dictionary<string, string?> settings, Action<IServiceCollection>? configure = null)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        foreach (var (key, value) in settings)
        {
            builder.Configuration[key] = value;
        }

        builder.AddExtraction();
        configure?.Invoke(builder.Services);
        return builder.Build();
    }

    private sealed class SingleLoggerFactory(ILogger logger) : ILoggerFactory
    {
        public ILogger CreateLogger(string categoryName) => logger;

        public void AddProvider(ILoggerProvider provider)
        {
        }

        public void Dispose()
        {
        }
    }
}
