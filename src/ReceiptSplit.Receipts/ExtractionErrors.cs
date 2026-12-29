using ImageMagick;
using ReceiptSplit.Extraction;

namespace ReceiptSplit.Receipts;

/// <summary>
/// Turns an extraction failure into the message shown on the receipt. Exception messages can carry server file
/// paths or a model server's raw error body, so those stay in the log and the receipt gets a plain explanation.
/// </summary>
internal static class ExtractionErrors
{
    public static string Describe(Exception exception) => exception switch
    {
        InvalidImageException invalid => invalid.Message,
        FileNotFoundException or DirectoryNotFoundException =>
            "The uploaded photo is missing from storage. Delete this receipt and upload the photo again.",
        MagickException => "The photo couldn't be decoded.",
        NoProviderAnsweredException =>
            "The receipt couldn't be read because no model server is available right now. "
            + "Try running extraction again later.",
        _ => "Extraction failed unexpectedly. The server log has the details.",
    };
}
