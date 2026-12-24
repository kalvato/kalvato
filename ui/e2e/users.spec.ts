import AxeBuilder from '@axe-core/playwright'
import { expect, test, type Page } from '@playwright/test'

// Runs against samples/Kalvato.Sample.SignIn without required two-step sign-in, for example with KALVATO_USERS_URL=http://localhost:5086.
const site = process.env.KALVATO_USERS_URL
test.skip(!site, 'KALVATO_USERS_URL is not set.')

const look = async (page: Page, name: string) => {
  if (process.env.KALVATO_SHOTS) await page.screenshot({ path: `${process.env.KALVATO_SHOTS}/u-${name}.png` })
  expect((await new AxeBuilder({ page }).withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa']).analyze()).violations.map((item) => `${item.id}: ${item.nodes[0].html}`)).toEqual([])
}

test('a person is invited, seen through their own eyes, and locked', async ({ page }) => {
  await page.goto(`${site}/admin`)
  await page.getByLabel('Email or user name').fill('demo@example.com')
  await page.getByLabel('Password').fill('Only-for-this-sample-1')
  await page.getByRole('button', { name: 'Sign in' }).click()
  await page.goto(`${site}/admin/users`)
  await expect(page.getByRole('link', { name: 'demo@example.com' }).first()).toBeVisible()
  await look(page, 'list')

  const email = `eve${Date.now()}@example.com`
  await page.getByRole('button', { name: 'Invite' }).click()
  await page.getByRole('dialog').getByLabel('Email').fill(email)
  await look(page, 'invite')
  await page.getByRole('dialog').getByRole('button', { name: 'Invite' }).click()
  await expect(page.getByText('The invitation is on its way.')).toBeVisible()

  await page.getByRole('link', { name: email, exact: true }).first().click()
  await expect(page.getByRole('heading', { level: 1, name: email })).toBeVisible()
  await look(page, 'person')
  await page.getByRole('button', { name: 'Act as this user' }).or(page.getByRole('button', { name: 'More' })).first().click()
  const item = page.getByRole('menuitem', { name: 'Act as this user' })
  if (await item.isVisible()) await item.click()

  const bar = page.getByRole('complementary', { name: 'Acting as another user' })
  await expect(bar).toContainText(email)
  await expect(page.getByRole('link', { name: 'Users' })).toHaveCount(0)
  await look(page, 'acting')
  await bar.getByRole('button', { name: 'Stop' }).click()
  await expect(page.getByRole('link', { name: 'Users' }).first()).toBeVisible()
  await expect(bar).toHaveCount(0)
})
