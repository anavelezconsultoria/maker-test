using Atlas.Pars.Core.Domain;

namespace Atlas.Pars.Core.Ports;

/// <summary>
/// Inbox de idempotencia con namespace por tenant (ADR-0003 + ADR-0005). El comportamiento es
/// ternario y se compara CONTRA el sha256 del body canonicalizado, no solo contra la key:
///
/// <list type="bullet">
///   <item><description><see cref="IdempotencyStatus.New"/>: nunca visto, proceder a evaluar.</description></item>
///   <item><description><see cref="IdempotencyStatus.DuplicateSameRequest"/>: misma key + mismo digest → retry legítimo, devolver la decisión cacheada.</description></item>
///   <item><description><see cref="IdempotencyStatus.ConflictDifferentRequest"/>: misma key + digest distinto → reuso indebido, 409 Conflict.</description></item>
/// </list>
///
/// El tercer caso es la defensa real: previene que un atacante recicle una key vieja con un
/// body de mayor monto y se cuele en la idempotencia.
/// </summary>
public interface IIdempotencyStore
{
    /// <summary>Consulta el inbox y devuelve uno de los tres status documentados.</summary>
    Task<IdempotencyLookup> LookupAsync(
        Guid tenantId,
        string idempotencyKey,
        string requestDigest,
        CancellationToken ct);
}

/// <summary>Resultado del lookup: status + decisión cacheada si aplica.</summary>
public sealed record IdempotencyLookup
{
    /// <summary>New | DuplicateSameRequest | ConflictDifferentRequest.</summary>
    public required IdempotencyStatus Status { get; init; }

    /// <summary>La decisión original firmada — solo poblada cuando Status = DuplicateSameRequest.</summary>
    public SignedDecision? CachedDecision { get; init; }
}

/// <summary>Resultado ternario del lookup en el inbox.</summary>
public enum IdempotencyStatus
{
    /// <summary>La clave nunca se ha visto para este tenant; proceder a evaluar.</summary>
    New,

    /// <summary>Misma clave + mismo digest = retry legítimo; devolver decisión cacheada.</summary>
    DuplicateSameRequest,

    /// <summary>Misma clave + digest distinto = reuso indebido; devolver 409.</summary>
    ConflictDifferentRequest,
}
