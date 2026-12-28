using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;

namespace MagpiesPulse;

public class ApiFootballDetailsService(
	HttpClient httpClient,
	IConfiguration config,
	IMemoryCache cache,
	ILogger<ApiFootballDetailsService> logger)
{
	private const int NewcastleApiFootballId = 34;

	private HttpRequestMessage CreateRequest(string relativeUrl)
	{
		var baseUrl = string.Concat("https://", "v3.football.", "api-sports.io/");
		var req = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}{relativeUrl}");
		req.Headers.Add("x-apisports-key", config["ApiFootballKey"]);
		return req;
	}

	// Находим ID матча в API-Football по дате игры Ньюкасла (кэшируем на 2 часа)
	private async Task<int?> FindFixtureIdByDateAsync(DateTime utcDate, CancellationToken ct)
	{
		var apiKey = config["ApiFootballKey"];
		if (string.IsNullOrWhiteSpace(apiKey)) return null;

		string dateStr = utcDate.ToString("yyyy-MM-dd");
		string cacheKey = $"apifb_fixture_{dateStr}";

		if (cache.TryGetValue(cacheKey, out int cachedId))
			return cachedId;

		using var req = CreateRequest($"fixtures?team={NewcastleApiFootballId}&date={dateStr}");
		using var res = await httpClient.SendAsync(req, ct);
		if (!res.IsSuccessStatusCode) return null;

		using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
		var responseArr = doc.RootElement.GetProperty("response");
		if (responseArr.GetArrayLength() == 0) return null;

		int fixtureId = responseArr[0].GetProperty("fixture").GetProperty("id").GetInt32();
		cache.Set(cacheKey, fixtureId, TimeSpan.FromHours(2));
		return fixtureId;
	}

	// 1. Получаем стартовые составы ОБЕИХ команд за 1 запрос
	public async Task<string?> GetStartingLineupsSummaryAsync(DateTime matchUtcDate, string lang = "ru", CancellationToken ct = default)
	{
		try
		{
			var fixtureId = await FindFixtureIdByDateAsync(matchUtcDate, ct);
			if (fixtureId is null) return null;

			string cacheKey = $"apifb_lineups_{fixtureId}_{lang}";
			if (cache.TryGetValue(cacheKey, out string? cachedLineups))
				return cachedLineups;

			using var req = CreateRequest($"fixtures/lineups?fixture={fixtureId}");
			using var res = await httpClient.SendAsync(req, ct);
			if (!res.IsSuccessStatusCode) return null;

			using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
			var responseArr = doc.RootElement.GetProperty("response");
			if (responseArr.GetArrayLength() < 2) return null; // Составы ещё не опубликованы

			var sb = new StringBuilder();
			foreach (var teamData in responseArr.EnumerateArray())
			{
				int teamId = teamData.GetProperty("team").GetProperty("id").GetInt32();
				string teamName = teamData.GetProperty("team").GetProperty("name").GetString() ?? "Team";
				string formation = teamData.GetProperty("formation").GetString() ?? "4-3-3";
				string marker = teamId == NewcastleApiFootballId ? "⚫⚪ " : "🆚 ";

				sb.AppendLine(lang == "en"
					? $"{marker}**{teamName} — Starting XI ({formation}):**"
					: $"{marker}**{teamName} — Стартовый состав ({formation}):**");

				var playersList = new List<string>();
				foreach (var item in teamData.GetProperty("startXI").EnumerateArray())
				{
					var player = item.GetProperty("player");
					int number = player.GetProperty("number").ValueKind == JsonValueKind.Number ? player.GetProperty("number").GetInt32() : 0;
					string name = player.GetProperty("name").GetString() ?? "";
					playersList.Add($"{name} (#{number})");
				}

				sb.AppendLine(string.Join(", ", playersList));
				sb.AppendLine();
			}

			var result = sb.ToString().TrimEnd();
			cache.Set(cacheKey, result, TimeSpan.FromHours(3));
			return result;
		}
		catch (Exception ex)
		{
			logger.LogWarning(ex, "Не удалось получить стартовые составы из API-Football.");
			return null;
		}
	}

	// 2. Получаем авторов голов и ключевую статистику после матча
	public async Task<string?> GetPostMatchStatsSummaryAsync(DateTime matchUtcDate, string lang = "ru", CancellationToken ct = default)
	{
		try
		{
			var fixtureId = await FindFixtureIdByDateAsync(matchUtcDate, ct);
			if (fixtureId is null) return null;

			string cacheKey = $"apifb_stats_{fixtureId}_{lang}";
			if (cache.TryGetValue(cacheKey, out string? cachedStats))
				return cachedStats;

			var sb = new StringBuilder();

			using var eventsReq = CreateRequest($"fixtures/events?fixture={fixtureId}");
			using var eventsRes = await httpClient.SendAsync(eventsReq, ct);
			if (eventsRes.IsSuccessStatusCode)
			{
				using var evDoc = await JsonDocument.ParseAsync(await eventsRes.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
				var goals = evDoc.RootElement.GetProperty("response").EnumerateArray()
					.Where(e => e.GetProperty("type").GetString() == "Goal")
					.ToList();

				if (goals.Count > 0)
				{
					sb.AppendLine(lang == "en" ? "⚽ **Goals:**" : "⚽ **Голы:**");
					foreach (var g in goals)
					{
						int min = g.GetProperty("time").GetProperty("elapsed").GetInt32();
						string player = g.GetProperty("player").GetProperty("name").GetString() ?? "Unknown";
						string detail = g.GetProperty("detail").GetString() ?? "";
						string tag = detail == "Penalty" ? " (pen.)" : detail == "Own Goal" ? " (OG)" : "";
						sb.AppendLine($"• {min}' — **{player}**{tag}");
					}
					sb.AppendLine();
				}
			}

			using var statsReq = CreateRequest($"fixtures/statistics?fixture={fixtureId}");
			using var statsRes = await httpClient.SendAsync(statsReq, ct);
			if (statsRes.IsSuccessStatusCode)
			{
				using var stDoc = await JsonDocument.ParseAsync(await statsRes.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
				var teams = stDoc.RootElement.GetProperty("response").EnumerateArray().ToList();
				if (teams.Count == 2)
				{
					string homeName = teams[0].GetProperty("team").GetProperty("name").GetString() ?? "Home";
					string awayName = teams[1].GetProperty("team").GetProperty("name").GetString() ?? "Away";

					string GetStat(JsonElement teamEl, string statType)
					{
						foreach (var s in teamEl.GetProperty("statistics").EnumerateArray())
						{
							if (s.GetProperty("type").GetString() == statType)
								return s.GetProperty("value").ToString() ?? "0";
						}
						return "0";
					}

					sb.AppendLine(lang == "en" ? $"📊 **Match Stats ({homeName} vs {awayName}):**" : $"📊 **Статистика матча ({homeName} — {awayName}):**");
					sb.AppendLine(lang == "en"
						? $"• Possession: **{GetStat(teams[0], "Ball Possession")}** vs **{GetStat(teams[1], "Ball Possession")}**"
						: $"• Владение мячом: **{GetStat(teams[0], "Ball Possession")}** — **{GetStat(teams[1], "Ball Possession")}**");
					sb.AppendLine(lang == "en"
						? $"• Total Shots (On Target): **{GetStat(teams[0], "Total Shots")} ({GetStat(teams[0], "Shots on Goal")})** vs **{GetStat(teams[1], "Total Shots")} ({GetStat(teams[1], "Shots on Goal")})**"
						: $"• Удары (в створ): **{GetStat(teams[0], "Total Shots")} ({GetStat(teams[0], "Shots on Goal")})** — **{GetStat(teams[1], "Total Shots")} ({GetStat(teams[1], "Shots on Goal")})**");
					sb.AppendLine(lang == "en"
						? $"• Corners: **{GetStat(teams[0], "Corner Kicks")}** vs **{GetStat(teams[1], "Corner Kicks")}**"
						: $"• Угловые: **{GetStat(teams[0], "Corner Kicks")}** — **{GetStat(teams[1], "Corner Kicks")}**");
				}
			}

			var result = sb.ToString().TrimEnd();
			if (!string.IsNullOrWhiteSpace(result))
				cache.Set(cacheKey, result, TimeSpan.FromHours(6));

			return string.IsNullOrWhiteSpace(result) ? null : result;
		}
		catch (Exception ex)
		{
			logger.LogWarning(ex, "Не удалось получить статистику матча из API-Football.");
			return null;
		}
	}
}
