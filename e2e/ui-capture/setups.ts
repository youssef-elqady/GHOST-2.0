import { expect, request as pwRequest, type Page } from '@playwright/test'

// Deterministic seeds, one per captured route. Each one leaves the database in exactly the state the page is meant to
// be judged in, and touches nothing the page does not show. Fixed names, fixed amounts, fixed order - a BEFORE and an
// AFTER must differ only by the page's own code.
const PW = process.env.E2E_PASSWORD ?? ''

export type Setup = (page: Page) => Promise<void>

async function loginAdmin(page: Page) {
  await page.goto('/admin/login')
  await page.getByPlaceholder('اسم المستخدم').fill('e2e_admin')
  await page.getByPlaceholder('كلمة المرور').fill(PW)
  await page.getByRole('button', { name: 'تسجيل الدخول' }).click()
  await page.waitForURL(/\/admin$/)
}

async function loginStaff(page: Page) {
  await page.goto('/')
  await page.getByPlaceholder('اسم المستخدم').fill('e2e_staff')
  await page.getByPlaceholder('كلمة المرور').fill(PW)
  await page.getByRole('button', { name: 'تسجيل الدخول' }).click()
  await page.waitForTimeout(1500)
}

async function devicesSection(page: Page) {
  await page.getByRole('button', { name: /الأجهزة والجلسات/ }).first().click()
  await page.waitForTimeout(1200)
}

async function openShift(page: Page) {
  await page.getByRole('button', { name: /شيفتي|شيفت/ }).first().click()
  await page.waitForTimeout(1000)
  const open = page.getByRole('button', { name: 'فتح الشيفت' })
  if (await open.count()) {
    await open.click()
    await expect(page.getByRole('heading', { name: 'إغلاق الشيفت' })).toBeVisible({ timeout: 15_000 })
  }
}

export const SETUPS: Record<string, Setup> = {
  // The staff shell, section الأجهزة والجلسات: three devices at fixed rates and one live session, so the card grid is
  // judged with real content and a running timer instead of an empty state.
  '/': async (page) => {
    await loginAdmin(page)
    const devices = [
      { name: 'جهاز 1', category: 'عادي', single: '30', multi: '40' },
      { name: 'جهاز 2', category: 'عادي', single: '30', multi: '40' },
      { name: 'جهاز 3', category: 'VIP', single: '50', multi: '60' },
    ]
    for (const d of devices) {
      await page.goto('/admin/devices')
      await page.getByRole('button', { name: 'إضافة جهاز', exact: true }).click()
      await page.getByLabel('اسم الجهاز').fill(d.name)
      await page.getByLabel('الفئة').fill(d.category)
      // Stable ids, not the Arabic labels: the labels are display copy (see aaa-business-day).
      await page.getByTestId('devices-create-single').fill(d.single)
      await page.getByTestId('devices-create-multi').fill(d.multi)
      await page.getByRole('button', { name: 'إنشاء الجهاز' }).click()
      await expect(page.getByText(/تم إنشاء الجهاز/)).toBeVisible()
    }

    await loginStaff(page)
    await devicesSection(page)
    await openShift(page)
    await devicesSection(page)

    // one live session on جهاز 1, started through the dialog the staff actually uses
    await page.getByRole('button', { name: /جهاز 1/ }).first().click()
    await expect(page.getByRole('heading', { name: 'بدء جلسة جديدة' })).toBeVisible()
    await page.getByRole('button', { name: 'فردية', exact: true }).click()
    await page.getByRole('button', { name: /بدء الجلسة/ }).click()
    await page.waitForTimeout(1500)

    await page.goto('/')
    await page.waitForTimeout(1200)
  },
}

const API = 'http://localhost:5153'
const H = { 'X-GHOST-Request': '1' }

// A standalone request context: the page's own context would keep the refresh cookie and the login page would then
// redirect away from the form.
async function adminHeaders(_page: Page) {
  const api = await pwRequest.newContext()
  const r = await api.post(`${API}/api/auth/login`, { data: { username: 'e2e_admin', password: PW }, headers: H })
  const token = (await r.json()).accessToken as string
  return { Authorization: `Bearer ${token}`, ...H }
}

// Added 5 Dec 2026 for the owner's sample request (not a BEFORE/AFTER page yet): three named workers at fixed day
// rates, then the admin signed in so the workers page is judged with real rows.
SETUPS['/admin/workers'] = async (page) => {
  const admin = await adminHeaders(page)
  const api = await pwRequest.newContext()
  await api.post(`${API}/api/business-days`, { data: { businessDate: new Date().toISOString().slice(0, 10) }, headers: admin })
  const day = (await (await api.get(`${API}/api/business-days/current`, { headers: admin })).json()).businessDate as string
  for (const [name, rate] of [['محمود صبري', 70], ['أحمد علي', 60], ['كريم حسن', 80]] as const) {
    const made = await api.post(`${API}/api/workers`, { headers: admin, data: { name } })
    expect(made.status(), `create worker ${name}`).toBeLessThan(300)
    const id = (await made.json()).id as string
    const put = await api.put(`${API}/api/workers/${id}/day-rate`, { headers: admin, data: { dailyRate: rate, effectiveFrom: day } })
    expect(put.status(), `rate for ${name}`).toBeLessThan(300)
  }
  await loginAdmin(page)
}

// Two expenses recorded through the page's own form (paid from outside the drawer), so the table and the form are both
// judged with content.
SETUPS['/admin/expenses'] = async (page) => {
  await loginAdmin(page)
  await page.goto('/admin/expenses')
  await expect(page.getByTestId('expense-totals')).toBeVisible()
  for (const [cat, amount, note] of [['كهرباء ومياه', '350', 'فاتورة الشهر'], ['كهرباء ومياه', '120.5', 'صيانة']] as const) {
    await page.getByLabel('البند').selectOption({ label: cat })
    await page.getByLabel('المبلغ (ج.م)').fill(amount)
    await page.getByLabel('مصدر الدفع').selectOption('Outside')
    await page.getByLabel('ملاحظة').fill(note)
    await page.getByRole('button', { name: /تسجيل المصروف/ }).click()
    await expect(page.getByText(/تم تسجيل المصروف/)).toBeVisible()
    await page.waitForTimeout(600)
  }
}
