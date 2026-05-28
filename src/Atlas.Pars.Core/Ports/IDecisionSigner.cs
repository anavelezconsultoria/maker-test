using Atlas.Pars.Core.Domain;

namespace Atlas.Pars.Core.Ports;

/// <summary>
/// Firma el contenido de una decisión produciendo un JWS compacto (ADR-0002).
/// La firma NO incluye el hash chain: ocurre fuera del lock por tenant (ADR-0005).
/// </summary>
public interface IDecisionSigner
{
    Task<string> SignAsync(DecisionPayload payload, CancellationToken ct);
}

/// <summary>
/// Contenido firmado del JWS. request_digest ata la decisión a la request específica
/// (mitiga confused deputy, THREAT-MODEL T6).
/// </summary>
public sealed record DecisionPayload
{
    public required Guid DecisionId { get; init; }

    public required Guid TenantId { get; init; }

    public required Decision Decision { get; init; }

    public required string PolicyVersion { get; init; }

    public required string RequestDigest { get; init; }

    public required DateTimeOffset DecidedAt { get; init; }
}
