import { createServer, type Server } from 'node:http'
import AxeBuilder from '@axe-core/playwright'
import { expect, test } from '@playwright/test'

// The sample sends questions to this address when it runs with --Model:Endpoint=http://localhost:5099/
const port = 5099
let server: Server
let reply: object = {}
let seen = ''

// Both tests use the same port.
test.describe.configure({ mode: 'serial' })

test.beforeAll(async () => {
  server = createServer((request, response) => {
    let body = ''
    request.on('data', (part) => (body += part))
    request.on('end', () => {
      seen = body
      response.setHeader('Content-Type', 'application/json')
      response.end(JSON.stringify({ choices: [{ message: { content: JSON.stringify(reply) } }] }))
    })
  })
  await new Promise<void>((done) => server.listen(port, done))
})
test.afterAll(() => new Promise((done) => server.close(done)))

const empty = { problem: null, match: 'all', conditions: [], period: null, measure: 'count', of: null, groupBy: null, unit: null, splitBy: null, sort: [], limit: null }

test('a question in words shows what was understood, can be changed, and becomes a card', async ({ page }) => {
  await page.goto('-/ask')
  const words = page.getByLabel('Your question')
  test.skip(!(await words.waitFor({ timeout: 5000 }).then(() => true, () => false)), 'The sample runs without a language model.')

  reply = { ...empty, resource: 'orders', show: 'bar', conditions: [{ path: 'Total', operator: 'greater', values: ['500'] }], groupBy: 'Customer.Country' }
  await words.fill('Orders over 500 by country')
  await page.getByRole('button', { name: 'Ask', exact: true }).click()
  await expect(page.getByRole('listitem').filter({ hasText: /^Total is more than/ })).toBeVisible()
  await expect(page.getByLabel('Show as', { exact: true })).toHaveValue('bar')
  await expect(page.getByLabel('Group by', { exact: true })).toHaveValue('Customer.Country')
  await expect(page.getByRole('region', { name: 'Answer' }).getByText('Japan').first()).toBeVisible()
  expect(seen).toContain('Orders over 500 by country')
  expect(seen).not.toContain('@example.com')

  await page.getByLabel('Show as', { exact: true }).selectOption('number')
  await page.getByLabel('Value', { exact: true }).selectOption('sum')
  await page.getByLabel('Of', { exact: true }).selectOption('Total')
  await expect(page.getByRole('region', { name: 'Answer' }).getByText('$').first()).toBeVisible()
  await page.goBack()
  await expect(page.getByRole('main')).toContainText('Of')

  const name = `Question ${Date.now().toString().slice(-7)}`
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  const dialog = page.getByRole('dialog')
  await dialog.getByLabel('Name').fill(name)
  await dialog.getByLabel('Show as a card on').selectOption({ index: 1 })
  const { violations } = await new AxeBuilder({ page }).withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa']).analyze()
  expect(violations.map((item) => `${item.id}: ${item.nodes.map((node) => node.target).join(' | ')}`)).toEqual([])
  const title = await dialog.getByLabel('Show as a card on').locator('option').nth(1).innerText()
  await dialog.getByRole('button', { name: 'Save' }).click()
  await page.getByRole('link', { name: title }).first().click()
  await page.getByRole('link', { name, exact: true }).click()
  await page.getByRole('button', { name: `Remove ${name}` }).click()
  await expect(page.getByRole('link', { name, exact: true })).toBeHidden()
})

test('a question is built by hand, and a refusal is explained', async ({ page }) => {
  await page.goto(`-/ask?q=${encodeURIComponent(JSON.stringify({ resource: 'orders', show: 'table' }))}`)
  await page.getByRole('button', { name: 'Condition', exact: true }).click()
  const dialog = page.getByRole('dialog')
  await dialog.getByLabel('Column').selectOption('Status')
  await dialog.getByLabel('Comparison').selectOption('in')
  await dialog.getByLabel('Paid').check()
  await dialog.getByRole('button', { name: 'Apply' }).click()
  await expect(page.getByText('Status is one of Pending, Paid')).toBeVisible()
  await expect(page.getByText(/^Records: \d+$/)).toBeVisible()
  await page.getByLabel('Show as', { exact: true }).selectOption('line')
  await page.getByLabel('Steps').selectOption('month')
  await page.getByLabel('Colors').selectOption('Status')
  await expect(page.getByRole('region', { name: 'Answer' })).toContainText('Pending')

  await page.goto(`-/ask?q=${encodeURIComponent(JSON.stringify({ resource: 'orders', show: 'number', measure: 'sum', of: 'Secret' }))}`)
  await expect(page.getByRole('alert')).toContainText("There is no value called 'Secret' here.")

  const words = page.getByLabel('Your question')
  if (!(await words.isVisible())) return
  reply = { ...empty, problem: 'This cannot change records.', resource: null, show: 'table' }
  await words.fill('Delete all orders')
  await page.getByRole('button', { name: 'Ask', exact: true }).click()
  await expect(page.getByText('This cannot change records.')).toBeVisible()
})
