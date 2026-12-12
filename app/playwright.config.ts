import { defineConfig, devices } from '@playwright/test'

/**
 * E2E suite guarding the UI's menus, layout, and styling against regressions
 * (e.g. from dependency/security updates).
 *
 * The whole stack (throwaway Postgres container + real API + Vite dev server)
 * is orchestrated by e2e/start-stack.mjs via `webServer`. The API runs with a
 * blank AssemblyAI key and dead service URLs — no transcription calls, no cost.
 *
 * Snapshot policy:
 *  - Chromium-only on Linux (local dev machine and GitHub Actions both run
 *    ubuntu + the pinned Playwright Chromium), colorScheme forced to 'light'.
 *  - Baselines live in e2e/*-snapshots/ and are committed. After an INTENTIONAL
 *    visual change, refresh with: npm run test:e2e:update
 *  - If CI rendering ever drifts from local, use the "Regenerate e2e baselines"
 *    workflow_dispatch run of .github/workflows/tests.yml and commit the
 *    downloaded artifact.
 */
export default defineConfig({
  testDir: './e2e',
  // Aborts in seconds if a REUSED stack has a dead database behind a live Vite.
  globalSetup: './e2e/global-setup.ts',
  // One shared backend with seeded data — keep tests sequential and isolated.
  fullyParallel: false,
  workers: 1,
  forbidOnly: !!process.env.CI,
  retries: process.env.CI ? 1 : 0,
  timeout: 60_000,
  reporter: process.env.CI
    ? [['github'], ['list'], ['html', { open: 'never' }]]
    : [['list'], ['html', { open: 'never' }]],

  expect: {
    timeout: 10_000,
    toHaveScreenshot: {
      // Tight enough to catch real visual changes, loose enough to absorb
      // sub-pixel antialiasing noise between identical Linux/Chromium setups.
      maxDiffPixelRatio: 0.01,
      animations: 'disabled',
    },
  },

  use: {
    baseURL: `http://localhost:${process.env.E2E_VITE_PORT || 5190}`,
    // Force light OS preference so the 'system' theme resolves deterministically.
    colorScheme: 'light',
    // Pin the browser timezone: several views format dates/times with
    // toLocaleDateString, and admin table columns include clock times.
    timezoneId: 'America/Chicago',
    locale: 'en-US',
    screenshot: 'only-on-failure',
    trace: 'retain-on-failure',
    video: 'off',
  },

  projects: [
    {
      name: 'chromium',
      use: {
        ...devices['Desktop Chrome'],
        viewport: { width: 1280, height: 800 },
      },
    },
  ],

  webServer: {
    command: 'node e2e/start-stack.mjs',
    url: `http://localhost:${process.env.E2E_VITE_PORT || 5190}`,
    // Locally, a stack already running on the fixed ports is reused (the seed
    // data is re-applied only on stack start — restart it after aborted runs).
    // CI always boots a fresh stack.
    reuseExistingServer: !process.env.CI,
    // docker pull + dotnet build + vite boot can be slow on cold CI runners.
    timeout: 420_000,
    stdout: 'pipe',
    stderr: 'pipe',
  },
})
