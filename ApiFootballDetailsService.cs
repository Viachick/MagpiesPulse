using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;

namespace MagpiesPulse;

public class ApiFootballDetailsService(
	HttpClient httpClient,
	IMemoryCache cache,
	ILogger<ApiFootballDetailsService> logger)
{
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

	// Находим свежий JSON матча Newcastle United (кэшируем не более чем на 1 минуту, чтобы не затирать live-события!)
	private async Task<(string League, string EventId, string EventJson)?> FindEspnEventAsync(
		DateTime utcDate,
		bool bypassCache,
		CancellationToken ct)
	{
		string cacheKey = $"espn_ev_json_{utcDate:yyyyMMdd}";
		if (!bypassCache && cache.TryGetValue(cacheKey, out (string League, string EventId, string EventJson) cached))
			return cached;

		string[] leagues = ["eng.1", "eng.league_cup", "eng.fa", "uefa.champions"];
		string[] candidateDates = [utcDate.ToString("yyyyMMdd"), utcDate.AddDays(-1).ToString("yyyyMMdd")];

		foreach (var dateStr in candidateDates)
		{
			foreach (var league in leagues)
			{
				using var req = CreateEspnRequest($"{league}/scoreboard?dates={dateStr}");
				using var res = await httpClient.SendAsync(req, ct);
				if (!res.IsSuccessStatusCode) continue;

				using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
				if (!doc.RootElement.TryGetProperty("events", out var events)) continue;

				foreach (var ev in events.EnumerateArray())
				{
					string name = ev.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? "" : "";
					if (name.Contains("Newcastle", StringComparison.OrdinalIgnoreCase))
					{
						string eventId = ev.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
						string rawJson = ev.GetRawText();
						var result = (league, eventId, rawJson);
						cache.Set(cacheKey, result, TimeSpan.FromMinutes(1));
						return result;
					}
				}
			}
		}

		return null;
	}

	// 1. Получаем стартовые составы ОБЕИХ команд перед матчем через summary?event=...
	public async Task<string?> GetStartingLineupsSummaryAsync(DateTime matchUtcDate, string lang = "ru", CancellationToken ct = default)
	{
		try
		{
			var found = await FindEspnEventAsync(matchUtcDate, bypassCache: false, ct);
			if (found is null) return null;

			string cacheKey = $"espn_lineups_v5_{found.Value.EventId}_{lang}";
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

	// 2. Получаем реальных авторов голов и статистику (без кэширования пустых нулей!)
	public async Task<string?> GetPostMatchStatsSummaryAsync(
		DateTime matchUtcDate,
		string lang = "ru",
		CancellationToken ct = default,
		bool bypassCache = false)
	{
		try
		{
			var found = await FindEspnEventAsync(matchUtcDate, bypassCache, ct);
			if (found is null) return null;

			string cacheKey = $"espn_stats_v5_{found.Value.EventId}_{lang}";
			if (!bypassCache && cache.TryGetValue(cacheKey, out string? cachedStats))
				return cachedStats;

			using var doc = JsonDocument.Parse(found.Value.EventJson);
			if (!doc.RootElement.TryGetProperty("competitions", out var comps) || comps.GetArrayLength() == 0)
				return null;

			var comp = comps[0];
			var sb = new StringBuilder();
			bool hasRealStats = false;

			// 1. Авторы голов из competitions[0].details (где scoringPlay == true)
			if (comp.TryGetProperty("details", out var details))
			{
				var goals = new List<string>();
				foreach (var d in details.EnumerateArray())
				{
					if (d.TryGetProperty("scoringPlay", out var sp) && sp.GetBoolean())
					{
						string clock = d.TryGetProperty("clock", out var cEl) && cEl.TryGetProperty("displayValue", out var dv)
							? dv.GetString() ?? "" : "";
						string scorer = "Unknown";
						if (d.TryGetProperty("athletesInvolved", out var ath) && ath.GetArrayLength() > 0)
						{
							scorer = ath[0].TryGetProperty("displayName", out var dn) ? dn.GetString() ?? "Unknown" : "Unknown";
						}

						bool isPen = d.TryGetProperty("penaltyKick", out var pk) && pk.GetBoolean();
						bool isOg = d.TryGetProperty("ownGoal", out var og) && og.GetBoolean();
						string tag = isPen ? " (pen.)" : isOg ? " (OG)" : "";

						goals.Add($"• {clock} — {scorer}{tag}");
					}
				}

				if (goals.Count > 0)
				{
					sb.AppendLine(lang == "en" ? "⚽ Goalscorers:" : "⚽ Авторы голов:");
					foreach (var g in goals) sb.AppendLine(g);
					sb.AppendLine();
				}
			}

			// 2. Статистика команд из competitions[0].competitors[].statistics
			if (comp.TryGetProperty("competitors", out var competitors) && competitors.GetArrayLength() == 2)
			{
				string homeName = competitors[0].GetProperty("team").GetProperty("shortDisplayName").GetString() ?? "Home";
				string awayName = competitors[1].GetProperty("team").GetProperty("shortDisplayName").GetString() ?? "Away";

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

				string homePoss = GetStat(competitors[0], "possessionPct");
				string awayPoss = GetStat(competitors[1], "possessionPct");
				string homeShots = GetStat(competitors[0], "totalShots");
				string awayShots = GetStat(competitors[1], "totalShots");
				string homeOnTarget = GetStat(competitors[0], "shotsOnTarget");
				string awayOnTarget = GetStat(competitors[1], "shotsOnTarget");
				string homeCorners = GetStat(competitors[0], "wonCorners");
				string awayCorners = GetStat(competitors[1], "wonCorners");

				hasRealStats = (homePoss != "-" && homePoss != "0") || (homeShots != "-" && homeShots != "0");

				if (hasRealStats)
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

			// Кэшируем на 6 часов ТОЛЬКО если реальная статистика уже заполнена (не 0% — 0%)
			if (!string.IsNullOrWhiteSpace(result) && hasRealStats)
				cache.Set(cacheKey, result, TimeSpan.FromHours(6));

			return string.IsNullOrWhiteSpace(result) ? null : result;
		}
		catch (Exception ex)
		{
			logger.LogWarning(ex, "Ошибка при парсинге статистики из ESPN API.");
			return null;
		}
	}
}
