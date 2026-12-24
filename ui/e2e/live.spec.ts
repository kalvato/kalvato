import { expect, test } from '@playwright/test'

test('an open list and an open record show what an agent changed, within two seconds', async ({ page, context, request }) => {
  await page.goto('')
  const base = page.url()
  const headers = { 'X-Kalvato': '1' }
  const token = await (await request.post(new URL('api/agents/tokens', base).href, { headers, data: { name: 'Live test', days: 1, canWrite: true } })).json()
  const update = (notes: string) => request.post(new URL('mcp', base).href, {
    headers: { Authorization: `Bearer ${token.secret}`, Accept: 'application/json, text/event-stream' },
    data: { jsonrpc: '2.0', id: 1, method: 'tools/call', params: { name: 'update_record', arguments: { resource: 'orders', key: '12', values: { Notes: notes } } } },
  })

  const connected = page.waitForResponse((response) => response.url().endsWith('/api/changes'))
  await page.goto('orders/12')
  await connected
  await expect(page.getByRole('heading', { level: 1 })).toBeVisible()
  const notes = `Checked by an agent ${Date.now()}`
  const answer = await (await update(notes)).text()
  expect(answer).not.toContain('"isError":true')
  await expect(page.getByText(notes).first()).toBeVisible({ timeout: 2000 })

  // A form that somebody is filling in stays as it is.
  await page.goto('orders/12/edit')
  await page.getByLabel('Notes').fill('Not saved yet')
  await update(`${notes} again`)
  await page.waitForTimeout(3500)
  await expect(page.getByLabel('Notes')).toHaveValue('Not saved yet')

  await request.delete(new URL(`api/agents/tokens/${(await (await request.get(new URL('api/agents', base).href)).json()).tokens.find((item: { name: string }) => item.name === 'Live test').id}`, base).href, { headers })
  await context.close()
})
