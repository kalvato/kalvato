import AxeBuilder from '@axe-core/playwright'
import { expect, test, type Page } from '@playwright/test'

const stamp = Date.now().toString().slice(-7)

async function noProblems(page: Page) {
  const { violations } = await new AxeBuilder({ page }).withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa']).analyze()
  expect(violations.map((item) => `${item.id}: ${item.nodes.map((node) => node.target).join(' | ')}`)).toEqual([])
}

test('a customer goes back to an earlier version, and returns after it was deleted', async ({ page }) => {
  const name = `Tess ${stamp}`
  await page.goto('customers/new')
  await page.getByLabel('Name', { exact: false }).first().fill(name)
  await page.getByLabel('Email', { exact: false }).first().fill(`tess${stamp}@example.com`)
  await page.getByRole('button', { name: 'Create', exact: true }).click()
  await expect(page.getByRole('heading', { name })).toBeVisible()

  // Only the keyboard: edit, save, then the history.
  await page.keyboard.press('e')
  await page.getByLabel('Country').first().fill('Norway')
  await page.keyboard.press('Control+s')
  await expect(page.getByRole('heading', { name, exact: true })).toBeVisible()
  await expect(page.locator('dl', { hasText: 'Country' }).getByText('Norway')).toBeVisible()
  await page.keyboard.press('h')
  const dialog = page.getByRole('dialog')
  await expect(dialog.getByText('Norway')).toBeVisible()
  await noProblems(page)
  await dialog.getByRole('button', { name: 'Back to this version' }).click()
  await dialog.getByRole('button', { name: 'Restore', exact: true }).click()
  await expect(page.getByText('Restored.')).toBeVisible()
  await expect(page.locator('dl', { hasText: 'Country' }).getByText('Norway')).toBeHidden()

  await page.getByRole('button', { name: 'More' }).click()
  await page.getByRole('menuitem', { name: 'Delete' }).click()
  await page.getByRole('dialog').getByRole('button', { name: 'Delete' }).click()
  await expect(page.getByRole('heading', { name: 'Customers' })).toBeVisible()
  await page.getByRole('button', { name: 'History' }).click()
  await dialog.getByLabel('What happened').selectOption('removed')
  const entry = dialog.getByRole('listitem').filter({ hasText: name })
  await entry.getByRole('button', { name: 'Bring back' }).click()
  await entry.getByRole('button', { name: 'Restore', exact: true }).click()
  await expect(page.getByRole('heading', { name })).toBeVisible()
})

test('the search finds records, pages and actions with the keyboard alone', async ({ page }) => {
  await page.goto('')
  await expect(page.getByRole('navigation', { name: 'Main' })).toBeVisible()
  await page.keyboard.press('Control+k')
  const box = page.getByRole('combobox', { name: 'Search everything' })
  await box.fill('SO-1003')
  await expect(page.getByRole('option', { name: /SO-1003/ })).toHaveAttribute('aria-selected', 'true')
  await noProblems(page)
  await page.keyboard.press('Enter')
  await expect(page.getByRole('heading', { name: 'SO-1003' })).toBeVisible()

  await page.keyboard.press('Control+k')
  await box.fill('new order')
  await expect(page.getByRole('option', { name: 'New order' })).toBeVisible()
  await page.getByRole('option', { name: 'New order' }).click()
  await expect(page).toHaveURL(/orders\/new$/)

  await page.goto('orders')
  await page.getByRole('searchbox').fill('SO-1003')
  await expect(page.getByRole('link', { name: 'SO-1003' })).toBeVisible()
  await expect(page.getByRole('link', { name: 'SO-1004' })).toBeHidden()
  await page.keyboard.press('ArrowDown')
  await expect(page.getByRole('link', { name: 'SO-1003' })).toBeFocused()
  await page.keyboard.press('e')
  await expect(page).toHaveURL(/\/edit$/)
})

test('single keys can be turned off', async ({ page }) => {
  await page.goto('customers')
  await page.getByRole('button', { name: 'Demo user' }).click()
  await page.getByLabel('Single-key shortcuts').uncheck()
  await page.keyboard.press('Escape')
  await page.getByRole('heading', { name: 'Customers' }).click()
  await page.keyboard.press('n')
  await expect(page).toHaveURL(/customers$/)
  await page.keyboard.press('Control+k')
  await expect(page.getByRole('combobox', { name: 'Search everything' })).toBeVisible()
})
