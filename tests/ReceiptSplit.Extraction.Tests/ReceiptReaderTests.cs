using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using ReceiptSplit.Testing;
using MsOptions = Microsoft.Extensions.Options.Options;

namespace ReceiptSplit.Extraction.Tests;

public class ReceiptReaderTests
{
    private const string NoLines = "I can't read this receipt.";

    private static readonly PreparedImage Photo = new([1, 2, 3], "image/jpeg", 10, 10, Converted: false);

    private readonly FakeLlmClient _first = new() { Name = "first", Model = "first-model" };

    private readonly FakeLlmClient _second = new() { Name = "second", Model = "second-model" };

    private readonly ListLogger<ReceiptReader> _logger = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<Exception> RequestFailures =>
    [
        Returned(HttpStatusCode.BadRequest),
        Returned(HttpStatusCode.Unauthorized),
        Returned(HttpStatusCode.TooManyRequests),
        Returned(HttpStatusCode.InternalServerError),
        new HttpRequestException(HttpRequestError.ConnectionError, "Connection refused"),
        new TaskCanceledException("The request timed out", new TimeoutException()),
        new JsonException("not JSON"),
    ];

    [Fact]
    public async Task The_first_provider_is_the_only_one_asked_when_its_output_is_usable()
    {
        var reading = await ReadAsync();

        Assert.Equal("first-model", reading.Completion.Model);
        Assert.Empty(_second.Requests);
        Assert.Empty(_logger.Entries);
    }

    [Theory]
    [MemberData(nameof(RequestFailures), DisableDiscoveryEnumeration = true)]
    public async Task A_failed_request_moves_on_to_the_next_provider(Exception failure)
    {
        _first.Failure = failure;

        var reading = await ReadAsync();

        Assert.Equal("second-model", reading.Completion.Model);
        AssertOneWarningAboutTheFirst();
        Assert.Contains(failure.Message, _logger.Entries[0].Message);
    }

    [Fact]
    public async Task The_log_says_when_connecting_took_too_long()
    {
        _first.Failure = new TaskCanceledException(
            "The operation was canceled.", new TimeoutException("A connection could not be established"));

        await ReadAsync();

        Assert.Contains("A connection could not be established", Assert.Single(_logger.Entries).Message);
    }

    [Fact]
    public async Task Output_without_lines_moves_on_to_the_next_provider()
    {
        _first.Content = NoLines;

        var reading = await ReadAsync();

        Assert.Equal("second-model", reading.Completion.Model);
        AssertOneWarningAboutTheFirst();
    }

    [Fact]
    public async Task Output_that_was_cut_off_moves_on_to_the_next_provider()
    {
        _first.FinishReason = "length";

        var reading = await ReadAsync();

        Assert.Equal("second-model", reading.Completion.Model);
        Assert.False(reading.CutOff);
        AssertOneWarningAboutTheFirst();
    }

    [Fact]
    public async Task Totals_that_dont_add_up_dont_move_on()
    {
        _first.Content = FakeLlmClient.ValidOutput.Replace("\"7.48\"", "\"7.84\"");

        var reading = await ReadAsync();

        Assert.Equal("first-model", reading.Completion.Model);
        Assert.Empty(_second.Requests);
    }

    [Fact]
    public async Task Cut_off_output_is_kept_when_the_next_provider_fails()
    {
        _first.FinishReason = "length";
        _second.Failure = Returned(HttpStatusCode.ServiceUnavailable);

        var reading = await ReadAsync();

        Assert.Equal(("first-model", true, 2),
            (reading.Completion.Model, reading.CutOff, reading.Receipt.Lines.Count));
    }

    [Fact]
    public async Task Output_without_lines_is_kept_when_the_next_provider_fails()
    {
        _first.Content = NoLines;
        _second.Failure = Returned(HttpStatusCode.ServiceUnavailable);

        var reading = await ReadAsync();

        Assert.Equal(NoLines, reading.Completion.Content);
        Assert.Empty(reading.Receipt.Lines);
    }

    [Fact]
    public async Task Cut_off_output_with_lines_is_kept_over_earlier_output_without_any()
    {
        _first.Content = NoLines;
        _second.FinishReason = "length";

        var reading = await ReadAsync();

        Assert.Equal("second-model", reading.Completion.Model);
    }

    [Fact]
    public async Task When_no_provider_answers_reading_fails_and_the_next_receipt_starts_from_the_first_again()
    {
        _first.Failure = Returned(HttpStatusCode.TooManyRequests);
        _second.Failure = new HttpRequestException(HttpRequestError.ConnectionError, "Connection refused");

        await Assert.ThrowsAsync<NoProviderAnsweredException>(ReadAsync);
        Assert.Equal(2, _logger.Entries.Count);

        _first.Failure = null;
        Assert.Equal("first-model", (await ReadAsync()).Completion.Model);
    }

    [Fact]
    public async Task Stopping_the_app_doesnt_move_on_to_the_next_provider()
    {
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        _first.Block();
        var reading = Reader().ReadAsync(Photo, stopping.Token);

        await stopping.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading);
        Assert.Empty(_second.Requests);
        Assert.Empty(_logger.Entries);
    }

    [Fact]
    public async Task An_unexpected_exception_isnt_taken_for_a_provider_failure()
    {
        _first.Failure = new InvalidOperationException("a bug");

        await Assert.ThrowsAsync<InvalidOperationException>(ReadAsync);
        Assert.Empty(_second.Requests);
    }

    private ReceiptReader Reader() => new([_first, _second], MsOptions.Create(new LlmOptions()), _logger);

    private Task<ReceiptReading> ReadAsync() => Reader().ReadAsync(Photo, Ct);

    private void AssertOneWarningAboutTheFirst()
    {
        var entry = Assert.Single(_logger.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains("first", entry.Message);
    }

    private static HttpRequestException Returned(HttpStatusCode status) =>
        new($"The model server returned {(int)status}: error", null, status);
}
