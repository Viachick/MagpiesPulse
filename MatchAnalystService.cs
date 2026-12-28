using System.Net.Http.Json;
using System.Text.Json;

namespace MagpiesPulse;

public class MatchAnalystService(HttpClient httpClient, IConfiguration config)
{
	public async Task<string> GenerateMatchInsightAsync(string promptContext, string lang = "ru", CancellationToken ct = default)
	{
		var apiKey = config["GeminiApiKey"];
		if (string.IsNullOrWhiteSpace(apiKey))
			return lang == "en" ? "AI analytics temporarily unavailable." : "ИИ-аналитика временно недоступна (не задан ключ).";

		var endpoint = string.Concat("https://", "generativelanguage.", "googleapis", ".com/v1beta/openai/chat/completions");
		using var req = new HttpRequestMessage(HttpMethod.Post, endpoint);
		req.Headers.Add("Authorization", $"Bearer {apiKey}");

		string systemPrompt = lang == "en"
			? "You are a professional football analyst and Newcastle United (The Magpies) expert. Reply in English, concisely, structurally, with emojis. CRITICAL RULE: Rely ONLY on the exact facts, scores, goalscorers, and stats provided in the prompt. NEVER invent or guess goalscorers, minutes, player names, head coach/manager names (do NOT mention Eddie Howe or any manager), possession percentages, or shot counts if they are not explicitly provided! Also, NEVER complain that data is missing—simply focus naturally on the scoreline, venue, competition context, and team form. Address the user as 'Hello, Magpie' or 'Howay the Lads'."
			: "Ты профессиональный футбольный аналитик и эксперт по клубу Newcastle United (The Magpies). Отвечай на русском языке, кратко, структурно, с эмодзи. КРИТИЧЕСКОЕ ПРАВИЛО: Опирайся ТОЛЬКО на точные факты, счет, авторов голов и статистику, переданные в запросе. НИКОГДА не выдумывай авторов голов, минуты, имена игроков, фамилию главного тренера (НЕ упоминай Эдди Хау или любого другого тренера!), процент владения или удары, если их нет в запросе! Также НИКОГДА не пиши фразу «в предоставленных данных отсутствуют сведения» — просто естественно анализируй сам счет, статус игры и форму команды. Обращайся к пользователю «привет, фанат Ньюкасла» или «привет, сорока» (никогда не используй слово «сокамерник»).";

		var body = new
		{
			model = "gemini-3.5-flash-lite",
			max_tokens = 850,
			messages = new[]
			{
				new { role = "system", content = systemPrompt },
				new { role = "user", content = promptContext }
			}
		};

		req.Content = JsonContent.Create(body);
		using var res = await httpClient.SendAsync(req, ct);
		if (!res.IsSuccessStatusCode)
			return lang == "en" ? "⚠️ Failed to get AI insight." : "⚠️ Не удалось получить аналитику от ИИ.";

		using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
		return doc.RootElement
			.GetProperty("choices")[0]
			.GetProperty("message")
			.GetProperty("content")
			.GetString() ?? (lang == "en" ? "No insight generated." : "Аналитика не сформирована.");
	}
}
