import AxeBuilder from '@axe-core/playwright'
import { expect, test } from '@playwright/test'

test('a person makes a token, an agent uses it, and the panel shows what it did', async ({ page, request }) => {
  const name = `Agent ${Date.now().toString().slice(-7)}`
  await page.goto('')
  await page.getByRole('button', { name: 'Demo user' }).click()
  await page.getByRole('link', { name: 'Agents' }).click()
  await expect(page.getByRole('heading', { name: 'Agents', exact: true })).toBeVisible()

  await page.getByRole('button', { name: 'New token' }).click()
  const dialog = page.getByRole('dialog')
  await dialog.getByRole('button', { name: 'Create' }).click()
  await expect(dialog.getByText('Enter a name of at most 100 characters.')).toBeVisible()
  await dialog.getByLabel('Name').fill(name)
  await dialog.getByLabel('Works for').selectOption('7')
  await dialog.getByRole('button', { name: 'Create' }).click()
  const secret = await dialog.getByRole('region', { name: 'Token', exact: true }).innerText()
  expect(secret).toMatch(/^kvt_[0-9a-f]{64}$/)
  const { violations } = await new AxeBuilder({ page }).withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa']).analyze()
  expect(violations.map((item) => `${item.id}: ${item.nodes.map((node) => node.target).join(' | ')}`)).toEqual([])
  await dialog.getByRole('button', { name: 'Done' }).click()
  await expect(page.getByText(secret)).toBeHidden()
  await expect(page.getByRole('listitem').filter({ hasText: name })).toContainText('Only reads')

  const call = (token: string) => request.post(new URL('mcp', page.url().split('-/')[0]).href, {
    headers: { Authorization: `Bearer ${token}`, Accept: 'application/json, text/event-stream' },
    data: { jsonrpc: '2.0', id: 1, method: 'tools/call', params: { name: 'get_record', arguments: { resource: 'orders', key: '3' } } },
  })
  expect(await (await call(secret)).text()).toContain('SO-1003')
  await page.reload()
  await expect(page.getByRole('listitem').filter({ hasText: 'get_record' }).filter({ hasText: name }).first()).toBeVisible()

  await page.getByRole('button', { name: `Remove ${name}` }).click()
  await page.getByRole('dialog').getByRole('button', { name: 'Remove' }).click()
  await expect(page.getByRole('button', { name: `Remove ${name}` })).toBeHidden()
  expect((await call(secret)).status()).toBe(401)
})
