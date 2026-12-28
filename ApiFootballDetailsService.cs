using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;

namespace MagpiesPulse;

public class ApiFootballDetailsService(
	HttpClient httpClient,
	IMemoryCache cache,
	ILogger<ApiFootballDetailsService> logger)
{
	// Находим ID матча Newcastle United в открытом ESPN API по дате (кэшируем на 4 часа)
	private async Task<string?> FindEspnEventIdAsync(DateTime utcDate, CancellationToken ct)
	{
		string dateStr = utcDate.ToString("yyyyMMdd");
		string cacheKey = $"espn_event_{dateStr}";

		if (cache.TryGetValue(cacheKey, out string? cachedId) && !string.IsNullOrEmpty(cachedId))
			return cachedId;

		// Проверяем АПЛ (eng.1), Кубок Лиги (eng.league_cup), Кубок Англии (eng.fa) и Лигу Чемпионов (uefa.champions)
		string[] leagues = ["eng.1", "eng.league_cup", "eng.fa", "uefa.champions"];

		foreach (var league in leagues)
		{
			var url = $"https://espn.com{league}/scoreboard?dates={dateStr}";
			using var res = await httpClient.GetAsync(url, ct);
			if (!res.IsSuccessStatusCode) continue;

			using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
			if (!doc.RootElement.TryGetProperty("events", out var events)) continue;

			foreach (var ev in events.EnumerateArray())
			{
				string name = ev.GetProperty("name").GetString() ?? "";
				if (name.Contains("Newcastle", StringComparison.OrdinalIgnoreCase))
				{
					string eventId = ev.GetProperty("id").GetString() ?? "";
					if (!string.IsNullOrEmpty(eventId))
					{
						cache.Set(cacheKey, eventId, TimeSpan.FromHours(4));
						return eventId;
					}
				}
			}
		}

		return null;
	}

	// 1. Получаем стартовые составы ОБЕИХ команд перед матчем
	public async Task<string?> GetStartingLineupsSummaryAsync(DateTime matchUtcDate, string lang = "ru", CancellationToken ct = default)
	{
		try
		{
			var eventId = await FindEspnEventIdAsync(matchUtcDate, ct);
			if (eventId is null) return null;

			string cacheKey = $"espn_lineups_{eventId}_{lang}";
			if (cache.TryGetValue(cacheKey, out string? cachedLineups))
				return cachedLineups;

			var url = $"https://espn.com{eventId}";
			using var res = await httpClient.GetAsync(url, ct);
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
						? $"{marker}**{teamName} — Starting XI{formTag}:**"
						: $"{marker}**{teamName} — Стартовый состав{formTag}:**");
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
			logger.LogWarning(ex, "Не удалось получить стартовые составы из ESPN API.");
			return null;
		}
	}

	// 2. Получаем реальных авторов голов и ключевую статистику после матча
	public async Task<string?> GetPostMatchStatsSummaryAsync(DateTime matchUtcDate, string lang = "ru", CancellationToken ct = default)
	{
		try
		{
			var eventId = await FindEspnEventIdAsync(matchUtcDate, ct);
			if (eventId is null) return null;

			string cacheKey = $"espn_stats_{eventId}_{lang}";
			if (cache.TryGetValue(cacheKey, out string? cachedStats))
				return cachedStats;

			var url = $"https://espn.com{eventId}";
			using var res = await httpClient.GetAsync(url, ct);
			if (!res.IsSuccessStatusCode) return null;

			using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
			var sb = new StringBuilder();

			// Извлекаем авторов голов (keyEvents)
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
						goals.Add($"• {clock} — **{shortText}**");
					}
				}

				if (goals.Count > 0)
				{
					sb.AppendLine(lang == "en" ? "⚽ **Goalscorers:**" : "⚽ **Авторы голов:**");
					foreach (var g in goals) sb.AppendLine(g);
					sb.AppendLine();
				}
			}

			// Извлекаем командную статистику (boxscore.teams)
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
					sb.AppendLine(lang == "en" ? $"📊 **Match Stats ({homeName} vs {awayName}):**" : $"📊 **Статистика матча ({homeName} — {awayName}):**");
					sb.AppendLine(lang == "en"
						? $"• Possession: **{homePoss}%** vs **{awayPoss}%**"
						: $"• Владение мячом: **{homePoss}%** — **{awayPoss}%**");
					sb.AppendLine(lang == "en"
						? $"• Shots (On Target): **{homeShots} ({homeOnTarget})** vs **{awayShots} ({awayOnTarget})**"
						: $"• Удары (в створ): **{homeShots} ({homeOnTarget})** — **{awayShots} ({awayOnTarget})**");
					sb.AppendLine(lang == "en"
						? $"• Corners: **{homeCorners}** vs **{awayCorners}**"
						: $"• Угловые: **{homeCorners}** — **{awayCorners}**");
				}
			}

			var result = sb.ToString().TrimEnd();
			if (!string.IsNullOrWhiteSpace(result))
				cache.Set(cacheKey, result, TimeSpan.FromHours(6));

			return string.IsNullOrWhiteSpace(result) ? null : result;
		}
		catch (Exception ex)
		{
			logger.LogWarning(ex, "Не удалось получить статистику матча из ESPN API.");
			return null;
		}
	}
}


