import { expect, test } from '@playwright/test'
import { adminPage, API, openShiftWithDrawer, pw, realClock, settle, setVenueHour, staffPage } from './support/helpers'

// Owner, 20 Dec 2026, item 6 - the UI half of the cashier permission review, read on the rendered pages in a real
// browser against the real API:
// 1. the cashier's attendance card carries no wage (the day rate left the shared payload, so there is nothing to print);
// 2. the debts screen answers nothing until a name is typed; a name that fits more than one person answers with their
//    names and no figures, and the balance appears only for the person the cashier picks (his rule of 20 Dec 2026);
// 3. his own advance is on his drawer screen and the Admin's expense on the same drawer is not;
// 4. the Admin's own screens are unchanged, including the attendance table's day-rate column, which he asked back on
//    20 Dec 2026 from a separate Admin-only read so the card a cashier fetches still carries no wage - and a rates read
//    that fails says so instead of printing a dash that reads as "no day rate".
const H = { 'X-GHOST-Request': '1' }

test('cashier: no wage on the attendance card, and the debts screen picks the person first', async ({ browser, request }) => {
  test.setTimeout(300_000)
  const login = async (u: string) => (await (await request.post(`${API}/api/auth/login`, { data: { username: u, password: pw }, headers: H })).json()).accessToken as string
  const admin = { Authorization: `Bearer ${await login('e2e_admin')}`, ...H }
  const staff = { Authorization: `Bearer ${await login('e2e_staff')}`, ...H }

  await request.post(`${API}/api/business-days`, { data: { businessDate: new Date().toISOString().slice(0, 10) }, headers: admin })
  await openShiftWithDrawer(request, staff, admin)
  const shiftId = (await (await request.get(`${API}/api/shifts/current`, { headers: staff })).json()).id as string
  const day = (await (await request.get(`${API}/api/business-days/current`, { headers: staff })).json()).businessDate as string

  // One person on a day rate of 70, so the card has a row to draw and the wage would have shown if it were still sent.
  const stamp = Date.now().toString().slice(-6)
  // A name with no digits in it, so "the rate is not printed on the card" cannot pass or fail by accident on a number
  // that belongs to the name.
  const tag = Date.now().toString(36).replace(/[0-9]/g, (d) => 'abcdefghij'[Number(d)])
  const workerName = `عامل واجهة ${tag}`
  const made = await request.post(`${API}/api/workers`, { headers: admin, data: { name: workerName } })
  expect(made.status(), `create the worker: ${await made.text()}`).toBeLessThan(300)
  const workerId = (await made.json()).id as string
  const rate = await request.put(`${API}/api/workers/${workerId}/day-rate`, { headers: admin, data: { dailyRate: 70, effectiveFrom: day } })
  expect(rate.status(), `set the day rate: ${await rate.text()}`).toBeLessThan(300)

  // Two people whose names fit the same search, one owing 60 and one owing 40, so the screen has to ask which of them the
  // cashier means before it shows a balance.
  const debtorName = `مدين واجهة ${tag}`
  const otherName = `${debtorName} ب`
  const person = await request.post(`${API}/api/customers`, { headers: staff, data: { name: debtorName } })
  expect(person.status(), `create the person: ${await person.text()}`).toBeLessThan(300)
  const customerId = (await person.json()).id as string
  const otherPerson = await request.post(`${API}/api/customers`, { headers: staff, data: { name: otherName } })
  expect(otherPerson.status(), `create the second person: ${await otherPerson.text()}`).toBeLessThan(300)
  const otherId = (await otherPerson.json()).id as string
  const product = await (await request.post(`${API}/api/products`, { headers: admin, data: { name: `خاص ${stamp}`, category: 'مشروبات', unit: 'قطعة', salePrice: 100 } })).json()
  const receipt = await request.post(`${API}/api/stock-receipts`, {
    headers: staff,
    data: { shiftId, supplierName: 'مورد', idempotencyKey: `zz21-r-${stamp}`, items: [{ productId: product.id, quantity: 10, unitCost: 10 }] }
  })
  expect(receipt.status(), `stock the product: ${await receipt.text()}`).toBeLessThan(300)
  const debtSale = await request.post(`${API}/api/sales/checkout`, {
    headers: staff,
    data: { shiftId, items: [{ productId: product.id, quantity: 1 }], amountReceived: 40, allowDebt: true, customerId, idempotencyKey: `zz21-c-${stamp}` }
  })
  expect(debtSale.status(), `a partly paid invoice: ${await debtSale.text()}`).toBe(201)
  const otherSale = await request.post(`${API}/api/sales/checkout`, {
    headers: staff,
    data: { shiftId, items: [{ productId: product.id, quantity: 1 }], amountReceived: 60, allowDebt: true, customerId: otherId, idempotencyKey: `zz21-c2-${stamp}` }
  })
  expect(otherSale.status(), `the second partly paid invoice: ${await otherSale.text()}`).toBe(201)

  // His own advance, recorded before the Admin's expense on the same drawer, so the screen has both to tell apart.
  const advance = await request.post(`${API}/api/shifts/${shiftId}/cash/withdrawals`, {
    headers: staff,
    data: { amount: 50, category: 1, reason: 'سلفة', idempotencyKey: `zz21-a-${stamp}` }
  })
  expect(advance.status(), `the cashier records his own advance: ${await advance.text()}`).toBe(201)

  // The card only exists from eight in the evening while a shift is open (owner, 4 Dec 2026).
  await setVenueHour(request, admin, day, 20, 30)

  const staffCtx = await staffPage(browser)
  try {
    const page = staffCtx.page
    const card = page.getByTestId('attendance-card')
    await expect(card, 'the card is up on the staff screen').toBeVisible({ timeout: 30_000 })
    const row = card.locator(`[data-testid="attendance-row"][data-worker="${workerName}"]`)
    await expect(row, 'the person on the day rate is on the card').toBeVisible()
    // 1. The wage is not on the card: no rate element, and the figure itself is not in the card's text.
    await expect(card.getByTestId('attendance-rate'), 'no wage line on the card').toHaveCount(0)
    await expect(card, 'and the rate figure is not printed anywhere on it').not.toContainText('70')
    await expect(card.getByTestId('attendance-present'), 'the answer buttons are still there').toBeVisible()
    await page.screenshot({ path: 'test-results/zz21-cashier-attendance-no-wage.png', fullPage: true })

    // 2. The debts screen: nothing until a name is typed.
    await page.getByTestId('nav-debts').click()
    await settle(page)
    const debts = page.getByRole('region', { name: 'الديون' })
    await expect(debts, 'the debts panel is open').toBeVisible({ timeout: 20_000 })
    await expect(debts.getByText('ابحث باسم العميل'), 'it asks for a name instead of listing everyone who owes').toBeVisible()
    await expect(page.getByTestId('staff-debt-row'), 'no register of debtors on the screen').toHaveCount(0)
    // A zero count alone proves nothing on a screen that loads asynchronously: it can be the screen before the answer. So the
    // panel is watched for a request while no name is typed (there must be none), and the empty answer is read from the
    // response of a name nobody has, before the screen is asked about its rows.
    const asked: string[] = []
    const watch = (r: import('@playwright/test').Request) => { if (r.url().includes('/api/staff/debts')) asked.push(r.url()) }
    page.on('request', watch)
    await page.waitForTimeout(1200)
    page.off('request', watch)
    expect(asked, 'the screen asks the server nothing until a name is typed').toHaveLength(0)
    await page.screenshot({ path: 'test-results/zz21-cashier-debts-needs-a-name.png', fullPage: true })

    const nobodyName = `لا احد ${tag}`
    const askedNobody = page.waitForResponse((r) => r.url().includes('/api/staff/debts?search=') && r.request().method() === 'GET', { timeout: 20_000 })
    await page.getByLabel('بحث في الديون').fill(nobodyName)
    const nobodyAnswer = await askedNobody
    expect(nobodyAnswer.status(), 'a name nobody has is answered').toBe(200)
    expect((await nobodyAnswer.json()).items, 'and answers nobody').toHaveLength(0)
    await expect(debts.getByText('لا توجد نتيجة'), 'the screen says so, after that answer').toBeVisible()
    await expect(page.getByTestId('staff-debt-row'), 'and still lists no debtor').toHaveCount(0)

    // Two people fit that name: the answer is their names, and not one figure.
    const askedTwo = page.waitForResponse((r) => r.url().includes('/api/staff/debts?search=') && r.request().method() === 'GET', { timeout: 20_000 })
    await page.getByLabel('بحث في الديون').fill(debtorName)
    const twoAnswer = await askedTwo
    const twoBody = await twoAnswer.json()
    expect(twoBody.needsChoice, 'two people answer to that name, so the cashier picks first').toBe(true)
    expect(twoBody.items, 'both names come back').toHaveLength(2)
    expect(twoBody.items.some((d: { remaining?: number }) => d.remaining !== undefined), 'with no balance in the payload').toBe(false)
    const choices = page.getByTestId('staff-debt-name')
    await expect(choices, 'the two names are on the screen').toHaveCount(2)
    await expect(page.getByTestId('staff-debt-row'), 'and no balance is drawn before one is picked').toHaveCount(0)
    await expect(debts, 'nothing that looks like a balance on the chooser').not.toContainText('60')
    await page.screenshot({ path: 'test-results/zz21-cashier-debts-choose-person.png', fullPage: true })

    // Pick the person who owes 60: only now does a balance appear, and only his.
    await choices.filter({ has: page.getByText(debtorName, { exact: true }) }).getByRole('button', { name: 'اختيار' }).click()
    const debtRow = page.getByTestId('staff-debt-row').filter({ hasText: debtorName })
    await expect(debtRow, 'the person he picked').toBeVisible({ timeout: 20_000 })
    await expect(debtRow, 'with what is still owed').toContainText('60')
    await expect(page.getByTestId('staff-debt-row'), 'and nobody else').toHaveCount(1)
    await page.screenshot({ path: 'test-results/zz21-cashier-debts-picked.png', fullPage: true })

    // 3. The Admin's own expense on the same drawer is not the cashier's to read, and his own advance is (owner, 20 Dec 2026).
    const adminExpense = await request.post(`${API}/api/shifts/${shiftId}/cash/expenses`, {
      headers: admin,
      data: { amount: 300, category: 'مشتريات للمكان', reason: 'إيجار', idempotencyKey: `zz21-e-${stamp}` }
    })
    expect(adminExpense.status(), `the Admin records an expense on the same drawer: ${await adminExpense.text()}`).toBeLessThan(300)
    // The read itself is waited for: an empty list on a panel that has not answered yet is not evidence of anything.
    const drawerRead = page.waitForResponse((r) => r.url().includes(`/api/shifts/${shiftId}/cash/withdrawals`) && r.request().method() === 'GET', { timeout: 30_000 })
    await page.getByTestId('nav-shift').click()
    await settle(page)
    const read = await drawerRead
    expect(read.status(), 'his own drawer read is answered').toBe(200)
    const entries = await read.json() as { amount: number }[]
    expect(entries.map((e) => e.amount), 'with his own advance in it').toContain(50)
    expect(entries.some((e) => e.amount === 300), 'and nothing the Admin recorded').toBe(false)
    await expect(page.getByTestId('drawer-withdrawals'), 'the drawer panel is open').toBeVisible({ timeout: 20_000 })
    const mine = page.getByRole('list', { name: 'ما سجلته في هذا الشيفت' })
    await expect(mine, 'his advance is listed on his screen').toBeVisible()
    await expect(mine, 'as the 50 he took').toContainText(/50/)
    await expect(page.getByTestId('drawer-withdrawals'), 'and the Admin expense is not on his screen').not.toContainText('300')
    await page.screenshot({ path: 'test-results/zz21-cashier-own-advance-not-admin-expense.png', fullPage: true })
  } finally {
    await realClock(request, admin)
    await staffCtx.ctx.close()
  }

  // 4. The Admin's own screens: unchanged, and the attendance table's day-rate column is his again.
  const adminCtx = await adminPage(browser)
  try {
    const page = adminCtx.page

    // A rates read that fails must say so: the dash means "no rate in force", and printing it for a failed read tells him
    // there is no rate when nobody knows (owner, 20 Dec 2026).
    await page.route('**/api/worker-attendance/rates**', (route) => route.abort())
    await page.goto('/admin/workers')
    await settle(page)
    const failedCard = page.getByTestId('admin-attendance-day')
    await expect(failedCard, 'the admin attendance card is still on the page').toBeVisible({ timeout: 30_000 })
    await expect(page.getByTestId('admin-attendance-rates-error'), 'a failed rates read is said out loud').toBeVisible()
    const failedCell = page.getByTestId('admin-attendance-day-row').filter({ hasText: workerName }).getByTestId('admin-attendance-day-rate')
    await expect(failedCell, 'and the cell does not claim there is no rate').not.toHaveText('—')
    await page.screenshot({ path: 'test-results/zz21-admin-attendance-rate-failed.png', fullPage: true })
    await page.unroute('**/api/worker-attendance/rates**')

    await page.reload()
    await settle(page)
    const dayCard = page.getByTestId('admin-attendance-day')
    await expect(dayCard, 'the admin attendance card is on the page').toBeVisible({ timeout: 30_000 })
    const adminRow = page.getByTestId('admin-attendance-day-row').filter({ hasText: workerName })
    await expect(adminRow, 'with the person listed').toBeVisible()
    // His decision of 20 Dec 2026: the column is back for the Admin only, from the Admin-only rates read.
    await expect(page.getByRole('columnheader', { name: 'اليومية' }), 'the day-rate column is on the Admin table').toBeVisible()
    await expect(adminRow.getByTestId('admin-attendance-day-rate'), 'with the rate in force for this person').toContainText('70')
    await page.screenshot({ path: 'test-results/zz21-admin-attendance-rate-column.png', fullPage: true })

    // The rate is still the Admin's, on the money screen where he sets it.
    const workerCard = page.getByTestId('worker-card').filter({ hasText: workerName })
    await expect(workerCard, 'the worker is on the admin money screen').toBeVisible()
    await page.screenshot({ path: 'test-results/zz21-admin-workers-rate-still-his.png', fullPage: true })
  } finally {
    await adminCtx.ctx.close()
  }
})
