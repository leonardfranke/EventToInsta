using EventToInsta.Domain;
using EventToInsta.Planning;

namespace EventToInsta.Tests.Planning;

public class PreviewPlannerTests
{
    // Mittwoch 18.11.2026, Wochenende ist Sonntag 22.11.2026.
    private static readonly DateOnly Today = new(2026, 11, 18);
    private static DateTime At(int day, int hour = 12) => new(2026, 11, day, hour, 0, 0);

    [Fact]
    public void Preview_HerrenHomeThenAway_JugendHomeAndAwayTogetherByKickoff()
    {
        var games = new[]
        {
            GameFactory.Make(5, At(21), home: false),
            GameFactory.Make(4, At(20), home: true),
            GameFactory.Make(3, At(19), herren: true, home: false),
            GameFactory.Make(2, At(21, 10), herren: true, home: true),
            GameFactory.Make(1, At(20, 10), home: true),
        };
        var plan = PreviewPlanner.Plan(games, Today, 6);
        Assert.Equal(3, plan.Count);
        Assert.Equal("herren-preview-2.jpg", Assert.IsType<HerrenPreview>(plan[0]).FileName);
        Assert.Equal("herren-preview-3.jpg", Assert.IsType<HerrenPreview>(plan[1]).FileName);
        var j = Assert.IsType<JugendPreview>(plan[2]);
        Assert.Matches(@"^jugend-preview-1-[0-9a-f]{8}\.jpg$", j.FileName);
        // Heim (1, 4) und Auswärts (5) in einer Liste, nach Anpfiff sortiert
        Assert.Equal(new[] { 1, 4, 5 }, j.Games.Select(g => g.MatchId).ToArray());
        // Erstes Spiel Freitag 20.11., Wochenende bis Sonntag 22.11.
        Assert.Equal(new DateOnly(2026, 11, 20), j.From);
        Assert.Equal(new DateOnly(2026, 11, 22), j.To);
    }

    [Theory]
    [InlineData(new[] { 21, 22 }, 21, 22)]  // nur Wochenende
    [InlineData(new[] { 21 }, 21, 22)]      // nur Samstag: Sonntag bleibt im Datum
    [InlineData(new[] { 22 }, 21, 22)]      // nur Sonntag: Samstag bleibt im Datum
    [InlineData(new[] { 19, 21 }, 19, 22)]  // Donnerstag bis Wochenende
    public void Preview_JugendDateRange_FirstToLastGameAtLeastWeekend(int[] days, int from, int to)
    {
        var games = days.Select((d, i) => GameFactory.Make(i + 1, At(d))).ToArray();

        var j = Assert.IsType<JugendPreview>(Assert.Single(PreviewPlanner.Plan(games, Today, 6)));

        Assert.Equal(new DateOnly(2026, 11, from), j.From);
        Assert.Equal(new DateOnly(2026, 11, to), j.To);
    }

    [Fact]
    public void Preview_JugendDateRange_SameForAllParts()
    {
        var games = new[] { GameFactory.Make(1, At(20)), GameFactory.Make(2, At(21)), GameFactory.Make(3, At(22)) };

        var parts = PreviewPlanner.Plan(games, Today, 1).Cast<JugendPreview>().ToList();

        Assert.Equal(3, parts.Count);
        Assert.All(parts, p => Assert.Equal((new DateOnly(2026, 11, 20), new DateOnly(2026, 11, 22)), (p.From, p.To)));
    }

    [Fact]
    public void Preview_OnSunday_JugendDateIsJustSunday()
    {
        var sunday = new DateOnly(2026, 11, 22);

        var j = Assert.IsType<JugendPreview>(Assert.Single(PreviewPlanner.Plan([GameFactory.Make(1, At(22))], sunday, 6)));

        Assert.Equal((sunday, sunday), (j.From, j.To));
    }

    [Fact]
    public void Preview_IgnoresGamesOutsideWeek()
    {
        var games = new[]
        {
            GameFactory.Make(1, At(23), herren: true),
            GameFactory.Make(2, At(18, 8), herren: true),
            GameFactory.Make(3, At(17), herren: true),
            GameFactory.Make(4, At(22, 23), herren: true),
        };
        var plan = PreviewPlanner.Plan(games, Today, 6);
        Assert.Equal(new[] { "herren-preview-2.jpg", "herren-preview-4.jpg" }, plan.Select(p => p.FileName).ToArray());
    }

    [Fact]
    public void Preview_SundayWindowIsJustToday()
    {
        var games = new[] { GameFactory.Make(1, At(22), herren: true), GameFactory.Make(2, At(23), herren: true) };
        var plan = PreviewPlanner.Plan(games, new DateOnly(2026, 11, 22), 6);
        Assert.Single(plan);
    }

    [Fact]
    public void Preview_EmptyGroupsProduceNoRequest()
    {
        var plan = PreviewPlanner.Plan(new[] { GameFactory.Make(1, At(20)) }, Today, 6);
        Assert.IsType<JugendPreview>(Assert.Single(plan));
    }

    [Fact]
    public void Preview_SevenJugendHomeAndAway_TwoPartsFourAndThree()
    {
        var games = Enumerable.Range(1, 7).Select(i => GameFactory.Make(i, At(20, 8 + i), home: i % 2 == 0)).ToArray();
        var plan = PreviewPlanner.Plan(games, Today, 6).Cast<JugendPreview>().ToArray();
        Assert.Equal(2, plan.Length);
        Assert.Equal(new[] { 4, 3 }, plan.Select(p => p.Games.Count).ToArray());
        Assert.Equal(new[] { 1, 2 }, plan.Select(p => p.Part).ToArray());
        Assert.All(plan, p => Assert.Equal(2, p.PartCount));
        Assert.Equal(new[] { 1, 2, 3, 4 }, plan[0].Games.Select(g => g.MatchId).ToArray());
        Assert.Matches(@"^jugend-preview-2-[0-9a-f]{8}\.jpg$", plan[1].FileName);
    }
}
