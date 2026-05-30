using DbUp;
using DbUp.Engine;

namespace Atlas.Pars.Infrastructure.Persistence;

/// <summary>
/// Ejecuta las migraciones SQL embebidas con DbUp. Se conecta con el rol OWNER (no la app),
/// porque crea el rol atlas_app, las tablas, RLS y los grants. La app corre como atlas_app.
/// </summary>
public static class DatabaseMigrator
{
    public static DatabaseUpgradeResult Migrate(string ownerConnectionString, string atlasAppPassword)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerConnectionString);
        ArgumentException.ThrowIfNullOrWhiteSpace(atlasAppPassword);

        // El password del rol de aplicación se inyecta vía variable de DbUp ($AtlasAppPassword$).
        // Nunca vive hardcoded en el .sql (ver ADR-0009): viene del .env en local, de Secrets
        // Manager en prod, y de una constante ephemeral en los Testcontainers.
        var upgrader = DeployChanges.To
            .PostgresqlDatabase(ownerConnectionString)
            .WithScriptsEmbeddedInAssembly(
                typeof(DatabaseMigrator).Assembly,
                name => name.EndsWith(".sql", StringComparison.OrdinalIgnoreCase))
            .WithVariable("AtlasAppPassword", atlasAppPassword)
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
