# AGENTS.md

## Project Overview

Church website for Brentwood Hills Primitive Baptist Church (bhpbc.org), a Primitive Baptist church located in East Fort Worth, Texas, near the Brentwood Hills neighborhood. Replaces an aging Django site. Provides static page management, sermon hosting, and podcast RSS feed.

## Repository Structure

```
church_website/
├── first_prompt.md          # Original project requirements
├── docker-compose.yml       # PostgreSQL container only (MVP)
├── .github/workflows/       # deploy.yml + tests.yml (API integration + e2e on PRs)
├── server/                  # .NET 10 backend
│   ├── ChurchWebsite.slnx
│   ├── src/
│   │   ├── ChurchWebsite.Core/          # Entities, interfaces
│   │   ├── ChurchWebsite.Infrastructure/ # Dapper, DB, Auth, Repositories
│   │   └── ChurchWebsite.Api/           # FastEndpoints, Program.cs
│   └── tests/
│       └── ChurchWebsite.Api.IntegrationTests/ # xUnit + Testcontainers + faked transcription
└── app/                     # Vue 3 frontend
    ├── src/
    │   ├── views/             # Page views
    │   ├── components/        # Shared components (NavMenu, ImageUploadHelper)
    │   ├── stores/            # Pinia stores (auth)
    │   ├── router/            # Vue Router
    │   └── api/               # Axios client
    ├── e2e/                 # Playwright specs, helpers, stack orchestrator, committed *-snapshots/
    ├── playwright.config.ts
    └── vite.config.ts
```

## Tech Stack

- **Backend:** .NET 10, FastEndpoints v8, Dapper, PostgreSQL, JWT authentication, BCrypt
- **Frontend:** Vue 3 (Composition API), TypeScript, Vite, Quasar v2, Pinia, Axios, `marked` for Markdown rendering
- **Database:** PostgreSQL 16 (Docker container)
- **Orchestration:** .NET Aspire AppHost (`server/ChurchWebsite.AppHost`) in dev; **`Aspire.Hosting.JavaScript`** → `AddViteApp` (Node hosting; the older `AddNodeApp` API is gone)
- **Dev Proxy:** Vite forwards `/api` and `/uploads` → API. Under Aspire the target is injected via `VITE_API_PROXY_TARGET` (falls back to `http://localhost:5001` standalone)

## Development Workflow

1. **Branching:** Create feature branches from `main`. Do NOT push directly to `main`.
2. **Commits:** Make focused commits with conventional commit style messages.
3. **Pull Requests:** Open PRs on GitHub for all feature work.
4. **Testing:** CI runs both automated suites on every PR (see **Automated Testing** below). After intentional visual changes, refresh e2e baselines with `npm run test:e2e:update` and commit them in the same PR. Smoke test via curl for quick manual checks.

## Running Locally

### Preferred: .NET Aspire AppHost (launches everything)

```bash
export SSL_CERT_DIR="$HOME/.aspnet/dev-certs/trust:/usr/lib/ssl/certs"
cd server/ChurchWebsite.AppHost
dotnet run
```

> The `SSL_CERT_DIR` export is required on Linux so OpenSSL-based clients trust the Aspire dev certificate. Without it, the dashboard logs `UntrustedRoot` errors while watching interactions ("The SSL connection could not be established... UntrustedRoot") **and the API loses the system CA bundle** — outbound HTTPS to external services (e.g. AssemblyAI transcript uploads) fails with `PartialChain` (`AuthenticationException: The remote certificate is invalid because of errors in the certificate chain`). Add the export to your shell profile to avoid repeating it.

Launches PostgreSQL container, API, and Vue dev server together. Open the Aspire dashboard (URL + login token printed in the log) to see resource status, logs, and the assigned ports. The Vite proxy target and DB connection string are injected automatically via `WithEnvironment`/`WithReference`, so no manual port wiring is needed.

### Manual / standalone (still supported)

```bash
# Start database
docker compose up -d

# Backend
cd server/src/ChurchWebsite.Api
dotnet run
# (uses launchSettings.json → http://localhost:5001)

# Frontend (separate terminal)
cd app
npm run dev
# (uses Vite proxy to backend on port 5001)
```

> Do not run both workflows at once — the AppHost creates its own anonymous Postgres container on a random port, which conflicts with the compose container.

## Automated Testing

Two suites guard against regressions (especially from agentic dependency/security updates). Both run in CI (`.github/workflows/tests.yml`, `ubuntu-24.04`) on PRs + pushes to `main`. **Neither ever calls AssemblyAI — zero transcription/summarization cost.**

### API integration tests — `server/tests/ChurchWebsite.Api.IntegrationTests`

```bash
dotnet test server/tests/ChurchWebsite.Api.IntegrationTests
```

- xUnit + FluentAssertions (pinned 7.2.0, Apache-2.0) + `WebApplicationFactory<Program>` + Testcontainers PostgreSQL 16 (a throwaway container per fixture; SSH.NET pinned 2026.0.1 over the vulnerable transitive; likewise `Microsoft.Bcl.Cryptography` pinned 10.0.16 in Infrastructure over the vulnerable 10.0.2 transitive via `Microsoft.IdentityModel.Tokens` — CVE-2026-128145, ships to prod).
- `ChurchWebsiteApiFactory` swaps `ITranscriptionService` for `FakeTranscriptionService`, points AssemblyAI URLs at the dead port `http://127.0.0.1:9`, overrides the key via env var, and redirects storage to temp dirs.
- **Config overrides are applied as `__`-delimited process environment variables, not `ConfigureAppConfiguration`** — Program.cs reads the connection string, JWT, and storage paths from `builder.Configuration` BEFORE `Build()`, where configure callbacks haven't run yet. Env vars also load after user-secrets, so a real local AssemblyAI key can never leak into a test run.
- Two collections: `Api` (background poller removed → deterministic endpoint tests) and `Pipeline` (real `TranscriptionProcessingService` polling at 1s against the fake). Parallelization disabled; DB reset + uploads cleaned + fake reset before every test.
- Tests assert the contract the Vue UI relies on: camelCase DTO props, 202-on-episode-create, `{ errors: { key: [msgs] } }` 400 bodies, 401 (not 403) on auth failure, nav/list ordering, filter semantics, RSS enclosure/transcript-link shape.

### UI e2e tests — `app/e2e` (Playwright)

```bash
cd app
npm run test:e2e           # boots its own stack via the webServer hook
npm run test:e2e:update    # refresh baselines after an INTENTIONAL visual change
npm run test:e2e:report    # open the HTML report
```

- `e2e/start-stack.mjs` orchestrates the full stack on **fixed ports**: Postgres `54330` (named container `churchwebsite-e2e-pg-54330`), API `5090`, Vite `5190` — deliberately different from every dev workflow so nothing collides. Seeds deterministic pages/episodes (fixed UUIDs, dates, files on disk incl. a committed silent MP3 `e2e/fixtures/silence.mp3`). The e2e API runs with a blank `AssemblyAI__ApiKey` + dead URLs.
- Chromium-only, `colorScheme: 'light'`, `timezoneId: 'America/Chicago'`, `locale: 'en-US'`, workers=1 → deterministic on Linux (local + CI match).
- **Pixel baselines are committed** in `app/e2e/*-snapshots/` (`toHaveScreenshot`, `maxDiffPixelRatio: 0.01`, animations disabled) alongside DOM-structure/computed-style assertions (brand colors, fonts, grid columns, radii, aria states).
- **Cost safety rules for e2e specs:** never create sermons through the UI (no skipTranscription checkbox in PodcastCreateView); never confirm Transcribe / Retry Transcription / Retry Summary / Regenerate Summary dialogs (open + Cancel only); never save the sermon edit form. Presence-only assertions for those buttons. Page CRUD via UI is fine but must clean up after itself (created page: published, Show-in-Nav OFF, deleted at test end).
- If CI rendering drifts from local baselines: run the **Tests** workflow via `workflow_dispatch` with `regenerate_e2e_baselines` → download the `e2e-baselines` artifact → commit.
- `reuseExistingServer: !CI` — locally a stack already running on the fixed ports is reused; `e2e/global-setup.ts` probes a DB-backed endpoint first so a stale/unhealthy reused stack fails in seconds instead of mid-suite. The Postgres container from a previous run is orphaned by Playwright's SIGKILL teardown and auto-removed at the next stack start.

## Authentication

- Superadmin seeded on startup: `admin` / `testing123`
- JWT token returned from `POST /api/auth/login`
- Token stored in `localStorage` and attached via Axios interceptor
- Role-based: `Admin` role required for all admin endpoints
- `User.Identity.IsAuthenticated` checked in `GetPageEndpoint` for unpublished pages

## Domain Model

### User
- `Id` (UUID)
- `Username`, `PasswordHash` (BCrypt)
- `Role` (Admin)
- `CreatedAt`

### Page
- `Id` (UUID)
- `Slug` (URL-friendly, unique, auto-generated from title)
- `Title`, `Body`
- `IsMarkdown` (bool)
- `IsPublished` (bool, default true)
- `ShowInNav` (bool, default true)
- `NavTitle` (string, max 25 chars, defaults to title)
- `UpdatedAt`

### PodcastEpisode
- `Id` (UUID)
- `Title`, `SpeakerName`, `Description` (nullable), `SeriesName` (nullable)
- `AudioFilePath`, `AudioFileName`, `AudioFileSize`, `AudioContentType`
- `PublishedAt`, `CreatedAt`, `UpdatedAt`
- `TranscriptStatus` (`none | queued | processing | completed | error`)
- `TranscriptFilePath` (path to generated `.txt`)
- `AssemblyAiTranscriptId` (AssemblyAI job id for polling)
- `TranscriptError` (nullable)
- `SummaryStatus` (`none | processing | completed | error`) — summary runs independently of transcription; a failed summary doesn't flip transcript status
- `SummaryError` (nullable)
- `Tags` (many-to-many via `episode_tags`)

## API Endpoints

| Method | Path | Access | Purpose |
|--------|------|--------|---------|
| POST | `/api/auth/login` | Anonymous | Login, returns JWT |
| POST | `/api/auth/change-password` | Admin | Change own password (requires current password) |
| GET | `/api/pages` | Admin | List all pages |
| GET | `/api/pages/nav` | Anonymous | List published nav pages |
| GET | `/api/pages/{slug}` | Anonymous | Get single page (404 if unpublished + anon) |
| POST | `/api/pages` | Admin | Create page |
| PUT | `/api/pages/{slug}` | Admin | Update page |
| DELETE | `/api/pages/{slug}` | Admin | Delete page |
| POST | `/api/images` | Admin | Upload image (returns public URL) |
| GET | `/api/podcast/episodes` | Anonymous | List published episodes |
| GET | `/api/podcast/episodes/{id}` | Anonymous | Get single episode |
| POST | `/api/podcast/episodes` | Admin | Create episode (triggers transcription unless `skipTranscription=true`) |
| PUT | `/api/podcast/episodes/{id}` | Admin | Update episode (re-transcribes if audio replaced) |
| DELETE | `/api/podcast/episodes/{id}` | Admin | Delete episode |
| POST | `/api/podcast/episodes/{id}/retry-transcription` | Admin | Start or re-submit transcription when status is `none`/`error` (new AssemblyAI job, new cost) |
| POST | `/api/podcast/episodes/{id}/retry-summary` | Admin | Re-run LLM summary from saved transcript (new cost) |
| POST | `/api/podcast/episodes/{id}/regenerate-cover` | Admin | Rebuild one episode's placeholder cover from current metadata (400 if a custom cover file exists) |
| POST | `/api/admin/podcast/episodes/regenerate-covers` | Admin | Emergency batch cover regeneration, no UI button — script it (missing files only; `{"force":true}` rebuilds all placeholders) |
| GET | `/podcast/rss` | Anonymous | Podcast RSS feed |
| GET | `/api/admin/dashboard` | Admin | Admin dashboard stub |

## Frontend Routes

| Path | Component | Access |
|------|-----------|--------|
| `/` | HomeView | Public (dynamic slug: home) |
| `/:slug` | HomeView | Public (any page slug) |
| `/login` | LoginView | Anonymous |
| `/admin` | AdminView | Admin (route guard) |
| `/admin/pages/create` | PageCreateView | Admin |
| `/admin/pages/:slug/edit` | PageEditorView | Admin |

## Database Conventions

- Dapper + Npgsql with snake_case column names
- `DefaultTypeMap.MatchNamesWithUnderscores = true` in Program.cs for PascalCase mapping
- Schema and seeding in-code via `DbInitializer` (runs on app startup)
- Migration strategy: `ALTER TABLE ADD COLUMN` checks in `DbInitializer` for schema changes

## Important Patterns

### Slug Generation
```
Lowercase → Remove special chars → Replace spaces with hyphens → Collapse multiple hyphens → Trim edges
```

### Markdown Rendering
- `marked` package converts Markdown → HTML on the frontend
- `v-html` renders the result
- HomeView uses a computed `renderedBody` property
- Images are uploaded via `POST /api/images` and inserted with standard Markdown syntax `![alt](url)` or HTML `<img>`

### Nav Menu
- `GET /api/pages/nav` filters: `ShowInNav = true AND IsPublished = true`
- Desktop: horizontal toolbar nav with active state highlighting
- Mobile: `q-drawer` with hamburger toggle
- Active state uses `bg-white text-dark` for contrast (NOT `text-primary` which clashed with `text-white`)

### Page Visibility Logic
- Unpublished pages: `404` for anonymous users
- Admins can view unpublished pages with an orange banner warning
- `GetPageEndpoint` checks `User.Identity?.IsAuthenticated`

### Sermon Cover Placeholders
- Episodes without an uploaded cover get a generated SVG placeholder (`SermonPlaceholderImageGenerator` → `uploads/images/sermon-placeholder-{episodeId}_{guid}.svg`), created on episode create and rebuilt on any metadata update while the cover is a placeholder.
- **Single episode:** `POST /api/podcast/episodes/{id}/regenerate-cover` rebuilds one placeholder from the episode's current metadata — for title changes or speaker-name corrections made outside the edit form. Returns the updated DTO. Rejects (400) episodes whose custom uploaded cover file exists; a custom cover whose file is lost is replaced with a placeholder. Admin UI: **Regenerate Cover** row button on Manage Sermons (shown only for placeholder covers).
- **Batch (emergency, deliberately no UI button):** if generated files are lost from disk (e.g. a wiped local `uploads/` folder) the DB still references them. Script `POST /api/admin/podcast/episodes/regenerate-covers` with an admin JWT — e.g. `curl -X POST .../api/admin/podcast/episodes/regenerate-covers -H "Authorization: Bearer $TOKEN" -H 'Content-Type: application/json' -d '{"force":false}'`. Default mode rebuilds only covers whose file is missing; `{"force":true}` rebuilds every placeholder (use after changing the generator design). Custom covers with an existing file are never touched; a custom cover whose file is lost is replaced with a placeholder and reported separately in the response.
- Both endpoints are free (no external API calls) and safe to re-run; they update only `cover_image_path` (not `updated_at`/tags).

### Sermon Transcription Pipeline (AssemblyAI)
- On episode create (or audio replacement on update), the backend submits the audio to AssemblyAI and stores the transcript id + `transcript_status` (`none | queued | processing | completed | error`) on the episode.
- `TranscriptionProcessingService` (a `BackgroundService` in Infrastructure) polls AssemblyAI every `AssemblyAI:PollIntervalSeconds`. On completion it:
  1. Writes the full transcript to a `.txt` file in `Storage:TranscriptPath` (served at `/uploads/transcripts`).
  2. Marks transcript status `completed` (or `error` with a message).
  3. Generates a summary **only if description is empty**, tracking `summary_status` (`none | processing | completed | error`) independently — a failed summary leaves transcript status `completed`.
- Transcript is exposed on the public podcast page as viewable + downloadable text. The RSS feed references it **only as a download link** in the item description — never inline.
- **Retries are independent admin actions, each with monetary cost:**
  - `POST /api/podcast/episodes/{id}/retry-transcription` — submits the audio (new AssemblyAI job) when `transcript_status` is `none` (never transcribed, e.g. imported with `skipTranscription`) or `error`. The admin UI surfaces this as a **Transcribe** button for `none` and **Retry Transcription** for `error`.
  - `POST /api/podcast/episodes/{id}/retry-summary` — re-runs the LLM summary from the saved `.txt` only when transcript is `completed`. A 400 keeps `summary_status = error` with the persisted `summary_error`.
- Summary generation uses the **LLM Gateway** API (the legacy `summarization`/`summary_type` transcript params are deprecated). See `AssemblyAITranscriptionService`.
- Auth header is the raw AssemblyAI key with **no `Bearer` prefix** (both STT and LLM Gateway). `/v2/upload` takes **raw binary**, not multipart.
- No official .NET SDK exists → raw HTTP via `HttpClient` (named client `"AssemblyAI"` registered with `AddHttpClient`).
- **Never commit `AssemblyAI:ApiKey`.** Supply via env var (`AssemblyAI__ApiKey`) or user-secrets.

#### Storing the AssemblyAI key locally (dev)
```bash
# Init user-secrets for the API project (adds UserSecretsId to the csproj)
dotnet user-secrets init --project server/src/ChurchWebsite.Api

# Save the key
dotnet user-secrets set "AssemblyAI:ApiKey" "<your-key>" --project server/src/ChurchWebsite.Api
```
The key is stored in `~/.microsoft/usersecrets/<UserSecretsId>/secrets.json` and is never written to appsettings or git. It loads in both standalone `dotnet run` and under the Aspire AppHost. Verify: `dotnet user-secrets list --project server/src/ChurchWebsite.Api`. **Do not commit the appsettings files with a real key** — keep `"ApiKey": ""` in `appsettings.json` / `appsettings.Development.json`.

#### Storing the AssemblyAI key in production (deploy)
Supply it as an environment variable; the `__` separator maps to the config key:
```bash
export AssemblyAI__ApiKey="<your-key>"
```
When deploying (e.g. a systemd unit, container, or platform env config), set `AssemblyAI__ApiKey` on the API process. This overrides both appsettings files and user-secrets, so no key file ships to the server. If the key is ever pushed in a commit, rotate it at AssemblyAI — git history won't hide it.

## Decision Log

1. **Custom JWT (not Identity):** Faster bootstrap, Dapper-friendly. Using `System.IdentityModel.Tokens.Jwt` + `BCrypt.Net-Next`.
2. **In-code migrations (not EF Migrations):** Consistent with Dapper approach. `DbInitializer` checks column existence before `ALTER TABLE`.
3. **Vite proxy (not CORS):** Avoids CORS issues during local development. Proxy config in `vite.config.ts`.
4. **FastEndpoints v8:** Response methods accessed via `Send.OkAsync()`, `Send.NotFoundAsync()`, etc. (not `SendAsync()`).
5. **No docker compose for app yet:** Deferred per user request. Only PostgreSQL container in `docker-compose.yml`.
6. **AssemblyAI polling (not webhook):** `BackgroundService` polls `GET /v2/transcript/{id}`. No public URL needed, survives restarts, state persisted in DB.
7. **LLM Gateway for summaries (not `summarization` param):** The transcript-level `summarization`/`summary_type`/`auto_chapters` params are deprecated. Summaries come from a second call to the LLM Gateway chat-completions API after transcription completes.
8. **Raw HTTP (not SDK):** AssemblyAI ships Python/Node SDKs only; no .NET SDK, so the API is called directly via `HttpClient`.
9. **Aspire AppHost for dev (not just compose):** `dotnet run` in the AppHost launches Postgres + API + Vue together. Uses `Aspire.Hosting.PostgreSQL` (postgres + database resources) and `Aspire.Hosting.JavaScript` (`AddViteApp` for the Vue dev server, since `AddNodeApp` is gone in 13.x). Vite proxy target and DB connection string are injected via `WithEnvironment`/`WithReference`. Compose + manual `dotnet run`/`npm run dev` remains as a standalone fallback.
10. **Testcontainers + faked transcription (not mocks-everywhere or a shared dev DB):** API integration tests boot the real Program.cs against a throwaway PostgreSQL 16 container; only `ITranscriptionService` is swapped (in-memory fake) and the background poller is removed for endpoint tests (kept real, at 1s polling, in a separate Pipeline collection). Guarantees zero AssemblyAI cost while testing the actual FastEndpoints/Dapper/DbInitializer stack.
11. **Env-var config injection in the test factory (not ConfigureAppConfiguration):** Program.cs reads connection string/JWT/storage from `builder.Configuration` before `Build()`, so overrides must be `__`-delimited environment variables set before the factory creates the host. Side benefit: env vars outrank user-secrets, so a developer's real AssemblyAI key can never leak into tests.
12. **Playwright pixel baselines + structural assertions (not visual-diff SaaS):** e2e guards menus/layout/style with committed Chromium-on-Linux screenshots AND computed-style/DOM assertions. The full stack is orchestrated by `app/e2e/start-stack.mjs` (fixed ports 54330/5090/5190) through Playwright's `webServer` hook; a `workflow_dispatch` baseline-regeneration fallback handles CI rendering drift.

## Common Gotchas

- **Port mismatch:** `launchSettings.json` must match Vite proxy target (both port 5001). Was previously 5006.
- **Aspire runs on random ports:** The AppHost assigns random ports to the API and Vite dev server. Don't hardcode these — the Vite proxy target comes from `VITE_API_PROXY_TARGET` (Aspire-injected) and the API port comes from Aspire's `AddProject`. The old fixed 5001/5173 only apply to the standalone workflow.
- **AddViteApp working dir:** `AddViteApp("frontend", "../../app")` is relative to the AppHost project dir, so it resolves to the repo-root `app/`.
- **Class libraries aren't resources:** Only the executable API project gets `AddProject`. Don't add Core/Infrastructure as resources (they aren't runnable and produce ASPIRE004 warnings).
- **QLayout required:** `QPage` components must be descendants of `QLayout`. `App.vue` wraps `<router-view>` in `<q-layout><q-page-container>`.
- **Quasar accessible names in Playwright:** when a `q-btn` has both `label` text and `aria-label`, the aria-label WINS as the accessible name — nav buttons read "Log in"/"Log out"/"Admin Dashboard" (visible text: Login/Logout/Admin) and sermon-admin action buttons read "Start AI transcription for this sermon" etc. Use `getByRole(..., { name: <aria-label> })` for clicks/counts and `toHaveText([...])` for visible text. The login form's two inputs both expose `role=textbox` — select by `getByLabel('Username'/'Password')`.
- **NavMenu renders TWO logo `<img>`s** (`lt-md` toolbar-title + `gt-sm` link); one is always CSS-hidden. Playwright needs `.locator('visible=true')` to avoid strict-mode violations.
- **Google Fonts `display=swap` race in e2e screenshots:** `document.fonts.ready` alone can resolve while the css2 stylesheet is still in flight or during the swap window → captures render fallback metrics (Georgia reflow) and fail with confusing 2–6% pixel diffs that look like visual drift but aren't. `waitForFonts` in `app/e2e/helpers.ts` gates captures deterministically: stylesheet parsed (`link.sheet !== null`) → explicit `document.fonts.load()` for every Inter/Spectral weight → `fonts.status === 'loaded'`. Do not regress it to a bare `fonts.ready` await.
- **Duplicate `id="main"` (known a11y bug):** App.vue wraps content in `<main id="main" class="main-content">` and HomeView renders its own `<main id="main" class="home-page">` — nested mains with duplicate ids. Also, `<q-drawer>`'s `:aria-hidden` binding never reaches the rendered `<aside>`. Tests document the current behavior; fix separately.
- **Orphaned e2e Postgres containers are normal:** Playwright tears its webServer down with an uncatchable SIGKILL to the whole process group, so `start-stack.mjs` cleanup handlers never fire and the `churchwebsite-e2e-pg-54330` container is orphaned after a run (child API/Vite processes DO die — they're spawned in-group). `start-stack.mjs` auto-removes a stale container by name at startup, so the next run self-heals. To clean up manually between runs: `docker rm -f churchwebsite-e2e-pg-54330`. A `globalSetup` health probe aborts the run in seconds if a *reused* local stack has a dead DB behind a live Vite (see `e2e/global-setup.ts`).
- **Vue Router dynamic route order:** `/:slug` must be AFTER all explicit routes (`/login`, `/admin`, etc.).
- **Node version:** Requires Node 22+ for latest Vite/Quasar packages.
- **Dapper + snake_case:** Always enable `MatchNamesWithUnderscores` or properties won't map.
- **Postgres version is pinned in FOUR places:** `docker-compose.yml`, `app/e2e/start-stack.mjs`, `server/tests/.../Fixtures.cs` (Testcontainers `WithImage`), and the Aspire AppHost (`.WithImageTag("16")` in `AppHost.cs`) all use `postgres:16`. The AppHost pin is easy to miss: without it `AddPostgres` silently uses the default image tag baked into `Aspire.Hosting.PostgreSQL` (13.x defaulted to `postgres:18.3`, 17.x to `18.6`), drifting dev from every other environment. The tag floats at patch level (16.x CVE fixes arrive on any container re-create, incl. every CI run), but a **major** bump (16→17) must be edited in all four together and validated deliberately — engine majors are an infrastructure decision, never automated. After changing the pinned major, the AppHost's `WithDataVolume()` volume still holds the old engine's data dir and Postgres refuses to boot a different major on it — dev volumes are disposable (`DbInitializer` re-seeds), so `docker volume rm` it once. There are **no Dockerfiles in this repo**, so Dependabot's `docker` ecosystem is intentionally absent from `.github/dependabot.yml`; container/DB engine versions are not tracked by Dependabot at all. The .NET SDK likewise isn't a tracked ecosystem — it stays current via the floating `10.0.x` in all workflows + self-contained publishes. NuGet *packages* (Npgsql driver included) and their security advisories ARE covered by the `nuget` ecosystem + repo-level Dependabot security updates.
- **AssemblyAI docs change often:** Before writing AssemblyAI code, read https://www.assemblyai.com/docs/agent-instructions.md and https://www.assemblyai.com/docs/llms.txt. Don't rely on memorized parameter names.
- **LLM Gateway model IDs get retired (caused a prod outage 2026-12-14):** `gpt-5-mini` hit its retirement date (2026-12-11) and the Gateway began rejecting it with `400 {"metadata":{"errors":["model gpt-5-mini is not supported"]}}` → episodes stuck at `summary_status=error`. Current model: `gpt-6-luna` with `gemini-2.5-flash-lite` as `AssemblyAI:LlmFallbackModel`. Check retirement dates at https://www.assemblyai.com/docs/llm-gateway/available-models before relying on a model id. The Gateway's `fallbacks` array covers provider 5xx/429/outages but **NOT 400s** — a retired model must be swapped in config. Prod gotcha: `/opt/church-website/server/appsettings.Production.json` is excluded from rsync, so repo config changes do NOT reach prod — edit that file on the server (or set `AssemblyAI__LlmModel` on the systemd unit), `sudo systemctl restart church-website-api`, then hit **Retry Summary** for failed episodes. Diagnose via `sudo journalctl -u church-website-api | grep "LLM Gateway"` (the fail-path logs the full response body + request_id).

## Code Style

- C#: file-scoped namespaces, `ImplicitUsings`, nullable reference types enabled
- Vue: Composition API with `<script setup lang="ts">`
- Use Quasar components for UI controls (accessibility built-in)
- Pinia stores for global state (auth)
- Axios interceptors for JWT attachment and 401 handling

## Environment

- .NET 10 SDK
- Node.js 22+
- Docker + Docker Compose
- PostgreSQL 16 (via container)

## Contact / Context

- This project is for Brentwood Hills Primitive Baptist Church (bhpbc.org)
- Replacement of deprecated Django site
- Accessibility (WCAG) is a priority
- Mobile-friendly design required

## Multi-Organization Deployability

The application is designed to be deployed for any church or small organization without code changes. All branding and site-specific values are driven by configuration:

- **Church name:** `Site:ChurchName` in `appsettings.json` (returned by `GET /api/site-info`)
- **Podcast metadata:** `Podcast:Title`, `Podcast:Description`, `Podcast:Author`, `Podcast:BaseUrl` in `appsettings.json`
- **Storage paths:** `Storage:AudioPath`, `Storage:PublicPath`, `Storage:ImagesPath`, `Storage:ImagesPublicPath`, `Storage:TranscriptPath`, and `Storage:TranscriptPublicPath` in `appsettings.json`
- **Transcription:** `AssemblyAI:ApiKey` (secret, env var), `AssemblyAI:BaseUrl`, `AssemblyAI:LlmGatewayUrl`, `AssemblyAI:LlmModel`, `AssemblyAI:LlmFallbackModel`, `AssemblyAI:SummaryPrompt` in `appsettings.json`
- **Database connection:** `ConnectionStrings:DefaultConnection` in `appsettings.json`

When onboarding a new church, only `appsettings.json` (or environment-specific overrides) need to be updated. No frontend or backend code should be modified for rebranding.
