using Microsoft.Extensions.Options;

namespace ReceiptSplit.Extraction;

public sealed record PreparedImage(byte[] Data, string MimeType, int Width, int Height, bool Converted);

/// <summary>What a model read from a photo, with the answer it was parsed from.</summary>
public sealed record ReceiptReading(ParsedReceipt Receipt, LlmCompletion Completion);

/// <summary>Asks a model to read a receipt photo, with the prompt and settings validated on real receipts.</summary>
public sealed class ReceiptReader(ILlmClient client, IOptions<LlmOptions> options)
{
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
        var completion = await client.CompleteAsync(request, cancellationToken);
        return new ReceiptReading(ReceiptOutputParser.Parse(completion.Content), completion);
    }
}
