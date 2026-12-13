using System.Globalization;

namespace EventToInsta;

public record AppConfig(
    int ClubId,
    string? UploadPostApiKey,
    string UploadPostUser,
    string? StateBucket,
    IReadOnlyDictionary<string, string> Sponsors,
    string Publisher = AppConfig.UploadPostPublisher,
    InstagramConfig? Instagram = null)
{
    public const string UploadPostPublisher = "upload-post";
    public const string InstagramPublisher = "instagram";
    public static readonly IReadOnlyList<string> Publishers = [UploadPostPublisher, InstagramPublisher];

    public const int DefaultClubId = 621;
    public const string DefaultUploadPostUser = "Dachse";
    public const string DefaultSponsors = "U8=Böhnke.png;U10=Böhnke.png;U12=Alupor.png;U14=Alupor.png;U16 1=Stockmeyer.webp;U16 2=Hilgo.png;U18=Böhnke.png;U20=Böhnke.png";

    /// <summary>Liest die Umgebungsvariablen; leere Werte gelten als nicht gesetzt.</summary>
    public static AppConfig FromEnvironment(Func<string, string?> getEnv)
    {
        string? Get(string key) => getEnv(key) is { } v && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;

        var clubIdText = Get("CLUB_ID");
        var clubId = DefaultClubId;
        if (clubIdText is not null && !int.TryParse(clubIdText, NumberStyles.None, CultureInfo.InvariantCulture, out clubId))
            throw new ArgumentException($"CLUB_ID ist keine gültige Zahl: \"{clubIdText}\"");

        var publisher = Get("PUBLISHER")?.ToLowerInvariant() ?? UploadPostPublisher;
        if (!Publishers.Contains(publisher))
            throw new ArgumentException($"PUBLISHER ungültig: \"{publisher}\" (erlaubt: {string.Join(", ", Publishers)})");

        var host = Get("INSTAGRAM_API_HOST") ?? Publishing.Instagram.InstagramApiOptions.InstagramLoginHost;
        if (host is not (Publishing.Instagram.InstagramApiOptions.InstagramLoginHost or Publishing.Instagram.InstagramApiOptions.FacebookLoginHost))
            throw new ArgumentException($"INSTAGRAM_API_HOST ungültig: \"{host}\"");

        return new AppConfig(
            clubId,
            Get("UPLOAD_POST_API_KEY"),
            Get("UPLOAD_POST_USER") ?? DefaultUploadPostUser,
            Get("STATE_BUCKET"),
            ParseSponsors(Get("SPONSORS") ?? DefaultSponsors),
            publisher,
            new InstagramConfig(
                Get("INSTAGRAM_USER_ID"),
                Get("INSTAGRAM_ACCESS_TOKEN"),
                Get("MEDIA_BUCKET"),
                host,
                Get("INSTAGRAM_API_VERSION") ?? Publishing.Instagram.InstagramApiOptions.DefaultVersion));
    }

    /// <summary>
    /// Format <c>AK=Datei;AK=Datei</c>. Bei mehreren Mannschaften einer Altersklasse auch <c>U16 1=Datei;U16 2=Datei</c>;
    /// ein Eintrag nur mit Altersklasse gilt für jede ihrer Mannschaften ohne eigenen Eintrag.
    /// </summary>
    private static IReadOnlyDictionary<string, string> ParseSponsors(string value)
    {
        var result = new Dictionary<string, string>();
        foreach (var entry in value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = entry.Split('=', StringSplitOptions.TrimEntries);
            if (parts.Length != 2 || parts[0].Length == 0 || parts[1].Length == 0)
                throw new ArgumentException($"SPONSORS-Eintrag ungültig (erwartet AK=Datei): \"{entry}\"");
            result[parts[0]] = parts[1];
        }
        return result;
    }
}

/// <summary>Einstellungen für <c>PUBLISHER=instagram</c>; geprüft wird erst beim Aufbau des Laufs.</summary>
public record InstagramConfig(string? UserId, string? AccessToken, string? MediaBucket, string ApiHost, string ApiVersion);
