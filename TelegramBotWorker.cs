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

		// Определяем язык по умолчанию из профиля Telegram (ru/uk/be -> ru, остальные -> en)
		string lang = UserLanguages.GetOrAdd(chatId, _ =>
		{
			var code = message.From?.LanguageCode?.ToLowerInvariant() ?? "en";
			return code is "ru" or "uk" or "be" ? "ru" : "en";
		});

		await bot.SendChatAction(chatId, ChatAction.Typing, cancellationToken: ct);

		using var scope = scopeFactory.CreateScope();
		var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
		var api = scope.ServiceProvider.GetRequiredService<FootballDataService>();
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
					? "⚫⚪ **Howay the Lads!** You are subscribed to **Newcastle United** pulse.\n\nCommands:\n/live — current match & live score\n/next — next fixture & AI preview\n/last — last match result & AI review\n/table — Top 6 & PL standings\n/fulltable — full 20-team PL table\n/lang — switch language (EN / RU)\nOr ask any question about the team!"
					: "⚫⚪ **Howay the Lads!** Вы подписаны на пульс **Newcastle United**.\n\nДоступные команды:\n/live — текущий матч и live-счет\n/next — ближайший матч и ИИ-превью\n/last — результат последней игры и разбор\n/table — топ-6 и позиция в таблице АПЛ\n/fulltable — полная таблица АПЛ (20 команд)\n/lang — сменить язык (RU / EN)\nИли задайте любой вопрос о форме команды!";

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

				var form = await MatchSyncWorker.GetLast5FormAsync(db, ct);
				string nextPrompt = lang == "en"
					? $"Upcoming Newcastle United match ({nextMatch.Competition}): {nextMatch.HomeTeam} vs {nextMatch.AwayTeam}, kickoff {nextMatch.UtcDate:dd.MM.yyyy HH:mm} UTC. Last 5 Newcastle games: {form}. Give a concise match preview in 4 sentences."
					: $"Ближайший матч Newcastle United ({nextMatch.Competition}): {nextMatch.HomeTeam} — {nextMatch.AwayTeam}, дата {nextMatch.UtcDate:dd.MM.yyyy HH:mm} UTC. Последние 5 игр Ньюкасла: {form}. Сделай краткое превью.";

				var preview = await analyst.GenerateMatchInsightAsync(nextPrompt, lang, ct);
				string nextHeader = lang == "en" ? "📅 **Next Match:**" : "📅 **Ближайший матч:**";
				string aiPreviewLabel = lang == "en" ? "🧠 **AI Preview:**" : "🧠 **ИИ-превью:**";

				await bot.SendMessage(chatId,
					$"{nextHeader}\n🏆 {nextMatch.Competition}\n⚽ **{nextMatch.HomeTeam} — {nextMatch.AwayTeam}**\n🕒 {nextMatch.UtcDate:dd.MM.yyyy HH:mm} UTC\n\n{aiPreviewLabel}\n{preview}",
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

				string lastPrompt = lang == "en"
					? $"Latest Newcastle United match ({lastMatch.Competition}): {lastMatch.HomeTeam} {lastMatch.HomeScore}:{lastMatch.AwayScore} {lastMatch.AwayTeam} ({lastMatch.UtcDate:dd.MM.yyyy}). Give a concise post-match analysis in 4 sentences."
					: $"Последний матч Newcastle United ({lastMatch.Competition}): {lastMatch.HomeTeam} {lastMatch.HomeScore}:{lastMatch.AwayScore} {lastMatch.AwayTeam} ({lastMatch.UtcDate:dd.MM.yyyy}). Дай краткий анализ этой игры.";

				var review = await analyst.GenerateMatchInsightAsync(lastPrompt, lang, ct);
				string lastHeader = lang == "en" ? "🏁 **Latest Match:**" : "🏁 **Последний матч:**";
				string aiReviewLabel = lang == "en" ? "🧠 **AI Review:**" : "🧠 **ИИ-разбор:**";

				await bot.SendMessage(chatId,
					$"{lastHeader}\n🏆 {lastMatch.Competition}\n⚽ **{lastMatch.HomeTeam} {lastMatch.HomeScore} : {lastMatch.AwayScore} {lastMatch.AwayTeam}**\n📅 {lastMatch.UtcDate:dd.MM.yyyy}\n\n{aiReviewLabel}\n{review}",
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
					.Select(s => string.IsNullOrWhiteSpace(s.Username) ? $"ID:{s.ChatId}" : $"@{s.Username}")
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
}
