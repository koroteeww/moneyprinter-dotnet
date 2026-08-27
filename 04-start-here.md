# Start Here

This ZIP contains the planning package for the **Material Finder Studio** MVP.

Files:
- `00-spec-overview.md` — product and technical spec
- `01-project-map.md` — architecture and folder map (single project — see below)
- `02-roo-rules.md` — rules for Roo Code implementation
- `03-slices/` — development slices, one file per slice, in build order (start with `00-index.md`)
- `05-migration-notes.md` — if you already started coding against the old 4-project layout, read this first

## Architecture note
This is a **single ASP.NET Core MVC project**, not a multi-project Clean Architecture
solution. Folders (`Models`, `Data`, `Services`, `Providers`) give enough separation
for an app this size — see `01-project-map.md` for the full layout.

## Recommended build approach
1. Read `00-spec-overview.md`.
2. Read `01-project-map.md`.
3. Put `02-roo-rules.md` into your Roo working context / custom rules.
4. Start implementing slices from `03-slices/00-index.md`, one file at a time.
5. Do not jump ahead more than one slice at a time.

## Providers
Five providers are in scope, each with its own slice: Wikimedia, Openverse, Pexels,
Pixabay, Coverr. Pexels previously had no slice or storage folder in this package —
that's fixed now, see slice 11.

## Opinion on TTS
For later phases, keep a TTS abstraction.
Use **OpenAI TTS** as the main planned production provider.
Treat **Xiaomi Mimo TTS** as an experimental/free option later.

## Important note about Coverr
Coverr is included in the design because you asked for it.
However, depending on the current state of its API and whether image search is
practically exposed, the Coverr provider may need to begin as a stub or be limited
compared with Wikimedia/Openverse/Pexels/Pixabay.
