using Microsoft.Extensions.Logging.Abstractions;
using ReceiptSplit.Testing;
using MsOptions = Microsoft.Extensions.Options.Options;

namespace ReceiptSplit.Extraction.Tests;

public class ModelServerMonitorTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly FakeLlmClient _llama = new();

    private readonly ModelServerState _state = new(NullLogger<ModelServerState>.Instance);

    [Fact]
    public async Task The_state_follows_the_server_going_down_and_coming_back()
    {
        _state.Seed(_llama.Name, new(ModelServerStatus.Available, "offers the model"));
        using var monitor = Monitor(TimeSpan.FromMilliseconds(50));
        await monitor.StartAsync(Ct);

        _llama.ListFailure = new HttpRequestException(HttpRequestError.ConnectionError, "Connection refused");
        await WaitForStatusAsync(ModelServerStatus.Unavailable);
        _llama.ListFailure = null;
        await WaitForStatusAsync(ModelServerStatus.Available);

        await monitor.StopAsync(Ct);
    }

    [Fact]
    public async Task The_first_check_waits_one_interval_after_the_startup_check()
    {
        _state.Seed(_llama.Name, new(ModelServerStatus.Unavailable, "Connection refused"));
        using var monitor = Monitor(TimeSpan.FromHours(1));

        await monitor.StartAsync(Ct);
        await Task.Delay(200, Ct);
        await monitor.StopAsync(Ct);

        Assert.Equal(0, _llama.ListCalls);
        Assert.Equal(ModelServerStatus.Unavailable, _state.Status);
    }

    [Fact]
    public async Task An_unexpected_failure_doesnt_stop_the_monitor()
    {
        _state.Seed(_llama.Name, new(ModelServerStatus.Available, "offers the model"));
        _llama.ListFailure = new InvalidOperationException("something unexpected");
        using var monitor = Monitor(TimeSpan.FromMilliseconds(50));
        await monitor.StartAsync(Ct);

        for (var attempt = 0; _llama.ListCalls < 2 && attempt < 200; attempt++)
        {
            await Task.Delay(50, Ct);
        }

        _llama.ListFailure = new HttpRequestException(HttpRequestError.ConnectionError, "Connection refused");
        await WaitForStatusAsync(ModelServerStatus.Unavailable);
        await monitor.StopAsync(Ct);
    }

    [Fact]
    public async Task A_provider_that_doesnt_answer_doesnt_hold_up_the_others()
    {
        _state.Seed("fake", new(ModelServerStatus.Unavailable, "Connection refused"));
        using var monitor = Monitor(TimeSpan.FromMilliseconds(50), new HangingClient());

        await monitor.StartAsync(Ct);
        await WaitForStatusAsync(ModelServerStatus.Available);
        var checks = _llama.ListCalls;
        for (var attempt = 0; _llama.ListCalls < checks + 2 && attempt < 200; attempt++)
        {
            await Task.Delay(50, Ct);
        }

        Assert.True(_llama.ListCalls >= checks + 2);
        await monitor.StopAsync(Ct);
    }

    private ModelServerMonitor Monitor(TimeSpan interval, params ILlmClient[] before) => new(
        [.. before, _llama],
        _state,
        MsOptions.Create(new LlmOptions { MonitorInterval = interval }),
        TimeProvider.System,
        NullLogger<ModelServerMonitor>.Instance);

    private async Task WaitForStatusAsync(ModelServerStatus status)
    {
        for (var attempt = 0; attempt < 200; attempt++)
        {
            if (_state.Status == status)
            {
                return;
            }

            await Task.Delay(50, Ct);
        }

        throw new TimeoutException($"The model server state didn't become {status} within 10 seconds.");
    }

    private sealed class HangingClient : ILlmClient
    {
        public string Name => "hanging";

        public string Model => "model";

        public Task<LlmCompletion> CompleteAsync(LlmRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public async Task<IReadOnlyList<string>> FindModelsAsync(CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return [];
        }
    }
}
