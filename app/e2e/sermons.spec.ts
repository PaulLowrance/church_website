import { expect, test } from '@playwright/test'
import { EPISODES, SITE_NAME, expectHealthyAudioPlayer, stabilize, waitForAudioPlayers, waitForFonts } from './helpers'

/**
 * Sermon archive regression guards (PodcastListView.vue + AudioPlayer.vue).
 * Seeded episodes (public, newest first):
 *   1. The Shepherd's Voice — Elder. John Miller — Gospel of John — Nov 1, 2026
 *   2. Strength in Weakness — James Parker — Second Corinthians — Oct 4, 2026
 *   3. Baptism of Christ — Elder. John Miller — Gospel of Matthew — Mar 9, 2025
 *   4. The Lord's Supper — Deacon. Robert Hall — (no series) — Jul 7, 2024
 * A future episode (Prophecy Conference, 2030) must never appear publicly.
 */

const CARD_TITLES = ["The Shepherd's Voice", 'Strength in Weakness', 'Baptism of Christ', "The Lord's Supper"]

test.describe('sermon list — structure', () => {
  test.beforeEach(async ({ page }) => {
    await page.goto('/podcast')
    await waitForFonts(page)
    await expect(page.locator('.sermon-list__title')).toHaveText('Sermons')
  })

  test('header shows the configured church name and the RSS subscribe link', async ({ page }) => {
    await expect(page.locator('.sermon-list__intro')).toContainText(`Listen to recent sermons from ${SITE_NAME}`)
    const rss = page.locator('a.sermon-list__subscribe')
    await expect(rss).toHaveText('Subscribe to the sermon feed (RSS)')
    await expect(rss).toHaveAttribute('href', '/podcast/rss')
    await expect(rss).toHaveAttribute('target', '_blank')

    // The proxied feed actually answers with RSS XML.
    const res = await page.request.get('/podcast/rss')
    expect(res.ok()).toBeTruthy()
    expect(await res.text()).toContain('<rss')
  })

  test('all published episodes render as cards, newest first, future ones excluded', async ({ page }) => {
    const cards = page.locator('article.sermon-card')
    await expect(cards).toHaveCount(4)
    await expect(cards.locator('.sermon-card__title')).toHaveText(CARD_TITLES)
    await expect(page.locator('article.sermon-card', { hasText: 'Prophecy Conference' })).toHaveCount(0)
  })

  test('card anatomy: cover, series badge, title link, speaker, date, description, player', async ({ page }) => {
    const card = page.locator('article.sermon-card').first()

    const cover = card.locator('img.sermon-card__image')
    await expect(cover).toHaveAttribute('src', '/uploads/images/bhpbc-sermon-placeholder.svg')
    await expect(cover).toHaveAttribute('alt', "The Shepherd's Voice")
    expect(await cover.evaluate((el: HTMLImageElement) => el.naturalWidth)).toBeGreaterThan(0)

    await expect(card.locator('.sermon-card__series')).toHaveText('Gospel of John')
    await expect(card.locator('.sermon-card__media')).toHaveAttribute('href', `/sermon/${EPISODES.shepherd}`)
    await expect(card.locator('.sermon-card__title a')).toHaveAttribute('href', `/sermon/${EPISODES.shepherd}`)
    await expect(card.locator('.sermon-card__speaker')).toHaveText('Elder. John Miller')
    await expect(card.locator('time.sermon-card__date')).toHaveText('November 1, 2026')

    // 173-char description is clipped at 140 chars with an ellipsis on cards.
    const desc = await card.locator('.sermon-card__description').textContent()
    expect(desc!.length).toBeLessThanOrEqual(141)
    expect(desc!.endsWith('…')).toBeTruthy()

    await waitForAudioPlayers(page)
    await expectHealthyAudioPlayer(page, "The Shepherd's Voice")
  })

  test('cards without series or description omit those elements', async ({ page }) => {
    const card = page.locator('article.sermon-card', { hasText: "The Lord's Supper" })
    await expect(card.locator('.sermon-card__series')).toHaveCount(0)
    await expect(card.locator('.sermon-card__description')).toHaveCount(0)
    await expect(card.locator('.sermon-card__speaker')).toHaveText('Deacon. Robert Hall')
  })

  test('layout tokens: two-column grid on desktop, rounded cards, serif headings', async ({ page }) => {
    const grid = page.locator('.sermon-grid')
    const columns = await grid.evaluate((el) => getComputedStyle(el).gridTemplateColumns)
    expect(columns.split(' ')).toHaveLength(2)

    const card = page.locator('article.sermon-card').first()
    expect(await card.evaluate((el) => getComputedStyle(el).borderRadius)).toBe('12px')

    const titleFamily = await page.locator('.sermon-list__title').evaluate((el) => getComputedStyle(el).fontFamily)
    expect(titleFamily).toContain('Spectral')

    // The filter sidebar is a landmark on desktop.
    await expect(page.locator('aside.filter-sidebar[aria-label="Sermon filters"]')).toBeVisible()
    await expect(page.locator('.filter-toggle')).toBeHidden()
  })

  test('single-column layout on mobile with the Filters dialog toggle', async ({ page }) => {
    await page.setViewportSize({ width: 375, height: 812 })
    await expect(page.locator('aside.filter-sidebar')).toBeHidden()
    await expect(page.locator('.filter-toggle')).toBeVisible()

    const grid = page.locator('.sermon-grid')
    const columns = await grid.evaluate((el) => getComputedStyle(el).gridTemplateColumns)
    expect(columns.split(' ')).toHaveLength(1)
  })

  test('sermon list desktop screenshot', async ({ page }) => {
    await waitForAudioPlayers(page)
    await stabilize(page)
    await expect(page).toHaveScreenshot('sermons-desktop.png', { fullPage: true, animations: 'disabled' })
  })

  test('sermon list mobile screenshot', async ({ page }) => {
    await page.setViewportSize({ width: 375, height: 812 })
    await waitForAudioPlayers(page)
    await stabilize(page)
    await expect(page).toHaveScreenshot('sermons-mobile.png', { fullPage: true, animations: 'disabled' })
  })
})

test.describe('sermon list — filters', () => {
  test.beforeEach(async ({ page }) => {
    await page.goto('/podcast')
    await waitForFonts(page)
    await expect(page.locator('article.sermon-card')).toHaveCount(4)
  })

  test('sidebar exposes derived Series, Speaker, Scripture, and Year options', async ({ page }) => {
    const sidebar = page.locator('aside.filter-sidebar')
    await expect(sidebar.locator('.filter-sidebar__title')).toHaveText('Filter')
    await expect(sidebar.locator('input[aria-label="Search sermons"]')).toBeVisible()

    const groupOptions = async (name: string) => {
      const group = sidebar.locator('details.filter-group', { has: page.locator(`summary:text-is("${name}")`) })
      await group.locator('summary').click() // open <details>
      return group.locator('.filter-option span').allTextContents()
    }

    expect(await groupOptions('Series')).toEqual(['Gospel of John', 'Gospel of Matthew', 'Second Corinthians'])
    expect(await groupOptions('Speaker')).toEqual(['Deacon. Robert Hall', 'Elder. John Miller', 'James Parker'])
    expect(await groupOptions('Scripture')).toEqual(['2 Corinthians 12:9', 'John 10:1-18', 'Matthew 3:13-17'])
    expect(await groupOptions('Year')).toEqual(['2026', '2025', '2024'])
  })

  test('year filter narrows results and shows the active-filter count', async ({ page }) => {
    const sidebar = page.locator('aside.filter-sidebar')
    await sidebar.locator('details.filter-group', { has: page.locator('summary:text-is("Year")') }).locator('summary').click()
    await sidebar.locator('.filter-option', { hasText: '2025' }).locator('input[type="radio"]').check()
    await sidebar.locator('button.filter-submit', { hasText: 'Apply Filters' }).click()

    await expect(page.locator('article.sermon-card')).toHaveCount(1)
    await expect(page.locator('.sermon-card__title')).toHaveText(['Baptism of Christ'])
    await expect(page.locator('.sermon-list__active-filters')).toHaveText('1 active filter')
    await expect(page.locator('.filter-sidebar__clear')).toHaveText('Clear 1')

    await page.locator('.filter-sidebar__clear').click()
    await expect(page.locator('article.sermon-card')).toHaveCount(4)
  })

  test('series filter narrows results', async ({ page }) => {
    const sidebar = page.locator('aside.filter-sidebar')
    await sidebar.locator('details.filter-group', { has: page.locator('summary:text-is("Series")') }).locator('summary').click()
    await sidebar.locator('.filter-option', { hasText: 'Gospel of Matthew' }).locator('input[type="radio"]').check()
    await sidebar.locator('button.filter-submit').click()

    await expect(page.locator('.sermon-card__title')).toHaveText(['Baptism of Christ'])
  })

  test('speaker filter matches titled speakers via the raw name value', async ({ page }) => {
    // Regression guard for #46: the radio VALUE is speakerName ("John Miller") —
    // what the API exact-matches on speaker_name — while the visible LABEL stays
    // speakerDisplay ("Elder. John Miller"). Previously the display form was sent
    // as ?speaker and titled speakers returned zero results.
    const sidebar = page.locator('aside.filter-sidebar')
    const speakerGroup = sidebar.locator('details.filter-group', { has: page.locator('summary:text-is("Speaker")') })
    await speakerGroup.locator('summary').click()

    const option = speakerGroup.locator('.filter-option', { hasText: 'Elder. John Miller' })
    await expect(option.locator('span')).toHaveText('Elder. John Miller')
    await expect(option.locator('input[type="radio"]')).toHaveValue('John Miller')
    await option.locator('input[type="radio"]').check()
    await sidebar.locator('button.filter-submit').click()

    await expect(page.locator('.sermon-card__title')).toHaveText(["The Shepherd's Voice", 'Baptism of Christ'])
  })

  test('speaker filter matches plain (untitled) speaker names', async ({ page }) => {
    const sidebar = page.locator('aside.filter-sidebar')
    await sidebar.locator('details.filter-group', { has: page.locator('summary:text-is("Speaker")') }).locator('summary').click()
    await sidebar.locator('.filter-option', { hasText: 'James Parker' }).locator('input[type="radio"]').check()
    await sidebar.locator('button.filter-submit').click()

    await expect(page.locator('.sermon-card__title')).toHaveText(['Strength in Weakness'])
  })

  test('scripture checkboxes support multi-select', async ({ page }) => {
    const sidebar = page.locator('aside.filter-sidebar')
    await sidebar.locator('details.filter-group', { has: page.locator('summary:text-is("Scripture")') }).locator('summary').click()
    await sidebar.locator('.filter-option', { hasText: 'John 10:1-18' }).locator('input[type="checkbox"]').check()
    await sidebar.locator('.filter-option', { hasText: 'Matthew 3:13-17' }).locator('input[type="checkbox"]').check()
    await sidebar.locator('button.filter-submit').click()

    await expect(page.locator('.sermon-card__title')).toHaveText(["The Shepherd's Voice", 'Baptism of Christ'])
    await expect(page.locator('.sermon-list__active-filters')).toHaveText('2 active filters')
  })

  test('search matches title, speaker, and description', async ({ page }) => {
    const sidebar = page.locator('aside.filter-sidebar')
    await sidebar.locator('input[aria-label="Search sermons"]').fill('shepherd')
    await sidebar.locator('button.filter-submit').click()
    await expect(page.locator('.sermon-card__title')).toHaveText(["The Shepherd's Voice"])

    // "meditation" only appears in the description text.
    await sidebar.locator('.filter-sidebar__clear').click()
    await sidebar.locator('input[aria-label="Search sermons"]').fill('meditation')
    await sidebar.locator('button.filter-submit').click()
    await expect(page.locator('.sermon-card__title')).toHaveText(["The Shepherd's Voice"])
  })

  test('empty state offers a clear-filters escape hatch', async ({ page }) => {
    const sidebar = page.locator('aside.filter-sidebar')
    await sidebar.locator('input[aria-label="Search sermons"]').fill('zzz-no-match')
    await sidebar.locator('button.filter-submit').click()

    const empty = page.locator('.sermon-list__empty')
    await expect(empty).toContainText('No sermons match the current filters.')
    await empty.locator('button', { hasText: 'Clear filters' }).click()
    await expect(page.locator('article.sermon-card')).toHaveCount(4)
  })

  test('mobile filter dialog applies filters from the sheet', async ({ page }) => {
    await page.setViewportSize({ width: 375, height: 812 })
    await page.locator('.filter-toggle').click()

    const sheet = page.locator('.filter-dialog__sheet[role="dialog"][aria-modal="true"]')
    await expect(sheet).toBeVisible()
    await expect(page.locator('.filter-dialog__title')).toHaveText('Filter Sermons')

    await sheet.locator('input[aria-label="Search sermons"]').fill('supper')
    await sheet.locator('button.filter-submit', { hasText: 'Apply Filters' }).click()

    // Sheet closes on apply; results and badge update.
    await expect(sheet).toBeHidden()
    await expect(page.locator('.sermon-card__title')).toHaveText(["The Lord's Supper"])
    await expect(page.locator('.filter-toggle__badge')).toHaveText('1')

    // Close button path.
    await page.locator('.filter-toggle').click()
    await expect(sheet).toBeVisible()
    await page.locator('.filter-dialog__close[aria-label="Close filters"]').click()
    await expect(sheet).toBeHidden()
  })

  test('filtered results screenshot', async ({ page }) => {
    const sidebar = page.locator('aside.filter-sidebar')
    await sidebar.locator('details.filter-group', { has: page.locator('summary:text-is("Year")') }).locator('summary').click()
    await sidebar.locator('.filter-option', { hasText: '2026' }).locator('input[type="radio"]').check()
    await sidebar.locator('button.filter-submit').click()
    await expect(page.locator('article.sermon-card')).toHaveCount(2)
    await waitForAudioPlayers(page)
    await stabilize(page)
    await expect(page).toHaveScreenshot('sermons-filtered.png', { animations: 'disabled' })
  })
})
