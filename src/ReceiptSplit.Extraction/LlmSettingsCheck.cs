using Microsoft.Extensions.Configuration;

namespace ReceiptSplit.Extraction;

/// <summary>
/// Finds mistakes in the provider list without contacting anyone. It reads the configuration rather than the bound
/// options, because binding silently leaves out a list entry holding a value it can't convert, such as a misspelled
/// type.
/// </summary>
internal sealed class LlmSettingsCheck(IConfiguration configuration)
{
    private const string ProvidersKey = $"{LlmOptions.SectionName}:{nameof(LlmOptions.Providers)}";

    /// <summary>Settings of the single model server the app had before there was a list.</summary>
    private static readonly string[] RemovedSettings = ["BaseUrl", "ApiKey", "Model", "Timeout"];

    /// <summary>
    /// Far longer than any model load. Catches a plain number, which .NET reads as days: "600" is 600 days.
    /// </summary>
    private static readonly TimeSpan MaxTimeout = TimeSpan.FromHours(1);

    /// <summary>One line for the log per problem, or none when the settings are fine.</summary>
    public IReadOnlyList<string> FindProblems()
    {
        var problems = RemovedSettings
            .Where(name => !string.IsNullOrWhiteSpace(configuration[$"{LlmOptions.SectionName}:{name}"]))
            .Select(name => $"{LlmOptions.SectionName}:{name} is no longer used. "
                + $"Set it on a provider in {ProvidersKey} instead, such as {ProvidersKey}:0:{name}")
            .ToList();

        var entries = configuration.GetSection(ProvidersKey).GetChildren().ToList();
        if (entries.Count == 0)
        {
            problems.Add($"{ProvidersKey} is empty, so there is no model to read receipts with");
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            LlmProviderOptions provider;
            try
            {
                provider = entry.Get<LlmProviderOptions>() ?? new LlmProviderOptions();
            }
            catch (InvalidOperationException ex)
            {
                // Names the setting and the value.
                problems.Add(ex.Message);
                continue;
            }

            problems.AddRange(FindProblems(entry.Path, provider));
            if (!string.IsNullOrWhiteSpace(provider.Name) && !names.Add(provider.Name))
            {
                problems.Add($"{entry.Path}:Name \"{provider.Name}\" is already another provider's name");
            }
        }

        return problems;
    }

    private static IEnumerable<string> FindProblems(string path, LlmProviderOptions provider)
    {
        if (string.IsNullOrWhiteSpace(provider.Name))
        {
            yield return Missing(nameof(provider.Name));
        }

        if (string.IsNullOrWhiteSpace(provider.Model))
        {
            yield return Missing(nameof(provider.Model));
        }

        if (provider.Timeout <= TimeSpan.Zero || provider.Timeout > MaxTimeout)
        {
            yield return $"{path}:Timeout has to be longer than zero and at most {MaxTimeout.TotalHours:0} hour, "
                + "written as hh:mm:ss";
        }

        // Doesn't show the key, since this goes to the log.
        if (provider.ApiKey?.Any(c => c is <= ' ' or > '~') == true)
        {
            yield return $"{path}:ApiKey has a space, a line break or another character that a key can't have";
        }

        switch (provider.Type)
        {
            case null:
                yield return Missing(nameof(provider.Type));
                break;
            case LlmProviderType.OpenAI when string.IsNullOrWhiteSpace(provider.BaseUrl):
                yield return Missing(nameof(provider.BaseUrl));
                break;
            // A value like localhost:8000 parses as a URL whose scheme is localhost, so the scheme is checked too.
            case LlmProviderType.OpenAI when !Uri.TryCreate(provider.BaseUrl, UriKind.Absolute, out var baseUrl)
                || baseUrl.Scheme is not ("http" or "https"):
                yield return $"{path}:BaseUrl \"{provider.BaseUrl}\" isn't an absolute http or https URL";
                break;
            case LlmProviderType.Cloudflare:
                if (string.IsNullOrWhiteSpace(provider.AccountId))
                {
                    yield return Missing(nameof(provider.AccountId));
                }

                if (string.IsNullOrWhiteSpace(provider.ApiKey))
                {
                    yield return Missing(nameof(provider.ApiKey));
                }

                break;
            // Configuration also accepts a number for an enum, whether or not it stands for anything.
            case { } type when !Enum.IsDefined(type):
                yield return $"{path}:Type \"{type}\" isn't one of {string.Join(", ", Enum.GetNames<LlmProviderType>())}";
                break;
        }

        string Missing(string setting) => $"{path}:{setting} is missing";
    }
}
