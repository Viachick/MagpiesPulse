using Microsoft.EntityFrameworkCore;
using Telegram.Bot;
using Telegram.Bot.Polling;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;

namespace MagpiesPulse;

public class TelegramBotWorker(IConfiguration config, IServiceScopeFactory scopeFactory) : BackgroundService
{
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
				await bot.SendMessage(chatId,
					"⚫⚪ **Howay the Lads!** Вы подписаны на пульс **Newcastle United**.\n\nДоступные команды:\n/live — текущий матч и live-счет\n/next — ближайший матч и ИИ-превью\n/last — результат последней игры и разбор\n/table — топ-6 и позиция в таблице АПЛ\n/fulltable — полная таблица АПЛ (20 команд)\nИли задайте любой вопрос о форме команды!",
					parseMode: ParseMode.Markdown, cancellationToken: ct);
				break;

			case "/live":
				var liveMatch = await db.Matches
					.Where(m => m.Status == "IN_PLAY" || m.Status == "PAUSED")
					.FirstOrDefaultAsync(ct);

				if (liveMatch is null)
				{
					await bot.SendMessage(chatId, "⏸ Прямо сейчас Newcastle United не играет. Нажмите /next, чтобы узнать дату следующего матча.", cancellationToken: ct);
					break;
				}

				string stateLabel = liveMatch.Status == "PAUSED" ? "Перерыв" : "Идет матч (LIVE)";
				await bot.SendMessage(chatId,
					$"🔴 **{stateLabel}**\n🏆 {liveMatch.Competition}\n⚽ **{liveMatch.HomeTeam} {liveMatch.HomeScore ?? 0} : {liveMatch.AwayScore ?? 0} {liveMatch.AwayTeam}**\n\n_Бот автоматически отслеживает голы каждую минуту и пришлет уведомление!_",
					parseMode: ParseMode.Markdown, cancellationToken: ct);
				break;

			case "/next":
				var nextMatch = await db.Matches
					.Where(m => (m.Status == "SCHEDULED" || m.Status == "TIMED") && m.UtcDate > DateTime.UtcNow)
					.OrderBy(m => m.UtcDate)
					.FirstOrDefaultAsync(ct);

				if (nextMatch is null)
				{
					await bot.SendMessage(chatId, "Ближайших запланированных матчей в календаре пока нет.", cancellationToken: ct);
					break;
				}

				var form = await MatchSyncWorker.GetLast5FormAsync(db, ct);
				var preview = await analyst.GenerateMatchInsightAsync(
					$"Ближайший матч Newcastle United ({nextMatch.Competition}): {nextMatch.HomeTeam} — {nextMatch.AwayTeam}, дата {nextMatch.UtcDate:dd.MM.yyyy HH:mm} UTC. Последние 5 игр Ньюкасла: {form}. Сделай краткое превью.", ct);

				await bot.SendMessage(chatId,
					$"📅 **Ближайший матч:**\n🏆 {nextMatch.Competition}\n⚽ **{nextMatch.HomeTeam} — {nextMatch.AwayTeam}**\n🕒 {nextMatch.UtcDate:dd.MM.yyyy HH:mm} UTC\n\n🧠 **ИИ-превью:**\n{preview}",
					parseMode: ParseMode.Markdown, cancellationToken: ct);
				break;

			case "/last":
				var lastMatch = await db.Matches
					.Where(m => m.Status == "FINISHED")
					.OrderByDescending(m => m.UtcDate)
					.FirstOrDefaultAsync(ct);

				if (lastMatch is null)
				{
					await bot.SendMessage(chatId, "Сыгранных матчей в базе пока нет.", cancellationToken: ct);
					break;
				}

				var review = await analyst.GenerateMatchInsightAsync(
					$"Последний матч Newcastle United ({lastMatch.Competition}): {lastMatch.HomeTeam} {lastMatch.HomeScore}:{lastMatch.AwayScore} {lastMatch.AwayTeam} ({lastMatch.UtcDate:dd.MM.yyyy}). Дай краткий анализ этой игры.", ct);

				await bot.SendMessage(chatId,
					$"🏁 **Последний матч:**\n🏆 {lastMatch.Competition}\n⚽ **{lastMatch.HomeTeam} {lastMatch.HomeScore} : {lastMatch.AwayScore} {lastMatch.AwayTeam}**\n📅 {lastMatch.UtcDate:dd.MM.yyyy}\n\n🧠 **ИИ-разбор:**\n{review}",
					parseMode: ParseMode.Markdown, cancellationToken: ct);
				break;

			case "/table":
				var table = await api.GetPremierLeagueTableSummaryAsync(fullTable: false, ct);
				await bot.SendMessage(chatId, table, parseMode: ParseMode.Markdown, cancellationToken: ct);
				break;

			case "/fulltable":
				var fullTable = await api.GetPremierLeagueTableSummaryAsync(fullTable: true, ct);
				await bot.SendMessage(chatId, fullTable, parseMode: ParseMode.Markdown, cancellationToken: ct);
				break;

			default:
				var recentForm = await MatchSyncWorker.GetLast5FormAsync(db, ct);
				var currentTable = await api.GetPremierLeagueTableSummaryAsync(fullTable: true, ct);

				var answer = await analyst.GenerateMatchInsightAsync(
					$"Вопрос болельщика Newcastle United: «{text}».\n\nАктуальная таблица АПЛ:\n{currentTable}\n\nПоследние 5 матчей клуба: {recentForm}.\n\nОтветь точно и по делу, опираясь на эти данные.", ct);

				await bot.SendMessage(chatId, answer, cancellationToken: ct);
				break;
		}
	}
}
