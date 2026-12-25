import AxeBuilder from '@axe-core/playwright'
import { expect, test, type Page } from '@playwright/test'

/** Looks for problems in both themes and on a phone. */
const look = async (page: Page, name: string) => {
  for (const colorScheme of ['light', 'dark'] as const) {
    await page.emulateMedia({ colorScheme })
    if (process.env.KALVATO_SHOTS) await page.screenshot({ path: `${process.env.KALVATO_SHOTS}/o-${name}-${colorScheme}.png` })
    expect((await new AxeBuilder({ page }).withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa']).analyze()).violations.map((item) => `${item.id}: ${item.nodes[0].html}`)).toEqual([])
  }
  await page.emulateMedia({ colorScheme: 'light' })
  const size = page.viewportSize()!
  await page.setViewportSize({ width: 360, height: 740 })
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(360)
  if (process.env.KALVATO_SHOTS) await page.screenshot({ path: `${process.env.KALVATO_SHOTS}/o-${name}-phone.png` })
  await page.setViewportSize(size)
}

test('numbers in the menu follow the language', async ({ browser }) => {
  const page = await browser.newPage({ locale: 'fa-IR' })
  await page.goto('./')
  await expect(page.locator('nav a').filter({ hasText: /سفارش‌ها/ })).toContainText(/[۰-۹]/)
  await page.close()
})

test('people comment on a record, and change and delete their own comments', async ({ page }) => {
  const text = `Called the customer ${Date.now()}`
  await page.goto('orders/7')
  const comments = page.getByRole('region', { name: 'Comments' })
  await comments.getByRole('textbox', { name: 'Write a comment' }).fill(`${text}\n<b>not bold</b>`)
  await look(page, 'comments')
  await comments.getByRole('button', { name: 'Add comment' }).click()
  const mine = comments.getByRole('listitem').filter({ hasText: text })
  await expect(mine).toContainText('<b>not bold</b>')
  await expect(comments.getByRole('textbox', { name: 'Write a comment' })).toHaveValue('')

  await mine.getByRole('button', { name: 'Change this comment' }).click()
  await comments.getByRole('textbox', { name: 'Change this comment' }).fill(`${text}, paid`)
  await page.keyboard.press('Control+Enter')
  await expect(mine).toContainText('paid')
  await expect(mine).toContainText('(changed)')

  await mine.getByRole('button', { name: 'Delete this comment' }).click()
  await page.getByRole('dialog').getByRole('button', { name: 'Delete' }).click()
  await expect(mine).toHaveCount(0)
})

test('settings change the message at the top, and people can close it', async ({ page }) => {
  const text = `Closed on Friday ${Date.now()}`
  await page.goto('-/settings/shop-settings')
  await expect(page.getByRole('heading', { level: 1, name: 'Shop settings' })).toBeVisible()
  await page.getByLabel('Support email').fill('no address')
  await page.getByRole('button', { name: 'Save' }).click()
  await expect(page.getByLabel('Support email')).toHaveAttribute('aria-invalid', 'true')
  await page.getByLabel('Support email').fill('help@northwind.example')
  await page.getByLabel('Banner text').fill(text)
  await page.getByRole('button', { name: 'Save' }).click()
  await expect(page.getByText('Last saved by')).toBeVisible()

  const banner = page.getByRole('region', { name: 'Announcement' })
  await expect(banner).toContainText(text)
  await look(page, 'settings')
  await page.goto('customers')
  await expect(banner).toContainText(text)
  await banner.getByRole('button', { name: 'Close this message' }).click()
  await expect(banner).toHaveCount(0)
  await page.reload()
  await expect(page.getByRole('heading', { level: 1, name: 'Customers' })).toBeVisible()
  await expect(banner).toHaveCount(0)

  await page.goto('-/settings/shop-settings')
  await page.getByLabel('Banner text').fill('')
  await page.getByRole('button', { name: 'Save' }).click()
  await expect(page.getByText('Saved.')).toBeVisible()
})

test('one message reaches everyone', async ({ page }) => {
  const title = `New prices ${Date.now()}`
  await page.goto('customers')
  await page.getByRole('button', { name: /^Messages/ }).click()
  await page.getByRole('button', { name: 'Write to everyone' }).click()
  const dialog = page.getByRole('dialog', { name: 'Write to everyone' })
  await dialog.getByRole('button', { name: 'Send to everyone' }).click()
  await expect(dialog.getByRole('alert')).toBeVisible()
  await dialog.getByLabel('Title').fill(title)
  await dialog.getByLabel('Message').fill('They start on Monday.')
  await look(page, 'everyone')
  await dialog.getByRole('button', { name: 'Send to everyone' }).click()
  await expect(page.getByText('Sent to everyone.')).toBeVisible()
  await page.getByRole('button', { name: /^Messages/ }).click()
  await expect(page.getByText(title)).toBeVisible()
  await page.getByRole('button', { name: `Remove ${title}` }).click()
  await expect(page.getByText(title)).toHaveCount(0)
})

test('the page of a record stays whole when the history opens', async ({ page }) => {
  await page.goto('orders/7')
  await expect(page.getByRole('region', { name: 'Comments' })).toBeVisible()
  const lists = page.getByRole('tablist', { name: 'Linked records' }).or(page.getByRole('heading', { name: 'Lines' }))
  await expect(lists.first()).toBeVisible()
  const count = await lists.count()
  await page.keyboard.press('h')
  await expect(page.getByRole('dialog')).toBeVisible()
  await page.keyboard.press('Escape')
  await expect(page.getByRole('dialog')).toHaveCount(0)
  await expect(lists).toHaveCount(count)
})

test('entries of the calendar stay inside their day', async ({ page }) => {
  await page.setViewportSize({ width: 1060, height: 800 })
  await page.goto('orders?view=calendar')
  await expect(page.locator('td a').first()).toBeVisible()
  const wide = await page.locator('td a').evaluateAll((links) => links.filter((link) => link.getBoundingClientRect().right > link.closest('td')!.getBoundingClientRect().right).length)
  expect(wide).toBe(0)
})
