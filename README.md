# Material Finder Studio — Open-Source AI Video Generator for .NET (MoneyPrinter Alternative in C#)

**Material Finder Studio** is a free, open-source **AI video generator built on .NET 8 / C# / ASP.NET Core MVC**.
It automates the full faceless-video workflow: **AI script writing → search-term generation → stock media search → AI voiceover → scene planning → FFmpeg rendering** — all from a simple web UI, with every artifact persisted to PostgreSQL and local storage.

If you are looking for a **MoneyPrinter alternative**, a **MoneyPrinterTurbo alternative**, or a
**MoneyPrinterV2 alternative written in .NET / C#**, this project is exactly that: the same
"one topic in, finished MP4 out" idea, but as a clean ASP.NET Core MVC application you can self-host,
extend, and audit.

> 🔗 Compare with the Python originals:
> [MoneyPrinterTurbo](https://github.com/harry0703/MoneyPrinterTurbo) ·
> [MoneyPrinterV2](https://github.com/FujiwaraChoki/MoneyPrinterV2)

---

## ✨ Why Material Finder Studio?

| | Material Finder Studio | MoneyPrinterTurbo | MoneyPrinterV2 |
|---|---|---|---|
| Language | **C# / .NET 8** | Python | Python |
| UI | **ASP.NET Core MVC (server-rendered)** | Streamlit / Web API | CLI |
| Database | **PostgreSQL + EF Core** | SQLite/MySQL | files |
| License | **MIT** | MIT | - |

### Key features

- 📝 **AI script generation** — turn one topic into a structured narration script via the OpenAI API (`gpt-4o-mini` by default).
- 🔎 **Automatic search-term generation** — the LLM produces image/video search queries per script segment.
- 🖼️ **Five stock-material providers out of the box**: Wikimedia Commons, Openverse, Pexels, Pixabay, Coverr — all behind one `IImageMaterialProvider` interface, so adding your own provider is one folder + one class.
- 🗣️ **AI voiceover (TTS)** — pluggable TTS abstraction with an **OpenAI TTS** provider and a **Xiaomi MiMo TTS** provider.
- 🎬 **Video scenario generation & FFmpeg rendering** — scenes are planned per voiceover segment and rendered into a final MP4 with fades and padding (1920×1080 @ 30fps configurable).
- ✅ **Human-in-the-loop review UI** — review scripts, search terms, materials, scenarios, and renders before moving to the next step.
- ⚙️ **Resilient background jobs** — every external call is a retryable row in a `FetchJob` table; one failed provider never crashes the pipeline.
- 🪪 **License/attribution compliance** — every saved image stores license type, author, source name, source URL, and attribution text. Every research fact stores its source URL.
- 💾 **Full persistence** — results are saved to PostgreSQL *and* to disk (`storage/tasks/{taskId}/…`) after every successful call. Nothing important lives only in memory.
- 🧪 **Unit-tested** — xUnit test suite covering orchestration, JSON parsing, provider mapping, FFmpeg command planning, and more.

---

## 🧠 How it works

```text
Topic
  │
  ▼
Script generation (OpenAI)
  │
  ▼
Search-term generation (OpenAI)
  │
  ▼
Material search ──► Wikimedia · Openverse · Pexels · Pixabay · Coverr
  │                  (retryable FetchJob rows, dedupe by content hash)
  ▼
Materials review UI (approve/reject assets)
  │
  ▼
Voiceover generation (OpenAI TTS or Xiaomi MiMo TTS)
  │
  ▼
Video scenario generation (scene plan per segment)
  │
  ▼
FFmpeg render ──► final MP4
```

Everything runs inside a single ASP.NET Core MVC app:

- `Controllers/`, `Views/`, `ViewModels/` — server-rendered web UI
- `Services/` — use-case orchestration
- `Providers/Materials/` — stock-media providers
- `Providers/Llm/` — OpenAI client
- `BackgroundJobs/` — hosted-service job workers
- `Data/` — EF Core `DbContext`, configurations, migrations

---

## 🚀 Getting started

### Prerequisites

- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
- [PostgreSQL](https://www.postgresql.org/) 14+
- [FFmpeg](https://ffmpeg.org/) available on `PATH` (or set its path in config)
- API keys:
  - [OpenAI](https://platform.openai.com/) (required — scripts, search terms, TTS)
  - [Pexels](https://www.pexels.com/api/), [Pixabay](https://pixabay.com/api/docs/), [Coverr](https://coverr.co/), [Openverse](https://api.openverse.org/) (optional — providers without keys stay disabled)
  - Xiaomi MiMo API key (optional — only if you use MiMo TTS)

### 1. Clone and restore

```bash
git clone https://github.com/<your-user>/material-finder-studio.git
cd material-finder-studio
dotnet restore
```

### 2. Configure secrets

Copy `.env.example` to `.env` and fill in your values. The `.env` file is loaded at startup and **must never be committed**.

```bash
cp .env.example .env
```

```dotenv
ConnectionStrings__Default=Host=localhost;Port=5432;Database=materialfinder;Username=postgres;Password=YOUR_PASSWORD
OpenAI__ApiKey=sk-YOUR_OPENAI_KEY
OpenAI__DefaultModel=gpt-4o-mini
Pexels__ApiKey=
Pixabay__ApiKey=
Coverr__ApiKey=
Openverse__ClientId=
Openverse__ClientSecret=
MiMo__ApiKey=
```

Alternatively use `dotnet user-secrets` or environment variables — keys follow the standard
`Section__Key` configuration pattern (`OpenAi:ApiKey`, `ConnectionStrings:Default`, …).

### 3. Create the database schema

```bash
dotnet ef database update --project src/MaterialFinderStudio
```

Or set `Database:MigrateOnStartup` to `true` in `appsettings.json` once, and let the app migrate itself on first run.

### 4. Run

```bash
dotnet run --project src/MaterialFinderStudio
```

Open `https://localhost:5001` (or the URL printed in the console), create a task with a topic,
and walk through the pipeline: **Script → Search terms → Materials → Voiceover → Scenario → Render**.

### 5. Tests

```bash
dotnet test
```

---

## ⚙️ Configuration highlights

All limits are configurable in [`appsettings.json`](src/MaterialFinderStudio/appsettings.json):

- `MaterialSearch` — max results/downloads per provider, min width/height, enable/disable each of the five providers individually.
- `Render` — output resolution, FPS, scene padding, fade duration, FFmpeg path, timeout.
- `Tts` — active TTS provider and voice.
- `Storage:RootPath` — where task artifacts live (`storage` by default).

Task artifacts are stored deterministically under:

```text
/storage/tasks/{taskId}/
  artifacts/
  materials/wikimedia/
  materials/openverse/
  materials/pexels/
  materials/pixabay/
  materials/coverr/
```

---

## 🏗️ Tech stack

- **ASP.NET Core MVC (.NET 8)** — server-rendered Razor views, no SPA
- **PostgreSQL + EF Core (Npgsql)** — normalized entities, migrations, timestamps, provider metadata
- **OpenAI API** — chat completions for scripts/search terms/scenarios, audio speech for TTS
- **HttpClientFactory** — all external HTTP calls
- **Serilog** — structured console + rolling file logging
- **xUnit** — unit tests for services, JSON parsing, provider mapping, FFmpeg planning
- **FFmpeg** — final video assembly

## 🤝 Contributing

Contributions are welcome! Good first contributions:

1. A new stock-media provider implementing `IImageMaterialProvider`.
2. A new TTS provider behind the existing TTS abstraction.
3. Better attribution display in the review UI.

Please keep PRs small and vertical — one feature per PR, tests included.

## 📄 License

Released under the [MIT License](LICENSE). Stock media downloaded through the bundled providers
remains subject to each provider's own license — attribution metadata is stored for every asset so
you can comply when publishing videos.

## ⭐ Acknowledgements

Inspired by the excellent Python projects
[MoneyPrinterTurbo](https://github.com/harry0703/MoneyPrinterTurbo) and
[MoneyPrinterV2](https://github.com/FujiwaraChoki/MoneyPrinterV2) — Material Finder Studio brings
the same automated faceless-video pipeline to the **.NET ecosystem**.

If this project helps you, please ⭐ star the repository — it genuinely helps others discover it.
