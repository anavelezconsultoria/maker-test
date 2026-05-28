using Atlas.Pars.Core.Domain;

namespace Atlas.Pars.Core.Ports;

/// <summary>
/// Produce un digest determinista (sha256 sobre JSON canónico) de la request. Se usa para
/// idempotencia (detectar reuso de key con body distinto) y para atar el JWS a la request.
/// </summary>
public interface IRequestDigester
{
    string Digest(AuthorizationRequest request);
}
