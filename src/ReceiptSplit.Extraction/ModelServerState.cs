using Microsoft.Extensions.Logging;

namespace ReceiptSplit.Extraction;

/// <summary>
/// The latest check of each provider's model server, which the health check reports. The startup check's results
/// are the first ones, so they are known before the app serves its first request.
/// </summary>
internal sealed class ModelServerState(ILogger<ModelServerState> logger)
{
    private readonly Lock _lock = new();

    private readonly Dictionary<string, ModelServerCheckResult> _results = [];

    /// <summary>
    /// Whether receipts can be read: Available when any provider is, and Misconfigured only when all are, since
    /// waiting can still help while one is only down.
    /// </summary>
    public ModelServerStatus Status
    {
        get
        {
            lock (_lock)
            {
                return Combined();
            }
        }
    }

    public ModelServerCheckResult? this[string provider]
    {
        get
        {
            lock (_lock)
            {
                return _results.GetValueOrDefault(provider);
            }
        }
    }

    /// <summary>Stores a startup check's result, which the startup check logs at its own levels.</summary>
    public void Seed(string provider, ModelServerCheckResult result)
    {
        lock (_lock)
        {
            _results[provider] = result;
        }
    }

    /// <summary>
    /// Stores a later check's result, logging only when the provider's status changes, so an outage logs once rather
    /// than on every check. A different reason within the same status isn't a change.
    /// </summary>
    public void Update(string provider, ModelServerCheckResult result)
    {
        ModelServerCheckResult? previous;
        ModelServerStatus combined;
        lock (_lock)
        {
            previous = _results.GetValueOrDefault(provider);
            _results[provider] = result;
            combined = Combined();
        }

        if (result.Status == previous?.Status)
        {
            return;
        }

        var consequence = combined == ModelServerStatus.Available
            ? "Another provider can still read receipts"
            : "Receipts can't be read until a provider is available";
        switch (result.Status)
        {
            case ModelServerStatus.Unavailable:
                logger.LogWarning(
                    "Provider {Provider} is unavailable: {Reason}. {Consequence}", provider, result.Reason, consequence);
                break;
            case ModelServerStatus.Misconfigured:
                logger.LogError(
                    "Provider {Provider}'s settings stopped working: {Reason}. {Consequence}",
                    provider, result.Reason, consequence);
                break;
            default:
                logger.LogInformation("Provider {Provider} is available again: {Reason}", provider, result.Reason);
                break;
        }
    }

    private ModelServerStatus Combined()
    {
        var statuses = _results.Values.Select(r => r.Status).ToHashSet();
        return statuses.Contains(ModelServerStatus.Available) ? ModelServerStatus.Available
            : statuses.Contains(ModelServerStatus.Unavailable) || statuses.Count == 0 ? ModelServerStatus.Unavailable
            : ModelServerStatus.Misconfigured;
    }
}
