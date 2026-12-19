namespace EventToInsta.Tests;

public class AppConfigTests
{
    private static Func<string, string?> Env(params (string Key, string Value)[] vars) =>
        key => vars.FirstOrDefault(v => v.Key == key).Value;

    [Fact]
    public void FromEnvironment_Defaults()
    {
        var cfg = AppConfig.FromEnvironment(Env());

        Assert.Equal(621, cfg.ClubId);
        Assert.Null(cfg.StateBucket);
        Assert.Equal("Böhnke.png", cfg.Sponsors["U8"]);
        Assert.Equal("Böhnke.png", cfg.Sponsors["U10"]);
        Assert.Equal("Alupor.png", cfg.Sponsors["U12"]);
        Assert.Equal("Alupor.png", cfg.Sponsors["U14"]);
        Assert.Equal("Stockmeyer.webp", cfg.Sponsors["U16 1"]);
        Assert.Equal("Hilgo.png", cfg.Sponsors["U16 2"]);
        Assert.Equal("Böhnke.png", cfg.Sponsors["U18"]);
        Assert.Equal("Böhnke.png", cfg.Sponsors["U20"]);
        Assert.Equal(8, cfg.Sponsors.Count);
    }

    [Fact]
    public void FromEnvironment_ReadsAllVariables()
    {
        var cfg = AppConfig.FromEnvironment(Env(
            ("CLUB_ID", "42"), ("STATE_BUCKET", "bucket")));

        Assert.Equal(42, cfg.ClubId);
        Assert.Equal("bucket", cfg.StateBucket);
    }

    [Fact]
    public void FromEnvironment_EmptyValuesCountAsUnset()
    {
        var cfg = AppConfig.FromEnvironment(Env(("INSTAGRAM_ACCESS_TOKEN", " "), ("STATE_BUCKET", ""), ("CLUB_ID", "")));

        Assert.Null(cfg.Instagram.AccessToken);
        Assert.Null(cfg.StateBucket);
        Assert.Equal(621, cfg.ClubId);
    }

    [Fact]
    public void FromEnvironment_SponsorsOverride()
    {
        var cfg = AppConfig.FromEnvironment(Env(("SPONSORS", " U10 = Hilgo.png ; U14=Neu.png ")));

        Assert.Equal(2, cfg.Sponsors.Count);
        Assert.Equal("Hilgo.png", cfg.Sponsors["U10"]);
        Assert.Equal("Neu.png", cfg.Sponsors["U14"]);
        Assert.False(cfg.Sponsors.ContainsKey("U12"));
    }

    [Fact]
    public void FromEnvironment_InvalidSponsorEntry_Throws()
    {
        var e = Assert.Throws<ArgumentException>(() => AppConfig.FromEnvironment(Env(("SPONSORS", "U12=Böhnke.png;Kaputt"))));
        Assert.Contains("SPONSORS", e.Message);
    }

    [Fact]
    public void FromEnvironment_InvalidClubId_Throws()
    {
        var e = Assert.Throws<ArgumentException>(() => AppConfig.FromEnvironment(Env(("CLUB_ID", "abc"))));
        Assert.Contains("CLUB_ID", e.Message);
    }

    [Fact]
    public void FromEnvironment_InstagramDefaults()
    {
        var cfg = AppConfig.FromEnvironment(Env());

        Assert.Equal("graph.instagram.com", cfg.Instagram.ApiHost);
        Assert.Equal("v25.0", cfg.Instagram.ApiVersion);
        Assert.Null(cfg.Instagram.AccessToken);
    }

    [Fact]
    public void FromEnvironment_ReadsInstagramVariables()
    {
        var cfg = AppConfig.FromEnvironment(Env(
            ("INSTAGRAM_USER_ID", "1784"), ("INSTAGRAM_ACCESS_TOKEN", "tok"),
            ("MEDIA_BUCKET", "media"), ("INSTAGRAM_API_HOST", "graph.facebook.com"), ("INSTAGRAM_API_VERSION", "v26.0")));

        Assert.Equal(new InstagramConfig("1784", "tok", "media", "graph.facebook.com", "v26.0"), cfg.Instagram);
    }

    [Fact]
    public void FromEnvironment_InvalidInstagramHost_Throws()
    {
        var e = Assert.Throws<ArgumentException>(() => AppConfig.FromEnvironment(Env(("INSTAGRAM_API_HOST", "example.com"))));
        Assert.Contains("INSTAGRAM_API_HOST", e.Message);
    }
}
