namespace Atlas.Pars.Infrastructure.Policies;

/// <summary>
/// Origen del bundle WASM de OPA. Permite separar el motor de evaluación del
/// mecanismo de distribución del bundle: en producción S3 (ADR-0001), en dev/tests
/// embebido en el ensamblado.
/// </summary>
public interface IPolicyBundleSource
{
    /// <summary>Devuelve los bytes del bundle actual.</summary>
    Task<byte[]> GetBundleAsync(CancellationToken ct);
}
