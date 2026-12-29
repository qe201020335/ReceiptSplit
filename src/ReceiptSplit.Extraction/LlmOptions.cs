namespace ReceiptSplit.Extraction;

/// <summary>The model providers, and the settings they share.</summary>
public sealed class LlmOptions
{
    public const string SectionName = "Llm";

    /// <summary>llama.cpp's default image token cap for Qwen vision models; one token covers 32×32 px.</summary>
    public int MaxImageTokens { get; set; } = 4096;

    public int MaxOutputTokens { get; set; } = 4096;

    /// <summary>How often the running app checks each provider, which the health endpoint reports.</summary>
    public TimeSpan MonitorInterval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Asked in this order. appsettings.json leaves it empty: configuration merges lists by position, so an entry
    /// there would mix with the first one a deployment sets.
    /// </summary>
    public List<LlmProviderOptions> Providers { get; set; } = [];
}

/// <summary>Which API a provider has, and so which client calls it.</summary>
public enum LlmProviderType
{
    /// <summary>OpenAI's API at a URL of its own, such as llama-server.</summary>
    OpenAI,

    /// <summary>Cloudflare Workers AI, at an account's own URL.</summary>
    Cloudflare,
}

/// <summary>Settings are nullable so that <see cref="LlmSettingsCheck"/> can report the missing ones.</summary>
public sealed class LlmProviderOptions
{
    /// <summary>What the logs call it.</summary>
    public string? Name { get; set; }

    public LlmProviderType? Type { get; set; }

    /// <summary>For <see cref="LlmProviderType.OpenAI"/>, without the <c>/v1</c>.</summary>
    public string? BaseUrl { get; set; }

    /// <summary>For <see cref="LlmProviderType.Cloudflare"/>, whose URL is made from it.</summary>
    public string? AccountId { get; set; }

    /// <summary>Optional for <see cref="LlmProviderType.OpenAI"/>, since llama-server can run without one.</summary>
    public string? ApiKey { get; set; }

    public string? Model { get; set; }

    /// <summary>For one receipt. Covers a cold model load plus waiting behind other requests on a shared server.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromMinutes(10);
}
