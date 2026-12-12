import { expect, test } from '@playwright/test'
import { COLORS, EPISODES, SITE_NAME, loginAsAdmin, stabilize, waitForAudioPlayers, waitForFonts } from './helpers'

/**
 * Home/page rendering regression guards (HomeView.vue).
 * Seeded "latest sermon" is The Shepherd's Voice (published 2026-11-01, the
 * newest past episode), with a completed transcript — so the hero shows
 * Listen + Read Transcript actions.
 */

test.describe('home page hero', () => {
  test.beforeEach(async ({ page }) => {
    await page.goto('/')
    await waitForFonts(page)
  })

  test('hero presents the latest sermon with speaker, date, and summary', async ({ page }) => {
    const hero = page.locator('.hero')
    await expect(hero).toBeVisible()
    await expect(hero.locator('#hero-eyebrow')).toHaveText("This Sunday's Sermon")
    await expect(hero.locator('#hero-title')).toHaveText("The Shepherd's Voice")
    await expect(hero.locator('.hero__speaker')).toHaveText('Elder. John Miller')

    const time = hero.locator('time.hero__date')
    await expect(time).toHaveText('November 1, 2026')
    await expect(time).toHaveAttribute('datetime', /2026-11-01/)

    // 173-char description is under the 200-char hero cutoff — shown in full.
    await expect(hero.locator('.hero__summary')).toContainText('The shepherd knoweth his sheep')
  })

  test('hero actions link to the sermon detail page', async ({ page }) => {
    const listen = page.locator('.hero__actions a.btn--primary', { hasText: 'Listen' })
    await expect(listen).toHaveAttribute('href', `/sermon/${EPISODES.shepherd}`)
    await expect(page.locator('.hero__actions a.btn--secondary', { hasText: 'Read Transcript' })).toBeVisible()
    await expect(page.locator('.hero__actions a', { hasText: 'Browse Sermons' })).toHaveCount(0)

    // Primary CTA uses the burgundy accent token.
    expect(await listen.evaluate((el) => getComputedStyle(el).backgroundColor)).toBe(COLORS.primaryRgb)
  })

  test('clicking Listen opens the sermon detail', async ({ page }) => {
    await page.locator('.hero__actions a.btn--primary').click()
    await page.waitForURL(`**/sermon/${EPISODES.shepherd}`)
    await expect(page.locator('.sermon-detail__title')).toHaveText("The Shepherd's Voice")
  })

  test('page body renders under the hero', async ({ page }) => {
    const body = page.locator('.page-content--hero .page-content__body')
    await expect(body).toBeVisible()
    await expect(body.locator('h2')).toHaveText('Service Times')
    await expect(body.locator('li').first()).toContainText('Sunday School')
    // The home route has no separate page-title header (the hero is the heading).
    await expect(page.locator('.page-content__header')).toHaveCount(0)
  })

  test('typography tokens drive hero and body fonts', async ({ page }) => {
    const titleFamily = await page.locator('#hero-title').evaluate((el) => getComputedStyle(el).fontFamily)
    expect(titleFamily).toContain('Spectral')
    const eyebrowFamily = await page.locator('#hero-eyebrow').evaluate((el) => getComputedStyle(el).fontFamily)
    expect(eyebrowFamily).toContain('Inter')
    // Root font size is 18px above the 1024px breakpoint.
    const rootSize = await page.evaluate(() => getComputedStyle(document.documentElement).fontSize)
    expect(rootSize).toBe('18px')
    // Light theme surfaces.
    const bodyBg = await page.locator('body').evaluate((el) => getComputedStyle(el).backgroundColor)
    expect([COLORS.paperRgb, 'rgba(0, 0, 0, 0)']).toContain(bodyBg)
  })

  test('home desktop screenshot', async ({ page }) => {
    await expect(page.locator('.hero')).toBeVisible()
    await stabilize(page)
    await expect(page).toHaveScreenshot('home-desktop.png', { fullPage: true, animations: 'disabled' })
  })

  test('home mobile screenshot with stacked hero actions', async ({ page }) => {
    await page.setViewportSize({ width: 375, height: 812 })
    await expect(page.locator('.hero')).toBeVisible()
    // Actions stack vertically below 600px.
    const dir = await page.locator('.hero__actions').evaluate((el) => getComputedStyle(el).flexDirection)
    expect(dir).toBe('column')
    await stabilize(page)
    await expect(page).toHaveScreenshot('home-mobile.png', { fullPage: true, animations: 'disabled' })
  })
})

test.describe('dynamic pages', () => {
  test('non-home pages render a title header and no hero', async ({ page }) => {
    await page.goto('/about-us')
    await waitForFonts(page)

    await expect(page.locator('.hero')).toHaveCount(0)
    await expect(page.locator('.page-content__header .page-content__title')).toHaveText('About Us')
    await expect(page.locator('.page-content__body')).toContainText('doctrines of grace')
    await expect(page).toHaveTitle(`About Us | ${SITE_NAME}`)
  })

  test('markdown pages render through marked', async ({ page }) => {
    await page.goto('/visit-us')
    await waitForFonts(page)

    const body = page.locator('.page-content__body')
    await expect(body.locator('h2')).toHaveText('Planning Your Visit')
    await expect(body.locator('strong')).toHaveText('Sunday morning')
    await expect(body.locator('ul li')).toHaveCount(2)
    await expect(body.locator('blockquote em')).toHaveText('Come as you are.')
  })

  test('markdown page screenshot', async ({ page }) => {
    await page.goto('/visit-us')
    await expect(page.locator('.page-content__body h2')).toBeVisible()
    await stabilize(page)
    await expect(page).toHaveScreenshot('page-markdown.png', { fullPage: true, animations: 'disabled' })
  })

  test('unknown slugs show the not-found state', async ({ page }) => {
    await page.goto('/no-such-page')
    await waitForFonts(page)

    const notFound = page.locator('.page-content__not-found')
    await expect(notFound).toBeVisible()
    await expect(notFound).toHaveAttribute('role', 'alert')
    await expect(notFound.locator('h1')).toHaveText('Page Not Found')

    await notFound.locator('a.btn--secondary', { hasText: 'Return home' }).click()
    await page.waitForURL(/\/$/)
    await expect(page.locator('.hero')).toBeVisible()
  })

  test('unpublished pages are 404 for anonymous visitors', async ({ page }) => {
    await page.goto('/draft-page')
    await waitForFonts(page)
    await expect(page.locator('.page-content__not-found')).toBeVisible()
    await expect(page.locator('.page-content__body')).toHaveCount(0)
  })

  test('admins see unpublished pages behind an orange warning banner', async ({ page }) => {
    await loginAsAdmin(page)
    await page.goto('/draft-page')
    await waitForFonts(page)

    const banner = page.locator('.q-banner[role="alert"]')
    await expect(banner).toBeVisible()
    await expect(banner).toContainText('This page has not been made public yet')
    expect(await banner.evaluate((el) => getComputedStyle(el).backgroundColor)).toBe('rgb(255, 152, 0)') // Quasar orange
    await expect(page.locator('.page-content__body')).toContainText('not ready for the public')

    // The unpublished page still never joins the nav, even for admins.
    const nav = page.locator('nav[aria-label="Main navigation"]')
    await expect(nav.getByRole('button', { name: 'Draft Page' })).toHaveCount(0)
  })

  test('404 page screenshot', async ({ page }) => {
    await page.goto('/no-such-page')
    await expect(page.locator('.page-content__not-found')).toBeVisible()
    await stabilize(page)
    await expect(page).toHaveScreenshot('page-not-found.png', { animations: 'disabled' })
  })
})

test.describe('home page shell', () => {
  test('document title on the home route includes page and site name', async ({ page }) => {
    await page.goto('/')
    await waitForFonts(page)
    await expect(page).toHaveTitle(`Welcome to Our Church | ${SITE_NAME}`)
  })

  test('main landmark exists for assistive tech', async ({ page }) => {
    await page.goto('/')
    // KNOWN A11Y BUG (reported separately): App.vue wraps the router view in
    // <main id="main" class="main-content"> while HomeView renders its own
    // <main id="main" class="home-page"> — duplicate ids and nested <main>
    // landmarks. Assert the page-level landmark is present despite the bug.
    await expect(page.locator('main#main').first()).toBeVisible()
    await expect(page.locator('main.home-page')).toBeVisible()
  })

  test('sermon audio players on public pages stay healthy', async ({ page }) => {
    // Guards the committed silent-MP3 fixture + AudioPlayer rendering.
    await page.goto('/podcast')
    await waitForAudioPlayers(page)
    await expect(page.locator('.audio-player__error')).toHaveCount(0)
  })
})
