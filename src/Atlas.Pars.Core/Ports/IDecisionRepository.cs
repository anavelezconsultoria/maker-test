using Atlas.Pars.Core.Domain;

namespace Atlas.Pars.Core.Ports;

/// <summary>
/// Persistencia SÍNCRONA y transaccional del audit trail (ADR-0005). El COMMIT ocurre antes de
/// responder al cliente: no hay autorizaciones fantasma. Append-only + hash chain por tenant.
/// </summary>
public interface IDecisionRepository
{
    /// <summary>
    /// Persiste la decisión dentro de una transacción que: establece el contexto de tenant (RLS),
    /// toma un advisory lock por tenant, lee el hash anterior, calcula el hash chain e inserta.
    /// Registra también la idempotencia en la misma transacción.
    /// </summary>
    Task PersistAsync(PersistDecisionCommand command, CancellationToken ct);
}

public sealed record PersistDecisionCommand
{
    public required SignedDecision Decision { get; init; }

    public required string IdempotencyKey { get; init; }

    public required string RequestDigest { get; init; }

    public required Guid CorrelationId { get; init; }
}
