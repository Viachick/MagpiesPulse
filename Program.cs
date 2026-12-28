using Microsoft.EntityFrameworkCore;
using MagpiesPulse;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
builder.Services.AddDbContext<AppDbContext>(options =>
	options.UseNpgsql(connectionString));

// Включаем in-memory кэширование для снижения нагрузки на внешние API
builder.Services.AddMemoryCache();

// Регистрируем HTTP-клиенты со стандартным пайплайном отказоустойчивости (Retry + Timeout + Circuit Breaker)
builder.Services.AddHttpClient<FootballDataService>()
	.AddStandardResilienceHandler();

builder.Services.AddHttpClient<ApiFootballDetailsService>()
	.AddStandardResilienceHandler();

builder.Services.AddHttpClient<MatchAnalystService>()
	.AddStandardResilienceHandler();

builder.Services.AddHostedService<MatchSyncWorker>();
builder.Services.AddHostedService<TelegramBotWorker>();

builder.Services.AddOpenApi();

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
	var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
	await db.Database.EnsureCreatedAsync();

	// Безопасно добавляем колонку LineupNotified в существующую таблицу Matches (PostgreSQL)
	await db.Database.ExecuteSqlRawAsync(
		"ALTER TABLE \"Matches\" ADD COLUMN IF NOT EXISTS \"LineupNotified\" boolean NOT NULL DEFAULT FALSE;");
}

if (app.Environment.IsDevelopment())
{
	app.MapOpenApi();
}

app.MapGet("/", () => "MagpiesPulse API (Newcastle United Tracker & AI Analyst) is running!");
app.MapGet("/api/matches", async (AppDbContext db) =>
	await db.Matches.OrderByDescending(m => m.UtcDate).Take(10).ToListAsync());

var port = Environment.GetEnvironmentVariable("PORT") ?? "8080";
app.Run($"http://0.0.0:{port}");
