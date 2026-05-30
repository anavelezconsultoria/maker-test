using System.Reflection;

namespace Atlas.Pars.Infrastructure.Policies;

/// <summary>
/// Lee el bundle WASM desde un EmbeddedResource del ensamblado. Para dev/tests:
/// permite correr sin S3 ni IaC. En producción se usa <see cref="S3PolicyBundleSource"/>.
/// </summary>
public sealed class EmbeddedPolicyBundleSource : IPolicyBundleSource
{
    private const string BundleResource =
        "Atlas.Pars.Infrastructure.Policies.Rego.policy-bundle.tar.gz";

    public Task<byte[]> GetBundleAsync(CancellationToken ct)
    {
        var assembly = Assembly.GetExecutingAssembly();
        using var stream = assembly.GetManifestResourceStream(BundleResource)
            ?? throw new InvalidOperationException($"No se encontró el bundle embebido: {BundleResource}");
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return Task.FromResult(ms.ToArray());
    }
}
