using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace EventToInsta.Publishing.Instagram;

/// <summary>
/// Langlebige Tokens aus „Instagram API mit Instagram-Login“ laufen nach 60 Tagen ab, lassen sich aber verlängern.
/// Der Token aus der Konfiguration (Secret) ist nur der Startwert; der jeweils aktuelle liegt im Zustands-Bucket
/// und wird bei einem Lauf erneuert, sobald er älter als <see cref="RefreshAfter"/> ist. Wird der Startwert ausgetauscht (neues Secret),
/// gilt wieder er. Tokens aus Facebook-Login (System-User) laufen nicht ab und werden nicht angefasst.
/// </summary>
public sealed class InstagramTokenStore(IBlobStore store, HttpClient http, Func<DateTimeOffset> utcNow, Action<string> log)
{
    public const string ObjectName = "instagram-token.json";
    public static readonly TimeSpan RefreshAfter = TimeSpan.FromDays(7);
    private const string RefreshEndpoint = "https://graph.instagram.com/refresh_access_token";

    private sealed record Stored(
        [property: JsonPropertyName("seed")] string Seed,
        [property: JsonPropertyName("accessToken")] string AccessToken,
        [property: JsonPropertyName("refreshedAt")] DateTimeOffset RefreshedAt);

    private string? _current;

    /// <summary>
    /// Zu Beginn jedes Laufs, auch ohne Beitrag: In der Sommerpause wird sonst länger als 60 Tage nicht verlängert.
    /// Fehler sind nur eine Warnung; wird wirklich gepostet, versucht es <see cref="GetAsync"/> erneut.
    /// </summary>
    public async Task KeepFreshAsync(string seedToken, bool refreshable, CancellationToken ct = default)
    {
        try
        {
            await GetAsync(seedToken, refreshable, ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            log($"Warnung: Instagram-Token nicht geprüft: {e.Message}");
        }
    }

    /// <summary>Der aktuelle Token; je Instanz (ein Lauf) wird höchstens einmal geladen und verlängert.</summary>
    public async Task<string> GetAsync(string seedToken, bool refreshable, CancellationToken ct = default) =>
        _current ??= await LoadOrRefreshAsync(seedToken, refreshable, ct);

    private async Task<string> LoadOrRefreshAsync(string seedToken, bool refreshable, CancellationToken ct)
    {
        if (!refreshable) return seedToken;

        var seed = Fingerprint(seedToken);
        var stored = await LoadAsync(ct);
        var (token, refreshedAt) = stored is not null && stored.Seed == seed
            ? (stored.AccessToken, (DateTimeOffset?)stored.RefreshedAt)
            : (seedToken, null);

        if (refreshedAt is { } at && utcNow() - at < RefreshAfter)
            return token;

        var refreshed = await TryRefreshAsync(token, ct);
        if (refreshed is null) return token;

        var json = JsonSerializer.SerializeToUtf8Bytes(new Stored(seed, refreshed, utcNow()));
        try
        {
            await store.WriteAsync(ObjectName, json, "application/json", ct);
            log("Instagram-Token verlängert.");
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            // Der neue Token gilt trotzdem; der nächste Lauf verlängert erneut.
            log($"Warnung: Verlängerter Instagram-Token nicht in {ObjectName} gespeichert: {e.Message}");
        }
        return refreshed;
    }

    private async Task<Stored?> LoadAsync(CancellationToken ct)
    {
        var bytes = await store.ReadAsync(ObjectName, ct);
        if (bytes is null) return null;
        try
        {
            return JsonSerializer.Deserialize<Stored>(bytes);
        }
        catch (JsonException)
        {
            log($"Warnung: {ObjectName} ist ungültig, verwende den Token aus der Konfiguration.");
            return null;
        }
    }

    /// <summary>Fehler sind nur eine Warnung: Der bisherige Token gilt meist noch (z. B. jünger als 24 h).</summary>
    private async Task<string?> TryRefreshAsync(string token, CancellationToken ct)
    {
        var url = $"{RefreshEndpoint}?grant_type=ig_refresh_token&access_token={Uri.EscapeDataString(token)}";
        try
        {
            using var response = await http.GetAsync(url, ct);
            var body = await response.Content.ReadAsStringAsync(ct);
            if (response.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("access_token", out var t) && t.GetString() is { Length: > 0 } fresh)
                    return fresh;
            }
            log($"Warnung: Instagram-Token nicht verlängert (HTTP {(int)response.StatusCode}): {GraphApi.ErrorMessage(body)}");
        }
        catch (Exception e) when ((e is HttpRequestException or JsonException or TaskCanceledException) && !ct.IsCancellationRequested)
        {
            log($"Warnung: Instagram-Token nicht verlängert: {e.GetType().Name}");
        }
        return null;
    }

    /// <summary>Nur ein Fingerabdruck des Startwerts landet im Bucket, nicht der Startwert selbst.</summary>
    private static string Fingerprint(string token) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)))[..16];
}
