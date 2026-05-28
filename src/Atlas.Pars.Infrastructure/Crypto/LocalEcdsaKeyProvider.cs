using System.Security.Cryptography;

namespace Atlas.Pars.Infrastructure.Crypto;

/// <summary>
/// Proveedor de clave para desarrollo local: genera (o carga) una clave ECDSA P-256 al startup.
/// La clave privada vive en el proceso SOLO en dev. En prod se usa el proveedor KMS (ADR-0002).
/// </summary>
public sealed class LocalEcdsaKeyProvider : IKeyProvider, IDisposable
{
    private readonly ECDsa _key;

    public LocalEcdsaKeyProvider()
    {
        _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        ActiveKeyId = DeriveKeyId(_key);
    }

    /// <summary>Construye desde una clave existente (PEM) para reproducibilidad en dev.</summary>
    public LocalEcdsaKeyProvider(string privateKeyPem)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(privateKeyPem);
        _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        _key.ImportFromPem(privateKeyPem);
        ActiveKeyId = DeriveKeyId(_key);
    }

    public string ActiveKeyId { get; }

    public ECDsa GetSigningKey() => _key;

    public IReadOnlyList<PublicKeyEntry> GetVerificationKeys()
    {
        var pub = ECDsa.Create(_key.ExportParameters(includePrivateParameters: false));
        return [new PublicKeyEntry(ActiveKeyId, pub)];
    }

    private static string DeriveKeyId(ECDsa key)
    {
        // kid estable derivado de la clave pública (no secreto): primeros bytes del sha256 de la curva.
        var pub = key.ExportSubjectPublicKeyInfo();
        var hash = SHA256.HashData(pub);
        return "local-" + Convert.ToHexString(hash)[..16].ToLowerInvariant();
    }

    public void Dispose() => _key.Dispose();
}
