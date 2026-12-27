using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;

namespace MagpiesPulse;

public class FootballDataService(
	HttpClient httpClient,
	IConfiguration config,
	IMemoryCache cache,
	ILogger<FootballDataService> logger)
{
	private const int NewcastleTeamId = 67;

	private HttpRequestMessage CreateRequest(string relativeUrl)
	{
		var baseApi = string.Concat("https://", "api.football-data", ".org/v4/");
		var req = new HttpRequestMessage(HttpMethod.Get, $"{baseApi}{relativeUrl}");
		req.Headers.Add("X-Auth-Token", config["FootballDataApiKey"]);
		return req;
	}

	// 1. Получаем список матчей Newcastle United
	public async Task<List<FootballMatch>> FetchNewcastleMatchesAsync(CancellationToken ct = default)
	{
		using var req = CreateRequest($"teams/{NewcastleTeamId}/matches");
		using var res = await httpClient.SendAsync(req, ct);
		res.EnsureSuccessStatusCode();

		using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
		var result = new List<FootballMatch>();

		foreach (var item in doc.RootElement.GetProperty("matches").EnumerateArray())
		{
			var scoreFullTime = item.GetProperty("score").GetProperty("fullTime");
			int? homeScore = scoreFullTime.GetProperty("home").ValueKind == JsonValueKind.Number
				? scoreFullTime.GetProperty("home").GetInt32() : null;
			int? awayScore = scoreFullTime.GetProperty("away").ValueKind == JsonValueKind.Number
				? scoreFullTime.GetProperty("away").GetInt32() : null;

			result.Add(new FootballMatch
			{
				Id = item.GetProperty("id").GetInt32(),
				Competition = item.GetProperty("competition").GetProperty("name").GetString() ?? "Unknown",
				HomeTeam = item.GetProperty("homeTeam").GetProperty("name").GetString() ?? "TBD",
				AwayTeam = item.GetProperty("awayTeam").GetProperty("name").GetString() ?? "TBD",
				UtcDate = item.GetProperty("utcDate").GetDateTime(),
				Status = item.GetProperty("status").GetString() ?? "SCHEDULED",
				HomeScore = homeScore,
				AwayScore = awayScore
			});
		}

		return result;
	}

	// 2. Получаем таблицу АПЛ с кэшированием на 5 минут и поддержкой языка (RU / EN)
	public async Task<string> GetPremierLeagueTableSummaryAsync(bool fullTable = false, string lang = "ru", CancellationToken ct = default)
	{
		string cacheKey = $"pl_table_{(fullTable ? "full" : "compact")}_{lang}";

		if (cache.TryGetValue(cacheKey, out string? cachedSummary) && cachedSummary is not null)
		{
			logger.LogInformation("Таблица АПЛ ({CacheKey}) отдана из IMemoryCache.", cacheKey);
			return cachedSummary;
		}

		using var req = CreateRequest("competitions/PL/standings");
		using var res = await httpClient.SendAsync(req, ct);
		if (!res.IsSuccessStatusCode)
			return lang == "en" ? "Failed to load Premier League table." : "Не удалось загрузить таблицу АПЛ.";

		using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
		var table = doc.RootElement
			.GetProperty("standings")[0]
			.GetProperty("table")
			.EnumerateArray()
			.ToList();

		var title = lang == "en"
			? (fullTable ? "🏆 **Full Premier League Table (20 teams):**\n\n" : "🏆 **Premier League Table (Top 6 + Newcastle United):**\n\n")
			: (fullTable ? "🏆 **Полная таблица АПЛ (20 команд):**\n\n" : "🏆 **Таблица АПЛ (Топ-6 + Newcastle United):**\n\n");

		var sb = new StringBuilder(title);
		foreach (var row in table)
		{
			int pos = row.GetProperty("position").GetInt32();
			int teamId = row.GetProperty("team").GetProperty("id").GetInt32();
			string name = row.GetProperty("team").GetProperty("shortName").GetString() ?? "";
			int played = row.GetProperty("playedGames").GetInt32();
			int points = row.GetProperty("points").GetInt32();
			int goalDiff = row.GetProperty("goalDifference").GetInt32();

			if (fullTable || pos <= 6 || teamId == NewcastleTeamId)
			{
				string marker = teamId == NewcastleTeamId ? "⚫⚪ " : "";
				string diffSign = goalDiff > 0 ? $"+{goalDiff}" : goalDiff.ToString();
				string stats = lang == "en"
					? $"{points} pts ({played} MP, GD {diffSign})"
					: $"{points} очк. ({played} игр, РМ {diffSign})";

				sb.AppendLine($"{marker}{pos}. **{name}** — {stats}");
			}
		}

		if (!fullTable)
		{
			sb.AppendLine(lang == "en"
				? "\n📋 _Tap /fulltable to view all 20 teams._"
				: "\n📋 _Нажмите /fulltable, чтобы увидеть все 20 команд._");
		}

		var summary = sb.ToString();

		// Сохраняем в кэш на 5 минут
		cache.Set(cacheKey, summary, TimeSpan.FromMinutes(5));
		logger.LogInformation("Таблица АПЛ ({CacheKey}) загружена из API и сохранена в кэш на 5 минут.", cacheKey);

		return summary;
	}
}
