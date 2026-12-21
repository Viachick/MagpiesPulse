# MagpiesPulse — Newcastle United Match Tracker & AI Analyst (.NET 10)

An automated football analytics backend and Telegram bot built with **ASP.NET Core (Minimal API)**, **PostgreSQL (EF Core)**, **football-data.org API**, and **Google Gemini AI**.

## Key Features
- **Automated Match Synchronization:** Uses a `BackgroundService` with `PeriodicTimer` to sync fixtures, live scores, and standings into **PostgreSQL**.
- **Proactive AI Match Insights:** Automatically generates pre-match previews (2 hours before kickoff) and post-match analytical breakdowns using **Google Gemini API** based on recent team form and live league standings.
- **Interactive Telegram Bot:** Supports `/start` (notifications subscription), `/next`, `/last`, `/table` (top-6 + Newcastle United), `/fulltable` (full 20-team Premier League table with goal difference), and free-text fan Q&A.
- **REST API Endpoints:** Exposes `/api/matches` via ASP.NET Core Minimal APIs.

## Tech Stack
- **Backend:** C#, .NET 10, ASP.NET Core Minimal APIs
- **Database:** PostgreSQL (`Npgsql.EntityFrameworkCore.PostgreSQL`)
- **External APIs:** football-data.org v4, Google Gemini API (OpenAI-compatible endpoint)
- **Messaging & DevOps:** Telegram.Bot SDK, Docker Compose, .NET User Secrets

## Quick Start

1. **Start PostgreSQL database:**
   ```bash
   docker compose up -d
   ```

2. **Configure API keys using .NET User Secrets:**
   ```bash
   dotnet user-secrets set "FootballDataApiKey" "YOUR_FOOTBALL_DATA_API_KEY"
   dotnet user-secrets set "GeminiApiKey" "YOUR_GEMINI_API_KEY"
   dotnet user-secrets set "TelegramBotToken" "YOUR_TELEGRAM_BOT_TOKEN"
   ```

3. **Run the application:**
   ```bash
   dotnet run
   ```
