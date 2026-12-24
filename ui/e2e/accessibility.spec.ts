import AxeBuilder from '@axe-core/playwright'
import { expect, test } from '@playwright/test'

const pages = [
  '', '-/dashboards/catalog', 'orders', 'orders/new', 'orders/20', 'orders/20/edit',
  'products', 'products/new', 'products/00000029-0000-0000-0000-000000000001/edit', 'customers', '../portal',
]

for (const path of pages) {
  test(`/${path} follows WCAG 2.1 AA`, async ({ page }) => {
    await page.goto(path)
    await page.getByRole('heading', { level: 1 }).waitFor()
    await page.waitForLoadState('networkidle')
    for (const colorScheme of ['light', 'dark'] as const) {
      await page.emulateMedia({ colorScheme, reducedMotion: 'reduce' })
      const { violations } = await new AxeBuilder({ page }).withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa']).analyze()
      expect.soft(violations.map((item) => `${item.id}: ${item.nodes.slice(0, 3).map((node) => node.html.slice(0, 160)).join('\n')}`), colorScheme).toEqual([])
    }
  })
}
