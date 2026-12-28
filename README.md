# MagpiesPulse — Newcastle United Match Tracker & AI Analyst (.NET 10)
![.NET Build & Test](https://github.com/Viachick/MagpiesPulse/actions/workflows/dotnet.yml/badge.svg)

An automated football analytics backend and bilingual Telegram bot built with **ASP.NET Core (Minimal API)**, **PostgreSQL (EF Core)**, **football-data.org API**, **ESPN Public API**, and **Google Gemini AI**.

## Key Features
- **Adaptive Live Match & Goal Tracking:** Dynamically switches polling interval from 15 minutes to **1 minute** during active matches (`IN_PLAY` / `PAUSED`), detecting score changes in real time and broadcasting instant goal alerts with AI commentary.
- **Starting Lineups & Post-Match Stats (Multi-API):** Automatically fetches official Starting XI and tactical formations for both teams 45 minutes before kick-off, plus real goalscorers, possession, shots on target, and corners after full-time via **ESPN Public API** (no extra API key required).
- **Grounded AI Match Insights:** Generates pre-match previews (2 hours before kickoff) and post-match analytical breakdowns using **Google Gemini API** strictly grounded in verified match statistics, recent team form, and live standings to prevent hallucinations.
- **Bilingual Interactive Telegram Bot (`EN` / `RU`):** Features one-tap inline keyboard navigation (`CallbackQuery`), auto-detects user language from Telegram settings, and supports `/start`, `/live`, `/next`, `/last`, `/table`, `/fulltable`, `/lang`, `/stats` (admin-only subscriber metrics), and free-text fan Q&A.
- **Caching, Resilience & Cloud Deployment:** Uses `IMemoryCache` and Polly resilience policies (`Retry`, `Timeout`, `Circuit Breaker`), packaged in a multi-stage `Dockerfile` for 24/7 hosting (Render + Neon Serverless Postgres).

## Tech Stack
- **Backend:** C#, .NET 10, ASP.NET Core Minimal APIs
- **Database:** PostgreSQL (`Npgsql.EntityFrameworkCore.PostgreSQL`)
- **External APIs:** football-data.org v4, ESPN Public Soccer API, Google Gemini API (OpenAI-compatible endpoint)
- **Messaging & DevOps:** Telegram.Bot SDK, Docker, Docker Compose, GitHub Actions CI/CD, .NET User Secrets
- **Testing:** xUnit, EF Core In-Memory Database
- **Performance & Resilience:** IMemoryCache, Microsoft.Extensions.Http.Resilience (Polly)

## Quick Start

1. **Start local PostgreSQL database:**
   ```bash
   docker compose up -d
   ```

2. **Configure API keys using .NET User Secrets:**
   ```bash
   dotnet user-secrets set "FootballDataApiKey" "YOUR_FOOTBALL_DATA_API_KEY"
   dotnet user-secrets set "GeminiApiKey" "YOUR_GEMINI_API_KEY"
   dotnet user-secrets set "TelegramBotToken" "YOUR_TELEGRAM_BOT_TOKEN"
   dotnet user-secrets set "AdminChatId" "YOUR_TELEGRAM_CHAT_ID"
   ```

3. **Run tests and start the application:**
   ```bash
   dotnet test
   dotnet run
   ```
