import AxeBuilder from '@axe-core/playwright'
import { expect, test, type Page } from '@playwright/test'
import { createHmac } from 'node:crypto'

// Runs against samples/Kalvato.Sample.SignIn, for example with KALVATO_SIGN_IN_URL=http://localhost:5083.
const site = process.env.KALVATO_SIGN_IN_URL
test.skip(!site, 'KALVATO_SIGN_IN_URL is not set.')

/** The code that an authenticator app shows now. */
function code(key: string) {
  const bits = [...key].map((letter) => 'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567'.indexOf(letter).toString(2).padStart(5, '0')).join('')
  const secret = Buffer.from(bits.match(/.{8}/g)!.map((byte) => parseInt(byte, 2)))
  const step = Buffer.alloc(8)
  step.writeBigInt64BE(BigInt(Math.floor(Date.now() / 30_000)))
  const hash = createHmac('sha1', secret).update(step).digest()
  return String((hash.readUInt32BE(hash[19] & 15) & 0x7fffffff) % 1_000_000).padStart(6, '0')
}

/** Looks for problems in both themes and on a phone. */
async function check(page: Page) {
  for (const colorScheme of ['light', 'dark'] as const) {
    await page.emulateMedia({ colorScheme })
    expect((await new AxeBuilder({ page }).withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa']).analyze()).violations).toEqual([])
  }
  await page.setViewportSize({ width: 360, height: 740 })
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(360)
  await page.setViewportSize({ width: 1280, height: 800 })
}

test('A person sets up two-step sign-in, comes back with a code, and starts again with another phone', async ({ page, context }) => {
  test.slow()
  await page.goto(`${site}/admin`)
  await check(page)
  await page.getByLabel('Email or user name').fill('demo@example.com')
  await page.getByLabel('Password').fill('wrong')
  await page.getByRole('button', { name: 'Sign in' }).click()
  await expect(page.getByRole('alert')).toContainText('wrong')
  await check(page)
  await page.getByLabel('Password').fill('Only-for-this-sample-1')
  await page.getByRole('button', { name: 'Sign in' }).click()

  await expect(page.getByRole('img', { name: 'QR code' })).toBeVisible()
  await check(page)
  const key = (await page.locator('code').innerText()).replaceAll(' ', '')
  await page.getByLabel('Code from the app').fill(code(key))
  await page.getByRole('button', { name: 'Turn on' }).click()
  await expect(page.getByRole('listitem')).toHaveCount(10)
  await check(page)
  await page.getByRole('link', { name: 'I have kept them' }).click()

  await expect(page.getByRole('button', { name: /demo@example.com/ })).toBeVisible()
  await page.getByRole('button', { name: /demo@example.com/ }).click()
  await page.getByRole('button', { name: 'Sign out' }).click()
  await expect(page.getByLabel('Email or user name')).toBeVisible()

  await context.addCookies([{ name: 'kalvato-language', value: 'fa', url: site! }])
  await page.reload()
  await expect(page.locator('html')).toHaveAttribute('dir', 'rtl')
  await check(page)
  await context.clearCookies({ name: 'kalvato-language' })
  await page.reload()

  await page.getByLabel('Email or user name').fill('demo@example.com')
  await page.getByLabel('Password').fill('Only-for-this-sample-1')
  await page.getByRole('button', { name: 'Sign in' }).click()
  await page.getByRole('link', { name: 'Use a recovery code' }).click()
  await check(page)
  await page.getByRole('link', { name: 'Use a code from the app' }).click()
  await check(page)
  await page.getByLabel('Code').fill(code(key))
  await page.getByRole('button', { name: 'Sign in' }).click()

  await page.getByRole('button', { name: /demo@example.com/ }).click()
  await page.getByRole('link', { name: 'Your account' }).click()
  await expect(page.getByText('You have 10 recovery codes left.')).toBeVisible()
  await check(page)
  await page.locator('#confirm-off').fill('Only-for-this-sample-1')
  await page.getByRole('button', { name: 'Use another phone' }).click()
  await expect(page.getByRole('img', { name: 'QR code' })).toBeVisible()
})

test('A person makes an account, forgets the password and chooses a new one', async ({ page }) => {
  test.slow()
  const email = `new-${Date.now()}@example.com`
  const open = async (name: string) => {
    await expect(async () => {
      await page.goto(`${site}/emails`)
      await page.getByRole('listitem').filter({ hasText: email }).getByRole('link', { name }).click({ timeout: 500 })
    }).toPass()
  }

  await page.goto(`${site}/account/sign-in`)
  test.skip(!(await page.getByRole('link', { name: 'Create an account' }).isVisible()), 'The sample runs without --AllowSignUp=true.')
  await check(page)
  await page.getByRole('link', { name: 'Create an account' }).click()
  await check(page)
  await page.getByLabel('Email').fill(email)
  await page.getByRole('button', { name: 'Send the link' }).click()
  await expect(page.getByRole('heading', { name: 'Check your email' })).toBeVisible()
  await check(page)
  await open('Finish your new account')
  await check(page)
  await page.getByLabel('New password').fill('First-password-1')
  await page.getByRole('button', { name: 'Save' }).click()
  await expect(page.getByRole('status')).toHaveText('Your account is ready.')

  await page.getByRole('link', { name: 'Forgot your password?' }).click()
  await check(page)
  await page.getByLabel('Email').fill(email)
  await page.getByRole('button', { name: 'Send the link' }).click()
  await expect(page.getByRole('heading', { name: 'Check your email' })).toBeVisible()
  await open('Choose a new password')
  await page.getByLabel('New password').fill('Second-password-2')
  await page.getByRole('button', { name: 'Save' }).click()
  await expect(page.getByRole('status')).toHaveText('Your password is changed.')
  await check(page)

  await page.getByLabel('Email or user name').fill(email)
  await page.getByLabel('Password').fill('Second-password-2')
  await page.getByRole('button', { name: 'Sign in' }).click()
  await expect(page).not.toHaveURL(/sign-in/)
})
