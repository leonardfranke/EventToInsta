using System.Text.Json;
using EventToInsta.Rendering;

namespace EventToInsta.Publishing.Instagram;

/// <summary>
/// Veröffentlicht Stories direkt über die Instagram-API (Content Publishing):
/// Bild öffentlich bereitstellen → Container mit <c>media_type=STORIES</c> anlegen → warten, bis er fertig ist →
/// <c>media_publish</c> → Bild wieder löschen. Je Bild ein eigener Ablauf; bereits veröffentlichte Bilder eines
/// Beitrags (laut <see cref="PublishLedger"/>) werden bei einer Wiederholung übersprungen.
/// </summary>
public sealed class InstagramPublisher(
    HttpClient http,
    InstagramApiOptions api,
    Func<CancellationToken, Task<string>> accessToken,
    IMediaHost media,
    PublishLedger ledger,
    Action<string> log,
    Func<TimeSpan, CancellationToken, Task>? delay = null) : IStoryPublisher
{
    public const int MaxStatusChecks = 20;
    public static readonly TimeSpan StatusInterval = TimeSpan.FromSeconds(3);
    /// <summary>So oft wird nach einem unklaren <c>media_publish</c> gefragt, ob das Bild doch online ist.</summary>
    public const int PublishedChecks = 3;
    private const int LedgerAttempts = 3;

    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;

    public async Task PublishAsync(StoryPost post, CancellationToken ct = default)
    {
        var duplicate = post.Images.GroupBy(i => i.FileName).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
            throw new ArgumentException($"Beitrag {post.Key}: Dateiname {duplicate.Key} kommt mehrfach vor.", nameof(post));

        string? token = null;
        foreach (var image in post.Images)
        {
            var key = PublishLedger.KeyFor(post.Key, image);
            if (await ledger.ContainsAsync(key, ct))
            {
                log($"Bereits auf Instagram, übersprungen: {key}");
                continue;
            }

            token ??= await accessToken(ct);
            await PublishImageAsync(image, token, ct);
            await RecordAsync(key);
        }
    }

    /// <summary>
    /// Nach dem Veröffentlichen nie abbrechen und kurz wiederholen. Scheitert das Speichern endgültig, ist das nur
    /// eine Warnung: Der Beitrag muss trotzdem als veröffentlicht gelten, damit der Job <c>posted.json</c> schreibt
    /// und der nächste Lauf ihn nicht doppelt postet. Der Eintrag bleibt im Speicher und geht mit dem nächsten mit.
    /// </summary>
    private async Task RecordAsync(string key)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await ledger.AddAsync(key, CancellationToken.None);
                return;
            }
            catch (Exception e) when (attempt < LedgerAttempts)
            {
                log($"{PublishLedger.ObjectName} nicht gespeichert (Versuch {attempt}/{LedgerAttempts}): {e.Message}");
                await _delay(TimeSpan.FromSeconds(2), CancellationToken.None);
            }
            catch (Exception e)
            {
                log($"Warnung: {key} ist veröffentlicht, aber nicht in {PublishLedger.ObjectName} vermerkt: {e.Message}");
                return;
            }
        }
    }

    private async Task PublishImageAsync(RenderedStory image, string token, CancellationToken ct)
    {
        var hosted = await media.PutAsync(image.FileName, image.Jpeg, ct);
        try
        {
            var containerId = await PostAsync(image, $"{api.UserId}/media", token, ct,
                ("image_url", hosted.Url.ToString()), ("media_type", "STORIES"));
            await WaitUntilFinishedAsync(image, containerId, token, ct);
            ct.ThrowIfCancellationRequested();
            await PublishContainerAsync(image, containerId, token);
        }
        finally
        {
            try
            {
                await media.DeleteAsync(hosted, CancellationToken.None);
            }
            catch (Exception e)
            {
                log($"Warnung: Bild {hosted.ObjectName} nicht gelöscht: {e.Message}");
            }
        }
    }

    /// <summary>
    /// Ab hier nicht mehr abbrechbar. Ein Fehler (Timeout, HTTP 5xx, Verbindungsabbruch) heißt nicht, dass das Bild
    /// nicht online ist. Deshalb erst den Container fragen; nur wenn er nicht <c>PUBLISHED</c> ist, gilt es als Fehler.
    /// </summary>
    private async Task PublishContainerAsync(RenderedStory image, string containerId, string token)
    {
        try
        {
            await PostAsync(image, $"{api.UserId}/media_publish", token, CancellationToken.None, ("creation_id", containerId));
        }
        catch (UploadFailedException e)
        {
            log($"Veröffentlichen von {image.FileName} unklar, prüfe den Status: {e.Message}");
            if (!await IsPublishedAsync(image, containerId, token)) throw;
            log($"{image.FileName} ist trotz Fehlermeldung veröffentlicht.");
        }
    }

    private async Task<bool> IsPublishedAsync(RenderedStory image, string containerId, string token)
    {
        for (var check = 1; check <= PublishedChecks; check++)
        {
            await _delay(StatusInterval, CancellationToken.None);
            try
            {
                var status = await GetStatusAsync(image, containerId, token, CancellationToken.None);
                log($"Container-Status von {image.FileName}: {status}");
                if (status == "PUBLISHED") return true;
            }
            catch (UploadFailedException e)
            {
                log($"Statusabfrage fehlgeschlagen: {e.Message}");
            }
        }
        return false;
    }

    private async Task WaitUntilFinishedAsync(RenderedStory image, string containerId, string token, CancellationToken ct)
    {
        for (var check = 1; check <= MaxStatusChecks; check++)
        {
            var status = await GetStatusAsync(image, containerId, token, ct);
            switch (status)
            {
                case "FINISHED":
                    return;
                case "ERROR" or "EXPIRED":
                    throw new UploadFailedException($"Instagram hat {image.FileName} nicht angenommen: Container-Status {status}");
            }
            if (check < MaxStatusChecks) await _delay(StatusInterval, ct);
        }
        throw new UploadFailedException($"Instagram hat {image.FileName} nicht rechtzeitig verarbeitet (Container {containerId}).");
    }

    private async Task<string?> GetStatusAsync(RenderedStory image, string containerId, string token, CancellationToken ct)
    {
        var url = $"{api.BaseUrl}/{containerId}?fields=status_code&access_token={Uri.EscapeDataString(token)}";
        using var response = await SendAsync(image, () => new HttpRequestMessage(HttpMethod.Get, url), ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw Failure(image, response, body);
        using var doc = Parse(image, body);
        return doc.RootElement.TryGetProperty("status_code", out var s) ? s.GetString() : null;
    }

    /// <summary>POST mit Formularfeldern; das Token steht im Body, damit es nie in einer geloggten URL auftaucht.</summary>
    private async Task<string> PostAsync(RenderedStory image, string path, string token, CancellationToken ct,
        params (string Name, string Value)[] fields)
    {
        var form = fields.Select(f => new KeyValuePair<string, string>(f.Name, f.Value))
            .Append(new KeyValuePair<string, string>("access_token", token));
        using var response = await SendAsync(image,
            () => new HttpRequestMessage(HttpMethod.Post, $"{api.BaseUrl}/{path}") { Content = new FormUrlEncodedContent(form) }, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw Failure(image, response, body);
        using var doc = Parse(image, body);
        if (doc.RootElement.TryGetProperty("id", out var id) && id.GetString() is { Length: > 0 } value)
            return value;
        throw new UploadFailedException($"Instagram-Antwort für {image.FileName} ohne id: {GraphApi.ErrorMessage(body)}");
    }

    private async Task<HttpResponseMessage> SendAsync(RenderedStory image, Func<HttpRequestMessage> request, CancellationToken ct)
    {
        using var message = request();
        try
        {
            return await http.SendAsync(message, ct);
        }
        catch (HttpRequestException ex)
        {
            // Bewusst ohne URL: Sie kann das Token enthalten.
            throw new UploadFailedException($"Instagram-Aufruf für {image.FileName} fehlgeschlagen: {ex.HttpRequestError}", ex);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new UploadFailedException($"Instagram-Aufruf für {image.FileName} fehlgeschlagen: Zeitüberschreitung", ex);
        }
    }

    private static JsonDocument Parse(RenderedStory image, string body)
    {
        try
        {
            return JsonDocument.Parse(body);
        }
        catch (JsonException)
        {
            throw new UploadFailedException($"Instagram-Antwort für {image.FileName} ist kein JSON: {GraphApi.ErrorMessage(body)}");
        }
    }

    private static UploadFailedException Failure(RenderedStory image, HttpResponseMessage response, string body) =>
        new($"Instagram-Upload von {image.FileName} fehlgeschlagen: HTTP {(int)response.StatusCode}, {GraphApi.ErrorMessage(body)}");
}

/// <param name="Host">graph.instagram.com (Instagram-Login) oder graph.facebook.com (Facebook-Login mit Seite).</param>
public sealed record InstagramApiOptions(string UserId, string Host, string Version)
{
    public const string InstagramLoginHost = "graph.instagram.com";
    public const string FacebookLoginHost = "graph.facebook.com";
    public const string DefaultVersion = "v25.0";

    public string BaseUrl => $"https://{Host}/{Version}";

    /// <summary>Nur Tokens aus Instagram-Login laufen nach 60 Tagen ab und lassen sich verlängern.</summary>
    public bool TokenRefreshable => Host == InstagramLoginHost;
}
