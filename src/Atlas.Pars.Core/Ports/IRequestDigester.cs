using Atlas.Pars.Core.Domain;

namespace Atlas.Pars.Core.Ports;

/// <summary>
/// Produce un digest determinista (sha256 sobre JSON canónico — claves ordenadas) de la request.
///
/// El digest cumple dos propósitos:
/// <list type="bullet">
///   <item><description>Idempotencia: la dupla (Idempotency-Key, digest) detecta reuso indebido.</description></item>
///   <item><description>Atadura criptográfica: el digest va en el payload firmado del JWS. Cualquiera puede verificar que un par (JWS, body) corresponde a la misma operación.</description></item>
/// </list>
///
/// REGLA: la canonicalización debe ser estable — mismo body semántico, mismo digest, sin
/// importar el orden de las claves del JSON. Verificado por el test
/// <c>Attribute_order_does_not_change_digest</c>.
/// </summary>
public interface IRequestDigester
{
    /// <summary>Calcula el digest determinista (sha256:&lt;hex&gt;) de la request.</summary>
    string Digest(AuthorizationRequest request);
}
