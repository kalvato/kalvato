import AxeBuilder from '@axe-core/playwright'
import { expect, test, type Page } from '@playwright/test'

const pages = [
  '', '-/dashboards/catalog', 'orders', 'orders?view=board', 'orders?view=calendar', 'products?view=cards', 'categories', 'orders/new', 'orders/20', 'orders/20/edit',
  'products', 'products/new', 'products/00000029-0000-0000-0000-000000000001/edit', 'customers', 'suppliers', 'suppliers/1', '-/agents', '-/ask', `-/ask?q=${encodeURIComponent('{"resource":"orders","show":"bar","groupBy":"Status","period":{"path":"PlacedAt","to":"2026-12-31"}}')}`, '../portal',
]

for (const path of pages) {
  test(`/${path} follows WCAG 2.1 AA`, async ({ page }) => {
    await page.goto(path)
    await page.getByRole('heading', { level: 1 }).waitFor()
    await page.waitForLoadState('networkidle')
    await check(page)
  })
}

// Persian and Arabic run from right to left, and German has the longest words.
for (const [language, path] of [['fa', ''], ['fa', 'orders'], ['fa', 'orders/20'], ['fa', 'products/new'], ['fa', 'suppliers'], ['fa', 'suppliers/1'], ['ar', 'orders'], ['ar', 'orders?view=board'], ['fa', 'orders?view=calendar'], ['fa', 'categories'], ['de', ''], ['de', 'orders'], ['de', 'orders/20/edit'], ['ru', 'orders/20/edit'], ['hi', ''], ['ja', 'orders'], ['zh', '']]) {
  test(`/${path} follows WCAG 2.1 AA in the language ${language}`, async ({ page, context }) => {
    await context.addCookies([{ name: 'kalvato-language', value: language, url: new URL(test.info().project.use.baseURL!).origin }])
    await page.goto(path)
    await page.getByRole('heading', { level: 1 }).waitFor()
    await page.waitForLoadState('networkidle')
    await expect(page.locator('html')).toHaveAttribute('dir', ['fa', 'ar'].includes(language) ? 'rtl' : 'ltr')
    await check(page)
  })
}

// Every tab of this form shows other kinds of fields.
for (const language of ['en', 'fa']) {
  for (const tab of [0, 1, 2, 3]) {
    test(`Tab ${tab + 1} of a form with every kind of field follows WCAG 2.1 AA in the language ${language}`, async ({ page, context }) => {
      await context.addCookies([{ name: 'kalvato-language', value: language, url: new URL(test.info().project.use.baseURL!).origin }])
      await page.goto('suppliers/1/edit')
      await page.getByRole('tab').nth(tab).click()
      await page.waitForLoadState('networkidle')
      await check(page)
    })
  }
}

test('A chart never makes the page wider, also before it has its new size', async ({ page }) => {
  await page.addInitScript(() => {
    const Original = window.ResizeObserver
    window.ResizeObserver = class extends Original {
      constructor(callback: ResizeObserverCallback) {
        super((...change) => { if (!('late' in window)) callback(...change) })
      }
    }
  })
  await page.goto('')
  await page.locator('svg[role=img]').first().waitFor()
  await page.waitForLoadState('networkidle')
  await page.evaluate(() => Object.assign(window, { late: true }))
  await page.setViewportSize({ width: 390, height: 860 })
  expect(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBeLessThanOrEqual(0)
})

async function check(page: Page) {
  // Nothing may stick out, also not on a phone.
  for (const width of [390, 1360]) {
    await page.setViewportSize({ width, height: 860 })
    expect.soft(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth), `at ${width}`).toBeLessThanOrEqual(0)
  }
  for (const colorScheme of ['light', 'dark'] as const) {
    await page.emulateMedia({ colorScheme, reducedMotion: 'reduce' })
    const { violations } = await new AxeBuilder({ page }).withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa']).analyze()
    expect.soft(violations.map((item) => `${item.id}: ${item.nodes.slice(0, 3).map((node) => node.html.slice(0, 160)).join('\n')}`), colorScheme).toEqual([])
  }
}
