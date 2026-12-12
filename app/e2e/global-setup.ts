import type { FullConfig } from '@playwright/test'

/**
 * Fail-fast guard for REUSED stacks (reuseExistingServer: !CI).
 *
 * Playwright's webServer readiness check only probes the Vite port. If a stale
 * stack from an earlier run is still serving Vite but its Postgres container
 * was removed out from under it, the whole suite would fail slowly (30+ min of
 * expect timeouts) with confusing assertion errors. Probing a DB-backed API
 * endpoint here aborts the run in seconds with actionable guidance instead.
 */
export default async function globalSetup(_config: FullConfig) {
  const apiPort = process.env.E2E_API_PORT || 5090
  const url = `http://127.0.0.1:${apiPort}/api/pages/nav`

  let res: Response
  try {
    res = await fetch(url, { signal: AbortSignal.timeout(10_000) })
  } catch (err) {
    throw new Error(
      `e2e API is not reachable at ${url}: ${(err as Error).message}\n` +
        `If Playwright reused an existing Vite server on port ${process.env.E2E_VITE_PORT || 5190}, ` +
        `that stack is stale — stop it (see AGENTS.md "Orphaned e2e stacks") and re-run.`,
    )
  }

  if (!res.ok) {
    throw new Error(
      `e2e API at ${url} returned HTTP ${res.status} — the stack is unhealthy ` +
        `(the database is likely down). Stop the stale stack and re-run so a fresh one is started.`,
    )
  }
}
