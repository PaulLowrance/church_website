import { expect, test } from '@playwright/test'
import { EPISODES, SITE_NAME, expectHealthyAudioPlayer, stabilize, waitForAudioPlayers, waitForFonts } from './helpers'

/**
 * Sermon detail regression guards (SermonDetailView.vue). Uses the seeded
 * "The Shepherd's Voice" episode: series eyebrow, completed transcript with
 * an on-disk fixture file, tags, and a custom audio player.
 */

const DETAIL_URL = `/sermon/${EPISODES.shepherd}`

test.describe('sermon detail', () => {
  test.beforeEach(async ({ page }) => {
    await page.goto(DETAIL_URL)
    await waitForFonts(page)
    await expect(page.locator('.sermon-detail__title')).toHaveText("The Shepherd's Voice")
  })

  test('header block: series eyebrow, title, speaker, and date', async ({ page }) => {
    await expect(page.locator('.sermon-detail__eyebrow')).toHaveText('Gospel of John')
    await expect(page.locator('.sermon-detail__speaker').first()).toHaveText('Elder. John Miller')
    const time = page.locator('time.sermon-detail__date')
    await expect(time).toHaveText('November 1, 2026')
    await expect(time).toHaveAttribute('datetime', /2026-11-01/)
    await expect(page).toHaveTitle(`The Shepherd's Voice | ${SITE_NAME}`)
  })

  test('cover image renders from the default placeholder asset', async ({ page }) => {
    const cover = page.locator('.sermon-detail__cover-image')
    await expect(cover).toBeVisible()
    await expect(cover).toHaveAttribute('src', '/uploads/images/bhpbc-sermon-placeholder.svg')
    await expect(cover).toHaveAttribute('alt', "The Shepherd's Voice")
    expect(await cover.evaluate((el: HTMLImageElement) => el.naturalWidth)).toBeGreaterThan(0)
  })

  test('audio player is present, healthy, and offers a download', async ({ page }) => {
    await waitForAudioPlayers(page)
    await expectHealthyAudioPlayer(page, "The Shepherd's Voice")
    const download = page.getByRole('link', { name: "Download The Shepherd's Voice" })
    await expect(download).toHaveAttribute('href', '/uploads/audio/shepherds-voice.mp3')
    await expect(download).toHaveAttribute('download', 'shepherds-voice.mp3')
  })

  test('description renders in the prose block', async ({ page }) => {
    await expect(page.locator('.sermon-detail__description')).toContainText('A reverent meditation on the Good Shepherd')
  })

  test('transcript expands inline, then collapses', async ({ page }) => {
    const toggle = page.getByRole('button', { name: /Transcript/ })
    await expect(toggle).toHaveText('Read Transcript')
    await expect(toggle).toHaveAttribute('aria-expanded', 'false')

    await toggle.click()
    const body = page.locator('.sermon-detail__transcript-text')
    await expect(body).toBeVisible()
    await expect(body).toContainText('Beloved brethren, let us turn our hearts to the word of God.')
    await expect(body).toContainText('deterministic fixture transcript')
    await expect(toggle).toHaveText('Hide Transcript')
    await expect(toggle).toHaveAttribute('aria-expanded', 'true')

    await toggle.click()
    await expect(body).toBeHidden()
    await expect(toggle).toHaveText('Read Transcript')
  })

  test('topics list renders the seeded tags', async ({ page }) => {
    const tags = page.locator('.sermon-detail__tags')
    await expect(tags).toContainText('Topics:')
    // Tags come back alphabetically (ORDER BY tag).
    await expect(tags.locator('.tag-list__item')).toHaveText(['comfort', 'shepherd'])
  })

  test('detail page screenshot', async ({ page }) => {
    await waitForAudioPlayers(page)
    await stabilize(page)
    await expect(page).toHaveScreenshot('sermon-detail.png', { fullPage: true, animations: 'disabled' })
  })

  test('detail page screenshot with transcript open', async ({ page }) => {
    await waitForAudioPlayers(page)
    await page.getByRole('button', { name: 'Read Transcript' }).click()
    await expect(page.locator('.sermon-detail__transcript-text')).toBeVisible()
    await stabilize(page)
    await expect(page).toHaveScreenshot('sermon-detail-transcript.png', { fullPage: true, animations: 'disabled' })
  })
})

test.describe('sermon detail — episode without transcript or series', () => {
  test('omits eyebrow and transcript toggle', async ({ page }) => {
    await page.goto(`/sermon/${EPISODES.supper}`)
    await waitForFonts(page)

    await expect(page.locator('.sermon-detail__title')).toHaveText("The Lord's Supper")
    await expect(page.locator('.sermon-detail__eyebrow')).toHaveCount(0)
    await expect(page.getByRole('button', { name: /Transcript/ })).toHaveCount(0)
    await expect(page.locator('.sermon-detail__description')).toHaveCount(0)
    await expect(page.locator('.sermon-detail__tags')).toHaveCount(0)
    await waitForAudioPlayers(page)
    await expectHealthyAudioPlayer(page, "The Lord's Supper")
  })
})

test.describe('sermon detail — error handling', () => {
  test('unknown episode id shows the error state with a way back', async ({ page }) => {
    await page.goto('/sermon/00000000-0000-0000-0000-000000000000')
    await waitForFonts(page)

    const errorState = page.locator('.sermon-detail__error[role="alert"]')
    await expect(errorState).toContainText('Failed to load sermon. Please try again later.')
    await errorState.getByRole('button', { name: 'Back to Sermons' }).click()
    await page.waitForURL('**/podcast')
    await expect(page.locator('.sermon-list__title')).toHaveText('Sermons')
  })

  test('the scheduled future episode is not publicly reachable', async ({ page }) => {
    await page.goto(`/sermon/${EPISODES.future}`)
    await waitForFonts(page)
    await expect(page.locator('.sermon-detail__error[role="alert"]')).toBeVisible()
  })
})
