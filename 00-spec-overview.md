# Material Finder Studio — MVP Spec

> This is an MVP. One ASP.NET Core project, small vertical slices, minimal ceremony.
> See `01-project-map.md` for the (deliberately simple) project structure.

## 1. Purpose
Build a **.NET 8 ASP.NET Core web application** with a **PostgreSQL + EF Core** backend that accepts a **video topic**, asks an LLM to generate a **voiceover script draft** plus **image search terms**, then searches and stores **image materials** from external providers.

This MVP **does not** generate voiceover or final video yet. It only prepares and stores the research/material package that can be used later by TTS and video-rendering modules.

The core idea is inspired by the useful part of MoneyPrinter-style workflows:
1. User enters a topic.
2. LLM generates a script draft.
3. LLM generates search terms or scene-level material needs.
4. App queries material providers.
5. App downloads and stores materials on disk.
6. App stores metadata in PostgreSQL.
7. App saves a `script.json` package and search results for later review.

---

## 2. Tech Stack
- **.NET 8**
- **ASP.NET Core MVC** web UI
- **Single project** — no Domain/Application/Infrastructure/Web split. Folders inside one project are enough separation at this size (see `01-project-map.md`).
- **PostgreSQL**
- **Entity Framework Core**
- **OpenAI API** for script + search-term generation
- **HttpClientFactory** for provider APIs
- **Background jobs** with hosted services and database-backed job state (keep simple; no Hangfire in MVP unless needed later)
- **Local file storage** on disk for downloaded materials and generated JSON artifacts
- **Serilog** for logs (console + rolling file)

---

## 3. Scope of MVP
### In scope
- Create project/task from UI by entering a topic.
- Generate script draft using OpenAI.
- Generate image search terms from the script.
- Search image materials from these providers (api key provided by user and saved in .env file):
  1) Wikimedia Commons (https://www.mediawiki.org/wiki/API:Search_and_discovery)
  2) Openverse with api key (API at https://api.openverse.org/v1/)
  3) Pexels with Api Key (https://www.pexels.com/api/documentation/)
  4) Pixabay with Api key (https://pixabay.com/api/docs/)
  5) Coverr with Api key (https://api.coverr.co/docs/)
- Limit search and download volume per provider (for example 10–20 items per provider per task).
- Download selected materials to local disk.
- Save metadata and file paths to PostgreSQL.
- Save a `script.json` artifact to disk.
- Provide a web UI to inspect task, script, queries, providers, and downloaded materials.
- Allow manual approve/reject/favorite on each material.
- Keep provider usage and downloaded files traceable with license/author/source URL metadata.

### Out of scope for MVP
- Voiceover generation
- TTS audio storage
- Video rendering
- Subtitle generation
- Timeline / scene editor
- Auto-publishing to YouTube/TikTok

---

## 4. Product Goals
1. **Reliable ingestion**: provider results are stored with metadata and download status.
2. **Traceability**: every material knows which task, provider, query, license, and source URL it came from.
3. **Roo-friendly development**: small slices, easy testing, clean compile state at each step.
4. **Future extensibility**: TTS and video layers can be added later without redesigning the data model.

---

## 5. User Stories
### Story A — Create task
As a user, I enter a topic like `Why Erling Haaland is so popular` and click **Create Task**.

### Story B — Generate script
As a user, I want the app to generate a concise script draft for voiceover so the system has context for material search.

### Story C — Generate search terms
As a user, I want the app to generate targeted image search terms from the script so it can find useful materials.

### Story D — Search providers
As a user, I want the app to query multiple sources and store candidate images from each one.

### Story E — Review results
As a user, I want to review found materials, see provider/source/license information, and approve/reject them.

### Story F — Export package later
As a future user, I want a structured `script.json` and task dataset so I can later feed it into TTS/video-generation steps.

---

## 6. Core Workflow
1. User creates task with topic.
2. App stores task in DB with status `Created`.
3. User clicks `Generate Script`.
4. App calls OpenAI and stores:
   - script title
   - hook
   - main script text
   - optional sections/scenes
5. App writes `script.json` to task folder.
6. User clicks `Generate Search Terms`.
7. App calls OpenAI to produce:
   - global search terms
   - optional scene-level image needs
8. App stores queries in DB.
9. User clicks `Search Materials`.
10. App queries enabled providers.
11. App stores raw provider items and downloads up to configured limits.
12. App writes files under task folder and saves paths and metadata to DB.
13. User reviews materials in UI.

---

## 7. Suggested Storage Layout
```text
/storage
  /tasks
    /{taskId-guid}
      /artifacts
        script.json
        search-terms.json
      /materials
        /wikimedia
        /openverse
        /pexels
        /pixabay
        /coverr
```

### Example file naming
Use deterministic but readable naming:
```text
{provider}_{providerItemId}_{slugified-title}.{ext}
```

If title is unavailable:
```text
{provider}_{providerItemId}_{guid}.{ext}
```

---

## 8. Database Model (high level)
### Task
Represents one topic / work item.

Fields:
- Id
- Topic
- Status
- CreatedAtUtc
- UpdatedAtUtc
- TaskFolderPath
- Notes

### ScriptDraft
Stores LLM-generated script.

Fields:
- Id
- TaskId
- ModelName
- PromptVersion
- ScriptTitle
- Hook
- FullText
- JsonPayload
- CreatedAtUtc

### SearchQuery
Stores generated search term(s).

Fields:
- Id
- TaskId
- ScriptDraftId
- QueryText
- QueryType (`Global`, `SceneSpecific`)
- SceneNumber (nullable)
- OrderIndex
- CreatedAtUtc

### ProviderSearchRun
One execution of a provider search.

Fields:
- Id
- TaskId
- ProviderName
- QueryText
- Status
- RequestedLimit
- ReturnedCount
- DownloadedCount
- StartedAtUtc
- FinishedAtUtc
- ErrorMessage

### MaterialAsset
Represents one stored media item.

Fields:
- Id
- TaskId
- ProviderSearchRunId
- ProviderName
- ProviderAssetId
- Title
- Description
- SourcePageUrl
- DownloadUrl
- LocalFilePath
- ThumbnailUrl
- Width
- Height
- MimeType
- FileSizeBytes
- AuthorName
- LicenseName
- LicenseUrl
- AttributionText
- TagsJson
- HashSha256
- ReviewStatus (`New`, `Approved`, `Rejected`, `Favorite`)
- CreatedAtUtc

### LlmPromptLog
Stores prompt/response/debug traces.

Fields:
- Id
- TaskId
- Purpose (`ScriptGeneration`, `SearchTermsGeneration`)
- ModelName
- PromptText
- ResponseText
- CreatedAtUtc

---

## 9. Provider Abstraction
Create a common provider interface:

```csharp
public interface IImageMaterialProvider
{
    string ProviderName { get; }

    Task<IReadOnlyList<ProviderImageResult>> SearchAsync(
        ProviderSearchRequest request,
        CancellationToken cancellationToken);

    Task<DownloadResult> DownloadAsync(
        ProviderImageResult item,
        string targetDirectory,
        CancellationToken cancellationToken);
}
```

### ProviderSearchRequest
- QueryText
- Limit
- Orientation (optional)
- MinWidth (optional)
- MinHeight (optional)

### ProviderImageResult
- ProviderAssetId
- Title
- Description
- SourcePageUrl
- DownloadUrl
- ThumbnailUrl
- Width
- Height
- MimeType
- AuthorName
- LicenseName
- LicenseUrl
- AttributionText
- Tags
- ExtraMetadataJson

---

## 10. LLM Design
Use OpenAI as the primary LLM for MVP.

### Script generation prompt goals
The script should be:
- concise
- factual in tone (but source verification can be a later feature)
- suitable for future voiceover
- structured enough to inspire material search

Expected output schema:
```json
{
  "title": "...",
  "hook": "...",
  "summary": "...",
  "script": "full voiceover-ready text",
  "scenes": [
    {
      "sceneNumber": 1,
      "goal": "...",
      "visualNeed": "..."
    }
  ]
}
```

### Search-term generation prompt goals
Generate:
- 5–12 total image-oriented search terms
- specific enough to avoid junk
- optionally scene-level terms
- no broad nonsense like `technology`, `internet`, `cute animal` unless truly relevant

Expected output schema:
```json
{
  "globalTerms": ["..."],
  "sceneTerms": [
    {
      "sceneNumber": 1,
      "terms": ["...", "..."]
    }
  ]
}
```

---

## 11. Opinion on TTS (for future phases)
Although this MVP does not generate audio yet, the architecture should anticipate TTS.

### Recommendation
- **Default future production provider**: **OpenAI TTS**
- **Optional experimental / cost-saving provider**: Xiaomi Mimo TTS or other free TTS providers, behind a provider abstraction

### Why
- OpenAI TTS is better for long-term maintainability, API consistency, and integration quality.
- Free TTS can be excellent for experiments, but quality, availability, terms, and reliability may change.

### Design decision now
Add a placeholder interface for later:
```csharp
public interface ITtsProvider
{
    string ProviderName { get; }
}
```

But **do not implement full TTS in MVP**.

---

## 12. Non-Functional Requirements
- Clean compile on .NET 8.
- PostgreSQL migrations must work from CLI.
- Provider failures must not crash the whole app.
- Downloads should be retryable.
- The app should work even if only one provider is configured.
- Configurable provider limits.
- All secrets in configuration / user secrets / env vars.
- No Python required.

---

## 13. Success Criteria for MVP
The app is successful if:
1. A user can create a topic-driven task in the UI.
2. A script draft is generated and persisted.
3. Search terms are generated and persisted.
4. At least Wikimedia + Openverse + Pexels + Pixabay work end-to-end (Coverr is best-effort, see slice 13).
5. Downloaded materials are visible in UI with source and license metadata.
6. A `script.json` artifact exists on disk for each task.
7. The system structure is ready for future TTS/video steps.
