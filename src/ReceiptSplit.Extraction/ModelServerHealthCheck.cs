using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace ReceiptSplit.Extraction;

/// <summary>
/// Reports the monitor's last results without contacting any provider, so requests to the health endpoint, which
/// needs no sign-in, never add load to a shared server.
/// </summary>
internal sealed class ModelServerHealthCheck(ModelServerState state) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(state.Status switch
        {
            ModelServerStatus.Available => HealthCheckResult.Healthy(),
            ModelServerStatus.Unavailable => HealthCheckResult.Degraded(),
            _ => HealthCheckResult.Unhealthy(),
        });
}
