using System.Net.Http.Headers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ReceiptSplit.Extraction;

public static class ExtractionExtensions
{
    /// <summary>Also the last part of the log category appsettings.json quiets.</summary>
    internal const string HttpClientName = "llm";

    /// <summary>
    /// A machine that is switched off often doesn't refuse a connection but never answers it. A model load comes
    /// after connecting, so this can be far shorter than a provider's timeout.
    /// </summary>
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Registers the provider settings and their check, a client per provider, the receipt reader, the monitor that
    /// keeps checking the providers and the health check reporting them. Libraries that read receipts call this too,
    /// so a second call does nothing.
    /// </summary>
    public static IHostApplicationBuilder AddExtraction(this IHostApplicationBuilder builder)
    {
        if (builder.Services.Any(s => s.ServiceType == typeof(ExtractionMarker)))
        {
            return builder;
        }

        builder.Services.AddSingleton<ExtractionMarker>();
        builder.Services.AddOptions<LlmOptions>()
            .Bind(builder.Configuration.GetSection(LlmOptions.SectionName));
        builder.Services.AddSingleton<LlmSettingsCheck>();
        // The clients live as long as the app, so the connections are what gets renewed to notice DNS changes.
        builder.Services.AddHttpClient(HttpClientName)
            .UseSocketsHttpHandler((handler, _) =>
            {
                handler.ConnectTimeout = ConnectTimeout;
                handler.PooledConnectionLifetime = TimeSpan.FromMinutes(5);
            })
            .SetHandlerLifetime(Timeout.InfiniteTimeSpan);
        builder.Services.AddSingleton<IReadOnlyList<ILlmClient>>(sp =>
        {
            var http = sp.GetRequiredService<IHttpClientFactory>();
            return sp.GetRequiredService<IOptions<LlmOptions>>().Value.Providers
                .Select(provider => CreateClient(provider, http.CreateClient(HttpClientName)))
                .ToList();
        });
        builder.Services.AddSingleton<ReceiptReader>();
        builder.Services.AddSingleton<ModelServerState>();
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.AddHostedService<ModelServerMonitor>();
        builder.Services.AddHealthChecks().AddCheck<ModelServerHealthCheck>("model-server");
        return builder;
    }

    /// <summary>
    /// Checks the provider settings, then every provider's model server, whose results it logs and makes the
    /// monitor's first states. Returns false when the settings hold a mistake, or when every provider is
    /// misconfigured. While another provider works or is only down, one that was refused doesn't stop the app: a key
    /// can expire or a model be retired without anyone touching the app, and the rest of it needs no model.
    /// </summary>
    public static async Task<bool> CheckModelServerAsync(
        this IServiceProvider services,
        CancellationToken cancellationToken = default)
    {
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(ModelServerCheck));
        var problems = services.GetRequiredService<LlmSettingsCheck>().FindProblems();
        foreach (var problem in problems)
        {
            logger.LogCritical("{Problem}", problem);
        }

        if (problems.Count > 0)
        {
            return false;
        }

        // Before logging any of them, since what one result means depends on the others.
        var results = await Task.WhenAll(services.GetRequiredService<IReadOnlyList<ILlmClient>>()
            .Select(async client => (client.Name, Result: await ModelServerCheck.RunAsync(client, cancellationToken))));
        var state = services.GetRequiredService<ModelServerState>();
        foreach (var (name, result) in results)
        {
            state.Seed(name, result);
        }

        var stops = state.Status == ModelServerStatus.Misconfigured;
        foreach (var (name, result) in results)
        {
            var level = result.Status switch
            {
                ModelServerStatus.Available => LogLevel.Information,
                ModelServerStatus.Unavailable => LogLevel.Warning,
                _ => stops ? LogLevel.Critical : LogLevel.Error,
            };
            logger.Log(level, "Provider {Provider} is {Status}: {Reason}",
                name, result.Status.ToString().ToLowerInvariant(), result.Reason);
        }

        if (state.Status == ModelServerStatus.Unavailable)
        {
            logger.LogWarning("Starting without a model provider, so receipts can't be read until one is available");
        }

        return !stops;
    }

    /// <summary>The settings were checked before anything asks for a client, so the required ones are there.</summary>
    private static ILlmClient CreateClient(LlmProviderOptions provider, HttpClient http)
    {
        http.Timeout = provider.Timeout;
        if (!string.IsNullOrEmpty(provider.ApiKey))
        {
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", provider.ApiKey);
        }

        switch (provider.Type)
        {
            case LlmProviderType.OpenAI:
                http.BaseAddress = new Uri(provider.BaseUrl!.Trim().TrimEnd('/') + "/");
                return new OpenAiClient(http, provider.Name!, provider.Model!);
            case LlmProviderType.Cloudflare:
                http.BaseAddress = CloudflareClient.BaseAddress(provider.AccountId!);
                return new CloudflareClient(http, provider.Name!, provider.Model!);
            default:
                throw new InvalidOperationException($"Provider {provider.Name} has no known type.");
        }
    }

    private sealed class ExtractionMarker;
}
