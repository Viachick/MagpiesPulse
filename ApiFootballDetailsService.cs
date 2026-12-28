using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;

namespace MagpiesPulse;

public class ApiFootballDetailsService(
	HttpClient httpClient,
	IMemoryCache cache,
	ILogger<ApiFootballDetailsService> logger)
{
	private const string NewcastleEspnTeamId = "361";

	private static HttpRequestMessage CreateEspnRequest(string relativePath)
	{
		string host = string.Join(".", "site", "api", "espn", "com");
		var ub = new UriBuilder("https", host)
		{
			Path = $"/apis/site/v2/sports/soccer/{relativePath.Split('?')[0]}",
			Query = relativePath.Contains('?') ? relativePath.Split('?')[1] : string.Empty
		};

		var req = new HttpRequestMessage(HttpMethod.Get, ub.Uri);
		req.Headers.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36");
		req.Headers.Add("Accept", "application/json");
		return req;
	}

	private async Task<(string League, string EventId)?> FindEspnEventAsync(DateTime utcDate, CancellationToken ct)
	{
		string cacheKey = $"espn_event_v3_{utcDate:yyyyMMdd}";
		if (cache.TryGetValue(cacheKey, out string? cachedValue) && !string.IsNullOrEmpty(cachedValue))
		{
			var parts = cachedValue.Split('|');
			if (parts.Length == 2) return (parts[0], parts[1]);
		}

		string[] leagues = ["eng.1", "eng.league_cup", "eng.fa", "uefa.champions"];
		string dateRange = $"{utcDate.AddDays(-1):yyyyMMdd}-{utcDate.AddDays(1):yyyyMMdd}";

		foreach (var league in leagues)
		{
			using var req = CreateEspnRequest($"{league}/scoreboard?dates={dateRange}");
			using var res = await httpClient.SendAsync(req, ct);
			if (!res.IsSuccessStatusCode)
			{
				logger.LogWarning("ESPN scoreboard status {Status} for {League}", res.StatusCode, league);
				continue;
			}

			using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
			if (!doc.RootElement.TryGetProperty("events", out var events)) continue;

			foreach (var ev in events.EnumerateArray())
			{
				string name = ev.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? "" : "";
				if (name.Contains("Newcastle", StringComparison.OrdinalIgnoreCase))
				{
					string eventId = ev.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
					if (!string.IsNullOrEmpty(eventId))
					{
						cache.Set(cacheKey, $"{league}|{eventId}", TimeSpan.FromHours(6));
						return (league, eventId);
					}
				}
			}
		}

		return null;
	}

	public async Task<string?> GetStartingLineupsSummaryAsync(DateTime matchUtcDate, string lang = "ru", CancellationToken ct = default)
	{
		try
		{
			var found = await FindEspnEventAsync(matchUtcDate, ct);
			if (found is null) return null;

			string cacheKey = $"espn_lineups_v3_{found.Value.EventId}_{lang}";
			if (cache.TryGetValue(cacheKey, out string? cachedLineups))
				return cachedLineups;

			using var req = CreateEspnRequest($"{found.Value.League}/summary?event={found.Value.EventId}");
			using var res = await httpClient.SendAsync(req, ct);
			if (!res.IsSuccessStatusCode) return null;

			using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
			if (!doc.RootElement.TryGetProperty("rosters", out var rosters) || rosters.GetArrayLength() < 2)
				return null;

			var sb = new StringBuilder();
			bool hasAnyStarters = false;

			foreach (var teamRoster in rosters.EnumerateArray())
			{
				string teamName = teamRoster.GetProperty("team").GetProperty("displayName").GetString() ?? "Team";
				string formation = teamRoster.TryGetProperty("formation", out var fEl) ? fEl.GetString() ?? "" : "";
				string formTag = string.IsNullOrWhiteSpace(formation) ? "" : $" ({formation})";
				string marker = teamName.Contains("Newcastle", StringComparison.OrdinalIgnoreCase) ? "⚫⚪ " : "🆚 ";

				var starters = new List<string>();
				if (teamRoster.TryGetProperty("roster", out var players))
				{
					foreach (var p in players.EnumerateArray())
					{
						if (p.TryGetProperty("starter", out var stEl) && stEl.GetBoolean())
						{
							string pName = p.GetProperty("athlete").GetProperty("shortName").GetString() ?? "";
							string jersey = p.TryGetProperty("jersey", out var jEl) ? $"#{jEl.GetString()}" : "";
							starters.Add($"{pName} ({jersey})".Replace(" ()", ""));
						}
					}
				}

				if (starters.Count > 0)
				{
					hasAnyStarters = true;
					sb.AppendLine(lang == "en"
						? $"{marker}{teamName} — Starting XI{formTag}:"
						: $"{marker}{teamName} — Стартовый состав{formTag}:");
					sb.AppendLine(string.Join(", ", starters));
					sb.AppendLine();
				}
			}

			if (!hasAnyStarters) return null;

			var result = sb.ToString().TrimEnd();
			cache.Set(cacheKey, result, TimeSpan.FromHours(3));
			return result;
		}
		catch (Exception ex)
		{
			logger.LogWarning(ex, "Ошибка при получении составов из ESPN API.");
			return null;
		}
	}

	public async Task<string?> GetPostMatchStatsSummaryAsync(DateTime matchUtcDate, string lang = "ru", CancellationToken ct = default)
	{
		try
		{
			var found = await FindEspnEventAsync(matchUtcDate, ct);
			if (found is null) return null;

			string cacheKey = $"espn_stats_v3_{found.Value.EventId}_{lang}";
			if (cache.TryGetValue(cacheKey, out string? cachedStats))
				return cachedStats;

			using var req = CreateEspnRequest($"{found.Value.League}/summary?event={found.Value.EventId}");
			using var res = await httpClient.SendAsync(req, ct);
			if (!res.IsSuccessStatusCode) return null;

			using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
			var sb = new StringBuilder();

			if (doc.RootElement.TryGetProperty("keyEvents", out var keyEvents))
			{
				var goals = new List<string>();
				foreach (var ev in keyEvents.EnumerateArray())
				{
					string typeText = ev.TryGetProperty("type", out var tEl) && tEl.TryGetProperty("text", out var txt)
						? txt.GetString() ?? "" : "";

					if (typeText.Contains("Goal", StringComparison.OrdinalIgnoreCase))
					{
						string clock = ev.TryGetProperty("clock", out var cEl) && cEl.TryGetProperty("displayValue", out var dv)
							? dv.GetString() ?? "" : "";
						string shortText = ev.TryGetProperty("shortText", out var sEl) ? sEl.GetString() ?? typeText : typeText;
						goals.Add($"• {clock} — {shortText}");
					}
				}

				if (goals.Count > 0)
				{
					sb.AppendLine(lang == "en" ? "⚽ Goalscorers:" : "⚽ Авторы голов:");
					foreach (var g in goals) sb.AppendLine(g);
					sb.AppendLine();
				}
			}

			if (doc.RootElement.TryGetProperty("boxscore", out var boxscore)
				&& boxscore.TryGetProperty("teams", out var teams)
				&& teams.GetArrayLength() == 2)
			{
				string homeName = teams[0].GetProperty("team").GetProperty("shortDisplayName").GetString() ?? "Home";
				string awayName = teams[1].GetProperty("team").GetProperty("shortDisplayName").GetString() ?? "Away";

				string GetStat(JsonElement teamEl, string statName)
				{
					if (!teamEl.TryGetProperty("statistics", out var stats)) return "-";
					foreach (var s in stats.EnumerateArray())
					{
						if (s.GetProperty("name").GetString() == statName)
							return s.GetProperty("displayValue").GetString() ?? "-";
					}
					return "-";
				}

				string homePoss = GetStat(teams[0], "possessionPct");
				string awayPoss = GetStat(teams[1], "possessionPct");
				string homeShots = GetStat(teams[0], "totalShots");
				string awayShots = GetStat(teams[1], "totalShots");
				string homeOnTarget = GetStat(teams[0], "shotsOnTarget");
				string awayOnTarget = GetStat(teams[1], "shotsOnTarget");
				string homeCorners = GetStat(teams[0], "wonCorners");
				string awayCorners = GetStat(teams[1], "wonCorners");

				if (homePoss != "-" || homeShots != "-")
				{
					sb.AppendLine(lang == "en" ? $"📊 Match Stats ({homeName} vs {awayName}):" : $"📊 Статистика матча ({homeName} — {awayName}):");
					sb.AppendLine(lang == "en"
						? $"• Possession: {homePoss}% vs {awayPoss}%"
						: $"• Владение мячом: {homePoss}% — {awayPoss}%");
					sb.AppendLine(lang == "en"
						? $"• Shots (On Target): {homeShots} ({homeOnTarget}) vs {awayShots} ({awayOnTarget})"
						: $"• Удары (в створ): {homeShots} ({homeOnTarget}) — {awayShots} ({awayOnTarget})");
					sb.AppendLine(lang == "en"
						? $"• Corners: {homeCorners} vs {awayCorners}"
						: $"• Угловые: {homeCorners} — {awayCorners}");
				}
			}

			var result = sb.ToString().TrimEnd();
			if (!string.IsNullOrWhiteSpace(result))
				cache.Set(cacheKey, result, TimeSpan.FromHours(6));

			return string.IsNullOrWhiteSpace(result) ? null : result;
		}
		catch (Exception ex)
		{
			logger.LogWarning(ex, "Ошибка при получении статистики из ESPN API.");
			return null;
		}
	}
}
