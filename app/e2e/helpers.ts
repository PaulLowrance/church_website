import { expect, type Page } from '@playwright/test'

/** Credentials of the superadmin seeded by DbInitializer. */
export const ADMIN = { username: 'admin', password: 'testing123' }

/** Fixed episode UUIDs seeded by e2e/start-stack.mjs. */
export const EPISODES = {
  shepherd: '11111111-1111-1111-1111-111111111111',
  weakness: '22222222-2222-2222-2222-222222222222',
  baptism: '33333333-3333-3333-3333-333333333333',
  supper: '44444444-4444-4444-4444-444444444444',
  future: '55555555-5555-5555-5555-555555555555',
} as const

/** Design-token colors from src/style.css / Quasar brand config. */
export const COLORS = {
  primaryRgb: 'rgb(111, 46, 42)', // #6f2e2a burgundy (--q-primary)
  goldRgb: 'rgb(176, 138, 62)', // #b08a3e (--accent-gold)
  paperRgb: 'rgb(251, 248, 243)', // #fbf8f3 light background (--paper)
  inkRgb: 'rgb(28, 26, 23)', // #1c1a17 light text (--ink)
  darkPaperRgb: 'rgb(21, 20, 15)', // #15140f dark background
  darkInkRgb: 'rgb(240, 233, 216)', // #f0e9d8 dark text
  whiteRgb: 'rgb(255, 255, 255)',
} as const

export const SITE_NAME = 'Brentwood Hills Primitive Baptist Church'

/**
 * Waits for webfonts (Inter/Spectral from Google Fonts + bundled Material Icons)
 * so text metrics and screenshots are stable.
 *
 * `document.fonts.ready` alone is NOT enough: index.html loads Google Fonts via
 * a `<link ... display=swap>`, and `ready` can resolve while the css2 stylesheet
 * is still in flight (no @font-face rules known yet) or during the swap window —
 * captures then show fallback metrics (serif→Georgia reflow), which reads as a
 * spurious ~2-6% pixel diff. Deterministic order here:
 *   1. the Google stylesheet element has a parsed CSSStyleSheet attached,
 *   2. every weight of both families is explicitly loaded via fonts.load(),
 *   3. the font set reports 'loaded' (idle).
 */
export async function waitForFonts(page: Page) {
  await page.waitForFunction(
    () => {
      const link = Array.from(document.querySelectorAll<HTMLLinkElement>('link[rel="stylesheet"]')).find((l) =>
        l.href.includes('fonts.googleapis.com'),
      )
      return link !== undefined && link.sheet !== null
    },
    undefined,
    { timeout: 20_000 },
  )

  await page.evaluate(async () => {
    const faces = ['400', '500', '600', '700'].flatMap((w) => [
      document.fonts.load(`${w} 1rem Inter`, 'Aa'),
      document.fonts.load(`${w} 1rem Spectral`, 'Aa'),
    ])
    await Promise.all(faces)
    await document.fonts.ready
    if (document.fonts.status !== 'loaded') {
      await document.fonts.ready
    }
  })
}

/**
 * Waits until every <audio> element has loaded metadata (or failed), so player
 * time displays are settled before assertions/screenshots. Kicks elements that
 * Chromium left at readyState 0 (preload heuristics).
 */
export async function waitForAudioPlayers(page: Page) {
  await page.waitForFunction(
    () => {
      const audios = Array.from(document.querySelectorAll<HTMLAudioElement>('audio'))
      if (audios.length === 0) return false
      for (const a of audios) {
        if (a.readyState === 0 && a.error === null && !a.dataset.e2eLoadKicked) {
          a.dataset.e2eLoadKicked = '1'
          a.load()
        }
      }
      return audios.every((a) => a.readyState >= 1 || a.error !== null)
    },
    undefined,
    { timeout: 20_000 },
  )
}

/** Full page-load stabilization helper used before screenshots. */
export async function stabilize(page: Page) {
  await page.waitForLoadState('domcontentloaded')
  await waitForFonts(page)
  // Let images (logo, covers) finish decoding so snapshots are stable.
  await page
    .waitForFunction(() => Array.from(document.images).every((img) => img.complete), undefined, { timeout: 10_000 })
    .catch(() => { /* surfaced by explicit naturalWidth assertions elsewhere */ })
  // Let Quasar transitions/ripples settle (screenshots also disable animations).
  await page.waitForTimeout(250)
}

/** Logs in through the real /login form (exercises LoginView + auth store + JWT). */
export async function loginAsAdmin(page: Page) {
  await page.goto('/login')
  await expect(page.getByText('Admin Login')).toBeVisible()
  // Both inputs expose role=textbox (Quasar), so select by their aria-labels.
  await page.getByLabel('Username').fill(ADMIN.username)
  await page.getByLabel('Password').fill(ADMIN.password)
  await page.locator('form button[type="submit"]').click()
  await page.waitForURL('**/admin')
  await expect(page.getByText('Admin Dashboard')).toBeVisible()
}

/** Clears any auth/theme state so each test starts anonymous + light theme. */
export async function resetBrowserState(page: Page) {
  await page.goto('/')
  await page.evaluate(() => localStorage.clear())
}

/** Asserts the audio player rendered healthy (fixture MP3 decoded successfully). */
export async function expectHealthyAudioPlayer(page: Page, title: string) {
  const player = page.getByRole('region', { name: `Audio player for ${title}` }).first()
  await expect(player).toBeVisible()
  await expect(player.getByRole('button', { name: `Play ${title}` })).toBeVisible()
  await expect(player.locator('.audio-player__error')).toHaveCount(0)
}
