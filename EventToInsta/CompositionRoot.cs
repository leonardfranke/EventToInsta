using EventToInsta.Data;
using EventToInsta.Jobs;
using EventToInsta.Publishing;
using EventToInsta.Publishing.Instagram;
using EventToInsta.Rendering;
using EventToInsta.State;
using EventToInsta.Time;
using Google.Cloud.Storage.V1;

namespace EventToInsta;

/// <summary>Verdrahtet die Bausteine je nach Konfiguration und Aufrufoptionen (ohne DI-Framework).</summary>
public static class CompositionRoot
{
    public const string OutputDirectory = "Output";
    private const string StateFile = "posted.json";
    private static readonly Uri BasketballBund = new("https://www.basketball-bund.net/");
    private static readonly TimeSpan UploadTimeout = TimeSpan.FromSeconds(120);

    /// <summary>
    /// Prüft die Konfiguration sofort (z. B. fehlender API-Key) und liefert den Lauf. HTTP-Clients leben nur
    /// für die Dauer eines Laufs, damit wiederholte Aufrufe der Cloud Function keine Verbindungen anhäufen.
    /// </summary>
    /// <param name="requireStateBucket">
    /// True für die Cloud Function: dort ist das Dateisystem flüchtig, ein lokaler Zustand würde bei jedem Aufruf
    /// verloren gehen und zu doppelten Beiträgen führen. Ohne STATE_BUCKET wird dann sofort abgebrochen.
    /// </param>
    public static Func<CancellationToken, Task> Build(AppConfig cfg, RunOptions opt, Action<string> log, bool requireStateBucket = false)
    {
        if (!RunOptions.Jobs.Contains(opt.Job))
            throw new ArgumentException($"Unbekannter Job: \"{opt.Job}\"");
        if (opt.Sample && !opt.DryRun)
            throw new ArgumentException("--sample ist nur zusammen mit --dry-run erlaubt (Beispieldaten dürfen nie gepostet werden).");
        if (requireStateBucket && !opt.DryRun && cfg.StateBucket is null)
            throw new InvalidOperationException("STATE_BUCKET ist nicht gesetzt. Die Cloud Function braucht den Bucket für den Zustand.");
        var useInstagram = cfg.Publisher == AppConfig.InstagramPublisher;
        if (!opt.DryRun && !useInstagram && cfg.UploadPostApiKey is null)
            throw new InvalidOperationException(
                "UPLOAD_POST_API_KEY ist nicht gesetzt. Ohne --dry-run wird der API-Key von upload-post.com benötigt.");
        if (!opt.DryRun && useInstagram)
            RequireInstagram(cfg.Instagram);

        Fonts.Register(Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts"));
        var imagesDirectory = Path.Combine(AppContext.BaseDirectory, "Images");
        IClock clock = opt.Now is { } now ? new FixedClock(now) : new SystemClock();

        return async ct =>
        {
            using var bundHttp = new HttpClient { BaseAddress = BasketballBund };
            using var uploadHttp = new HttpClient { Timeout = UploadTimeout };

            IGameSource games;
            ILogoSource logos;
            if (opt.Sample)
            {
                games = new SampleGameSource(clock, opt.Job == RunOptions.PreviewJob ? SampleSet.Week : SampleSet.Today);
                logos = new SampleLogoSource(await File.ReadAllBytesAsync(Path.Combine(imagesDirectory, "Logos", "Dachse.png"), ct));
            }
            else
            {
                var client = new BasketballBundClient(bundHttp, cfg.ClubId, log);
                games = client;
                logos = client;
            }

            // Lebt wie die HTTP-Clients genau einen Lauf; Dispose erst nach dem Job (inkl. Speichern des Zustands).
            using var storage = !opt.DryRun && (cfg.StateBucket is not null || useInstagram) ? await StorageClient.CreateAsync() : null;
            IPostedStateStore state = opt.DryRun ? new NullPostedStateStore()
                : cfg.StateBucket is not null ? new GcsPostedStateStore(storage!, cfg.StateBucket)
                : new FilePostedStateStore(StateFile);

            IStoryPublisher publisher;
            if (opt.DryRun)
            {
                ClearOutputDirectory();
                publisher = new LocalFolderPublisher(OutputDirectory);
                log($"Testlauf: nichts wird hochgeladen, Bilder landen in {Path.GetFullPath(OutputDirectory)}");
            }
            else if (useInstagram)
            {
                var ig = cfg.Instagram!;
                // Ledger und Token liegen beim Zustand: im Bucket oder lokal im Arbeitsordner.
                IBlobStore stateBlobs = cfg.StateBucket is not null ? new GcsBlobStore(storage!, cfg.StateBucket) : new FileBlobStore(".");
                var api = new InstagramApiOptions(ig.UserId!, ig.ApiHost, ig.ApiVersion);
                var tokens = new InstagramTokenStore(stateBlobs, uploadHttp, () => DateTimeOffset.UtcNow, log);
                publisher = new InstagramPublisher(
                    uploadHttp, api,
                    c => tokens.GetAsync(ig.AccessToken!, api.TokenRefreshable, c),
                    new BucketMediaHost(new GcsBlobStore(storage!, ig.MediaBucket!), ig.MediaBucket!),
                    new PublishLedger(stateBlobs, () => DateTimeOffset.UtcNow),
                    log);
            }
            else
            {
                publisher = new UploadPostPublisher(uploadHttp, cfg.UploadPostApiKey!, cfg.UploadPostUser);
            }

            var renderer = new StoryRenderer(new AssetStore(imagesDirectory, cfg.Sponsors, log), logos);

            if (opt.Job == RunOptions.PreviewJob)
                await new PreviewJob(games, renderer, publisher, state, clock, JugendStory.MaxCards, log).RunAsync(ct);
            else
                await new ResultsJob(games, renderer, publisher, state, clock, JugendStory.MaxCards, log).RunAsync(ct);
        };
    }

    private static void RequireInstagram(InstagramConfig? ig)
    {
        var missing = new List<string>();
        if (ig?.UserId is null) missing.Add("INSTAGRAM_USER_ID");
        if (ig?.AccessToken is null) missing.Add("INSTAGRAM_ACCESS_TOKEN");
        if (ig?.MediaBucket is null) missing.Add("MEDIA_BUCKET");
        if (missing.Count > 0)
            throw new InvalidOperationException(
                $"PUBLISHER=instagram, aber {string.Join(", ", missing)} nicht gesetzt.");
    }

    /// <summary>Nur Dateien, keine Unterordner: ein Testlauf zeigt genau die Bilder dieses Laufs.</summary>
    private static void ClearOutputDirectory()
    {
        if (!Directory.Exists(OutputDirectory)) return;
        foreach (var file in Directory.EnumerateFiles(OutputDirectory))
            File.Delete(file);
    }
}
