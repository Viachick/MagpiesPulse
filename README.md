# MagpiesPulse — Newcastle United Match Tracker & AI Analyst (.NET 10)

An automated football analytics backend and Telegram bot built with **ASP.NET Core (Minimal API)**, **PostgreSQL (EF Core)**, **football-data.org API**, and **Google Gemini AI**.

## Key Features
- **Automated Match Synchronization:** Uses a `BackgroundService` with `PeriodicTimer` to sync fixtures, live scores, and standings into **PostgreSQL**.
- **Proactive AI Match Insights:** Automatically generates pre-match previews (2 hours before kickoff) and post-match analytical breakdowns using **Google Gemini API** based on recent team form.
- **Interactive Telegram Bot:** Supports `/start` (notifications subscription), `/next`, `/last`, `/table`, and free-text fan Q&A.
- **REST API Endpoints:** Exposes `/api/matches` via ASP.NET Core Minimal APIs.

## Tech Stack
- **Backend:** C#, .NET 10, ASP.NET Core Minimal APIs
- **Database:** PostgreSQL (`Npgsql.EntityFrameworkCore.PostgreSQL`)
- **External APIs:** football-data.org v4, Google Gemini API
- **Messaging & DevOps:** Telegram.Bot SDK, Docker Compose, .NET User Secrets
