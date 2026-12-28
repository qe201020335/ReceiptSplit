using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ReceiptSplit.Extraction;

public sealed record PreparedImage(byte[] Data, string MimeType, int Width, int Height, bool Converted);

/// <summary>What a model read from a photo, with the answer it was parsed from.</summary>
public sealed record ReceiptReading(ParsedReceipt Receipt, LlmCompletion Completion)
{
    /// <summary>The answer ended at the output token limit, so lines or totals may be missing.</summary>
    public bool CutOff => Completion.FinishReason == "length";
}

/// <summary>Every provider's request failed. The log has each one's reason.</summary>
public sealed class NoProviderAnsweredException() : Exception("No model provider answered.");

/// <summary>
/// Reads a receipt photo with the prompt and settings validated on real receipts. Asks the providers in order until
/// one gives usable output, starting from the first for every receipt. Whether the totals add up isn't its concern:
/// that needs a person more often than another model.
/// </summary>
public sealed class ReceiptReader(
    IReadOnlyList<ILlmClient> clients,
    IOptions<LlmOptions> options,
    ILogger<ReceiptReader> logger)
{
    /// <summary>
    /// Returns the first usable reading. Without one it returns the best of the rest, which is cut off or has no
    /// lines.
    /// </summary>
    /// <exception cref="NoProviderAnsweredException">No provider answered at all.</exception>
    public async Task<ReceiptReading> ReadAsync(PreparedImage image, CancellationToken cancellationToken)
    {
        // Asks for no JSON schema: grammar-constrained output flipped the sign of every amount.
        var request = new LlmRequest(
            ExtractionPrompt.System,
            ExtractionPrompt.User,
            new LlmImage(image.Data, image.MimeType),
            options.Value.MaxOutputTokens,
            Temperature: 0,
            Thinking: false);

        ReceiptReading? cutOff = null;
        ReceiptReading? withoutLines = null;
        foreach (var client in clients)
        {
            LlmCompletion completion;
            try
            {
                completion = await client.CompleteAsync(request, cancellationToken);
            }
            // HttpClient reports its own timeouts as cancellations. When the app stops, the receipt has to wait for
            // the next start instead of going to another provider.
            catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException
                && !cancellationToken.IsCancellationRequested)
            {
                // Without the stack trace: a used-up quota logs this for every receipt.
                logger.LogWarning("Provider {Provider} failed to read a receipt: {Reason}", client.Name, ex.Reason());
                continue;
            }

            var reading = new ReceiptReading(ReceiptOutputParser.Parse(completion.Content), completion);
            if (reading.Receipt.Lines.Count == 0)
            {
                logger.LogWarning("Provider {Provider} found no receipt lines in a photo", client.Name);
                withoutLines ??= reading;
            }
            else if (reading.CutOff)
            {
                logger.LogWarning("Provider {Provider} was cut off at the output token limit", client.Name);
                cutOff ??= reading;
            }
            else
            {
                return reading;
            }
        }

        return cutOff ?? withoutLines ?? throw new NoProviderAnsweredException();
    }
}
