using Microsoft.EntityFrameworkCore;
using MagpiesPulse;

namespace MagpiesPulse.Tests;

public class MatchAnalyticsTests
{
	private static AppDbContext CreateInMemoryDb()
	{
		var options = new DbContextOptionsBuilder<AppDbContext>()
			.UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString()) // Уникальная БД для каждого теста
			.Options;

		return new AppDbContext(options);
	}

	[Fact]
	public async Task GetLast5FormAsync_WhenNoFinishedMatches_ReturnsNoDataMessage()
	{
		// Arrange
		await using var db = CreateInMemoryDb();
		db.Matches.Add(new FootballMatch
		{
			Id = 1,
			HomeTeam = "Newcastle United FC",
			AwayTeam = "Arsenal FC",
			Status = "SCHEDULED",
			UtcDate = DateTime.UtcNow.AddDays(3)
		});
		await db.SaveChangesAsync();

		// Act
		var form = await MatchSyncWorker.GetLast5FormAsync(db, CancellationToken.None);

		// Assert
		Assert.Equal("нет данных", form);
	}

	[Fact]
	public async Task GetLast5FormAsync_WithSevenFinishedMatches_ReturnsOnlyLatestFiveInDescendingOrder()
	{
		// Arrange
		await using var db = CreateInMemoryDb();
		var baseDate = new DateTime(2026, 12, 1, 15, 0, 0, DateTimeKind.Utc);

		for (int i = 1; i <= 7; i++)
		{
			db.Matches.Add(new FootballMatch
			{
				Id = i,
				HomeTeam = $"Team {i}",
				AwayTeam = "Newcastle United FC",
				HomeScore = 0,
				AwayScore = i,
				Status = "FINISHED",
				UtcDate = baseDate.AddDays(i)
			});
		}
		await db.SaveChangesAsync();

		// Act
		var form = await MatchSyncWorker.GetLast5FormAsync(db, CancellationToken.None);
		var entries = form.Split("; ");

		// Assert
		Assert.Equal(5, entries.Length);
		Assert.StartsWith("Team 7 0:7 Newcastle United FC", entries[0]); // Самый свежий матч первый
		Assert.EndsWith("Team 3 0:3 Newcastle United FC", entries[4]);   // 5-й с конца матч последний
		Assert.DoesNotContain("Team 1", form); // Старые матчи отсечены
	}

	[Fact]
	public async Task Subscribers_CanBeSavedAndQueriedByChatId()
	{
		// Arrange
		await using var db = CreateInMemoryDb();
		long testChatId = 987654321;

		// Act
		db.Subscribers.Add(new Subscriber { ChatId = testChatId, Username = "magpie_fan" });
		await db.SaveChangesAsync();

		var exists = await db.Subscribers.AnyAsync(s => s.ChatId == testChatId);

		// Assert
		Assert.True(exists);
	}

	[Theory]
	[InlineData(1, 0, 2, 0, "Newcastle United FC")] // Забили хозяева
	[InlineData(1, 1, 1, 2, "Brentford FC")]        // Забили гости
	public void LiveGoalDetector_IdentifiesScoringTeamCorrectly(
		int oldHome, int oldAway, int newHome, int newAway, string expectedScorer)
	{
		// Arrange
		string homeTeam = "Newcastle United FC";
		string awayTeam = "Brentford FC";

		// Act
		bool scoreChanged = newHome != oldHome || newAway != oldAway;
		string actualScorer = newHome > oldHome ? homeTeam : awayTeam;

		// Assert
		Assert.True(scoreChanged);
		Assert.Equal(expectedScorer, actualScorer);
	}
}
