using System.Security.Cryptography;

namespace Atlas.Pars.Infrastructure.Crypto;

/// <summary>
/// Abstrae el origen de la clave de firma ES256. Dos implementaciones (ADR-0002):
/// local (dev, clave en memoria/PEM) y KMS (prod, la clave privada nunca sale de KMS).
/// </summary>
public interface IKeyProvider
{
    /// <summary>Identificador de la clave activa (kid del header JWS y del JWKS).</summary>
    string ActiveKeyId { get; }

    /// <summary>ECDsa con clave privada para firmar (curva P-256).</summary>
    ECDsa GetSigningKey();

    /// <summary>Claves públicas vigentes (activa + rotadas no expiradas) para JWKS y verificación.</summary>
    IReadOnlyList<PublicKeyEntry> GetVerificationKeys();
}

public sealed record PublicKeyEntry(string KeyId, ECDsa PublicKey);
