using System.Security.Cryptography;
using System.Text;

namespace Atlas.Pars.Infrastructure.Hashing;

/// <summary>
/// Hash chain del audit: sha256(jws ‖ previous_hash). Compartido por el repo en memoria y el de
/// Postgres para que ambos produzcan exactamente la misma cadena (ADR-0003 §8).
/// </summary>
public static class DecisionChainHash
{
    public const string Genesis =
        "0000000000000000000000000000000000000000000000000000000000000000";

    public static string Compute(string jws, string previousHash)
    {
        var bytes = Encoding.UTF8.GetBytes(jws + "‖" + previousHash);
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }
}
