using EventToInsta.Domain;

namespace EventToInsta.Planning;

public static class PreviewPlanner
{
    public static IReadOnlyList<StoryRequest> Plan(IReadOnlyList<Game> games, DateOnly today, int maxCardsPerImage)
    {
        var daysToSunday = ((int)DayOfWeek.Sunday - (int)today.DayOfWeek + 7) % 7;
        var weekEnd = today.AddDays(daysToSunday);

        var inWindow = games
            .Where(g =>
            {
                var d = DateOnly.FromDateTime(g.Kickoff);
                return d >= today && d <= weekEnd;
            })
            .OrderBy(g => g.Kickoff).ThenBy(g => g.MatchId)
            .ToList();

        var plan = new List<StoryRequest>();
        var herren = inWindow.Where(g => g.IsHerren).ToList();
        plan.AddRange(herren.Where(g => g.IsHome).Select(g => new HerrenPreview(g)));
        plan.AddRange(herren.Where(g => !g.IsHome).Select(g => new HerrenPreview(g)));

        // Jugend: Heim und Auswärts gemeinsam, nach Anpfiff sortiert („vs“ bzw. „@ … in Ort“ auf der Karte).
        var jugend = inWindow.Where(g => !g.IsHerren).ToList();
        if (jugend.Count == 0)
            return plan;

        var (from, to) = JugendDateRange(jugend, today, weekEnd);
        var parts = Chunker.SplitEvenly(jugend, maxCardsPerImage);
        for (var i = 0; i < parts.Count; i++)
            plan.Add(new JugendPreview(from, to, parts[i], i + 1, parts.Count));
        return plan;
    }

    /// <summary>
    /// Vom ersten bis zum letzten Spiel aller Teile, aber immer mit dem ganzen Wochenende (Samstag und Sonntag,
    /// soweit nicht schon vorbei).
    /// </summary>
    private static (DateOnly From, DateOnly To) JugendDateRange(IReadOnlyList<Game> jugend, DateOnly today, DateOnly sunday)
    {
        var saturday = sunday.AddDays(-1);
        var first = DateOnly.FromDateTime(jugend[0].Kickoff);
        var last = DateOnly.FromDateTime(jugend[^1].Kickoff);
        var from = first < saturday ? first : saturday < today ? today : saturday;
        var to = last > sunday ? last : sunday;
        return (from, to);
    }
}
