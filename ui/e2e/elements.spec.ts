import AxeBuilder from '@axe-core/playwright'
import { expect, test } from '@playwright/test'

test('every field works in one form, in both themes and on a phone', async ({ page }) => {
  test.setTimeout(60_000)
  const problems: string[] = []
  page.on('console', (message) => message.type() === 'error' && problems.push(message.text()))
  page.on('pageerror', (error) => problems.push(error.message))
  await page.goto('-/settings/all-elements')
  await expect(page.getByRole('heading', { level: 1, name: 'All elements' })).toBeVisible()

  for (const name of ['Text', 'Numbers', 'Choices', 'Dates', 'Rich content', 'Files', 'Layout']) {
    await page.getByRole('tab', { name, exact: true }).click()
    await expect(page.getByRole('tabpanel')).toBeVisible()
    await expect(page.locator('main .animate-spin')).toHaveCount(0)
    for (const colorScheme of ['light', 'dark'] as const) {
      await page.emulateMedia({ colorScheme })
      if (process.env.KALVATO_SHOTS) await page.screenshot({ path: `${process.env.KALVATO_SHOTS}/e-${name.replace(' ', '-')}-${colorScheme}.png`, fullPage: true })
      const result = await new AxeBuilder({ page }).withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa']).analyze()
      expect(result.violations.map((item) => `${name}: ${item.id}: ${item.nodes[0].html}`)).toEqual([])
    }
    await page.emulateMedia({ colorScheme: 'light' })
    const size = page.viewportSize()!
    await page.setViewportSize({ width: 360, height: 740 })
    expect(await page.evaluate(() => document.documentElement.scrollWidth), name).toBeLessThanOrEqual(360)
    await page.setViewportSize(size)
  }

  const text = `Tried ${Date.now()}`
  await page.getByRole('tab', { name: 'Text', exact: true }).click()
  await page.getByRole('textbox', { name: /^Text/ }).fill(text)
  await page.getByRole('button', { name: 'Save' }).click()
  await expect(page.getByText('Last saved by')).toBeVisible()
  await page.reload()
  await expect(page.getByRole('textbox', { name: /^Text/ })).toHaveValue(text)
  expect(problems).toEqual([])
})
