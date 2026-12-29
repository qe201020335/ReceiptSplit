using System.Net;
using System.Text.Json;

namespace ReceiptSplit.Extraction;

internal enum ModelServerStatus
{
    Available,

    /// <summary>Down, restarting, loading a model or not answering: waiting may fix it.</summary>
    Unavailable,

    /// <summary>The settings are wrong (API key, URL, model), so waiting won't fix it.</summary>
    Misconfigured,
}

/// <summary>A check's outcome, with the reason logged for it.</summary>
internal sealed record ModelServerCheckResult(ModelServerStatus Status, string Reason);

/// <summary>
/// Checks that a provider's model server can be reached, accepts the API key and offers the configured model, and
/// tells a server that is only unavailable from settings that are wrong. Without it those mistakes only show up as
/// failed receipts after someone uploads a photo.
/// </summary>
internal static class ModelServerCheck
{
    /// <summary>Looking for a model doesn't load one, so it answers quickly even when the server is busy.</summary>
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    public static async Task<ModelServerCheckResult> RunAsync(ILlmClient client, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> models;
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            timeout.CancelAfter(Timeout);
            try
            {
                models = await client.FindModelsAsync(timeout.Token);
            }
            catch (HttpRequestException ex)
            {
                return new(Classify(ex), CouldntList(ex.Message));
            }
            catch (JsonException)
            {
                return new(ModelServerStatus.Misconfigured,
                    CouldntList("the answer isn't a model list, so it may not be a model server"));
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                // Giving up on connecting ends in a cancellation too, long before the check's own limit.
                return new(ModelServerStatus.Unavailable, CouldntList(
                    timeout.IsCancellationRequested ? $"no answer within {Timeout.TotalSeconds} s" : ex.Reason()));
            }
        }

        if (models.Contains(client.Model))
        {
            return new(ModelServerStatus.Available, $"it offers the model {client.Model}");
        }

        var offered = models.Count == 0 ? "" : $". It offers: {string.Join(", ", models)}";
        return new(ModelServerStatus.Misconfigured, $"it doesn't offer the model {client.Model}{offered}");
    }

    /// <summary>
    /// Answers that come and go are Unavailable: 5xx (llama-server answers 503 while it loads a model), 408 and 429.
    /// Any other status means the URL or the API key is wrong. Without a status, a TLS failure or something that
    /// isn't HTTP means the URL is wrong; every other network error, including DNS, counts as an outage, so a
    /// hiccup doesn't stop a deploy.
    /// </summary>
    private static ModelServerStatus Classify(HttpRequestException exception) => exception switch
    {
        { StatusCode: { } status } => (int)status >= 500 || status is HttpStatusCode.RequestTimeout
            or HttpStatusCode.TooManyRequests
            ? ModelServerStatus.Unavailable
            : ModelServerStatus.Misconfigured,
        { HttpRequestError: HttpRequestError.SecureConnectionError or HttpRequestError.HttpProtocolError
            or HttpRequestError.InvalidResponse } => ModelServerStatus.Misconfigured,
        _ => ModelServerStatus.Unavailable,
    };

    private static string CouldntList(string error) => $"couldn't list its models: {error}";
}
