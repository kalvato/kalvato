import { expect, test, type Page } from '@playwright/test'

const pixel = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==', 'base64')
const tab = (page: Page, name: string) => page.getByRole('tab', { name }).click()

test('every kind of field saves what was entered', async ({ page }) => {
  const name = `Supplier ${Date.now().toString().slice(-7)}`
  await page.goto('suppliers/new')
  await expect(page.getByLabel('Name *').first()).toBeFocused()
  await page.getByLabel('Name *').first().fill(name)
  await page.getByLabel('City').fill('Porto')
  await page.getByLabel('Email', { exact: true }).first().fill('hello@example.com')
  // Letters and signs that do not fit are put in the right place.
  await page.getByLabel('Tax number').pressSequentially('nl123456')
  await expect(page.getByLabel('Tax number')).toHaveValue('nl-1234-56')
  await page.getByRole('button', { name: 'Make a strong one: Access key' }).click()
  await expect(page.getByLabel('Access key', { exact: true })).toHaveValue(/.{12,}/)

  for (const contact of ['First', 'Second']) {
    await page.getByRole('button', { name: 'Add row' }).click()
    await page.getByRole('row').last().getByRole('textbox').first().fill(contact)
  }
  await page.getByRole('button', { name: /^Move .* up$/ }).last().click()
  await expect(page.getByRole('row').nth(1).getByRole('textbox').first()).toHaveValue('Second')

  await tab(page, 'Agreement')
  await page.getByRole('radio', { name: '4 of 5' }).check({ force: true })
  await page.getByRole('slider', { name: 'On time' }).fill('80')
  await page.getByLabel('Next review', { exact: true }).selectOption('March')
  await page.getByLabel('Next review: Year').fill('2027')
  await page.getByLabel('Monday').check()
  await page.getByLabel('Friday').check()

  await tab(page, 'Files')
  await page.locator('input[type=file]').first().setInputFiles([{ name: 'a.png', mimeType: 'image/png', buffer: pixel }, { name: 'b.png', mimeType: 'image/png', buffer: pixel }])
  await expect(page.getByRole('button', { name: 'Remove b.png' })).toBeVisible()

  await tab(page, 'Page')
  await page.getByRole('button', { name: 'Quote', exact: true }).click()
  await page.getByRole('button', { name: 'Create', exact: true }).click()
  await expect(page.getByText('This field is required.').first()).toBeVisible()
  await page.getByLabel('Text *').fill('Good wood needs time.')
  await page.getByRole('button', { name: 'Create', exact: true }).click()

  await expect(page.getByRole('heading', { level: 1, name })).toBeVisible()
  await expect(page.getByText('March 2027')).toBeVisible()
  await expect(page.getByText('Good wood needs time.')).toBeVisible()
  await expect(page.getByText('Monday')).toBeVisible()
  await expect(page.locator('main img[src*="Photos"]')).toHaveCount(2)
  await expect.poll(() => page.locator('main img[src*="Photos"]').first().evaluate((image: HTMLImageElement) => image.naturalWidth)).toBeGreaterThan(0)

  await page.getByRole('link', { name: 'Edit' }).or(page.getByRole('button', { name: 'Edit', exact: true })).first().click()
  await expect(page.getByLabel('Access key', { exact: true })).toHaveValue('')
  await expect(page.getByLabel('Access key', { exact: true })).toHaveAttribute('placeholder', 'Leave empty to keep it')
  await expect(page.getByRole('row').nth(1).getByRole('textbox').first()).toHaveValue('Second')
})

test('columns show progress, stars, time since and a copy button', async ({ page, context }) => {
  await context.grantPermissions(['clipboard-read', 'clipboard-write'])
  await page.goto('suppliers?search=Northwood')
  const row = page.getByRole('row', { name: /Northwood Joinery/ })
  await expect(row.getByText('58%')).toBeVisible()
  await expect(row.getByText(/ago|yesterday|last/)).toBeVisible()
  await row.getByRole('button', { name: /^Copy/ }).click()
  await expect(page.getByText('Copied.')).toBeVisible()
  expect(await page.evaluate(() => navigator.clipboard.readText())).toBe('orders@northwoodjoinery.example')
  await expect(page.getByRole('columnheader', { name: 'Quality' })).toBeVisible()
})
