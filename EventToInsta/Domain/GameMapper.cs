using System.Globalization;
using System.Text.RegularExpressions;
using EventToInsta.Data;

namespace EventToInsta.Domain
{
    public static class GameMapper
    {
        private static readonly Regex AkSuffix = new(@"\(ak\)", RegexOptions.IgnoreCase);
        private static readonly Regex TeamSuffix = new(@"\s(I{1,3}|IV|V|[1-9])$");

        /// <param name="roster">
        /// Spiele aus einem längeren Zeitraum, nur um zu erkennen, welche Altersklassen mehrere eigene Mannschaften haben
        /// (sonst hieße die erste U16 in einer Woche ohne Spiel der zweiten nur „U16“).
        /// </param>
        public static IReadOnlyList<Game> Map(
            IEnumerable<MatchDto> matches, int clubId, Action<string>? warn = null, IEnumerable<MatchDto>? roster = null)
        {
            var matchList = matches.ToList();
            var games = new List<Game>();
            foreach (var m in matchList)
            {
                if (m.Abgesagt || m.Verzicht || m.HomeTeam == null || m.GuestTeam == null
                    || m.HomeTeam.Verzicht || m.GuestTeam.Verzicht)
                    continue;

                if (!DateTime.TryParseExact($"{m.KickoffDate} {m.KickoffTime}", "yyyy-MM-dd HH:mm",
                        CultureInfo.InvariantCulture, DateTimeStyles.None, out var kickoff))
                {
                    warn?.Invoke($"Spiel {m.MatchId}: Anpfiff nicht lesbar ({m.KickoffDate} {m.KickoffTime})");
                    continue;
                }
                if (kickoff.Hour < 7)
                    continue;

                if (m.HomeTeam.ClubId == clubId && m.GuestTeam.ClubId == clubId)
                {
                    warn?.Invoke($"Spiel {m.MatchId}: vereinsinternes Spiel wird übersprungen");
                    continue;
                }
                if (m.HomeTeam.ClubId != clubId && m.GuestTeam.ClubId != clubId)
                    continue;

                games.Add(new Game(
                    m.MatchId,
                    m.LigaData?.AkName ?? "",
                    m.LigaData?.SkName ?? "",
                    kickoff,
                    MapTeam(m.HomeTeam),
                    MapTeam(m.GuestTeam),
                    null,
                    Score.Parse(m.Result),
                    clubId));
            }
            return WithTeamNumbers(games, OwnTeamsPerAge(matchList.Concat(roster ?? []), clubId));
        }

        /// <summary>Anzahl eigener Mannschaften je Altersklasse, auch aus abgesagten Spielen.</summary>
        private static Dictionary<string, int> OwnTeamsPerAge(IEnumerable<MatchDto> matches, int clubId) =>
            matches
                .SelectMany(m => new[] { m.HomeTeam, m.GuestTeam }
                    .Where(t => t != null && t.ClubId == clubId)
                    .Select(t => (Age: m.LigaData?.AkName ?? "", t!.TeamPermanentId)))
                .Distinct()
                .GroupBy(x => x.Age)
                .ToDictionary(grp => grp.Key, grp => grp.Count());

        /// <summary>
        /// Nummeriert eigene Mannschaften einer Altersklasse: „SV Bad Laer II“ wird 2, die Mannschaft ohne Zusatz 1 –
        /// aber nur, wenn es eine weitere eigene Mannschaft derselben Altersklasse gibt.
        /// </summary>
        private static IReadOnlyList<Game> WithTeamNumbers(List<Game> games, Dictionary<string, int> teamsPerAge)
        {
            return games.Select(g =>
            {
                var number = TeamNumberFromName(g.Us.Name);
                if (number == null && teamsPerAge.GetValueOrDefault(g.AgeClass) > 1)
                    number = 1;
                return g with { TeamNumber = number };
            }).ToList();
        }

        private static int? TeamNumberFromName(string name)
        {
            var match = TeamSuffix.Match(name);
            if (!match.Success) return null;
            var suffix = match.Groups[1].Value;
            return suffix switch
            {
                "I" => 1,
                "II" => 2,
                "III" => 3,
                "IV" => 4,
                "V" => 5,
                _ => int.Parse(suffix, CultureInfo.InvariantCulture),
            };
        }

        private static Team MapTeam(TeamDto t) =>
            new(t.TeamPermanentId, Clean(t.TeamName), Clean(t.TeamNameSmall), t.ClubId);

        private static string Clean(string? name) => AkSuffix.Replace(name ?? "", "").Trim();
    }
}
