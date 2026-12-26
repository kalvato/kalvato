import { expect, test } from '@playwright/test'
import { startAction } from './actions'

const stamp = Date.now().toString().slice(-7)

test('the first page is a dashboard that follows the period', async ({ page }) => {
  await page.goto('')
  await expect(page.getByRole('heading', { level: 1, name: 'Overview' })).toBeVisible()
  const orders = page.getByRole('region', { name: 'Orders', exact: true })
  await expect(orders.getByText(/Before:/)).toBeVisible()
  const text = await orders.textContent()
  await page.getByLabel('Period').selectOption('7')
  await expect(page).toHaveURL(/from=/)
  await expect(orders).not.toHaveText(text!)

  // Charts work with the keyboard and as a table.
  const chart = page.getByRole('region', { name: 'Revenue over time' })
  await chart.getByRole('img').focus()
  await page.keyboard.press('ArrowRight')
  await expect(chart.getByRole('status')).toContainText('$')
  await chart.getByRole('button', { name: 'Show as table' }).click()
  await expect(chart.getByRole('row')).toHaveCount(8)

  // A script of the host app draws this one.
  await expect(page.getByRole('region', { name: 'Goal of the month' })).toContainText('of 80 orders')
})

test('a list keeps a saved view', async ({ page }) => {
  await page.goto('customers?q=liam')
  await page.getByRole('button', { name: 'Saved views' }).click()
  await page.getByRole('button', { name: 'Save this view' }).click()
  await page.getByLabel('Name', { exact: true }).fill(`Liam ${stamp}`)
  await page.getByRole('dialog').getByRole('button', { name: 'Save' }).click()
  await expect(page.getByRole('dialog')).toBeHidden()

  await page.goto('customers')
  await page.getByRole('button', { name: 'Saved views' }).click()
  await page.getByRole('button', { name: `Liam ${stamp}`, exact: true }).click()
  await expect(page).toHaveURL(/q=liam/)
  await expect(page.getByRole('searchbox')).toHaveValue('liam')
  await page.getByRole('button', { name: 'Saved views' }).click()
  await page.getByRole('button', { name: `Remove Liam ${stamp}` }).click()
  await expect(page.getByRole('button', { name: `Liam ${stamp}`, exact: true })).toBeHidden()
})

test('messages arrive in the inbox', async ({ page }) => {
  await page.goto('orders/20')
  await startAction(page, 'Remind me')
  await expect(page.getByText('Remind me: done.')).toBeVisible()
  await page.reload()
  await page.getByRole('button', { name: /Messages, \d+ unread/ }).click()
  await page.getByRole('button', { name: /Look at/ }).first().click()
  await expect(page).toHaveURL(/orders\/20$/)
  await page.getByRole('button', { name: /^Messages/ }).click()
  await page.getByRole('button', { name: /^Remove Look at/ }).first().click()
})

test('compact rows and the theme are remembered', async ({ page }) => {
  await page.goto('orders')
  const row = page.getByRole('row').nth(1)
  const before = (await row.boundingBox())!.height
  await page.getByRole('button', { name: 'Demo user' }).click()
  await page.getByText('Compact').locator('..').click()
  await page.getByText('Dark', { exact: true }).locator('..').click()
  await page.reload()
  await row.waitFor()
  expect((await row.boundingBox())!.height).toBeLessThan(before)
  await expect(page.locator('html')).toHaveAttribute('data-theme', 'dark')
})

test('leaving a form with rich text causes no error', async ({ page }) => {
  const errors: string[] = []
  page.on('pageerror', (error) => errors.push(error.message))
  await page.goto('products/new')
  await page.locator('[contenteditable]').click()
  await page.keyboard.type('Hello')
  page.on('dialog', (dialog) => void dialog.accept())
  await page.getByRole('link', { name: 'Orders' }).click()
  await expect(page.getByRole('heading', { level: 1, name: 'Orders' })).toBeVisible()
  expect(errors).toEqual([])
})

test('a list goes to a file and comes back changed', async ({ page }) => {
  await page.goto('categories')
  const menu = page.getByRole('button', { name: 'Import and export' })
  const waiting = page.waitForEvent('download')
  await menu.click()
  await page.getByRole('menuitem', { name: 'Export to CSV' }).click()
  const download = await waiting
  expect(download.suggestedFilename()).toMatch(/^categories-.*\.csv$/)

  await menu.click()
  await page.getByRole('menuitem', { name: 'Import from CSV' }).click()
  const dialog = page.getByRole('dialog')
  await dialog.locator('input[type=file]').setInputFiles({ name: 'new.csv', mimeType: 'text/csv', buffer: Buffer.from(`Title;Parent\nImported ${stamp};\nWrong ${stamp};Nowhere\n`) })
  await expect(dialog.getByText('Pick a column for: Name.')).toBeVisible()
  await dialog.getByLabel('Column for Name').selectOption({ label: 'Title' })
  await dialog.getByRole('button', { name: 'Import 2 rows' }).click()
  await expect(page.getByText(/1 saved, 1 not saved/)).toBeVisible()
  const problems = page.waitForEvent('download')
  await page.getByRole('link', { name: 'Download these rows' }).click()
  expect((await problems).suggestedFilename()).toBe('categories-not-saved.csv')
  await page.getByRole('searchbox').fill(`${stamp}`)
  await expect(page.getByRole('link', { name: `Imported ${stamp}`, exact: true })).toBeVisible()
  await expect(page.getByRole('link', { name: `Wrong ${stamp}`, exact: true })).toHaveCount(0)
})

test('a second panel keeps customers apart', async ({ page }) => {
  await page.goto('../portal')
  await expect(page).toHaveURL(/\/portal\/~\d+\/$/)
  await page.getByRole('link', { name: 'Orders' }).first().click()
  const first = await page.getByRole('row').nth(1).textContent()
  await expect(page.getByRole('row').nth(1)).toBeVisible()

  await page.getByRole('button', { name: /^Customer:/ }).click()
  await page.getByRole('list', { name: 'Customer' }).getByRole('link').last().click()
  await page.getByRole('link', { name: 'Orders' }).first().click()
  await expect(page.getByRole('row').nth(1)).toBeVisible()
  expect(await page.getByRole('row').nth(1).textContent()).not.toBe(first)

  // The form does not ask whose order it is.
  await page.getByRole('button', { name: 'New order' }).click()
  await expect(page.getByLabel('Notes')).toBeVisible()
  await expect(page.getByText('Customer', { exact: true })).toHaveCount(0)
})

test('a person picks a language', async ({ page }) => {
  await page.goto('orders')
  await page.getByRole('button', { name: 'Demo user' }).click()
  await page.getByLabel('Language').selectOption('فارسی')
  await expect(page.getByRole('heading', { level: 1, name: 'سفارش‌ها' })).toBeVisible()
  await expect(page.locator('html')).toHaveAttribute('dir', 'rtl')

  // The menu of a row opens inside the page, and messages of the server are translated too.
  await page.getByRole('button', { name: 'سفارش جدید' }).click()
  await page.getByRole('button', { name: 'ایجاد', exact: true }).click()
  await expect(page.getByText('این بخش باید پر شود.').first()).toBeVisible()
})

test('a relative time looks forward and back', async ({ page }) => {
  const now = new Date(2026, 5, 15, 18, 0)
  const at = (hours: number) => new Date(+now + hours * 3_600_000).toISOString()
  // The last ones are dates without a time. They count days, also late in the evening.
  const cases = [
    [at(-49), '2 days ago'], [at(-0.1), '6 minutes ago'], [at(0), 'this minute'], [at(0.1), 'in 6 minutes'], [at(73), 'in 3 days'], [at(24 * 70), 'in 2 months'],
    ['2026-06-15', 'today'], ['2026-06-16', 'tomorrow'], ['2026-06-10', '5 days ago'],
  ]
  let current = ''
  await page.clock.setFixedTime(now)
  await page.route('**/api/resources/suppliers/list', async (route) => {
    const response = await route.fetch()
    await route.fulfill({ response, body: (await response.text()).replace(/"LastOrderAt":"[^"]*"/g, `"LastOrderAt":"${current}"`) })
  })
  for (const [value, text] of cases) {
    current = value!
    await page.goto('suppliers')
    await expect(page.locator('main time').first()).toHaveText(text!)
  }
  await expect(page.locator('main time').first()).toHaveAttribute('title', 'Jun 10, 2026')
})
