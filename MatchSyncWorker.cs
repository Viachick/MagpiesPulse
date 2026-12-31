using Microsoft.EntityFrameworkCore;
using Telegram.Bot;
using Telegram.Bot.Types.Enums;

namespace MagpiesPulse;

public class MatchSyncWorker(
	IServiceScopeFactory scopeFactory,
	IConfiguration config,
	ILogger<MatchSyncWorker> logger) : BackgroundService
{
	protected override async Task ExecuteAsync(CancellationToken stoppingToken)
	{
		var nextDelay = await SyncAndNotifyAsync(stoppingToken);

		while (!stoppingToken.IsCancellationRequested)
		{
			await Task.Delay(nextDelay, stoppingToken);
			nextDelay = await SyncAndNotifyAsync(stoppingToken);
		}
	}

	public async Task<TimeSpan> SyncAndNotifyAsync(CancellationToken ct)
	{
		try
		{
			using var scope = scopeFactory.CreateScope();
			var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
			var api = scope.ServiceProvider.GetRequiredService<FootballDataService>();
			var detailsApi = scope.ServiceProvider.GetRequiredService<ApiFootballDetailsService>();
			var analyst = scope.ServiceProvider.GetRequiredService<MatchAnalystService>();

			var freshMatches = await api.FetchNewcastleMatchesAsync(ct);
			var subscribers = await db.Subscribers.Select(s => s.ChatId).ToListAsync(ct);
			var botToken = config["TelegramBotToken"];
			var bot = !string.IsNullOrWhiteSpace(botToken) ? new TelegramBotClient(botToken) : null;

			foreach (var item in freshMatches)
			{
				var existing = await db.Matches.FindAsync([item.Id], ct);
				if (existing is null)
				{
					db.Matches.Add(item);
				}
				else
				{
					bool isLiveNow = item.Status is "IN_PLAY" or "PAUSED";
					int oldHome = existing.HomeScore ?? 0;
					int oldAway = existing.AwayScore ?? 0;
					int newHome = item.HomeScore ?? 0;
					int newAway = item.AwayScore ?? 0;

					if (isLiveNow && item.HomeScore.HasValue && item.AwayScore.HasValue && (newHome != oldHome || newAway != oldAway))
					{
						if (bot is not null && subscribers.Count > 0)
						{
							string scorerTeam = newHome > oldHome ? item.HomeTeam : item.AwayTeam;

							// Подтягиваем хронологию голов из ESPN / второго источника
							var liveStats = await detailsApi.GetPostMatchStatsSummaryAsync(item.UtcDate, "ru", ct, bypassCache: true);
							var goalsLine = ExtractGoalsLine(liveStats);
							string scorerContext = !string.IsNullOrWhiteSpace(goalsLine)
								? $"\nХронология голов: {goalsLine}"
								: "";

							var liveReaction = await analyst.GenerateMatchInsightAsync(
								$"LIVE-событие в матче ({item.Competition}): {item.HomeTeam} {newHome}:{newAway} {item.AwayTeam}. Только что забила команда {scorerTeam}!{scorerContext}\n" +
								$"Если в хронологии указан автор гола и минута — обязательно назови их. Никогда не упоминай фамилии главных тренеров и не выдумывай факты! Напиши эмоциональную live-реакцию для болельщиков Ньюкасла в 2 коротких предложениях.",
								ct: ct);

							string scorerDisplay = !string.IsNullOrWhiteSpace(goalsLine)
								? $"\n🎯 {EscapeMd(goalsLine)}"
								: "";

							var goalMsg = $"🚨 **ГОООЛ! Изменение счета ({item.Competition})**\n" +
										  $"⚽ **{item.HomeTeam} {newHome} : {newAway} {item.AwayTeam}**{scorerDisplay}\n\n" +
										  $"🎙 {EscapeMd(liveReaction)}";

							await BroadcastAsync(bot, subscribers, goalMsg, ct);
						}
					}

					existing.Status = item.Status;
					existing.UtcDate = item.UtcDate;
					existing.HomeScore = item.HomeScore;
					existing.AwayScore = item.AwayScore;
				}
			}
			await db.SaveChangesAsync(ct);

			if (bot is not null && subscribers.Count > 0)
			{
				var now = DateTime.UtcNow;

				// 1. Превью за 2 часа до стартового свистка
				var upcoming = await db.Matches
					.Where(m => !m.PreMatchNotified && (m.Status == "SCHEDULED" || m.Status == "TIMED")
								&& m.UtcDate > now && m.UtcDate <= now.AddHours(2))
					.FirstOrDefaultAsync(ct);

				if (upcoming is not null)
				{
					var last5 = await GetLast5FormAsync(db, ct);
					var insight = await analyst.GenerateMatchInsightAsync(
						$"Скоро матч ({upcoming.Competition}): {upcoming.HomeTeam} — {upcoming.AwayTeam} ({upcoming.UtcDate:dd.MM HH:mm} UTC). Форма Ньюкасла: {last5}. " +
						$"СТРОГОЕ ПРАВИЛО: никогда не упоминай фамилии главных тренеров команд. Дай краткое превью и прогноз в 4-5 предложениях.",
						ct: ct);

					var msg = $"⚫⚪ **Скоро матч Newcastle United!**\n🏆 {upcoming.Competition}\n⚽ **{upcoming.HomeTeam} — {upcoming.AwayTeam}**\n🕒 Начало: {upcoming.UtcDate:dd.MM.yyyy HH:mm} UTC\n\n🧠 **ИИ-превью:**\n{EscapeMd(insight)}";
					await BroadcastAsync(bot, subscribers, msg, ct);

					upcoming.PreMatchNotified = true;
					await db.SaveChangesAsync(ct);
				}

				// 2. Стартовые составы обеих команд за 45 минут до игры
				var lineupMatch = await db.Matches
					.Where(m => !m.LineupNotified && (m.Status == "SCHEDULED" || m.Status == "TIMED")
								&& m.UtcDate > now && m.UtcDate <= now.AddMinutes(45))
					.FirstOrDefaultAsync(ct);

				if (lineupMatch is not null)
				{
					var lineupsText = await detailsApi.GetStartingLineupsSummaryAsync(lineupMatch.UtcDate, "ru", ct);
					if (!string.IsNullOrWhiteSpace(lineupsText))
					{
						var tacticalNote = await analyst.GenerateMatchInsightAsync(
							$"Стартовые составы на матч {lineupMatch.HomeTeam} — {lineupMatch.AwayTeam}:\n{lineupsText}\n" +
							$"СТРОГОЕ ПРАВИЛО: никогда не называй фамилии главных тренеров (используй «тренерский штаб»), анализируй только игроков и схемы. Дай короткий тактический комментарий (2-3 предложения).",
							ct: ct);

						var lineupMsg = $"📣 **Официальные стартовые составы!**\n⚽ **{lineupMatch.HomeTeam} — {lineupMatch.AwayTeam}**\n\n{EscapeMd(lineupsText)}\n\n🧠 **Тактический взгляд:**\n{EscapeMd(tacticalNote)}";
						await BroadcastAsync(bot, subscribers, lineupMsg, ct);

						lineupMatch.LineupNotified = true;
						await db.SaveChangesAsync(ct);
					}
				}

				// 3. Итоги + авторы голов + статистика после финального свистка
				var finished = await db.Matches
					.Where(m => !m.PostMatchNotified && m.Status == "FINISHED" && m.UtcDate >= now.AddHours(-24))
					.FirstOrDefaultAsync(ct);

				if (finished is not null)
				{
					var postStats = await detailsApi.GetPostMatchStatsSummaryAsync(finished.UtcDate, "ru", ct);
					bool statsAreEmptyOrZero = string.IsNullOrWhiteSpace(postStats) || postStats.Contains("0% — 0%");

					// Даем ESPN 3-5 минут после финального свистка (до 2ч 10м от начала игры), чтобы подгрузить реальные цифры вместо 0%
					if (statsAreEmptyOrZero && finished.UtcDate >= now.AddMinutes(-130))
					{
						logger.LogInformation("Ожидаем обновления статистики ESPN для матча {Home} - {Away}...", finished.HomeTeam, finished.AwayTeam);
					}
					else
					{
						string cleanStats = statsAreEmptyOrZero ? "" : postStats!;
						string statsContext = string.IsNullOrWhiteSpace(cleanStats) ? "" : $"\n\nДетальная статистика матча:\n{cleanStats}";

						var insight = await analyst.GenerateMatchInsightAsync(
							$"Завершился матч ({finished.Competition}): {finished.HomeTeam} {finished.HomeScore}:{finished.AwayScore} {finished.AwayTeam}.{statsContext}\n" +
							$"СТРОГОЕ ПРАВИЛО: никогда не упоминай фамилии главных тренеров. Дай эмоциональный и точный разбор результата для болельщиков Ньюкасла в 4 предложениях, опираясь только на предоставленные данные.",
							ct: ct);

						string statsBlock = string.IsNullOrWhiteSpace(cleanStats) ? "" : $"\n\n{EscapeMd(cleanStats)}";
						var msg = $"🏁 **Матч завершен!**\n🏆 {finished.Competition}\n⚽ **{finished.HomeTeam} {finished.HomeScore} : {finished.AwayScore} {finished.AwayTeam}**{statsBlock}\n\n🧠 **ИИ-разбор:**\n{EscapeMd(insight)}";
						await BroadcastAsync(bot, subscribers, msg, ct);

						finished.PostMatchNotified = true;
						await db.SaveChangesAsync(ct);
					}
				}
			}

			bool hasActiveOrStartingMatch = await db.Matches.AnyAsync(
				m => m.Status == "IN_PLAY" || m.Status == "PAUSED"
					 || ((m.Status == "SCHEDULED" || m.Status == "TIMED") && m.UtcDate <= DateTime.UtcNow.AddMinutes(45) && m.UtcDate >= DateTime.UtcNow.AddHours(-3))
					 || (!m.PostMatchNotified && m.Status == "FINISHED" && m.UtcDate >= DateTime.UtcNow.AddMinutes(-135)),
				ct);

			return hasActiveOrStartingMatch ? TimeSpan.FromMinutes(1) : TimeSpan.FromMinutes(15);
		}
		catch (Exception ex)
		{
			logger.LogError(ex, "Ошибка при синхронизации матчей Newcastle United.");
			return TimeSpan.FromMinutes(5);
		}
	}

	private static string ExtractGoalsLine(string? statsSummary)
	{
		if (string.IsNullOrWhiteSpace(statsSummary)) return string.Empty;

		var lines = statsSummary.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
		var goals = new List<string>();
		bool inGoalsBlock = false;

		foreach (var rawLine in lines)
		{
			var line = rawLine.Trim();
			if (line.StartsWith("⚽"))
			{
				inGoalsBlock = true;
				continue;
			}
			if (inGoalsBlock)
			{
				if (line.StartsWith("📊")) break;
				goals.Add(line.TrimStart('•', ' '));
			}
		}

		return string.Join(", ", goals);
	}

	private static async Task BroadcastAsync(ITelegramBotClient bot, List<long> chatIds, string text, CancellationToken ct)
	{
		foreach (var chatId in chatIds)
		{
			try { await bot.SendMessage(chatId, text, parseMode: ParseMode.Markdown, cancellationToken: ct); }
			catch { }
		}
	}

	public static async Task<string> GetLast5FormAsync(AppDbContext db, CancellationToken ct)
	{
		var recent = await db.Matches
			.Where(m => m.Status == "FINISHED")
			.OrderByDescending(m => m.UtcDate)
			.Take(5)
			.ToListAsync(ct);

		return recent.Count == 0
			? "нет данных"
			: string.Join("; ", recent.Select(m => $"{m.HomeTeam} {m.HomeScore}:{m.AwayScore} {m.AwayTeam}"));
	}

	private static string EscapeMd(string? text)
	{
		if (string.IsNullOrEmpty(text)) return string.Empty;
		return text
			.Replace('_', '-')
			.Replace('*', ' ')
			.Replace('`', '\'')
			.Replace('[', '(')
			.Replace(']', ')');
	}
}
