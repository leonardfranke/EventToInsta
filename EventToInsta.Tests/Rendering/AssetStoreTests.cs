using EventToInsta.Domain;
using EventToInsta.Rendering;
using SkiaSharp;

namespace EventToInsta.Tests.Rendering;

public sealed class AssetStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "assets-" + Guid.NewGuid());

    public AssetStoreTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, true);

    private void WritePng(string relative, int width = 10)
    {
        var path = Path.Combine(_dir, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var bmp = new SKBitmap(width, 10);
        using var data = SKImage.FromBitmap(bmp).Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, data.ToArray());
    }

    private AssetStore Store(Dictionary<string, string>? sponsors = null) =>
        new(_dir, sponsors ?? new Dictionary<string, string>());

    [Fact]
    public void AssetStore_UnknownAge_NoSponsor()
    {
        WritePng("Sponsoren/a.png");

        Assert.Null(Store(new() { ["U12"] = "a.png" }).SponsorLogo("U99"));
    }

    [Fact]
    public void AssetStore_ConfiguredSponsorFileMissing_NullAndWarningLogged()
    {
        var log = new List<string>();
        var store = new AssetStore(_dir, new Dictionary<string, string> { ["U12"] = "fehlt.png" }, log.Add);

        Assert.Null(store.SponsorLogo("U12"));
        Assert.Contains(log, l => l.Contains("fehlt.png") && l.Contains("U12"));
    }

    [Fact]
    public void AssetStore_KnownAge_LoadsSponsor()
    {
        WritePng("Sponsoren/a.png");

        using var logo = Store(new() { ["U12"] = "a.png" }).SponsorLogo("U12");

        Assert.NotNull(logo);
    }

    private static Game U16(int? teamNumber) =>
        new(1, "U16", "Liga", new DateTime(2026, 11, 28, 10, 0, 0), new Team(1, "SV Bad Laer", "SVBL", 621),
            new Team(2, "SC Melle", "SCM", 999), null, null, 621, teamNumber);

    [Theory]
    [InlineData(1, 11)]
    [InlineData(2, 12)]
    [InlineData(null, 11)] // erste Mannschaft, deren Nummer diese Woche nicht erkannt wurde
    public void AssetStore_TeamSponsor_PreferredOverAgeClass(int? teamNumber, int expectedWidth)
    {
        WritePng("Sponsoren/eins.png", 11);
        WritePng("Sponsoren/zwei.png", 12);
        WritePng("Sponsoren/alle.png", 13);
        var store = Store(new() { ["U16 1"] = "eins.png", ["U16 2"] = "zwei.png", ["U16"] = "alle.png" });

        using var logo = store.SponsorLogo(U16(teamNumber));

        Assert.Equal(expectedWidth, logo!.Width);
    }

    [Fact]
    public void AssetStore_NoTeamSponsor_FallsBackToAgeClass()
    {
        WritePng("Sponsoren/alle.png", 13);

        using var logo = Store(new() { ["U16"] = "alle.png" }).SponsorLogo(U16(2));

        Assert.Equal(13, logo!.Width);
    }
}
