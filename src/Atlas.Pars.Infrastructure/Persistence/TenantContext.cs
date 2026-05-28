using Dapper;
using Npgsql;

namespace Atlas.Pars.Infrastructure.Persistence;

/// <summary>
/// Fija el tenant para RLS dentro de una transacción usando set_config(..., true) — la variante
/// local (se libera al COMMIT). Se usa set_config en vez de SET LOCAL porque acepta parámetros
/// (SET no parametriza, lo que abriría riesgo de inyección).
/// </summary>
internal static class TenantContext
{
    public static Task SetAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid tenantId, CancellationToken ct) =>
        conn.ExecuteAsync(new CommandDefinition(
            "SELECT set_config('app.tenant_id', @tenant, true)",
            new { tenant = tenantId.ToString() },
            transaction: tx,
            cancellationToken: ct));
}
