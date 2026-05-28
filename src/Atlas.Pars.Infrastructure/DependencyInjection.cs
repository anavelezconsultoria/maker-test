using Atlas.Pars.Core;
using Atlas.Pars.Core.Ports;
using Atlas.Pars.Infrastructure.Crypto;
using Atlas.Pars.Infrastructure.Hashing;
using Atlas.Pars.Infrastructure.Local;
using Atlas.Pars.Infrastructure.Policies;
using Atlas.Pars.Infrastructure.Time;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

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

        throw new NotSupportedException($"Motor de políticas no soportado aún: {engine}. Use 'Static'.");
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

        throw new NotSupportedException($"Perfil de persistencia no soportado aún: {persistence}. Use 'InMemory'.");
    }
}
