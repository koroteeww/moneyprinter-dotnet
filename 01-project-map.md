# Project Map — Material Finder Studio

This is a single-project MVP. There is no Domain/Application/Infrastructure/Web split —
one ASP.NET Core MVC project, organized by folder. That's enough separation for
something this size, and it avoids four csproj files, four sets of project references,
and four test projects for what is fundamentally one small app.

## Solution Structure
```text
MaterialFinderStudio.sln

/src
  /MaterialFinderStudio
    Controllers/
    Views/
    ViewModels/
    wwwroot/

    Models/
      Entities/
      Enums/
      Dtos/

    Data/
      AppDbContext.cs
      Configurations/
      Migrations/

    Services/
      ITaskService.cs / TaskService.cs
      IScriptGenerationService.cs / ScriptGenerationService.cs
      ISearchTermGenerationService.cs / SearchTermGenerationService.cs
      IMaterialSearchOrchestrator.cs / MaterialSearchOrchestrator.cs
      IMaterialReviewService.cs / MaterialReviewService.cs
      IArtifactWriter.cs / ArtifactWriter.cs

    Providers/
      Llm/
        IOpenAiClient.cs / OpenAiClient.cs
      Materials/
        IImageMaterialProvider.cs
        ProviderSearchRequest.cs
        ProviderImageResult.cs
        DownloadResult.cs
        Wikimedia/
        Openverse/
        Pexels/
        Pixabay/
        Coverr/
      Storage/
        IFileStorageService.cs / FileStorageService.cs

    BackgroundJobs/
    Logging/
    Configuration/

    Program.cs
    appsettings.json

/tests
  /MaterialFinderStudio.Tests
```

No separate `/docs` folder inside the solution — this planning package (the files
you're reading now) is the project documentation. If you want in-repo notes later
(e.g. quirks discovered per provider), a single `NOTES.md` at the repo root is enough.

---

## Folder Responsibilities

### Controllers / Views / ViewModels / wwwroot
- MVC controllers and views
- forms and task pages
- calling services (never calling providers or EF Core directly)
- showing task status and downloaded materials

Suggested pages:
- `/` dashboard
- `/Tasks/Create`
- `/Tasks/Details/{id}`
- `/Tasks/{id}/GenerateScript`
- `/Tasks/{id}/GenerateSearchTerms`
- `/Tasks/{id}/SearchMaterials`
- `/Tasks/{id}/Materials`

### Services
- use-case orchestration (plain classes with an interface each — no CQRS/MediatR ceremony needed at this size)
- one interface + one implementation per use case, listed above
- DTOs live in `Models/Dtos`, validation stays inline in the service method (a MVP doesn't need a separate validation pipeline)

### Models
- `Entities/` — EF Core entities
- `Enums/` — status/type enums
- `Dtos/` — shapes used to move data between Services and Controllers

Entities:
- `TaskItem`
- `ScriptDraft`
- `SearchQuery`
- `ProviderSearchRun`
- `MaterialAsset`
- `LlmPromptLog`

Enums:
- `TaskStatus`
- `ProviderSearchStatus`
- `MaterialReviewStatus`
- `SearchQueryType`

### Data
- EF Core `AppDbContext` and migrations
- entity configurations (`IEntityTypeConfiguration<T>` per entity, in `Configurations/`)

### Providers
- `Llm/` — OpenAI client implementation used by the script/search-term services
- `Materials/` — one folder per image provider, all implementing the shared `IImageMaterialProvider` interface: **Wikimedia, Openverse, Pexels, Pixabay, Coverr**
- `Storage/` — local disk file storage for downloaded materials and JSON artifacts

### BackgroundJobs
- hosted services that run script generation, search-term generation, and material search off the request thread (see slice 17)

---

## Task Folder Design
A task should have a deterministic directory:
```text
/storage/tasks/{taskId-guid}/
```

Subfolders:
```text
artifacts/
materials/wikimedia/
materials/openverse/
materials/pexels/
materials/pixabay/
materials/coverr/
```

---

## Proposed MVC ViewModels
- `TaskListItemVm`
- `TaskCreateVm`
- `TaskDetailsVm`
- `ScriptDraftVm`
- `SearchQueryVm`
- `MaterialAssetVm`
- `ProviderSearchRunVm`

---

## Configuration Sections
```json
{
  "ConnectionStrings": {
    "Default": "Host=localhost;Port=5432;Database=materialfinder;Username=postgres;Password=postgres"
  },
  "OpenAI": {
    "ApiKey": "",
    "Model": "gpt-5.4-mini"
  },
  "Storage": {
    "RootPath": "storage"
  },
  "MaterialProviders": {
    "DefaultLimitPerProvider": 10,
    "MaxLimitPerProvider": 20,
    "Enabled": ["Wikimedia", "Openverse", "Pexels", "Pixabay", "Coverr"]
  },
  "Pexels": {
    "ApiKey": ""
  },
  "Pixabay": {
    "ApiKey": ""
  },
  "Coverr": {
    "ApiKey": ""
  },
  "Openverse": {
    "BaseUrl": "https://api.openverse.org/",
    "ApiKey": ""
  },
  "Wikimedia": {
    "BaseUrl": "https://commons.wikimedia.org/w/api.php"
  }
}
```

---

## Future Extensions (not in MVP)
- TTS provider implementations
- Scene editor
- thumbnail and perceptual dedupe
- vision scoring / relevance checks
- video timeline generation
- Remotion or FFmpeg renderer
- YouTube packaging/export
