using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;

namespace Atlas.Pars.Api.HealthChecks;

/// <summary>
/// Health check de Postgres: hace un <c>SELECT 1</c> con timeout corto contra el data source
/// inyectado. Solo se registra cuando el perfil es Postgres (en InMemory no aplica). Fail-closed:
/// si la DB no responde a tiempo, el servicio NO está listo para autorizar (la decisión requiere
/// persistencia síncrona).
/// </summary>
public sealed class PostgresHealthCheck(NpgsqlDataSource dataSource) : IHealthCheck
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(2);

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var probe = new CancellationTokenSource(ProbeTimeout);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, probe.Token);

            await using var conn = await dataSource.OpenConnectionAsync(linked.Token).ConfigureAwait(false);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT 1";
            var result = await cmd.ExecuteScalarAsync(linked.Token).ConfigureAwait(false);

            return result is null
                ? HealthCheckResult.Unhealthy("SELECT 1 devolvió null")
                : HealthCheckResult.Healthy("postgres responde");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return HealthCheckResult.Unhealthy($"postgres no respondió en {ProbeTimeout.TotalSeconds}s");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return HealthCheckResult.Unhealthy("postgres no disponible", ex);
        }
    }
}
