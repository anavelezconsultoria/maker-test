using Atlas.Pars.Core.Domain;
using Atlas.Pars.Core.Exceptions;
using Atlas.Pars.Core.Ports;
using Microsoft.Extensions.Logging;

namespace Atlas.Pars.Core;

/// <summary>
/// Orquesta el caso de uso de autorización (ADR-0005, sección 2 — frontera transaccional).
/// Orden: idempotencia -> evaluación -> firma (fuera del lock) -> persistencia síncrona -> publicación async.
/// La decisión solo se devuelve después de persistirse (sin autorizaciones fantasma).
/// </summary>
public sealed class AuthorizationService(
    IRequestDigester digester,
    IIdempotencyStore idempotencyStore,
    IPolicyEvaluator evaluator,
    IDecisionSigner signer,
    IDecisionRepository repository,
    IEventPublisher eventPublisher,
    IClock clock,
    ILogger<AuthorizationService> logger)
{
    public async Task<SignedDecision> AuthorizeAsync(AuthorizationRequest request, CancellationToken ct)
    {
        var requestDigest = digester.Digest(request);

        var lookup = await idempotencyStore
            .LookupAsync(request.TenantId, request.IdempotencyKey, requestDigest, ct)
            .ConfigureAwait(false);

        switch (lookup.Status)
        {
            case IdempotencyStatus.ConflictDifferentRequest:
                throw new IdempotencyConflictException(request.TenantId, request.IdempotencyKey);

            case IdempotencyStatus.DuplicateSameRequest:
                return lookup.CachedDecision!;

            case IdempotencyStatus.New:
            default:
                return await EvaluateSignPersistAsync(request, requestDigest, ct).ConfigureAwait(false);
        }
    }

    private async Task<SignedDecision> EvaluateSignPersistAsync(
        AuthorizationRequest request,
        string requestDigest,
        CancellationToken ct)
    {
        var policyResult = await evaluator.EvaluateAsync(request, ct).ConfigureAwait(false);

        var decisionId = Guid.NewGuid();
        var decidedAt = clock.UtcNow;

        // La firma ocurre ANTES de la transacción (fuera del advisory lock): el JWS no depende
        // del hash chain. Así el lock por tenant solo cubre el INSERT rápido (ADR-0002, ADR-0005).
        var jws = await signer.SignAsync(
            new DecisionPayload
            {
                DecisionId = decisionId,
                TenantId = request.TenantId,
                Decision = policyResult.Decision,
                PolicyVersion = policyResult.PolicyVersion,
                RequestDigest = requestDigest,
                DecidedAt = decidedAt,
            },
            ct).ConfigureAwait(false);

        var signed = new SignedDecision
        {
            DecisionId = decisionId,
            TenantId = request.TenantId,
            Decision = policyResult.Decision,
            PolicyVersion = policyResult.PolicyVersion,
            Jws = jws,
            DecidedAt = decidedAt,
            MatchedRules = policyResult.MatchedRules,
            Challenge = policyResult.Challenge,
        };

        // Persistencia SÍNCRONA: commit antes de responder. Si falla, propaga (fail closed),
        // el endpoint responde error y el cliente NO recibe una decisión no auditada.
        await repository.PersistAsync(
            new PersistDecisionCommand
            {
                Decision = signed,
                IdempotencyKey = request.IdempotencyKey,
                RequestDigest = requestDigest,
                CorrelationId = request.CorrelationId,
            },
            ct).ConfigureAwait(false);

        // Publicación a downstream: eventualmente consistente y best-effort. La decisión ya está
        // commiteada y es auditable; un fallo aquí NO se propaga ni invalida la respuesta
        // (ADR-0005: el límite de consistencia fuerte termina en el COMMIT; downstream es eventual).
        await PublishBestEffortAsync(signed, ct).ConfigureAwait(false);

        return signed;
    }

    private async Task PublishBestEffortAsync(SignedDecision signed, CancellationToken ct)
    {
        try
        {
            await eventPublisher.PublishDecisionAsync(signed, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // No se relanza: la decisión ya es durable. En producción el dispatcher del outbox reintenta.
            logger.LogWarning(
                ex,
                "downstream publish failed for decision {DecisionId} (tenant {TenantId}); decision is already durable",
                signed.DecisionId,
                signed.TenantId);
        }
    }
}
