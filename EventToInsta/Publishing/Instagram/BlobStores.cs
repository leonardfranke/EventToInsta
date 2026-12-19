using System.Net;
using Google;
using Google.Cloud.Storage.V1;

namespace EventToInsta.Publishing.Instagram;

/// <summary>Kleine Dateien für den Instagram-Weg (Ledger, Token, Bilder): im Bucket oder lokal.</summary>
public interface IBlobStore
{
    /// <summary>Inhalt oder null, wenn es das Objekt nicht gibt.</summary>
    Task<byte[]?> ReadAsync(string name, CancellationToken ct = default);
    Task WriteAsync(string name, byte[] content, string contentType, CancellationToken ct = default);
    Task DeleteAsync(string name, CancellationToken ct = default);
}

public sealed class GcsBlobStore(StorageClient client, string bucket) : IBlobStore
{
    public string Bucket => bucket;

    public async Task<byte[]?> ReadAsync(string name, CancellationToken ct = default)
    {
        try
        {
            using var ms = new MemoryStream();
            await client.DownloadObjectAsync(bucket, name, ms, cancellationToken: ct);
            return ms.ToArray();
        }
        catch (GoogleApiException e) when (e.HttpStatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task WriteAsync(string name, byte[] content, string contentType, CancellationToken ct = default)
    {
        using var ms = new MemoryStream(content);
        await client.UploadObjectAsync(bucket, name, contentType, ms, cancellationToken: ct);
    }

    public async Task DeleteAsync(string name, CancellationToken ct = default)
    {
        try
        {
            await client.DeleteObjectAsync(bucket, name, cancellationToken: ct);
        }
        catch (GoogleApiException e) when (e.HttpStatusCode == HttpStatusCode.NotFound)
        {
        }
    }
}

public sealed class FileBlobStore(string directory) : IBlobStore
{
    public async Task<byte[]?> ReadAsync(string name, CancellationToken ct = default)
    {
        var path = Path.Combine(directory, name);
        return File.Exists(path) ? await File.ReadAllBytesAsync(path, ct) : null;
    }

    public async Task WriteAsync(string name, byte[] content, string contentType, CancellationToken ct = default)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, name);
        var tmp = path + ".tmp";
        await File.WriteAllBytesAsync(tmp, content, ct);
        File.Move(tmp, path, overwrite: true);
    }

    public Task DeleteAsync(string name, CancellationToken ct = default)
    {
        File.Delete(Path.Combine(directory, name));
        return Task.CompletedTask;
    }
}
