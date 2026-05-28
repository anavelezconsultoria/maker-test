using DbUp;
using DbUp.Engine;

namespace Atlas.Pars.Infrastructure.Persistence;

/// <summary>
/// Ejecuta las migraciones SQL embebidas con DbUp. Se conecta con el rol OWNER (no la app),
/// porque crea el rol atlas_app, las tablas, RLS y los grants. La app corre como atlas_app.
/// </summary>
public static class DatabaseMigrator
{
    public static DatabaseUpgradeResult Migrate(string ownerConnectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerConnectionString);

        var upgrader = DeployChanges.To
            .PostgresqlDatabase(ownerConnectionString)
            .WithScriptsEmbeddedInAssembly(
                typeof(DatabaseMigrator).Assembly,
                name => name.EndsWith(".sql", StringComparison.OrdinalIgnoreCase))
            .WithTransactionPerScript()
            .LogToConsole()
            .Build();

        var result = upgrader.PerformUpgrade();
        if (!result.Successful)
        {
            throw new InvalidOperationException("Falló la migración de base de datos.", result.Error);
        }

        return result;
    }
}
