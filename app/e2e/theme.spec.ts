import { expect, test } from '@playwright/test'
import { COLORS, stabilize, waitForFonts } from './helpers'

/**
 * Theme toggle regression guards (ThemeToggle.vue + stores/theme.ts + the
 * [data-theme] token overrides in style.css).
 *
 * The Playwright config forces colorScheme 'light', so the 'system' theme must
 * resolve to light everywhere in this suite.
 */

const htmlTheme = (page: import('@playwright/test').Page) =>
  page.evaluate(() => document.documentElement.getAttribute('data-theme'))

test.describe('theme toggle', () => {
  test.beforeEach(async ({ page }) => {
    await page.goto('/')
    await waitForFonts(page)
  })

  test('starts in light mode with the dark-mode affordance', async ({ page }) => {
    const toggle = page.getByRole('button', { name: 'Switch to dark mode' })
    await expect(toggle).toBeVisible()
    await expect(toggle.locator('.theme-toggle__text')).toHaveText('Light')
    expect(await htmlTheme(page)).toBe('light')

    const bodyBg = await page.locator('body').evaluate((el) => getComputedStyle(el).backgroundColor)
    expect(bodyBg).toBe(COLORS.paperRgb)
  })

  test('toggling switches tokens, Quasar body class, and the button state', async ({ page }) => {
    await page.getByRole('button', { name: 'Switch to dark mode' }).click()

    expect(await htmlTheme(page)).toBe('dark')
    await expect(page.locator('body')).toHaveClass(/body--dark/)

    const toggle = page.getByRole('button', { name: 'Switch to light mode' })
    await expect(toggle).toBeVisible()
    await expect(toggle.locator('.theme-toggle__text')).toHaveText('Dark')

    // Dark token values from style.css [data-theme='dark'].
    const bodyBg = await page.locator('body').evaluate((el) => getComputedStyle(el).backgroundColor)
    expect(bodyBg).toBe(COLORS.darkPaperRgb)
    const paper = await page.evaluate(() =>
      getComputedStyle(document.documentElement).getPropertyValue('--paper').trim()
    )
    expect(paper).toBe('#15140f')

    // Toggling again returns to light.
    await toggle.click()
    expect(await htmlTheme(page)).toBe('light')
    const lightBg = await page.locator('body').evaluate((el) => getComputedStyle(el).backgroundColor)
    expect(lightBg).toBe(COLORS.paperRgb)
  })

  test('the choice persists across reloads via localStorage', async ({ page }) => {
    await page.getByRole('button', { name: 'Switch to dark mode' }).click()
    expect(await htmlTheme(page)).toBe('dark')
    expect(await page.evaluate(() => localStorage.getItem('theme-preference'))).toBe('dark')

    await page.reload()
    await waitForFonts(page)
    expect(await htmlTheme(page)).toBe('dark')
    await expect(page.getByRole('button', { name: 'Switch to light mode' })).toBeVisible()
  })

  test('a stored preference is applied on first paint', async ({ page }) => {
    // Preset 'dark' before any app script runs.
    await page.evaluate(() => localStorage.setItem('theme-preference', 'dark'))
    await page.goto('/podcast')
    await waitForFonts(page)

    expect(await htmlTheme(page)).toBe('dark')
    const bodyBg = await page.locator('body').evaluate((el) => getComputedStyle(el).backgroundColor)
    expect(bodyBg).toBe(COLORS.darkPaperRgb)
  })

  test("'system' resolves to light under the forced light OS preference", async ({ page }) => {
    await page.evaluate(() => localStorage.setItem('theme-preference', 'system'))
    await page.goto('/podcast')
    await waitForFonts(page)

    expect(await htmlTheme(page)).toBe('light')
    // Toggling from 'system' (light OS) moves to explicit dark.
    await page.getByRole('button', { name: 'Switch to dark mode' }).click()
    expect(await htmlTheme(page)).toBe('dark')
    expect(await page.evaluate(() => localStorage.getItem('theme-preference'))).toBe('dark')
  })

  test('the toggle is reachable on mobile widths too', async ({ page }) => {
    await page.setViewportSize({ width: 375, height: 812 })
    const toggle = page.getByRole('button', { name: 'Switch to dark mode' })
    await expect(toggle).toBeVisible()
    await toggle.click()
    expect(await htmlTheme(page)).toBe('dark')
  })

  test('dark home screenshot', async ({ page }) => {
    await page.getByRole('button', { name: 'Switch to dark mode' }).click()
    await expect(page.locator('.hero')).toBeVisible()
    await stabilize(page)
    await expect(page).toHaveScreenshot('home-dark.png', { fullPage: true, animations: 'disabled' })
  })

  test('dark sermons screenshot', async ({ page }) => {
    await page.getByRole('button', { name: 'Switch to dark mode' }).click()
    await page.goto('/podcast')
    await waitForFonts(page)
    await expect(page.locator('.sermon-list__title')).toHaveText('Sermons')
    expect(await htmlTheme(page)).toBe('dark')
    await stabilize(page)
    await expect(page).toHaveScreenshot('sermons-dark.png', { fullPage: true, animations: 'disabled' })
  })
})
