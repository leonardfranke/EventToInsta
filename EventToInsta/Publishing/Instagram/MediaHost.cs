using System.Security.Cryptography;

namespace EventToInsta.Publishing.Instagram;

/// <summary>
/// Instagram holt Bilder nur über eine öffentliche HTTPS-URL ab. Das Bild liegt dafür kurz in einem
/// öffentlich lesbaren Bucket, unter einem nicht erratbaren Namen, und wird nach dem Veröffentlichen gelöscht.
/// </summary>
public interface IMediaHost
{
    Task<HostedMedia> PutAsync(string fileName, byte[] jpeg, CancellationToken ct = default);
    Task DeleteAsync(HostedMedia media, CancellationToken ct = default);
}

public sealed record HostedMedia(string ObjectName, Uri Url);

public sealed class BucketMediaHost(IBlobStore store, string bucket) : IMediaHost
{
    public async Task<HostedMedia> PutAsync(string fileName, byte[] jpeg, CancellationToken ct = default)
    {
        var random = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        var objectName = $"stories/{random}-{Uri.EscapeDataString(fileName)}";
        await store.WriteAsync(objectName, jpeg, "image/jpeg", ct);
        return new HostedMedia(objectName, new Uri($"https://storage.googleapis.com/{bucket}/{objectName}"));
    }

    public Task DeleteAsync(HostedMedia media, CancellationToken ct = default) => store.DeleteAsync(media.ObjectName, ct);
}
