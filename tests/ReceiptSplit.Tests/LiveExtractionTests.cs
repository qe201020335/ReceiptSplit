using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ReceiptSplit.Extraction;
using ReceiptSplit.Receipts;
using ReceiptSplit.Testing;
using ReceiptSplit.Tests.Support;

namespace ReceiptSplit.Tests;

/// <summary>
/// Sends the sample photos to each real provider configured for the app (user secrets or environment), without falling
/// back from one to the next. Opt-in because it loads a model on a shared server or uses up a daily quota:
/// RECEIPTSPLIT_LIVE_TESTS=1 dotnet test --project tests/ReceiptSplit.Tests --filter-class ReceiptSplit.Tests.LiveExtractionTests
/// </summary>
public class LiveExtractionTests
{
    [Theory]
    [InlineData("receipt.jpg")]
    [InlineData("receipt2.jpg")]
    public async Task Extracts_sample_receipt_photo(string photo)
    {
        Assert.SkipUnless(
            Environment.GetEnvironmentVariable("RECEIPTSPLIT_LIVE_TESTS") == "1",
            "Set RECEIPTSPLIT_LIVE_TESTS=1 to call the real model providers.");
        Assert.SkipUnless(TestPaths.SamplesAvailable, "samples/ is not available.");

        await using var factory = new ReceiptApiFactory(useFakeLlm: false);
        using var scope = factory.Services.CreateScope();
        var preparer = scope.ServiceProvider.GetRequiredService<ImagePreparer>();
        var clients = scope.ServiceProvider.GetRequiredService<IReadOnlyList<ILlmClient>>();

        var image = preparer.Prepare(
            await File.ReadAllBytesAsync(Path.Combine(TestPaths.Samples, photo), TestContext.Current.CancellationToken));
        var truth = SampleTruth.For(photo);

        // Every provider is asked, whether or not the ones before it got the receipt right.
        await Assert.MultipleAsync(clients.Select(client => (Func<Task>)(() => ReadAsync(client))).ToArray());

        async Task ReadAsync(ILlmClient client)
        {
            var output = TestContext.Current.TestOutputHelper;
            var logger = new ListLogger<ReceiptReader>();
            var reader = new ReceiptReader(
                [client], scope.ServiceProvider.GetRequiredService<IOptions<LlmOptions>>(), logger);
            ReceiptReading reading;
            try
            {
                reading = await reader.ReadAsync(image, TestContext.Current.CancellationToken);
            }
            finally
            {
                foreach (var entry in logger.Entries)
                {
                    output?.WriteLine(entry.Message);
                }
            }

            var (parsed, completion) = reading;
            output?.WriteLine(
                $"{photo} by {client.Name}: sent {image.Width}×{image.Height} (converted: {image.Converted}), " +
                $"{completion.PromptTokens} prompt + {completion.CompletionTokens} completion tokens in {completion.Elapsed.TotalSeconds:F1} s\n" +
                completion.Content);

            Assert.Equal(truth.Amounts.Order(), parsed.Lines.Select(l => l.Amount).Order());
            Assert.Equal(truth.Subtotal, parsed.Subtotal);
            Assert.Equal(truth.Tax, parsed.Tax);
            Assert.Equal(truth.Total, parsed.Total);
            Assert.Equal(truth.Date, parsed.PurchaseDate);
            Assert.NotNull(parsed.StoreName);
        }
    }
}
