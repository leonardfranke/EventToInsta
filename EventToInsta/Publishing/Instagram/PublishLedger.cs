using System.Text;
using System.Text.Json;

namespace EventToInsta.Publishing.Instagram;

/// <summary>
/// Merkt sich je Bild, dass es auf Instagram veröffentlicht ist. Ersetzt den Idempotency-Key von upload-post.com:
/// Schlägt bei einem mehrteiligen Beitrag ein späteres Bild fehl, lädt die Wiederholung nur die fehlenden hoch.
/// Einträge älter als <see cref="Retention"/> fallen weg, damit die Datei klein bleibt.
/// </summary>
public sealed class PublishLedger(IBlobStore store, Func<DateTimeOffset> utcNow)
{
    public const string ObjectName = "instagram-published.json";
    public static readonly TimeSpan Retention = TimeSpan.FromDays(30);

    private Dictionary<string, DateTimeOffset>? _entries;

    public async Task<bool> ContainsAsync(string key, CancellationToken ct = default) =>
        (await LoadAsync(ct)).ContainsKey(key);

    public async Task AddAsync(string key, CancellationToken ct = default)
    {
        var entries = await LoadAsync(ct);
        var now = utcNow();
        entries[key] = now;
        foreach (var old in entries.Where(e => now - e.Value > Retention).Select(e => e.Key).ToList())
            entries.Remove(old);
        var json = JsonSerializer.Serialize(entries, new JsonSerializerOptions { WriteIndented = true });
        await store.WriteAsync(ObjectName, Encoding.UTF8.GetBytes(json), "application/json", ct);
    }

    private async Task<Dictionary<string, DateTimeOffset>> LoadAsync(CancellationToken ct)
    {
        if (_entries is not null) return _entries;
        var bytes = await store.ReadAsync(ObjectName, ct);
        try
        {
            _entries = bytes is null
                ? []
                : JsonSerializer.Deserialize<Dictionary<string, DateTimeOffset>>(bytes) ?? [];
        }
        catch (JsonException e)
        {
            // Lieber abbrechen als doppelt posten: eine kaputte Datei muss man sich ansehen.
            throw new InvalidOperationException($"{ObjectName} ist kein gültiges JSON: {e.Message}", e);
        }
        return _entries;
    }
}
