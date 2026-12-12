import { expect, test, type Page } from '@playwright/test'
import { EPISODES, loginAsAdmin, stabilize, waitForFonts } from './helpers'

/**
 * Admin area regression guards: route guard, login form, dashboard, full page
 * CRUD through the UI, and the Manage Sermons table.
 *
 * COST SAFETY RULES (AssemblyAI must never be called from e2e):
 *  - Never confirm the Transcribe / Retry Transcription / Retry Summary /
 *    Regenerate Summary dialogs — tests open them and click Cancel only.
 *  - Never save the sermon edit form.
 *  - The e2e API also runs with a blank AssemblyAI key and dead service URLs,
 *    so even an accidental confirm could not produce a billable request.
 *
 * STATE HYGIENE: the created page is published with Show-in-Nav OFF and is
 * deleted at the end of the CRUD flow, so later specs (navigation, sermons,
 * screenshots) see exactly the seeded fixture state.
 */

const SEEDED_PAGE_TITLES = ['About Us', 'Community', 'Draft Page', 'Visit Us', 'Welcome to Our Church']
// GET /api/admin/podcast/episodes returns ALL episodes, published_at DESC.
const ADMIN_EPISODE_TITLES = [
  'Prophecy Conference',
  "The Shepherd's Voice",
  'Strength in Weakness',
  'Baptism of Christ',
  "The Lord's Supper",
]

function tableRows(page: Page) {
  return page.locator('.q-table tbody tr:not(.q-table__top-row)')
}

test.describe('route guard + login', () => {
  test('anonymous visitors are redirected from admin routes to /login', async ({ page }) => {
    for (const adminRoute of ['/admin', '/admin/pages/create', '/admin/podcast']) {
      await page.goto(adminRoute)
      await page.waitForURL('**/login')
    }
    await expect(page.getByText('Admin Login')).toBeVisible()
  })

  test('wrong credentials show an inline error and stay on /login', async ({ page }) => {
    await page.goto('/login')
    await page.getByLabel('Username').fill('admin')
    await page.getByLabel('Password').fill('wrong-password')
    await page.locator('form button[type="submit"]').click()

    const error = page.locator('.text-negative', { hasText: 'Invalid username or password' })
    await expect(error).toBeVisible()
    await expect(page).toHaveURL(/\/login$/)
  })

  test('successful login lands on the dashboard and the nav swaps to Admin/Logout', async ({ page }) => {
    await loginAsAdmin(page)

    await expect(page.getByRole('button', { name: 'Manage Sermons' })).toBeVisible()
    const nav = page.locator('nav[aria-label="Main navigation"]')
    // Nav buttons' accessible names come from their aria-labels, which differ
    // from the visible text ("Admin"/"Logout" render as "Admin Dashboard"/"Log out").
    await expect(nav.getByRole('button', { name: 'Admin Dashboard' })).toBeVisible()
    await expect(nav.getByRole('button', { name: 'Log out' })).toBeVisible()
    await expect(nav.getByRole('button', { name: 'Log in' })).toHaveCount(0)
  })

  test('login page screenshot', async ({ page }) => {
    await page.goto('/login')
    await waitForFonts(page)
    await stabilize(page)
    await expect(page).toHaveScreenshot('login.png', { animations: 'disabled' })
  })
})

test.describe('admin dashboard — pages table', () => {
  test.beforeEach(async ({ page }) => {
    await loginAsAdmin(page)
  })

  test('dashboard header, section buttons, and seeded page rows', async ({ page }) => {
    await expect(page.getByText('Admin Dashboard')).toBeVisible()
    await expect(page.getByRole('button', { name: 'Change Password' })).toBeVisible()
    await expect(page.getByRole('button', { name: 'Manage Pages' })).toBeVisible()
    await expect(page.getByRole('button', { name: 'Manage Sermons' })).toBeVisible()
    await expect(page.getByRole('button', { name: 'Create New Page' })).toBeVisible()

    // GET /api/pages lists ALL pages (including unpublished/hidden), ORDER BY title.
    const titles = tableRows(page).locator('td:first-child')
    await expect(titles).toHaveText(SEEDED_PAGE_TITLES)

    // Format chips: visit-us is the only markdown seed.
    const visitRow = tableRows(page).filter({ hasText: 'Visit Us' })
    await expect(visitRow.locator('.q-chip')).toContainText('Markdown')
    const aboutRow = tableRows(page).filter({ hasText: 'About Us' })
    await expect(aboutRow.locator('.q-chip')).toContainText('WYSIWYG')
  })

  test('Manage Sermons button navigates to the sermon admin', async ({ page }) => {
    await page.getByRole('button', { name: 'Manage Sermons' }).click()
    await page.waitForURL('**/admin/podcast')
    await expect(page.getByText('Manage Sermons').first()).toBeVisible()
  })

  test('change-password dialog opens with the three fields and closes on Cancel', async ({ page }) => {
    // Never actually change the password — every later test logs in with the
    // seeded credentials.
    await page.getByRole('button', { name: 'Change Password' }).click()

    const dialog = page.locator('.q-dialog')
    await expect(dialog.locator('#change-password-title')).toHaveText('Change Password')
    await expect(dialog.locator('input[autocomplete="current-password"]')).toBeVisible()
    await expect(dialog.locator('input[autocomplete="new-password"]')).toHaveCount(2)

    await dialog.getByRole('button', { name: 'Cancel' }).click()
    await expect(page.locator('.q-dialog')).toBeHidden()
  })

  test('Logout button returns to the public site and clears the session', async ({ page }) => {
    await page.getByRole('button', { name: 'Logout' }).click()
    await page.waitForURL(/\/$/)
    await expect(page.locator('.hero')).toBeVisible()

    // The admin route is guarded again after logout.
    await page.goto('/admin')
    await page.waitForURL('**/login')
  })

  test('dashboard screenshot', async ({ page }) => {
    await expect(tableRows(page).locator('td:first-child')).toHaveText(SEEDED_PAGE_TITLES)
    await stabilize(page)
    await expect(page).toHaveScreenshot('admin-dashboard.png', { animations: 'disabled' })
  })
})

test.describe('page CRUD through the UI', () => {
  test('create → publish → edit → delete a markdown page', async ({ page }) => {
    await loginAsAdmin(page)

    // --- Create -------------------------------------------------------------
    await page.getByRole('button', { name: 'Create New Page' }).click()
    await page.waitForURL('**/admin/pages/create')
    await expect(page.getByText('Create New Page')).toBeVisible()

    await page.getByLabel('Page Title *').fill('E2E Test Page')
    // Slug is auto-generated from the title (watcher in PageCreateView).
    await expect(page.getByLabel('URL Slug *')).toHaveValue('e2e-test-page')

    // Switch to Markdown so the body textarea + live preview are exercised.
    await page.getByLabel('Content Format').click()
    await page.getByRole('option', { name: 'Markdown' }).click()
    await page.getByLabel('Markdown Content').fill('## Hello E2E\n\nCreated by the **Playwright** suite.')

    // Preview renders through `marked` before saving.
    const preview = page.locator('.q-card', { hasText: 'Preview' })
    await expect(preview.locator('h2')).toHaveText('Hello E2E')
    await expect(preview.locator('strong')).toHaveText('Playwright')

    // Publish, but keep it OUT of the nav so navigation specs stay untouched.
    await page.getByText('Publish Page').click()
    await page.getByText('Show in Navigation Menu').click()

    await page.getByRole('button', { name: 'Create Page' }).click()
    await page.waitForURL(/\/admin$/)
    await expect(tableRows(page).filter({ hasText: 'E2E Test Page' })).toHaveCount(1)

    // Public check: page renders, nav is unchanged.
    await page.goto('/e2e-test-page')
    await waitForFonts(page)
    await expect(page.locator('.page-content__title')).toHaveText('E2E Test Page')
    await expect(page.locator('.page-content__body h2')).toHaveText('Hello E2E')
    const nav = page.locator('nav[aria-label="Main navigation"]')
    await expect(nav.getByRole('button', { name: 'E2E Test Page' })).toHaveCount(0)

    // --- Edit ---------------------------------------------------------------
    await page.goto('/admin')
    await tableRows(page).filter({ hasText: 'E2E Test Page' }).getByRole('button', { name: 'Edit' }).click()
    await page.waitForURL('**/admin/pages/e2e-test-page/edit')

    await expect(page.getByLabel('Page Title')).toHaveValue('E2E Test Page')
    await page.getByLabel('Page Title').fill('E2E Updated Page')
    await page.getByRole('button', { name: 'Save Changes' }).click()
    await page.waitForURL(/\/admin$/)
    await expect(tableRows(page).filter({ hasText: 'E2E Updated Page' })).toHaveCount(1)

    // Slug is stable across the title change.
    await page.goto('/e2e-test-page')
    await waitForFonts(page)
    await expect(page.locator('.page-content__title')).toHaveText('E2E Updated Page')

    // --- Delete -------------------------------------------------------------
    await page.goto('/admin')
    const row = tableRows(page).filter({ hasText: 'E2E Updated Page' })
    await row.getByRole('button', { name: 'Delete' }).click()

    const dialog = page.locator('.q-dialog')
    await expect(dialog).toContainText('Are you sure you want to delete "E2E Updated Page"?')
    await dialog.getByRole('button', { name: 'Delete' }).click()
    await expect(dialog).toBeHidden()
    await expect(tableRows(page).filter({ hasText: 'E2E Updated Page' })).toHaveCount(0)

    // Public check: the deleted slug is a 404 again.
    await page.goto('/e2e-test-page')
    await waitForFonts(page)
    await expect(page.locator('.page-content__not-found')).toBeVisible()
  })

  test('create form validates required fields', async ({ page }) => {
    await loginAsAdmin(page)
    await page.goto('/admin/pages/create')

    await page.getByRole('button', { name: 'Create Page' }).click()

    // Client-side validation blocks the submit with inline errors.
    await expect(page.getByText('Title is required')).toBeVisible()
    await expect(page).toHaveURL(/\/admin\/pages\/create$/)
  })

  test('deleting a seeded page can be cancelled without side effects', async ({ page }) => {
    await loginAsAdmin(page)

    const row = tableRows(page).filter({ hasText: 'Community' })
    await row.getByRole('button', { name: 'Delete' }).click()

    const dialog = page.locator('.q-dialog')
    await expect(dialog).toContainText('Are you sure you want to delete "Community"?')
    await dialog.getByRole('button', { name: 'Cancel' }).click()

    await expect(page.locator('.q-dialog')).toBeHidden()
    await expect(tableRows(page).filter({ hasText: 'Community' })).toHaveCount(1)
  })
})

test.describe('sermon admin — table and cost-guarded dialogs', () => {
  test.beforeEach(async ({ page }) => {
    await loginAsAdmin(page)
    await page.goto('/admin/podcast')
    await expect(page.getByText('Manage Sermons').first()).toBeVisible()
    await expect(tableRows(page).locator('td:first-child')).toHaveText(ADMIN_EPISODE_TITLES)
  })

  test('admin list includes the unpublished future episode', async ({ page }) => {
    await expect(tableRows(page).filter({ hasText: 'Prophecy Conference' })).toHaveCount(1)
  })

  test('transcript/summary chips reflect the seeded statuses', async ({ page }) => {
    const shepherdRow = tableRows(page).filter({ hasText: "The Shepherd's Voice" })
    await expect(shepherdRow.locator('.q-chip')).toHaveText(['Completed', 'Summary Done'])

    const weaknessRow = tableRows(page).filter({ hasText: 'Strength in Weakness' })
    await expect(weaknessRow.locator('.q-chip')).toHaveText(['None', 'No Summary'])
  })

  test('action buttons appear only in their valid states', async ({ page }) => {
    // NOTE: Transcribe / Regenerate Summary / Regenerate Cover carry aria-labels,
    // which override the visible button text as the accessible name.
    // Transcribe: exactly the 4 episodes with transcript_status 'none'.
    await expect(page.getByRole('button', { name: 'Start AI transcription for this sermon' })).toHaveCount(4)
    // No seeded episode is in an error state.
    await expect(page.getByRole('button', { name: 'Retry Transcription' })).toHaveCount(0)
    await expect(page.getByRole('button', { name: 'Retry Summary' })).toHaveCount(0)
    // Regenerate Summary: only the completed-transcript episode.
    await expect(page.getByRole('button', { name: 'Regenerate AI summary for this sermon' })).toHaveCount(1)
    // Every seeded episode has NULL cover → default placeholder → button shown.
    await expect(page.getByRole('button', { name: "Regenerate this sermon's cover image from its current title and speaker" })).toHaveCount(5)
    await expect(page.getByRole('button', { name: 'Edit', exact: true })).toHaveCount(5)
    await expect(page.getByRole('button', { name: 'Delete', exact: true })).toHaveCount(5)
  })

  test('Transcribe opens the cost warning dialog — Cancel queues nothing', async ({ page }) => {
    const weaknessRow = tableRows(page).filter({ hasText: 'Strength in Weakness' })
    await weaknessRow.getByRole('button', { name: 'Start AI transcription for this sermon' }).click()

    const dialog = page.locator('.q-dialog')
    await expect(dialog).toContainText('Start transcription for "Strength in Weakness"?')
    await expect(dialog).toContainText('This will incur an additional API cost.')
    // NEVER confirm — Cancel keeps the episode in 'none' (no AssemblyAI job, no cost).
    await dialog.getByRole('button', { name: 'Cancel' }).click()
    await expect(page.locator('.q-dialog')).toBeHidden()

    await expect(weaknessRow.locator('.q-chip')).toHaveText(['None', 'No Summary'])
  })

  test('sermon edit form loads populated — Cancel leaves without saving', async ({ page }) => {
    const shepherdRow = tableRows(page).filter({ hasText: "The Shepherd's Voice" })
    await shepherdRow.getByRole('button', { name: 'Edit', exact: true }).click()
    await page.waitForURL(`**/admin/podcast/${EPISODES.shepherd}/edit`)

    await expect(page.getByText('Edit Sermon')).toBeVisible()
    await expect(page.getByLabel('Sermon title')).toHaveValue("The Shepherd's Voice")
    await expect(page.getByLabel('Speaker title')).toHaveValue('Elder')
    await expect(page.getByLabel('Speaker name')).toHaveValue('John Miller')
    await expect(page.getByLabel('Series name')).toHaveValue('Gospel of John')
    await expect(page.getByLabel('Scripture reference')).toHaveValue('John 10:1-18')
    // Tags arrive alphabetically from the API and are joined with ', '.
    await expect(page.getByLabel('Tags')).toHaveValue('comfort, shepherd')

    // NEVER Save Changes (audio replacement would re-trigger transcription).
    await page.getByRole('button', { name: 'Cancel' }).click()
    await page.waitForURL(/\/admin\/podcast$/)
    await expect(tableRows(page).locator('td:first-child')).toHaveText(ADMIN_EPISODE_TITLES)
  })

  test('deleting a seeded sermon can be cancelled without side effects', async ({ page }) => {
    const supperRow = tableRows(page).filter({ hasText: "The Lord's Supper" })
    await supperRow.getByRole('button', { name: 'Delete', exact: true }).click()

    const dialog = page.locator('.q-dialog')
    await expect(dialog).toContainText('Are you sure you want to delete "The Lord\'s Supper"?')
    await dialog.getByRole('button', { name: 'Cancel' }).click()

    await expect(page.locator('.q-dialog')).toBeHidden()
    await expect(tableRows(page).filter({ hasText: "The Lord's Supper" })).toHaveCount(1)
  })

  test('sermon admin screenshot', async ({ page }) => {
    await expect(page.getByRole('button', { name: 'Start AI transcription for this sermon' })).toHaveCount(4)
    await stabilize(page)
    await expect(page).toHaveScreenshot('admin-sermons.png', { animations: 'disabled' })
  })
})
