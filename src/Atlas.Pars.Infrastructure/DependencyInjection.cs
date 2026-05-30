using Atlas.Pars.Core;
using Atlas.Pars.Core.Ports;
using Atlas.Pars.Infrastructure.Crypto;
using Atlas.Pars.Infrastructure.Hashing;
using Atlas.Pars.Infrastructure.Local;
using Atlas.Pars.Infrastructure.Persistence;
using Atlas.Pars.Infrastructure.Policies;
using Atlas.Pars.Infrastructure.Time;
using Amazon.S3;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Atlas.Pars.Infrastructure;

public static class DependencyInjection
{
    /// <summary>
    /// Registra el núcleo y los adaptadores. El perfil se elige por configuración:
    /// - Atlas:Persistence = InMemory | Postgres
    /// - Atlas:PolicyEngine = Static | Opa
    /// - Atlas:Signing = Local | Kms
    /// El perfil InMemory/Static/Local permite correr sin dependencias externas (dev/tests).
    /// </summary>
    public static IServiceCollection AddAtlasPars(this IServiceCollection services, IConfiguration config)
    {
        services.AddSingleton<IClock, SystemClock>();
        services.AddSingleton<IRequestDigester, Sha256RequestDigester>();

        AddSigning(services, config);
        AddPolicyEngine(services, config);
        AddPersistence(services, config);

        services.AddScoped<AuthorizationService>();
        return services;
    }

    private static void AddSigning(IServiceCollection services, IConfiguration config)
    {
        var signing = config["Atlas:Signing"] ?? "Local";

        // El perfil KMS se añade cuando el adaptador KMS esté implementado; por ahora local.
        if (!string.Equals(signing, "Local", StringComparison.OrdinalIgnoreCase))
        {
            throw new NotSupportedException($"Perfil de firma no soportado aún: {signing}. Use 'Local'.");
        }

        services.AddSingleton<IKeyProvider, LocalEcdsaKeyProvider>();
        services.AddSingleton<IDecisionSigner, JwsDecisionSigner>();
        services.AddSingleton<JwsDecisionVerifier>();
    }

    private static void AddPolicyEngine(IServiceCollection services, IConfiguration config)
    {
        var engine = config["Atlas:PolicyEngine"] ?? "Static";

        if (string.Equals(engine, "Static", StringComparison.OrdinalIgnoreCase))
        {
            services.AddSingleton<IPolicyEvaluator, StaticDemoPolicyEvaluator>();
            return;
        }

        if (string.Equals(engine, "Opa", StringComparison.OrdinalIgnoreCase))
        {
            AddPolicyBundleSource(services, config);
            services.AddSingleton<IPolicyEvaluator, OpaWasmPolicyEvaluator>();
            return;
        }

        throw new NotSupportedException($"Motor de políticas no soportado: {engine}. Use 'Static' u 'Opa'.");
    }

    private static void AddPolicyBundleSource(IServiceCollection services, IConfiguration config)
    {
        // Por defecto Embedded (dev/tests corren sin S3). En producción la IaC pone
        // Atlas:PolicyBundle:Source=S3 + BucketName + Key (ADR-0001).
        var source = config["Atlas:PolicyBundle:Source"] ?? "Embedded";

        if (string.Equals(source, "Embedded", StringComparison.OrdinalIgnoreCase))
        {
            services.AddSingleton<IPolicyBundleSource, EmbeddedPolicyBundleSource>();
            return;
        }

        if (string.Equals(source, "S3", StringComparison.OrdinalIgnoreCase))
        {
            var bucket = config["Atlas:PolicyBundle:BucketName"]
                ?? throw new InvalidOperationException("Falta Atlas:PolicyBundle:BucketName para el perfil S3.");
            var key = config["Atlas:PolicyBundle:Key"]
                ?? throw new InvalidOperationException("Falta Atlas:PolicyBundle:Key para el perfil S3.");

            services.AddSingleton<IAmazonS3>(_ => new AmazonS3Client());
            services.AddSingleton<IPolicyBundleSource>(sp =>
                new S3PolicyBundleSource(sp.GetRequiredService<IAmazonS3>(), bucket, key));
            return;
        }

        throw new NotSupportedException($"Perfil de bundle de políticas no soportado: {source}. Use 'Embedded' o 'S3'.");
    }

    private static void AddPersistence(IServiceCollection services, IConfiguration config)
    {
        var persistence = config["Atlas:Persistence"] ?? "InMemory";

        if (string.Equals(persistence, "InMemory", StringComparison.OrdinalIgnoreCase))
        {
            services.AddSingleton<InMemoryIdempotencyStore>();
            services.AddSingleton<IIdempotencyStore>(sp => sp.GetRequiredService<InMemoryIdempotencyStore>());
            services.AddSingleton<IDecisionRepository, InMemoryDecisionRepository>();
            services.AddSingleton<IEventPublisher, LoggingEventPublisher>();
            return;
        }

        if (string.Equals(persistence, "Postgres", StringComparison.OrdinalIgnoreCase))
        {
            var appConnection = config["Atlas:Db:ConnectionString"]
                ?? throw new InvalidOperationException("Falta Atlas:Db:ConnectionString para el perfil Postgres.");

            services.AddSingleton(_ => NpgsqlDataSource.Create(appConnection));
            services.AddSingleton<IIdempotencyStore, PostgresIdempotencyStore>();
            services.AddSingleton<IDecisionRepository, PostgresDecisionRepository>();
            services.AddSingleton<IEventPublisher, LoggingEventPublisher>();
            return;
        }

        throw new NotSupportedException($"Perfil de persistencia no soportado: {persistence}. Use 'InMemory' o 'Postgres'.");
    }

    /// <summary>
    /// Ejecuta las migraciones si el perfil es Postgres. Se invoca al startup con el rol owner.
    /// </summary>
    public static void MigrateIfPostgres(IConfiguration config)
    {
        if (!string.Equals(config["Atlas:Persistence"], "Postgres", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var ownerConnection = config["Atlas:Db:MigratorConnectionString"]
            ?? throw new InvalidOperationException("Falta Atlas:Db:MigratorConnectionString para migrar.");

        // El password del rol atlas_app es un secreto: viene de Secrets Manager en prod, .env en
        // local, una constante ephemeral en los Testcontainers. NUNCA hardcoded en el .sql (ADR-0009).
        var atlasAppPassword = config["Atlas:Db:AppRolePassword"]
            ?? throw new InvalidOperationException("Falta Atlas:Db:AppRolePassword para crear el rol atlas_app.");

        DatabaseMigrator.Migrate(ownerConnection, atlasAppPassword);
    }
}
