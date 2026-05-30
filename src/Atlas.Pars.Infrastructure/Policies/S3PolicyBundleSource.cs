using Amazon.S3;
using Amazon.S3.Model;

namespace Atlas.Pars.Infrastructure.Policies;

/// <summary>
/// Lee el bundle WASM desde S3 (ADR-0001 — distribución desacoplada del binario).
/// El task role de ECS tiene <c>s3:GetObject</c> sobre el bucket de bundles (menor
/// privilegio, ver IaC). Cambio de política = subir bundle, no redeploy de la app.
/// </summary>
public sealed class S3PolicyBundleSource : IPolicyBundleSource
{
    private readonly IAmazonS3 _client;
    private readonly string _bucketName;
    private readonly string _key;

    public S3PolicyBundleSource(IAmazonS3 client, string bucketName, string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bucketName);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _bucketName = bucketName;
        _key = key;
    }

    public async Task<byte[]> GetBundleAsync(CancellationToken ct)
    {
        using var response = await _client.GetObjectAsync(
            new GetObjectRequest { BucketName = _bucketName, Key = _key },
            ct).ConfigureAwait(false);

        using var ms = new MemoryStream();
        await response.ResponseStream.CopyToAsync(ms, ct).ConfigureAwait(false);
        return ms.ToArray();
    }
}
