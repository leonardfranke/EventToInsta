using System.Net.Http.Json;
using System.Text.Json;
using EventToInsta.Domain;

namespace EventToInsta.Data
{
    public interface IGameSource
    {
        Task<IReadOnlyList<Game>> LoadGamesAsync(CancellationToken ct = default);
    }

    public interface ILogoSource
    {
        Task<byte[]?> LoadTeamLogoAsync(int teamPermanentId, CancellationToken ct = default);
    }

    public sealed class BasketballBundClient(HttpClient http, int clubId, Action<string>? log = null) : IGameSource, ILogoSource
    {
        private const int MinLogoBytes = 2000;
        private const int RosterRangeDays = 365;

        public async Task<IReadOnlyList<Game>> LoadGamesAsync(CancellationToken ct = default)
        {
            var response = await http.GetFromJsonAsync<MatchesResponse>(
                $"rest/club/id/{clubId}/actualmatches?justHome=false&rangeDays=7", ct);
            var roster = await LoadRosterAsync(ct);
            var games = GameMapper.Map(response?.Data?.Matches ?? new List<MatchDto>(), clubId, log, roster);

            var result = new List<Game>();
            foreach (var game in games)
                result.Add(game.WithPlace(await LoadPlaceAsync(game.MatchId, ct)));
            return result;
        }

        public async Task<byte[]?> LoadTeamLogoAsync(int teamPermanentId, CancellationToken ct = default)
        {
            try
            {
                using var response = await http.GetAsync($"media/team/{teamPermanentId}/logo", ct);
                if (!response.IsSuccessStatusCode)
                    return null;
                var bytes = await response.Content.ReadAsByteArrayAsync(ct);
                return bytes.Length < MinLogoBytes ? null : bytes;
            }
            catch (Exception e) when (IsTransient(e, ct))
            {
                log?.Invoke($"Warnung: Logo von Team {teamPermanentId} nicht geladen ({e.GetType().Name}: {e.Message}).");
                return null;
            }
        }

        /// <summary>
        /// Spiele der umliegenden Wochen, nur um mehrere Mannschaften einer Altersklasse zu erkennen (U16 1/U16 2).
        /// Schlägt die Abfrage fehl, wird nur aus den Spielen der Woche nummeriert.
        /// </summary>
        private async Task<IReadOnlyList<MatchDto>> LoadRosterAsync(CancellationToken ct)
        {
            try
            {
                var response = await http.GetFromJsonAsync<MatchesResponse>(
                    $"rest/club/id/{clubId}/actualmatches?justHome=false&rangeDays={RosterRangeDays}", ct);
                return response?.Data?.Matches ?? [];
            }
            catch (Exception e) when (IsTransient(e, ct))
            {
                log?.Invoke($"Warnung: Mannschaftsliste nicht geladen ({e.GetType().Name}: {e.Message}); "
                    + "Mannschaftsnummern nur aus den Spielen dieser Woche.");
                return [];
            }
        }

        private async Task<string?> LoadPlaceAsync(int matchId, CancellationToken ct)
        {
            try
            {
                var info = await http.GetFromJsonAsync<MatchInfoResponse>($"rest/match/id/{matchId}/matchInfo", ct);
                return info?.Data?.MatchInfo?.Spielfeld?.Ort;
            }
            catch (Exception e) when (IsTransient(e, ct))
            {
                log?.Invoke($"Warnung: Spielort für Spiel {matchId} nicht geladen ({e.GetType().Name}: {e.Message}).");
                return null;
            }
        }

        /// <summary>
        /// Fehler einer einzelnen Zusatzabfrage, die den Lauf nicht abbrechen dürfen: Netzwerk, ungültiges JSON,
        /// falscher Content-Type und HttpClient-Timeout (TaskCanceledException ohne Abbruch durch den Aufrufer).
        /// </summary>
        private static bool IsTransient(Exception e, CancellationToken ct) =>
            e is HttpRequestException or JsonException or NotSupportedException
            || (e is OperationCanceledException && !ct.IsCancellationRequested);
    }
}
