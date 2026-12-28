using Microsoft.Extensions.Logging;
using ReceiptSplit.Testing;

namespace ReceiptSplit.Extraction.Tests;

public class ModelServerStateTests
{
    private static readonly ModelServerCheckResult Available = new(ModelServerStatus.Available, "offers the model");

    private static readonly ModelServerCheckResult Down = new(ModelServerStatus.Unavailable, "Connection refused");

    private static readonly ModelServerCheckResult KeyRejected = new(ModelServerStatus.Misconfigured, "returned 401");

    private readonly ListLogger<ModelServerState> _logger = new();

    [Fact]
    public void The_startup_result_is_the_first_state_and_isnt_logged_again()
    {
        var state = new ModelServerState(_logger);

        state.Seed("home", Down);

        Assert.Equal(Down, state["home"]);
        Assert.Empty(_logger.Entries);
    }

    [Fact]
    public void An_outage_logs_one_warning_however_many_checks_see_it()
    {
        var state = Seeded(Available);

        state.Update("home", Down);
        state.Update("home", Down);
        state.Update("home", Down);

        var entry = Assert.Single(_logger.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains("home", entry.Message);
        Assert.Contains("Connection refused", entry.Message);
        Assert.Contains("Receipts can't be read", entry.Message);
        Assert.Equal(ModelServerStatus.Unavailable, state.Status);
    }

    [Fact]
    public void Coming_back_logs_one_information_line()
    {
        var state = Seeded(Down);

        state.Update("home", Available);
        state.Update("home", Available);

        Assert.Equal(LogLevel.Information, Assert.Single(_logger.Entries).Level);
    }

    [Fact]
    public void Settings_that_stop_working_log_an_error()
    {
        var state = Seeded(Available);

        state.Update("home", KeyRejected);

        var entry = Assert.Single(_logger.Entries);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.Contains("returned 401", entry.Message);
    }

    [Fact]
    public void A_new_reason_for_the_same_status_isnt_logged_but_is_kept()
    {
        var state = Seeded(Down);
        var timedOut = new ModelServerCheckResult(ModelServerStatus.Unavailable, "no answer within 30 s");

        state.Update("home", timedOut);

        Assert.Empty(_logger.Entries);
        Assert.Equal(timedOut, state["home"]);
    }

    [Fact]
    public void One_provider_going_down_logs_nothing_about_the_other()
    {
        var state = Seeded(Available);
        state.Seed("cloud", Available);

        state.Update("cloud", Down);
        state.Update("home", Available);

        var entry = Assert.Single(_logger.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains("cloud", entry.Message);
        Assert.Contains("Another provider can still read receipts", entry.Message);
    }

    [Theory]
    [InlineData(nameof(ModelServerStatus.Available), nameof(ModelServerStatus.Available), "Available")]
    [InlineData(nameof(ModelServerStatus.Available), nameof(ModelServerStatus.Unavailable), "Available")]
    [InlineData(nameof(ModelServerStatus.Misconfigured), nameof(ModelServerStatus.Available), "Available")]
    [InlineData(nameof(ModelServerStatus.Unavailable), nameof(ModelServerStatus.Unavailable), "Unavailable")]
    [InlineData(nameof(ModelServerStatus.Unavailable), nameof(ModelServerStatus.Misconfigured), "Unavailable")]
    [InlineData(nameof(ModelServerStatus.Misconfigured), nameof(ModelServerStatus.Misconfigured), "Misconfigured")]
    public void The_combined_status_says_whether_receipts_can_be_read(string first, string second, string combined)
    {
        var state = new ModelServerState(_logger);

        state.Seed("first", new(Enum.Parse<ModelServerStatus>(first), "reason"));
        state.Seed("second", new(Enum.Parse<ModelServerStatus>(second), "reason"));

        Assert.Equal(Enum.Parse<ModelServerStatus>(combined), state.Status);
    }

    private ModelServerState Seeded(ModelServerCheckResult result)
    {
        var state = new ModelServerState(_logger);
        state.Seed("home", result);
        return state;
    }
}
