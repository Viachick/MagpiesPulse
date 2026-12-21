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
		// Сразу выполняем первичную синхронизацию при запуске приложения
		await SyncAndNotifyAsync(stoppingToken);

		using var timer = new PeriodicTimer(TimeSpan.FromMinutes(15));
		while (await timer.WaitForNextTickAsync(stoppingToken))
		{
			await SyncAndNotifyAsync(stoppingToken);
		}
	}

	public async Task SyncAndNotifyAsync(CancellationToken ct)
	{
		try
		{
			using var scope = scopeFactory.CreateScope();
			var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
			var api = scope.ServiceProvider.GetRequiredService<FootballDataService>();
			var analyst = scope.ServiceProvider.GetRequiredService<MatchAnalystService>();

			var freshMatches = await api.FetchNewcastleMatchesAsync(ct);

			foreach (var item in freshMatches)
			{
				var existing = await db.Matches.FindAsync([item.Id], ct);
				if (existing is null)
				{
					db.Matches.Add(item);
				}
				else
				{
					existing.Status = item.Status;
					existing.UtcDate = item.UtcDate;
					existing.HomeScore = item.HomeScore;
					existing.AwayScore = item.AwayScore;
				}
			}
			await db.SaveChangesAsync(ct);

			// Проверяем события для рассылки подписчикам
			var subscribers = await db.Subscribers.Select(s => s.ChatId).ToListAsync(ct);
			var botToken = config["TelegramBotToken"];
			if (subscribers.Count == 0 || string.IsNullOrWhiteSpace(botToken)) return;

			var bot = new TelegramBotClient(botToken);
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
					$"Скоро матч ({upcoming.Competition}): {upcoming.HomeTeam} — {upcoming.AwayTeam} ({upcoming.UtcDate:dd.MM HH:mm} UTC). Форма Ньюкасла: {last5}. Дай краткое превью и прогноз в 4-5 предложениях.", ct);

				var msg = $"⚫⚪ **Скоро матч Newcastle United!**\n🏆 {upcoming.Competition}\n⚽ **{upcoming.HomeTeam} — {upcoming.AwayTeam}**\n🕒 Начало: {upcoming.UtcDate:dd.MM.yyyy HH:mm} UTC\n\n🧠 **ИИ-превью:**\n{insight}";
				await BroadcastAsync(bot, subscribers, msg, ct);

				upcoming.PreMatchNotified = true;
				await db.SaveChangesAsync(ct);
			}

			// 2. Итоги после финального свистка (за последние 24 часа)
			var finished = await db.Matches
				.Where(m => !m.PostMatchNotified && m.Status == "FINISHED" && m.UtcDate >= now.AddHours(-24))
				.FirstOrDefaultAsync(ct);

			if (finished is not null)
			{
				var insight = await analyst.GenerateMatchInsightAsync(
					$"Завершился матч ({finished.Competition}): {finished.HomeTeam} {finished.HomeScore}:{finished.AwayScore} {finished.AwayTeam}. Дай эмоциональный и точный разбор результата для болельщиков Ньюкасла в 4 предложениях.", ct);

				var msg = $"🏁 **Матч завершен!**\n🏆 {finished.Competition}\n⚽ **{finished.HomeTeam} {finished.HomeScore} : {finished.AwayScore} {finished.AwayTeam}**\n\n🧠 **ИИ-разбор:**\n{insight}";
				await BroadcastAsync(bot, subscribers, msg, ct);

				finished.PostMatchNotified = true;
				await db.SaveChangesAsync(ct);
			}
		}
		catch (Exception ex)
		{
			logger.LogError(ex, "Ошибка при синхронизации матчей Newcastle United.");
		}
	}

	private static async Task BroadcastAsync(ITelegramBotClient bot, List<long> chatIds, string text, CancellationToken ct)
	{
		foreach (var chatId in chatIds)
		{
			try { await bot.SendMessage(chatId, text, parseMode: ParseMode.Markdown, cancellationToken: ct); }
			catch { /* Игнорируем пользователей, заблокировавших бота */ }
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
}
