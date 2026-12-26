# MagpiesPulse — Newcastle United Match Tracker & AI Analyst (.NET 10)
![.NET Build & Test](https://github.com/Viachick/MagpiesPulse/actions/workflows/dotnet.yml/badge.svg)

An automated football analytics backend and Telegram bot built with **ASP.NET Core (Minimal API)**, **PostgreSQL (EF Core)**, **football-data.org API**, and **Google Gemini AI**.

## Key Features
- **Adaptive Live Match & Goal Tracking:** Dynamically switches polling interval from 15 minutes to **1 minute** during active matches (`IN_PLAY` / `PAUSED`), detecting score changes in real time and broadcasting instant goal alerts with AI commentary.
- **Automated Match Synchronization:** Syncs fixtures, live scores, and league standings into **PostgreSQL** via a `BackgroundService` worker.
- **Proactive AI Match Insights:** Automatically generates pre-match previews (2 hours before kickoff) and post-match analytical breakdowns using **Google Gemini API** based on recent team form and live standings.
- **Interactive Telegram Bot:** Supports `/start` (notifications subscription), `/live` (current match & live score), `/next`, `/last`, `/table` (top-6 + Newcastle United), `/fulltable` (full 20-team Premier League table with goal difference), and free-text fan Q&A.
- **Cloud-Ready Deployment:** Includes multi-stage `Dockerfile` and dynamic `PORT` binding for 24/7 cloud hosting (Render + Neon Serverless Postgres).

## Tech Stack
- **Backend:** C#, .NET 10, ASP.NET Core Minimal APIs
- **Database:** PostgreSQL (`Npgsql.EntityFrameworkCore.PostgreSQL`)
- **External APIs:** football-data.org v4, Google Gemini API (OpenAI-compatible endpoint)
- **Messaging & DevOps:** Telegram.Bot SDK, Docker, Docker Compose, .NET User Secrets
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
   ```

3. **Run the application:**
   ```bash
   dotnet run
   ```
