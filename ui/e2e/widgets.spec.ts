import AxeBuilder from '@axe-core/playwright'
import { expect, test } from '@playwright/test'

test('a number shows its goal and a link', async ({ page }) => {
  await page.goto('')
  await expect(page.getByRole('region', { name: 'Revenue', exact: true }).getByRole('progressbar', { name: 'Goal' })).toHaveAttribute('aria-valuetext', /% of \$/)
  await page.getByRole('link', { name: 'Orders to pay' }).click()
  await expect(page).toHaveURL(/orders\?tab=to-pay/)
})

test('areas and squares show their values as a table too', async ({ page }) => {
  await page.goto('')
  const areas = page.getByRole('region', { name: 'Revenue by status' }).first()
  await areas.getByRole('img').focus()
  await page.keyboard.press('ArrowRight')
  await expect(areas.getByRole('status')).toContainText('Total')
  const days = page.getByRole('region', { name: 'Busy days' }).first()
  await days.getByRole('button', { name: 'Show as table' }).click()
  await expect(days.getByRole('rowheader')).toHaveCount(90)
})

test('the newest records and changes lead to their pages', async ({ page }) => {
  await page.goto('')
  await expect(page.getByRole('region', { name: 'Latest orders' }).getByRole('listitem')).toHaveCount(5)
  await page.getByRole('region', { name: 'Latest orders' }).getByRole('link').first().click()
  await expect(page).toHaveURL(/orders\/\d+$/)
})

test('squares for pairs of values are readable for everyone', async ({ page }) => {
  await page.goto('-/dashboards/catalog')
  await expect(page.getByRole('columnheader', { name: 'Yes' })).toBeVisible()
  const result = await new AxeBuilder({ page }).withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa']).analyze()
  expect(result.violations.map((item) => `${item.id}: ${item.nodes[0].html}`)).toEqual([])
})

test('two scripts that use the same name get a warning', async ({ page }) => {
  const warnings: string[] = []
  page.on('console', (message) => message.type() === 'warning' && warnings.push(message.text()))
  await page.goto('')
  await expect(page.getByRole('region', { name: 'Revenue', exact: true })).toBeVisible()
  expect(warnings.filter((text) => text.startsWith('Kalvato:'))).toEqual([])
  await page.evaluate(() => {
    const { registerWidget } = (window as unknown as { Kalvato: { registerWidget: (name: string, component: () => null) => void } }).Kalvato
    const first = () => null
    registerWidget('twice', first)
    registerWidget('twice', first)
    registerWidget('twice', () => null)
  })
  await expect.poll(() => warnings.filter((text) => text.includes('a widget called "twice"')).length).toBe(1)
})
