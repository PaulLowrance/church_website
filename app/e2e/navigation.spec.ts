import { expect, test } from '@playwright/test'
import { COLORS, SITE_NAME, loginAsAdmin, stabilize, waitForFonts } from './helpers'

/**
 * Navigation menu regression guards (NavMenu.vue + App.vue shell).
 * Seeded nav pages (ORDER BY title): About Us→"About", Visit Us→"Visit",
 * Welcome to Our Church→"Welcome" (slug: home). "Community" is hidden from
 * nav; "Draft Page" is unpublished and must never appear.
 */

const DESKTOP_NAV_LABELS = ['Home', 'About', 'Visit', 'Welcome', 'Sermons', 'Login']

test.describe('navigation — desktop', () => {
  test.beforeEach(async ({ page }) => {
    await page.goto('/')
    await waitForFonts(page)
  })

  test('header renders logo on the brand burgundy background', async ({ page }) => {
    const header = page.locator('header.q-header')
    await expect(header).toBeVisible()
    expect(await header.evaluate((el) => getComputedStyle(el).backgroundColor)).toBe(COLORS.primaryRgb)

    // NavMenu renders TWO logo <img>s (lt-md title + gt-sm link); exactly one
    // is visible at any breakpoint.
    const logo = header.locator('img.header-logo').locator('visible=true')
    await expect(logo).toHaveCount(1)
    await expect(logo).toHaveAttribute('alt', SITE_NAME)
    // The logo is served by the API from uploads/images — it must actually load.
    expect(await logo.evaluate((el: HTMLImageElement) => el.naturalWidth)).toBeGreaterThan(0)
  })

  test('desktop nav shows the exact menu buttons in order', async ({ page }) => {
    const nav = page.locator('nav[aria-label="Main navigation"]')
    await expect(nav).toBeVisible()
    await expect(nav.getByRole('button')).toHaveText(DESKTOP_NAV_LABELS)

    // Hamburger is mobile-only (lt-md).
    await expect(page.getByRole('button', { name: 'Toggle navigation menu' })).toBeHidden()
  })

  test('Home button carries the active-state styling on the home route', async ({ page }) => {
    const nav = page.locator('nav[aria-label="Main navigation"]')
    const home = nav.getByRole('button', { name: 'Home', exact: true })

    // Active state uses bg-white text-dark for contrast (see AGENTS.md nav notes).
    await expect(home).toHaveClass(/bg-white/)
    await expect(home).toHaveClass(/text-dark/)
    expect(await home.evaluate((el) => getComputedStyle(el).backgroundColor)).toBe(COLORS.whiteRgb)

    const sermons = nav.getByRole('button', { name: 'Sermons', exact: true })
    await expect(sermons).toHaveClass(/text-white/)
    await expect(sermons).not.toHaveClass(/bg-white/)
  })

  test('clicking a nav page navigates, highlights, and marks aria-current', async ({ page }) => {
    const nav = page.locator('nav[aria-label="Main navigation"]')
    await nav.getByRole('button', { name: 'About', exact: true }).click()

    await page.waitForURL('**/about-us')
    await expect(page.locator('.page-content__title')).toHaveText('About Us')
    await expect(page).toHaveTitle(`About Us | ${SITE_NAME}`)

    const about = nav.getByRole('button', { name: 'About', exact: true })
    await expect(about).toHaveClass(/bg-white/)
    await expect(about).toHaveAttribute('aria-current', 'page')
    await expect(nav.getByRole('button', { name: 'Home', exact: true })).not.toHaveClass(/bg-white/)
  })

  test('the seeded "Welcome" nav item routes to /home and highlights instead of Home', async ({ page }) => {
    const nav = page.locator('nav[aria-label="Main navigation"]')
    await nav.getByRole('button', { name: 'Welcome', exact: true }).click()

    await page.waitForURL(/\/home$/)
    // /home is the hero page too (slug === 'home').
    await expect(page.locator('.hero')).toBeVisible()
    await expect(nav.getByRole('button', { name: 'Welcome', exact: true })).toHaveClass(/bg-white/)
    await expect(nav.getByRole('button', { name: 'Home', exact: true })).not.toHaveClass(/bg-white/)
  })

  test('hidden and unpublished pages never appear in the nav', async ({ page }) => {
    const nav = page.locator('nav[aria-label="Main navigation"]')
    await expect(nav.getByRole('button', { name: 'Community' })).toHaveCount(0)
    await expect(nav.getByRole('button', { name: 'Draft Page' })).toHaveCount(0)
  })

  test('Sermons and Login buttons route correctly', async ({ page }) => {
    const nav = page.locator('nav[aria-label="Main navigation"]')

    await nav.getByRole('button', { name: 'Sermons', exact: true }).click()
    await page.waitForURL('**/podcast')
    await expect(page.locator('.sermon-list__title')).toHaveText('Sermons')

    // The nav buttons carry aria-labels ("Log in") that differ from their
    // visible text ("Login") — the aria-label is the accessible name.
    await nav.getByRole('button', { name: 'Log in', exact: true }).click()
    await page.waitForURL('**/login')
    await expect(page.getByText('Admin Login')).toBeVisible()
  })

  test('admin login swaps Login for Admin + Logout in the nav', async ({ page }) => {
    await loginAsAdmin(page)
    await page.goto('/')
    await waitForFonts(page)

    const nav = page.locator('nav[aria-label="Main navigation"]')
    await expect(nav.getByRole('button')).toHaveText([
      'Home', 'About', 'Visit', 'Welcome', 'Sermons', 'Admin', 'Logout',
    ])

    // Accessible names come from the aria-labels: "Admin Dashboard" / "Log out".
    await nav.getByRole('button', { name: 'Log out', exact: true }).click()
    await page.waitForURL(/\/$/)
    await expect(nav.getByRole('button')).toHaveText(DESKTOP_NAV_LABELS)
  })

  test('skip-to-main link is the first keyboard stop', async ({ page }) => {
    const skip = page.locator('a.skip-link', { hasText: 'Skip to main content' })
    await expect(skip).toHaveAttribute('href', '#main')
    // Off-screen until focused (positioned at top: -100%).
    expect((await skip.boundingBox())?.y).toBeLessThan(0)

    await page.keyboard.press('Tab')
    const focused = await page.evaluate(() => document.activeElement?.className ?? '')
    expect(focused).toContain('skip-link')
    // The :focus rule animates top to 0.5rem over 200ms — toBeInViewport polls.
    await expect(skip).toBeInViewport()
  })

  test('desktop header screenshot', async ({ page }) => {
    await stabilize(page)
    await expect(page.locator('.hero')).toBeVisible()
    await expect(page.locator('header.q-header')).toHaveScreenshot('nav-desktop-header.png', { animations: 'disabled' })
    await expect(page).toHaveScreenshot('nav-desktop.png', { animations: 'disabled' })
  })
})

test.describe('navigation — mobile drawer', () => {
  test.beforeEach(async ({ page }) => {
    await page.setViewportSize({ width: 375, height: 812 })
    await page.goto('/')
    await waitForFonts(page)
  })

  test('hamburger replaces the desktop nav below the md breakpoint', async ({ page }) => {
    await expect(page.locator('nav[aria-label="Main navigation"]')).toBeHidden()
    await expect(page.getByRole('button', { name: 'Toggle navigation menu' })).toBeVisible()
    // NOTE: the template binds :aria-hidden="!drawerOpen" on <q-drawer>, but the
    // attribute never reaches the rendered <aside> (Quasar doesn't forward it) —
    // a known a11y gap reported separately. Assert the closed drawer is
    // off-canvas / not displayed instead.
    const box = await page.locator('aside.q-drawer').boundingBox()
    if (box !== null) {
      expect(box.x + box.width).toBeLessThanOrEqual(0)
    }
  })

  test('drawer opens with the full menu and navigates on click', async ({ page }) => {
    await page.getByRole('button', { name: 'Toggle navigation menu' }).click()

    const menu = page.getByRole('menu', { name: 'Mobile navigation menu' })
    await expect(menu).toBeVisible()
    await expect(menu.getByText('Navigation')).toBeVisible()
    await expect(menu.getByRole('menuitem')).toHaveText([
      'Home', 'About', 'Visit', 'Welcome', 'Sermons', 'Login',
    ])

    await menu.getByRole('menuitem', { name: 'Sermons' }).click()
    await page.waitForURL('**/podcast')
    // Drawer closes after navigation.
    await expect(menu).toBeHidden()
  })

  test('mobile drawer screenshot', async ({ page }) => {
    await page.getByRole('button', { name: 'Toggle navigation menu' }).click()
    await expect(page.getByRole('menu', { name: 'Mobile navigation menu' })).toBeVisible()
    // Neutralize any incidental scroll (focus/open side effects) so the viewport
    // screenshot is position-stable; a low-loaded CI machine once captured a
    // shifted frame here.
    await page.evaluate(() => window.scrollTo(0, 0))
    await stabilize(page)
    await expect(page).toHaveScreenshot('nav-mobile-drawer.png', { animations: 'disabled' })
  })
})
