using ImageMagick;
using ReceiptSplit.Extraction;

namespace ReceiptSplit.Receipts.Tests;

public class ExtractionErrorsTests
{
    [Fact]
    public void Keeps_the_server_path_out_of_a_missing_photo_message()
    {
        var message = ExtractionErrors.Describe(
            new FileNotFoundException("Could not find file '/app/data/uploads/0199.jpg'."));

        Assert.DoesNotContain("/app/data", message);
        Assert.Contains("missing", message);
    }

    [Fact]
    public void Says_to_try_again_later_when_no_provider_answered()
    {
        var message = ExtractionErrors.Describe(new NoProviderAnsweredException());

        Assert.Equal(
            "The receipt couldn't be read because no model server is available right now. "
            + "Try running extraction again later.",
            message);
    }

    [Fact]
    public void Describes_the_other_failures_plainly()
    {
        Assert.Equal("Unsupported image format: Svg.", ExtractionErrors.Describe(new InvalidImageException("Unsupported image format: Svg.")));
        Assert.Equal("The photo couldn't be decoded.", ExtractionErrors.Describe(new MagickCorruptImageErrorException("broken")));
        Assert.StartsWith("Extraction failed unexpectedly", ExtractionErrors.Describe(new InvalidOperationException("Sequence contains no elements")));
    }
}
