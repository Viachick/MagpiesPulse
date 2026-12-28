using Microsoft.EntityFrameworkCore;

namespace MagpiesPulse;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
	public DbSet<FootballMatch> Matches => Set<FootballMatch>();
	public DbSet<Subscriber> Subscribers => Set<Subscriber>();
}

public class FootballMatch
{
	public int Id { get; set; } // Внешний ID матча из football-data.org
	public string Competition { get; set; } = string.Empty; // Premier League, Champions League и т.д.
	public string HomeTeam { get; set; } = string.Empty;
	public string AwayTeam { get; set; } = string.Empty;
	public DateTime UtcDate { get; set; }
	public string Status { get; set; } = string.Empty; // SCHEDULED, TIMED, IN_PLAY, FINISHED
	public int? HomeScore { get; set; }
	public int? AwayScore { get; set; }

	// Флаги, чтобы фоновый воркер не присылал одно уведомление дважды
	public bool PreMatchNotified { get; set; }
	public bool LineupNotified { get; set; }
	public bool PostMatchNotified { get; set; }
}

public class Subscriber
{
	public int Id { get; set; }
	public long ChatId { get; set; }
	public string? Username { get; set; }
	public DateTime SubscribedAt { get; set; } = DateTime.UtcNow;
}
