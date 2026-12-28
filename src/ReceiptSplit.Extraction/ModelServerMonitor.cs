using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ReceiptSplit.Extraction;

/// <summary>
/// Checks each provider's model server every <see cref="LlmOptions.MonitorInterval"/> while the app runs, so its
/// state follows the server. The first check comes one interval after the startup check, whose result is the first
/// state. A result never stops the app, whatever it is.
/// </summary>
internal sealed class ModelServerMonitor(
    IReadOnlyList<ILlmClient> clients,
    ModelServerState state,
    IOptions<LlmOptions> options,
    TimeProvider time,
    ILogger<ModelServerMonitor> logger) : BackgroundService
{
    /// <summary>Each provider is watched on its own, so one that doesn't answer never delays another's checks.</summary>
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(clients.Select(client => WatchAsync(client, stoppingToken)));

    private async Task WatchAsync(ILlmClient client, CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(options.Value.MonitorInterval, time);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                state.Update(client.Name, await ModelServerCheck.RunAsync(client, stoppingToken));
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // An exception escaping a background service stops the host, which the monitor must never do.
                logger.LogError(ex, "Checking provider {Provider} failed unexpectedly", client.Name);
            }
        }
    }
}
