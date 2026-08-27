# Changelog

## Unreleased
- Slice B4: voiceover generation service ([`VoiceoverGenerationService`](src/MaterialFinderStudio/Services/VoiceoverGenerationService.cs)).
  `POST /Tasks/{id}/GenerateVoiceover` (optional `force=true`) enqueues a
  resumable `generate-voiceover` FetchJob that segments the latest script draft
  via `ScriptSegmenter`, upserts `VoiceoverSegment` rows (unchanged text is kept,
  changed/missing rows are reset to Pending) and persists them BEFORE synthesis;
  each pending segment is synthesized through the resolved `ITtsProvider`,
  saved to `{audio}/{orderIndex:d3}_{slug8}.mp3` with its real measured duration,
  logged as an `LlmPromptLog` (`tts.synthesize`) and persisted immediately — one
  failed segment never aborts the rest. Writes `artifacts/voiceover.json`
  (taskId, provider, voice, totalDurationSeconds, segments). Details page shows a
  Voiceover card with per-segment `<audio>` players served by
  `GET /Tasks/Audio/{id}?fileName=...` (path-traversal validated), status badges,
  error text and total duration. New config: `Tts:MinCharactersPerSegment`.
- Initial project state before slice implementation.
- Slice B3: Xiaomi MiMo TTS provider ([`MimoTtsProvider`](src/MaterialFinderStudio/Providers/Tts/Mimo/MimoTtsProvider.cs))
  as an experimental second `ITtsProvider`, selected purely via config
  (`Tts:Provider=MiMo`). Implemented against the verified official docs
  (`new-slices/mimo_doc.md`): raw `HttpClient` POST to
  `https://api.xiaomimimo.com/v1/chat/completions` with the documented
  `api-key` header, target text in an assistant message, optional style
  instruction in a user message (`MiMo:StyleInstruction`), and base64 audio
  extracted from `choices[0].message.audio.data`. Supports `wav` output and
  `pcm16` (raw 24 kHz PCM16LE mono wrapped into a WAV container on save);
  retries once on 429/5xx with a 5-second delay; never throws. Added pure C#
  WAV duration parsing ([`WavDurationReader`](src/MaterialFinderStudio/Providers/Tts/WavDurationReader.cs)).
  New config section `MiMo` (`BaseUrl`, `ApiKey`, `Model`, `Voice`,
  `OutputFormat`, `TtsPath`, `StyleInstruction`); `.env`: `MiMo__ApiKey=...`.
  Added `Newtonsoft.Json` 13.0.3 package.
- Slice B2: OpenAI TTS provider ([`OpenAiTtsProvider`](src/MaterialFinderStudio/Providers/Tts/OpenAi/OpenAiTtsProvider.cs))
  using the official `OpenAI` 2.2.0 SDK (`GetAudioClient` + `GenerateSpeechAsync`).
  Each synthesis writes an MP3 under the task audio folder and measures its real
  duration with a pure C# frame parser ([`Mp3DurationReader`](src/MaterialFinderStudio/Providers/Tts/Mp3DurationReader.cs));
  failures are returned as failed results, never thrown. New config:
  `OpenAI:TtsModel` (default `gpt-4o-mini-tts`), enabled via `Tts:Provider=OpenAI`
  (set in Development). Diagnostics endpoint `POST /Tasks/{id}/TtsSelfTest?text=...`
  returns duration + file path as JSON.
- Slice A8: startup migration is now gated behind the `Database:MigrateOnStartup`
  configuration flag (default off; on in Development). When the flag is on,
  pending EF Core migrations are applied via `MigrateAsync` at startup and a
  log line confirms it. A startup diagnostics line always logs the environment,
  the migrate-on-startup value, and the registered material providers.

### Applying migrations from the CLI
When `Database:MigrateOnStartup` is disabled (any environment except Development
by default), apply migrations explicitly:

```
dotnet ef database update --project src/MaterialFinderStudio
```

List migrations without touching the database:

```
dotnet ef migrations list --project src/MaterialFinderStudio
```

The design-time factory [`AppDbContextFactory`](src/MaterialFinderStudio/Data/AppDbContextFactory.cs)
loads `.env`-based configuration, so both commands work without extra setup as
long as `ConnectionStrings__Default` is present in `.env` or the environment.
Verify with `dotnet ef migrations list --project src/MaterialFinderStudio`.
