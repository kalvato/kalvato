import { expect, test } from '@playwright/test'

test('tabs show a part of the list and stay in the address', async ({ page }) => {
  await page.goto('orders')
  const tabs = page.getByRole('navigation', { name: 'Parts of the list' })
  await tabs.getByRole('button', { name: /^To pay/ }).click()
  await expect(page).toHaveURL(/tab=to-pay/)
  await expect(page.getByRole('row').nth(1)).toContainText('Pending')
  const count = (await tabs.getByRole('button', { name: /^To pay/ }).textContent())!.replace(/\D/g, '')
  await expect(page.getByText(new RegExp(`of ${count}$`))).toBeVisible()
})

test('a card moves to another column with a drag and with the menu', async ({ page }) => {
  // All columns and cards fit, because a page that scrolls between press and move puts another card below the pointer.
  await page.setViewportSize({ width: 1900, height: 3200 })
  await page.goto('orders?view=board')
  const pending = page.getByRole('region', { name: 'Pending' })
  const cancelled = page.getByRole('region', { name: 'Cancelled' })
  const card = pending.getByRole('listitem').first()
  const name = (await card.getByRole('link').first().textContent())!
  await card.getByRole('button', { name: `Tools for ${name}` }).click()
  await page.getByRole('menuitem', { name: 'Move to Cancelled' }).click()
  await expect(pending.getByRole('link', { name, exact: true })).toHaveCount(0)
  await expect(cancelled.getByRole('link', { name, exact: true })).toBeVisible()
  await cancelled.getByRole('listitem').filter({ hasText: name }).dragTo(pending, { targetPosition: { x: 140, y: 60 } })
  await expect(pending.getByRole('link', { name, exact: true })).toBeVisible()
})

test('a calendar goes from month to month and moves a record to another day', async ({ page }) => {
  // The sample orders end on the day that the shop was filled, so the month comes from the order itself.
  await page.goto('orders/577/edit')
  await expect(page.getByRole('textbox', { name: 'Number', exact: true })).toHaveValue('SO-1577')
  const month = (await page.getByRole('textbox', { name: 'Placed at', exact: true }).inputValue()).slice(0, 7)
  const [year, number] = month.split('-').map(Number)
  const name = (offset: number) => new Date(Date.UTC(year!, number! - 1 + offset, 1)).toLocaleDateString('en', { month: 'long', year: 'numeric', timeZone: 'UTC' })
  const day = (text: string) => page.locator('td', { has: page.locator(`time[datetime="${month}-${text}"]`) })

  await page.goto(`orders?view=calendar&day=${month}-01`)
  await expect(page.getByRole('heading', { name: name(0) })).toBeVisible()
  const link = page.getByRole('table').getByRole('link', { name: /SO-1577/ })
  await link.dragTo(day('20'))
  await expect(day('20').getByRole('link', { name: /SO-1577/ })).toBeVisible()
  await link.dragTo(day('06'))
  await expect(day('06').getByRole('link', { name: /SO-1577/ })).toBeVisible()
  await page.getByRole('button', { name: 'Previous month' }).click()
  await expect(page.getByRole('heading', { name: name(-1) })).toBeVisible()
  await expect(page).toHaveURL(new RegExp(`day=${new Date(Date.UTC(year!, number! - 1, 0)).toISOString().slice(0, 10)}`))
})

test('a tree opens, closes and changes its order', async ({ page }) => {
  await page.goto('categories')
  const names = () => page.locator('main li li a').filter({ hasText: /^(Lighting|Kitchen)$/ }).allTextContents()
  await expect.poll(names).toEqual(['Lighting', 'Kitchen'])
  const label = await page.locator('main li').filter({ hasText: 'Home' }).first().getByText('Products', { exact: true }).first().boundingBox()
  const number = await page.locator('main li').filter({ hasText: 'Home' }).first().getByText('Products', { exact: true }).first().locator('xpath=following-sibling::*').boundingBox()
  expect(Math.abs(label!.y + label!.height / 2 - number!.y - number!.height / 2), 'the label is beside its value').toBeLessThan(6)
  await page.getByRole('button', { name: 'Tools for Kitchen' }).click()
  await page.getByRole('menuitem', { name: 'Move up' }).click()
  await expect.poll(names).toEqual(['Kitchen', 'Lighting'])
  const row = page.locator('main li li').filter({ hasText: 'Lighting' })
  await row.locator('[draggable]').first().dragTo(page.locator('main li li').filter({ hasText: 'Kitchen' }), { targetPosition: { x: 200, y: 4 } })
  await expect.poll(names).toEqual(['Lighting', 'Kitchen'])
  await page.getByRole('button', { name: 'Records below Home' }).click()
  await expect.poll(names).toEqual([])
})

test('cards show the records of a page and can be picked', async ({ page }) => {
  await page.goto('products?view=cards')
  await page.getByRole('checkbox', { name: /^Pick / }).first().check()
  await expect(page.getByText('1 picked')).toBeVisible()
  await page.getByRole('group', { name: 'Show as' }).getByRole('button', { name: 'Table' }).click()
  await expect(page.getByRole('table')).toBeVisible()
})
