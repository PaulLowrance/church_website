# Brentwood Hills Primitive Baptist Church Website

A modern website for Brentwood Hills Primitive Baptist Church (bhpbc.org), a Primitive Baptist church located in East Fort Worth, Texas, near the Brentwood Hills neighborhood. Replaces an aging Django platform. Provides static page management, sermon hosting, and a podcast RSS feed.

## Development Setup

### Prerequisites

- .NET 10 SDK
- Node.js 22+
- Docker + Docker Compose

### Running Locally

1. **Start the database**
   ```bash
   docker compose up -d
   ```

2. **Start the backend**
   ```bash
   cd server/src/ChurchWebsite.Api
   dotnet run
   ```
   The API will be available at `http://localhost:5001`.

3. **Start the frontend** (in a separate terminal)
   ```bash
   cd app
   npm run dev
   ```
   The Vite dev server will proxy `/api` and `/podcast/rss` to the backend.

4. **Log in**
   - Default admin credentials: `admin` / `testing123`
   - Log in at `http://localhost:5173/login`

### Smoke Testing

Before opening pull requests, verify the podcast RSS feed returns valid XML:

```bash
curl -s http://localhost:5001/podcast/rss | head -n 5
```

## Testing

Two automated suites guard the app against regressions (e.g. from dependency/security updates). Both run in CI (`.github/workflows/tests.yml`) on every PR and push to `main`. **Neither suite ever calls AssemblyAI** — transcription is faked/blanked, so running tests costs nothing.

### API integration tests (.NET)

xUnit + FluentAssertions + WebApplicationFactory + Testcontainers. Boots the real API (FastEndpoints, Dapper, DbInitializer) against a throwaway PostgreSQL 16 container; `ITranscriptionService` is replaced with an in-memory fake and the AssemblyAI URLs point at a dead port.

```bash
dotnet test server/tests/ChurchWebsite.Api.IntegrationTests
```

122 tests covering auth, pages, images, site-info, podcast CRUD + filters, retry-transcription/retry-summary, cover regeneration, the RSS feed, and the background transcription pipeline. Requirements: Docker running; no secrets or appsettings changes needed.

### UI e2e tests (Playwright)

Verifies menus, layout, styling, and the admin flows in a real browser against the full stack (throwaway Postgres container + real API + Vite dev server), orchestrated by `app/e2e/start-stack.mjs` via Playwright's `webServer` hook. Fixed ports: Postgres `54330`, API `5090`, UI `5190` — no collision with the normal dev workflow.

```bash
cd app
npm run test:e2e            # run the suite (boots its own stack)
npm run test:e2e:update     # refresh screenshot baselines after an INTENTIONAL visual change
npm run test:e2e:report     # open the last HTML report
```

- Chromium only, light color-scheme forced, timezone pinned — snapshots are deterministic on Linux.
- Screenshot baselines live in `app/e2e/*-snapshots/` and are **committed**. Commit refreshed baselines in the same PR as the visual change.
- After a run, the throwaway Postgres container may linger (Playwright tears the stack's process group down with SIGKILL). The next run auto-removes it; manually: `docker rm -f churchwebsite-e2e-pg-54330`.
- Cost safety: e2e tests never create sermons through the UI and never confirm the Transcribe/Retry/Regenerate-Summary dialogs (they open + Cancel only). The e2e API additionally runs with a blank `AssemblyAI__ApiKey` and dead service URLs.
- If CI rendering ever drifts from local baselines, run the **Tests** workflow via `workflow_dispatch` with `regenerate_e2e_baselines` checked, download the `e2e-baselines` artifact, and commit it.

## Production Deployment

### Reverse Proxy Routing

The podcast RSS feed lives at `/podcast/rss` — **not** under `/api`. Your production reverse proxy (e.g., nginx, Traefik, or a cloud load balancer) must route this path to the backend, not to the static frontend files.

**Example nginx configuration:**

```nginx
server {
    listen 80;
    server_name bhpbc.org;

    location / {
        root /var/www/app/dist;
        try_files $uri $uri/ /index.html;
    }

    location /api/ {
        proxy_pass http://localhost:5001/;
        proxy_set_header Host $host;
        proxy_set_header X-Real-IP $remote_addr;
    }

    location /podcast/rss {
        proxy_pass http://localhost:5001/podcast/rss;
        proxy_set_header Host $host;
        proxy_set_header X-Real-IP $remote_addr;
    }
}
```

If `/podcast/rss` is served by the frontend, RSS readers will receive HTML instead of XML.

## Tech Stack

- **Backend:** .NET 10, FastEndpoints v8, Dapper, PostgreSQL, JWT authentication
- **Frontend:** Vue 3 (Composition API), TypeScript, Vite, Quasar v2, Pinia, Axios
- **Database:** PostgreSQL 16 (Docker container)

## Contributing

1. Create a feature branch from `main`
2. Make focused commits with conventional commit messages
3. Open a pull request on GitHub
4. Smoke test via curl before opening PRs
5. CI runs the API integration tests and Playwright e2e suite on every PR (see [Testing](#testing))
