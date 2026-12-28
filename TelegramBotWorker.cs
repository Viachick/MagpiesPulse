using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Telegram.Bot;
using Telegram.Bot.Polling;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;

namespace MagpiesPulse;

public class TelegramBotWorker(IConfiguration config, IServiceScopeFactory scopeFactory) : BackgroundService
{
	private static readonly ConcurrentDictionary<long, string> UserLanguages = new();

	protected override async Task ExecuteAsync(CancellationToken stoppingToken)
	{
		var token = config["TelegramBotToken"];
		if (string.IsNullOrWhiteSpace(token)) return;

		var botClient = new TelegramBotClient(token);

		botClient.StartReceiving(
			updateHandler: HandleUpdateAsync,
			errorHandler: (_, ex, _) => { Console.WriteLine($"Telegram error: {ex.Message}"); return Task.CompletedTask; },
			receiverOptions: new ReceiverOptions { AllowedUpdates = [UpdateType.Message] },
			cancellationToken: stoppingToken
		);

		await Task.Delay(Timeout.Infinite, stoppingToken);
	}

	private async Task HandleUpdateAsync(ITelegramBotClient bot, Update update, CancellationToken ct)
	{
		if (update.Message is not { Text: { } text } message) return;
		var chatId = message.Chat.Id;

		string lang = UserLanguages.GetOrAdd(chatId, _ =>
		{
			var code = message.From?.LanguageCode?.ToLowerInvariant() ?? "en";
			return code is "ru" or "uk" or "be" ? "ru" : "en";
		});

		await bot.SendChatAction(chatId, ChatAction.Typing, cancellationToken: ct);

		using var scope = scopeFactory.CreateScope();
		var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
		var api = scope.ServiceProvider.GetRequiredService<FootballDataService>();
		var detailsApi = scope.ServiceProvider.GetRequiredService<ApiFootballDetailsService>();
		var analyst = scope.ServiceProvider.GetRequiredService<MatchAnalystService>();

		var command = text.Split(' ')[0].ToLowerInvariant();

		switch (command)
		{
			case "/start":
				if (!await db.Subscribers.AnyAsync(s => s.ChatId == chatId, ct))
				{
					db.Subscribers.Add(new Subscriber { ChatId = chatId, Username = message.Chat.Username });
					await db.SaveChangesAsync(ct);
				}

				string welcome = lang == "en"
					? "⚫⚪ **Howay the Lads!** You are subscribed to **Newcastle United** pulse.\n\nCommands:\n/live — current match & live score\n/next — next fixture, lineups & AI preview\n/last — last match result, goalscorers & stats\n/table — Top 6 & PL standings\n/fulltable — full 20-team PL table\n/lang — switch language (EN / RU)\nOr ask any question about the team!"
					: "⚫⚪ **Howay the Lads!** Вы подписаны на пульс **Newcastle United**.\n\nДоступные команды:\n/live — текущий матч и live-счет\n/next — ближайший матч, составы и ИИ-превью\n/last — результат последней игры, голы и статистика\n/table — топ-6 и позиция в таблице АПЛ\n/fulltable — полная таблица АПЛ (20 команд)\n/lang — сменить язык (RU / EN)\nИли задайте любой вопрос о форме команды!";

				await bot.SendMessage(chatId, welcome, parseMode: ParseMode.Markdown, cancellationToken: ct);
				break;

			case "/lang":
				lang = lang == "ru" ? "en" : "ru";
				UserLanguages[chatId] = lang;

				string langMsg = lang == "en"
					? "🇬🇧 Language switched to **English**! Try /next, /last, /table, or ask a question."
					: "🇷🇺 Язык переключен на **Русский**! Попробуйте /next, /last, /table или задайте вопрос.";

				await bot.SendMessage(chatId, langMsg, parseMode: ParseMode.Markdown, cancellationToken: ct);
				break;

			case "/live":
				var liveMatch = await db.Matches
					.Where(m => m.Status == "IN_PLAY" || m.Status == "PAUSED")
					.FirstOrDefaultAsync(ct);

				if (liveMatch is null)
				{
					await bot.SendMessage(chatId,
						lang == "en"
							? "⏸ Newcastle United is not playing right now. Tap /next to check the upcoming fixture."
							: "⏸ Прямо сейчас Newcastle United не играет. Нажмите /next, чтобы узнать дату следующего матча.",
						cancellationToken: ct);
					break;
				}

				string stateLabel = lang == "en"
					? (liveMatch.Status == "PAUSED" ? "Half-Time" : "LIVE Match")
					: (liveMatch.Status == "PAUSED" ? "Перерыв" : "Идет матч (LIVE)");

				string liveNote = lang == "en"
					? "_Bot tracks goals every minute and sends instant alerts!_"
					: "_Бот автоматически отслеживает голы каждую минуту и пришлет уведомление!_";

				await bot.SendMessage(chatId,
					$"🔴 **{stateLabel}**\n🏆 {liveMatch.Competition}\n⚽ **{liveMatch.HomeTeam} {liveMatch.HomeScore ?? 0} : {liveMatch.AwayScore ?? 0} {liveMatch.AwayTeam}**\n\n{liveNote}",
					parseMode: ParseMode.Markdown, cancellationToken: ct);
				break;

			case "/next":
				var nextMatch = await db.Matches
					.Where(m => (m.Status == "SCHEDULED" || m.Status == "TIMED") && m.UtcDate > DateTime.UtcNow)
					.OrderBy(m => m.UtcDate)
					.FirstOrDefaultAsync(ct);

				if (nextMatch is null)
				{
					await bot.SendMessage(chatId,
						lang == "en" ? "No upcoming scheduled matches found." : "Ближайших запланированных матчей в календаре пока нет.",
						cancellationToken: ct);
					break;
				}

				string? lineups = nextMatch.UtcDate <= DateTime.UtcNow.AddMinutes(75)
					? await detailsApi.GetStartingLineupsSummaryAsync(nextMatch.UtcDate, lang, ct)
					: null;

				var form = await MatchSyncWorker.GetLast5FormAsync(db, ct);
				string lineupPromptPart = string.IsNullOrWhiteSpace(lineups) ? "" : $"\nConfirmed Starting Lineups:\n{lineups}";
				string nextPrompt = lang == "en"
					? $"Upcoming Newcastle United match ({nextMatch.Competition}): {nextMatch.HomeTeam} vs {nextMatch.AwayTeam}, kickoff {nextMatch.UtcDate:dd.MM.yyyy HH:mm} UTC. Last 5 Newcastle games: {form}.{lineupPromptPart}\nGive a concise match preview in 4 sentences."
					: $"Ближайший матч Newcastle United ({nextMatch.Competition}): {nextMatch.HomeTeam} — {nextMatch.AwayTeam}, дата {nextMatch.UtcDate:dd.MM.yyyy HH:mm} UTC. Последние 5 игр Ньюкасла: {form}.{lineupPromptPart}\nСделай краткое превью.";

				var preview = await analyst.GenerateMatchInsightAsync(nextPrompt, lang, ct);
				string nextHeader = lang == "en" ? "📅 **Next Match:**" : "📅 **Ближайший матч:**";
				string aiPreviewLabel = lang == "en" ? "🧠 **AI Preview:**" : "🧠 **ИИ-превью:**";
				string lineupBlock = string.IsNullOrWhiteSpace(lineups) ? "" : $"\n\n{EscapeMd(lineups)}";

				await bot.SendMessage(chatId,
					$"{nextHeader}\n🏆 {nextMatch.Competition}\n⚽ **{nextMatch.HomeTeam} — {nextMatch.AwayTeam}**\n🕒 {nextMatch.UtcDate:dd.MM.yyyy HH:mm} UTC{lineupBlock}\n\n{aiPreviewLabel}\n{EscapeMd(preview)}",
					parseMode: ParseMode.Markdown, cancellationToken: ct);
				break;

			case "/last":
				var lastMatch = await db.Matches
					.Where(m => m.Status == "FINISHED")
					.OrderByDescending(m => m.UtcDate)
					.FirstOrDefaultAsync(ct);

				if (lastMatch is null)
				{
					await bot.SendMessage(chatId,
						lang == "en" ? "No finished matches in the database yet." : "Сыгранных матчей в базе пока нет.",
						cancellationToken: ct);
					break;
				}

				var matchStats = await detailsApi.GetPostMatchStatsSummaryAsync(lastMatch.UtcDate, lang, ct);
				string statsPromptPart = string.IsNullOrWhiteSpace(matchStats) ? "" : $"\nDetailed match stats:\n{matchStats}";

				string lastPrompt = lang == "en"
					? $"Latest Newcastle United match ({lastMatch.Competition}): {lastMatch.HomeTeam} {lastMatch.HomeScore}:{lastMatch.AwayScore} {lastMatch.AwayTeam} ({lastMatch.UtcDate:dd.MM.yyyy}).{statsPromptPart}\nGive a concise post-match analysis in 4 sentences based on the goalscorers and stats."
					: $"Последний матч Newcastle United ({lastMatch.Competition}): {lastMatch.HomeTeam} {lastMatch.HomeScore}:{lastMatch.AwayScore} {lastMatch.AwayTeam} ({lastMatch.UtcDate:dd.MM.yyyy}).{statsPromptPart}\nДай краткий анализ этой игры, опираясь на авторов голов и статистику.";

				var review = await analyst.GenerateMatchInsightAsync(lastPrompt, lang, ct);
				string lastHeader = lang == "en" ? "🏁 **Latest Match:**" : "🏁 **Последний матч:**";
				string aiReviewLabel = lang == "en" ? "🧠 **AI Review:**" : "🧠 **ИИ-разбор:**";
				string statsSection = string.IsNullOrWhiteSpace(matchStats) ? "" : $"\n\n{EscapeMd(matchStats)}";

				await bot.SendMessage(chatId,
					$"{lastHeader}\n🏆 {lastMatch.Competition}\n⚽ **{lastMatch.HomeTeam} {lastMatch.HomeScore} : {lastMatch.AwayScore} {lastMatch.AwayTeam}**\n📅 {lastMatch.UtcDate:dd.MM.yyyy}{statsSection}\n\n{aiReviewLabel}\n{EscapeMd(review)}",
					parseMode: ParseMode.Markdown, cancellationToken: ct);
				break;

			case "/table":
				var table = await api.GetPremierLeagueTableSummaryAsync(fullTable: false, lang, ct);
				await bot.SendMessage(chatId, table, parseMode: ParseMode.Markdown, cancellationToken: ct);
				break;

			case "/fulltable":
				var fullTable = await api.GetPremierLeagueTableSummaryAsync(fullTable: true, lang, ct);
				await bot.SendMessage(chatId, fullTable, parseMode: ParseMode.Markdown, cancellationToken: ct);
				break;

			case "/stats":
				if (!long.TryParse(config["AdminChatId"], out var adminId) || chatId != adminId)
				{
					await bot.SendMessage(chatId, "⛔ Доступ запрещён.", cancellationToken: ct);
					break;
				}

				var totalSubs = await db.Subscribers.CountAsync(ct);
				var totalMatches = await db.Matches.CountAsync(ct);
				var recentSubs = await db.Subscribers
					.OrderByDescending(s => s.Id)
					.Take(5)
					.Select(s => string.IsNullOrWhiteSpace(s.Username) ? $"ID:{s.ChatId}" : $"@{EscapeMd(s.Username)}")
					.ToListAsync(ct);

				string recentList = recentSubs.Count > 0 ? string.Join(", ", recentSubs) : "пока нет";
				await bot.SendMessage(chatId,
					$"📊 **Статистика MagpiesPulse:**\n\n" +
					$"👥 Всего подписчиков: **{totalSubs}**\n" +
					$"🆕 Последние 5: {recentList}\n" +
					$"⚽ Матчей в базе: **{totalMatches}**\n" +
					$"🌍 Активных сессий языка в памяти: **{UserLanguages.Count}**",
					parseMode: ParseMode.Markdown, cancellationToken: ct);
				break;

			case "/testlineup":
				if (!long.TryParse(config["AdminChatId"], out var testAdminId) || chatId != testAdminId)
				{
					await bot.SendMessage(chatId, "⛔ Доступ запрещён.", cancellationToken: ct);
					break;
				}
				var recentGame = await db.Matches
				.Where(m => m.Status == "FINISHED")
				.OrderByDescending(m => m.UtcDate)
				.FirstOrDefaultAsync(ct);
				if (recentGame is null)
				{
					await bot.SendMessage(chatId, "В базе нет завершённых матчей для теста.", cancellationToken: ct);
					break;
				}
				var testLineups = await detailsApi.GetStartingLineupsSummaryAsync(recentGame.UtcDate, lang, ct);
				await bot.SendMessage(chatId,
				testLineups is not null ? EscapeMd(testLineups) : "⚠️ ESPN не вернул составы для этого матча.",
				parseMode: ParseMode.Markdown, cancellationToken: ct);
				break;
			default:
				var recentForm = await MatchSyncWorker.GetLast5FormAsync(db, ct);
				var currentTable = await api.GetPremierLeagueTableSummaryAsync(fullTable: true, lang, ct);
				string qaPrompt = lang == "en"
				? $"Newcastle United fan question: «{text}».\n\nCurrent Premier League Table:\n{currentTable}\n\nLast 5 matches: {recentForm}.\n\nAnswer accurately based on these stats."
				: $"Вопрос болельщика Newcastle United: «{text}».\n\nАктуальная таблица АПЛ:\n{currentTable}\n\nПоследние 5 матчей клуба: {recentForm}.\n\nОтветь точно и по делу, опираясь на эти данные.";
				var answer = await analyst.GenerateMatchInsightAsync(qaPrompt, lang, ct);
				await bot.SendMessage(chatId, answer, cancellationToken: ct);
				break;
		}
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