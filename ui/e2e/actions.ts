import { expect, type Page } from '@playwright/test'

/** Starts an action of a page. It is a button of its own, or it waits in the menu behind "More", which opens a moment after the click. */
export async function startAction(page: Page, name: string) {
  const button = page.getByRole('button', { name })
  const more = page.getByRole('button', { name: 'More' })
  await expect(button.or(more).first()).toBeVisible()
  if (await button.isVisible()) return button.click()
  await more.click()
  await page.getByRole('menuitem', { name }).click()
}
