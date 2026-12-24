import { expect, test, type Page } from '@playwright/test'

// Needs the sample shop with --Demo=true. Its address goes in KALVATO_DEMO_URL.
const address = process.env.KALVATO_DEMO_URL
test.skip(!address, 'The demo is not running.')

async function open(page: Page) {
  await page.goto(address!)
  await page.getByRole('button', { name: 'Open a shop' }).click()
  await page.getByRole('heading', { level: 1, name: 'Overview' }).waitFor()
  return page.url().replace(/\/$/, '')
}

test('every visitor has a shop of their own, with files, live updates and agents', async ({ page, browser, request }) => {
  const shop = await open(page)
  const other = await browser.newPage()
  const otherShop = await open(other)
  expect(otherShop).not.toBe(shop)

  // A change of one visitor.
  await page.goto(`${shop}/customers/3/edit`)
  await page.getByLabel('Name').first().fill('Changed in the demo')
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  await expect(page.getByRole('heading', { name: 'Changed in the demo' })).toBeVisible()
  await other.goto(`${otherShop}/customers/3`)
  await expect(other.getByRole('heading', { name: 'Sofia Mokoena' })).toBeVisible()
  await other.close()

  // A file goes through a background job and the store of this shop.
  await page.goto(`${shop}/customers`)
  await page.getByRole('button', { name: 'Import and export' }).click()
  const [download] = await Promise.all([page.waitForEvent('download'), page.getByRole('menuitem', { name: 'Export to CSV' }).click()])
  expect(download.suggestedFilename()).toContain('.csv')

  // An agent works in this shop, and the open page follows.
  const token = (await (await request.post(`${shop}/api/agents/tokens`, { headers: { 'X-Kalvato': '1' }, data: { name: 'Demo', days: 1, canWrite: true } })).json()).secret
  const connected = page.waitForResponse((response) => response.url().endsWith('/api/changes'))
  await page.goto(`${shop}/orders/20`)
  await expect(page.getByRole('heading', { name: 'SO-1020' })).toBeVisible()
  await connected
  const reply = await request.post(`${shop}/mcp`, {
    headers: { Authorization: `Bearer ${token}`, Accept: 'application/json, text/event-stream' },
    data: { jsonrpc: '2.0', id: 1, method: 'tools/call', params: { name: 'update_record', arguments: { resource: 'orders', key: '20', values: { Notes: 'Written by an agent' } } } },
  })
  expect(await reply.text()).not.toContain('"isError":true')
  await expect(page.getByText('Written by an agent').first()).toBeVisible({ timeout: 8000 })

  // Starting over leads to a new shop, and the old address leads back to the start.
  await page.getByRole('button', { name: 'Demo user' }).click()
  await page.getByRole('link', { name: 'Start over' }).click()
  await page.getByRole('button', { name: 'Start a new shop' }).click()
  await page.getByRole('heading', { level: 1, name: 'Overview' }).waitFor()
  await page.goto(`${shop}/orders`)
  await expect(page.getByRole('heading', { name: 'Try Kalvato in a small furniture shop' })).toBeVisible()
})
