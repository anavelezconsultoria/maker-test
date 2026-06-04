using Atlas.Pars.Core.Domain;

namespace Atlas.Pars.Core.Ports;

/// <summary>
/// Firma el contenido de una decisión produciendo un JWS compacto ES256 (ADR-0002). La firma
/// es asimétrica: la clave privada vive en el <c>IKeyProvider</c> (KMS en prod, ECDSA local en
/// dev); la pública se expone vía /.well-known/jwks.json para verificación offline.
///
/// La firma ocurre FUERA de la transacción de persistencia (ADR-0005): el JWS no depende del
/// hash chain, así que el lock por tenant solo cubre el INSERT rápido y no serializa la llamada
/// lenta a KMS.
/// </summary>
public interface IDecisionSigner
{
    /// <summary>Firma el payload y devuelve el JWS compacto (header.payload.signature).</summary>
    Task<string> SignAsync(DecisionPayload payload, CancellationToken ct);
}

/// <summary>
/// Contenido firmado dentro del JWS. NOTA: este payload NO incluye <c>exp</c> deliberadamente
/// (ver <see cref="IDecisionSigner"/>). El <see cref="RequestDigest"/> ata la decisión a la
/// request específica (mitiga T6 confused deputy del THREAT-MODEL).
/// </summary>
public sealed record DecisionPayload
{
    /// <summary>Identificador único de la decisión, también persistido en el audit trail.</summary>
    public required Guid DecisionId { get; init; }

    /// <summary>Tenant que firmó la decisión — va EN el payload firmado, no en metadata externa.</summary>
    public required Guid TenantId { get; init; }

    /// <summary>PERMIT / DENY / CHALLENGE.</summary>
    public required Decision Decision { get; init; }

    /// <summary>Versión del bundle de políticas usado para tomar la decisión (ADR-0001).</summary>
    public required string PolicyVersion { get; init; }

    /// <summary>sha256 del body canonicalizado — ata el JWS a la request específica.</summary>
    public required string RequestDigest { get; init; }

    /// <summary>
    /// Timestamp UTC en el que se tomó la decisión. El cliente puede usarlo para gestión de
    /// freshness; el JWS no caduca por sí mismo.
    /// </summary>
    public required DateTimeOffset DecidedAt { get; init; }
}
