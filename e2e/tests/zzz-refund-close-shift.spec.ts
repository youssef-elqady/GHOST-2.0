import { expect, test } from '@playwright/test'
import { adminPage, API, openShiftWithDrawer, pw, staffPage, visibleText, settle } from './support/helpers'

// Runs last on the shared throwaway DB: admin refunds a paid invoice (cash comes out of the open shift), staff closes the shift
// with the counted cash, and the admin sees the closed shift and the refund. Money rules are only observed here, never changed.
test('refund then close shift, admin sees both', async ({ browser, request }) => {
  test.setTimeout(180_000)
  const problems: string[] = []
  const login = async (u: string) => (await (await request.post(`${API}/api/auth/login`, { data: { username: u, password: pw }, headers: { 'X-GHOST-Request': '1' } })).json()).accessToken as string
  const A = { Authorization: `Bearer ${await login('e2e_admin')}`, 'X-GHOST-Request': '1' }
  const S = { Authorization: `Bearer ${await login('e2e_staff')}`, 'X-GHOST-Request': '1' }

  // The specs before this one close the shift (zzc closes it to test the opening screen), and a refund needs an open one.
  await openShiftWithDrawer(request, S, A)

  const sales = await (await request.get(`${API}/api/sales`, { headers: A })).json()
  const list = Array.isArray(sales) ? sales : sales.items
  const paid = list.find((s: { status: string; debtAmount?: number }) => s.status === 'Paid' && !(s.debtAmount && s.debtAmount > 0)) // a debt sale with payments cannot be refunded (by design)
  expect(paid, 'a paid invoice from the earlier flow').toBeTruthy()

  const rf = await request.post(`${API}/api/sales/${paid.id}/refund`, { headers: A, data: { reason: 'اختبار استرداد', returnToStock: false } })
  console.log('refund status', rf.status(), rf.status() >= 400 ? await rf.text() : '')
  expect(rf.status(), 'refund of a paid invoice with a shift open').toBeLessThan(300)

  const again = await request.post(`${API}/api/sales/${paid.id}/refund`, { headers: A, data: { reason: 'تكرار', returnToStock: false } })
  expect(again.status(), 'second refund of the same invoice must be refused').toBeGreaterThanOrEqual(400)

  const s = await staffPage(browser)
  s.page.on('pageerror', (e) => problems.push(e.message))
  s.page.on('dialog', (d) => void d.accept())
  await s.page.getByRole('button', { name: /شيفتي/ }).first().click()
  await expect(s.page.getByRole('heading', { name: 'إغلاق الشيفت' })).toBeVisible()
  await s.page.screenshot({ path: 'test-results/close-1-form.png', fullPage: true })
  await s.page.getByLabel('النقدية المعدودة (ج.م)').fill('500')
  await s.page.getByLabel(/سبب الفرق/).fill('فرق متوقع بعد الاسترداد في الاختبار')
  await s.page.getByRole('button', { name: 'إغلاق الشيفت' }).click()
  await s.page.waitForTimeout(2000)
  await s.page.screenshot({ path: 'test-results/close-2-after.png', fullPage: true })
  const t = await visibleText(s.page)
  // closing with a difference may ask for a reason: record what the screen says instead of guessing
  console.log('close shift screen mentions closed:', /تم إغلاق الشيفت/.test(t))
  expect(t).toContain('تم إغلاق الشيفت')

  const a = await adminPage(browser)
  await a.page.goto('/admin/shifts'); await settle(a.page)
  await a.page.screenshot({ path: 'test-results/close-3-admin-shifts.png', fullPage: true })
  await a.page.goto('/admin/sales'); await settle(a.page)
  await a.page.screenshot({ path: 'test-results/close-4-admin-sales-refunded.png', fullPage: true })
  expect(await visibleText(a.page)).toContain('مستردة')
  await a.page.goto('/admin/reports'); await settle(a.page)
  await a.page.screenshot({ path: 'test-results/close-5-admin-reports.png', fullPage: true })
  expect(problems).toEqual([])
})
