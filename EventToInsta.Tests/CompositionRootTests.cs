namespace EventToInsta.Tests;

public class CompositionRootTests
{
    private static AppConfig Config(params (string Key, string Value)[] vars) =>
        AppConfig.FromEnvironment(key => vars.FirstOrDefault(v => v.Key == key).Value);

    [Fact]
    public void Build_SampleWithoutDryRun_Throws()
    {
        var e = Assert.Throws<ArgumentException>(() =>
            CompositionRoot.Build(Config(),
                new RunOptions("preview", DryRun: false, Sample: true, Now: null), _ => { }));

        Assert.Contains("--sample", e.Message);
    }

    [Fact]
    public void Build_RequireStateBucketWithoutBucket_Throws()
    {
        var e = Assert.Throws<InvalidOperationException>(() =>
            CompositionRoot.Build(Config(),
                new RunOptions("results", DryRun: false, Sample: false, Now: null), _ => { }, requireStateBucket: true));

        Assert.Contains("STATE_BUCKET ist nicht gesetzt", e.Message);
    }

    [Fact]
    public void Build_WithoutDryRun_NamesMissingVariables()
    {
        var e = Assert.Throws<InvalidOperationException>(() =>
            CompositionRoot.Build(Config(("INSTAGRAM_USER_ID", "1784")),
                new RunOptions("preview", DryRun: false, Sample: false, Now: null), _ => { }));

        Assert.Contains("INSTAGRAM_ACCESS_TOKEN", e.Message);
        Assert.Contains("MEDIA_BUCKET", e.Message);
        Assert.DoesNotContain("INSTAGRAM_USER_ID", e.Message);
    }

    [Fact]
    public void Build_InstagramSettingsComplete_Succeeds()
    {
        var run = CompositionRoot.Build(
            Config(("INSTAGRAM_USER_ID", "1784"), ("INSTAGRAM_ACCESS_TOKEN", "tok"), ("MEDIA_BUCKET", "m")),
            new RunOptions("preview", DryRun: false, Sample: false, Now: null), _ => { });

        Assert.NotNull(run);
    }

    [Fact]
    public void Build_DryRun_NeedsNoInstagramSettings()
    {
        var run = CompositionRoot.Build(Config(),
            new RunOptions("preview", DryRun: true, Sample: true, Now: null), _ => { });

        Assert.NotNull(run);
    }
}
