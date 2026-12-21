using System.Net.Http.Json;
using System.Text.Json;

namespace MagpiesPulse;

public class MatchAnalystService(HttpClient httpClient, IConfiguration config)
{
	public async Task<string> GenerateMatchInsightAsync(string promptContext, CancellationToken ct = default)
	{
		var apiKey = config["GeminiApiKey"];
		if (string.IsNullOrWhiteSpace(apiKey))
			return "ИИ-аналитика временно недоступна (не задан ключ).";

		var endpoint = string.Concat("https://", "generativelanguage.", "googleapis", ".com/v1beta/openai/chat/completions");
		using var req = new HttpRequestMessage(HttpMethod.Post, endpoint);
		req.Headers.Add("Authorization", $"Bearer {apiKey}");

		var body = new
		{
			model = "gemini-3.5-flash-lite",
			max_tokens = 850,
			messages = new[]
			{
				new
				{
					role = "system",
					content = "Ты профессиональный футбольный аналитик и эксперт по клубу Newcastle United (The Magpies). Отвечай на русском языке, кратко, структурно, с эмодзи, опираясь строго на переданную статистику матчей. Обращайся к пользователю «привет, фанат Ньюкасла» или «привет, сорока» (никогда не используй слово «сокамерник»)."
				},
				new { role = "user", content = promptContext }
			}
		};

		req.Content = JsonContent.Create(body);
		using var res = await httpClient.SendAsync(req, ct);
		if (!res.IsSuccessStatusCode)
			return "⚠️ Не удалось получить аналитику от ИИ.";

		using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
		return doc.RootElement
			.GetProperty("choices")[0]
			.GetProperty("message")
			.GetProperty("content")
			.GetString() ?? "Аналитика не сформирована.";
	}
}
