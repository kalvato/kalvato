import { expect, test, type Page } from '@playwright/test'

const stamp = Date.now().toString().slice(-7)
const field = (page: Page, label: string) => page.getByLabel(label, { exact: false }).first()

async function pick(page: Page, trigger: string, text: string) {
  await page.getByRole('button', { name: trigger }).first().click()
  await page.getByRole('combobox', { name: trigger.replace(' *', '') }).fill(text)
  await page.getByRole('option', { name: text }).first().click()
}

test('an order goes from new to deleted and back', async ({ page }) => {
  const number = `T-${stamp}`
  await page.goto('orders')
  await page.getByRole('button', { name: 'New order' }).click()
  await field(page, 'Number').fill(number)

  // Nothing is sent while something is missing.
  await page.getByRole('button', { name: 'Create', exact: true }).click()
  await expect(page.getByText('This field is required.').first()).toBeVisible()
  await expect(page.getByText('Add at least 1.')).toBeVisible()

  await pick(page, 'Customer', 'Liam Smith')
  await page.getByRole('button', { name: 'Add row' }).click()
  const row = page.getByRole('row').nth(1)
  await row.getByRole('button').first().click()
  await page.getByRole('combobox', { name: 'Product' }).fill('Oak Chair')
  await page.getByRole('option', { name: 'Oak Chair' }).click()
  // The price comes from the product, through C#.
  await expect(row.getByLabel('Unit price')).toHaveValue(/180\.5/)
  await row.getByLabel('Quantity').fill('2')
  await page.getByRole('button', { name: 'Create', exact: true }).click()
  await expect(page.getByRole('heading', { name: number })).toBeVisible()
  await expect(page.getByText('$361.00').first()).toBeVisible()

  // An action without a form, then one with a form.
  await page.getByRole('button', { name: 'Mark as paid' }).click()
  await expect(page.getByText('Mark as paid: done.')).toBeVisible()
  await expect(page.locator('dl', { hasText: 'Status' }).getByText('Paid', { exact: true })).toBeVisible()
  await page.getByRole('button', { name: 'Cancel order' }).click()
  const dialog = page.getByRole('dialog')
  await dialog.getByRole('button', { name: 'Cancel order' }).click()
  await expect(dialog.getByText('This field is required.')).toBeVisible()
  await dialog.getByLabel('Reason').fill('Too late')
  await dialog.getByRole('button', { name: 'Cancel order' }).click()
  await expect(page.getByText('Cancelled: Too late')).toBeVisible()

  const download = page.waitForEvent('download')
  await page.getByRole('button', { name: 'Packing slip' }).click()
  expect((await download).suggestedFilename()).toBe(`${number}.txt`)

  await page.getByRole('button', { name: 'More' }).click()
  await page.getByRole('menuitem', { name: 'Delete' }).click()
  await page.getByRole('dialog').getByRole('button', { name: 'Delete' }).click()
  await expect(page.getByRole('heading', { name: 'Orders' })).toBeVisible()
  await page.getByRole('searchbox').fill(number)
  await expect(page.getByText('Nothing matches your search.')).toBeVisible()
  await page.getByRole('button', { name: 'Deleted records' }).click()
  await page.getByRole('button', { name: `Tools for ${number}` }).click()
  await page.getByRole('menuitem', { name: 'Restore' }).click()
  await expect(page.getByText('Restore: done.')).toBeVisible()
  await page.getByRole('button', { name: 'Deleted records' }).click()
  await expect(page.getByRole('link', { name: number })).toBeVisible()
})

test('two people change the same order', async ({ page, request }) => {
  await page.goto('orders/12/edit')
  await field(page, 'Notes').fill(`Mine ${stamp}`)
  const saved = await request.put('api/resources/orders/records/12', { headers: { 'X-Kalvato': '1' }, data: { values: { notes: `Theirs ${stamp}` } } })
  expect(saved.ok()).toBeTruthy()
  await page.getByRole('button', { name: 'Save' }).click()
  await expect(page.getByText(`Theirs ${stamp}`)).toBeVisible()
  await page.getByRole('button', { name: 'Keep mine' }).click()
  await page.getByRole('button', { name: 'Save' }).click()
  await expect(page.locator('dl', { hasText: 'Notes' }).getByText(`Mine ${stamp}`)).toBeVisible()
})

test('a customer is added beside the list, edited inline and removed', async ({ page }) => {
  const name = `Test Person ${stamp}`
  await page.goto('customers')
  await page.getByRole('button', { name: 'New customer' }).click()
  const dialog = page.getByRole('dialog')
  await dialog.getByLabel('Name').fill(name)
  await dialog.getByLabel('Email').fill('not an address')
  await dialog.getByRole('button', { name: 'Create' }).click()
  await expect(dialog.getByText('Enter an email address.')).toBeVisible()
  await dialog.getByLabel('Email').fill(`t${stamp}@example.com`)
  await dialog.getByRole('button', { name: 'Create' }).click()
  await expect(dialog).toBeHidden()

  await page.getByRole('searchbox').fill(name)
  await expect(page).toHaveURL(/q=/)
  const active = page.getByRole('checkbox', { name: `Active: ${name}` })
  const before = await active.isChecked()
  await active.click()
  await expect(active).toBeEnabled()
  await page.reload()
  await expect(active).toBeChecked({ checked: !before })

  await page.getByRole('checkbox', { name: `Pick ${name}` }).check()
  await page.getByRole('region', { name: 'Picked records' }).getByRole('button', { name: 'Delete' }).click()
  await page.getByRole('dialog').getByRole('button', { name: 'Delete' }).click()
  await expect(page.getByText('Nothing matches your search.')).toBeVisible()
})

test('a product gets a photo, formatted text, tags and a new category', async ({ page }) => {
  const name = `Test Lamp ${stamp}`
  await page.goto('products/new')
  await field(page, 'Name').fill(name)
  await field(page, 'SKU').fill(`T${stamp}`)
  await page.getByRole('button', { name: 'Category' }).click()
  await page.getByRole('button', { name: 'Add new' }).click()
  const dialog = page.getByRole('dialog')
  await dialog.getByLabel('Name').fill(`Test ${stamp}`)
  await dialog.getByRole('button', { name: 'Create' }).click()
  await expect(dialog).toBeHidden()
  await expect(page.getByRole('button', { name: 'Category' })).toContainText(`Test ${stamp}`)
  await page.getByRole('button', { name: 'Bold' }).click()
  await page.getByRole('textbox', { name: 'Description' }).pressSequentially('Warm light')
  await page.getByRole('tab', { name: 'Price and stock' }).click()
  await page.getByRole('spinbutton', { name: 'Price' }).first().fill('19.99')
  await page.getByRole('spinbutton', { name: 'Stock' }).fill('5')
  await page.getByRole('tab', { name: 'Appearance' }).click()
  const pixel = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==', 'base64')
  await page.locator('input[type=file]').setInputFiles({ name: 'lamp.png', mimeType: 'image/png', buffer: pixel })
  await expect(page.getByRole('link', { name: 'lamp.png' })).toBeVisible()
  await page.getByRole('button', { name: 'Create', exact: true }).click()
  await expect(page.getByRole('heading', { name })).toBeVisible()
  await expect(page.locator('strong', { hasText: 'Warm light' })).toBeVisible()
  const photo = page.locator('dl', { hasText: 'Photo' }).locator('img')
  await expect(photo).toBeVisible()
  expect(await photo.evaluate((image: HTMLImageElement) => image.decode().then(() => image.naturalWidth))).toBe(1)

  // Tags are attached on the page of the product.
  await page.getByRole('button', { name: 'Attach' }).click()
  await page.getByRole('option', { name: 'Sale' }).click()
  await page.getByRole('dialog').getByRole('button', { name: 'Attach' }).click()
  await expect(page.getByRole('cell', { name: 'Sale', exact: true })).toBeVisible()

  await page.getByRole('button', { name: 'More' }).click()
  await page.getByRole('menuitem', { name: 'Delete' }).click()
  await page.getByRole('dialog').getByRole('button', { name: 'Delete' }).click()
  await expect(page.getByRole('heading', { name: 'Products' })).toBeVisible()
})

test('leaving a changed form asks first', async ({ page }) => {
  await page.goto('orders/15/edit')
  await field(page, 'Notes').fill('Not saved')
  page.once('dialog', (dialog) => dialog.dismiss())
  await page.getByRole('link', { name: 'Customers' }).click()
  await expect(page).toHaveURL(/orders\/15\/edit/)
  page.once('dialog', (dialog) => dialog.accept())
  await page.getByRole('link', { name: 'Customers' }).click()
  await expect(page.getByRole('heading', { name: 'Customers' })).toBeVisible()
})
