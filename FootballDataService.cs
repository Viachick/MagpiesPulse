using System.Text;
using System.Text.Json;

namespace MagpiesPulse;

public class FootballDataService(HttpClient httpClient, IConfiguration config)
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

	// 2. Получаем таблицу АПЛ (по умолчанию топ-6 + Newcastle, при fullTable = true — все 20 команд)
	public async Task<string> GetPremierLeagueTableSummaryAsync(bool fullTable = false, CancellationToken ct = default)
	{
		using var req = CreateRequest("competitions/PL/standings");
		using var res = await httpClient.SendAsync(req, ct);
		if (!res.IsSuccessStatusCode) return "Не удалось загрузить таблицу АПЛ.";

		using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
		var table = doc.RootElement
			.GetProperty("standings")[0]
			.GetProperty("table")
			.EnumerateArray()
			.ToList();

		var title = fullTable
			? "🏆 **Полная таблица АПЛ (20 команд):**\n\n"
			: "🏆 **Таблица АПЛ (Топ-6 + Newcastle United):**\n\n";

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
				sb.AppendLine($"{marker}{pos}. **{name}** — {points} очк. ({played} игр, РМ {diffSign})");
			}
		}

		if (!fullTable)
			sb.AppendLine("\n📋 _Нажмите /fulltable, чтобы увидеть все 20 команд._");

		return sb.ToString();
	}
}
