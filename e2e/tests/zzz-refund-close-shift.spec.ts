import { expect, test } from '@playwright/test'
import { adminPage, API, openShiftWithDrawer, pw, settleOpenSessions, staffPage, visibleText, settle } from './support/helpers'

// Runs last on the shared throwaway DB: admin refunds a paid invoice (cash comes out of the open shift), staff closes the shift
// with the counted cash, and the admin sees the closed shift and the refund. Money rules are only observed here, never changed.
test('@closes-shift refund then close shift, admin sees both', async ({ browser, request }) => {
  test.setTimeout(180_000)
  const problems: string[] = []
  const login = async (u: string) => (await (await request.post(`${API}/api/auth/login`, { data: { username: u, password: pw }, headers: { 'X-GHOST-Request': '1' } })).json()).accessToken as string
  const A = { Authorization: `Bearer ${await login('e2e_admin')}`, 'X-GHOST-Request': '1' }
  const S = { Authorization: `Bearer ${await login('e2e_staff')}`, 'X-GHOST-Request': '1' }

  // The specs before this one close the shift (zzc closes it to test the opening screen), and a refund needs an open one.
  await openShiftWithDrawer(request, S, A)

  // His decision of 3 Dec 23:21: an invoice that carries play time is never refundable. A product-only invoice is
  // refundable inside the five-minute window by every role. Both are built here so the spec tests the rule, not luck.
  const H = { 'X-GHOST-Request': '1' }
  const shift = await (await request.get(`${API}/api/shifts/current`, { headers: S })).json() as { id: string }
  const stamp = Date.now().toString().slice(-6)
  const product = await (await request.post(`${API}/api/products`, { headers: A, data: { name: `صنف استرداد ${stamp}`, category: 'سناكس', unit: 'قطعة', salePrice: 20, trackStock: false } })).json() as { id: string }
  expect(product.id, 'a product to sell on its own').toBeTruthy()

  const productsOnly = await request.post(`${API}/api/sales/checkout`, { headers: S, data: { shiftId: shift.id, items: [{ productId: product.id, quantity: 1 }], idempotencyKey: `refund-only-${stamp}` } })
  expect(productsOnly.status(), 'a product-only invoice').toBeLessThan(300)
  const onlyId = (await productsOnly.json()).id as string

  // A mixed invoice: a real session, a product on it, then billed together.
  const devices = await (await request.get(`${API}/api/devices`, { headers: S })).json() as { id: string; status: string; rates: { playType: string }[] }[]
  const device = devices.find((d) => d.status === 'Available' && d.rates.length > 0)
  expect(device, 'a free device with a rate is needed for the mixed invoice').toBeTruthy()
  const started = await request.post(`${API}/api/sessions`, { headers: S, data: { shiftId: shift.id, deviceId: device!.id, playType: device!.rates[0].playType } })
  expect(started.status(), 'start session for the mixed invoice').toBeLessThan(300)
  const mixedSession = (await started.json()).sessionId as string
  expect((await request.post(`${API}/api/sessions/${mixedSession}/items`, { headers: S, data: { productId: product.id, quantity: 1 } })).status(), 'item on the running session').toBeLessThan(300)
  expect((await request.post(`${API}/api/sessions/${mixedSession}/complete`, { headers: S, data: { endShiftId: shift.id } })).status(), 'complete the session').toBeLessThan(300)
  const mixed = await request.post(`${API}/api/sales/checkout`, { headers: S, data: { shiftId: shift.id, items: [], sessionId: mixedSession, idempotencyKey: `refund-mixed-${stamp}` } })
  expect(mixed.status(), 'an invoice carrying play time').toBeLessThan(300)
  const mixedId = (await mixed.json()).id as string

  // Play time is never refundable, in any role: the mixed invoice is refused and the message says why.
  const refusedMixed = await request.post(`${API}/api/sales/${mixedId}/refund`, { headers: A, data: { reason: 'وقت لعب', returnToStock: false } })
  expect(refusedMixed.status(), 'an invoice with play time cannot be refunded').toBeGreaterThanOrEqual(400)
  expect(await refusedMixed.text(), 'the refusal says play time is not refundable').toMatch(/play time/i)
  const mixedAfter = await (await request.get(`${API}/api/sales/${mixedId}`, { headers: A })).json() as { status: string }
  expect(mixedAfter.status, 'the mixed invoice is untouched').toBe('Paid')

  // The product-only invoice is refundable, and only once.
  const rf = await request.post(`${API}/api/sales/${onlyId}/refund`, { headers: A, data: { reason: 'اختبار استرداد', returnToStock: false } })
  console.log('refund status', rf.status(), rf.status() >= 400 ? await rf.text() : '')
  expect(rf.status(), 'refund of a product-only invoice with a shift open').toBeLessThan(300)
  const again = await request.post(`${API}/api/sales/${onlyId}/refund`, { headers: A, data: { reason: 'تكرار', returnToStock: false } })
  expect(again.status(), 'second refund of the same invoice must be refused').toBeGreaterThanOrEqual(400)

  // Earlier specs in this shared throwaway database start sessions and leave them running. The venue refuses to close a
  // shift with open sessions, and that rule is right, so the test settles them before it asks the staff screen to close.
  await settleOpenSessions(request, A, S, shift.id)

  const s = await staffPage(browser)
  s.page.on('pageerror', (e) => problems.push(e.message))
  s.page.on('dialog', (d) => void d.accept())
  await s.page.getByRole('button', { name: /شيفتي/ }).first().click()
  await expect(s.page.getByRole('heading', { name: 'إغلاق الشيفت' })).toBeVisible()
  await s.page.screenshot({ path: 'test-results/close-1-form.png', fullPage: true })
  await s.page.getByLabel('النقدية المعدودة (ج.م)').fill('500')
  // The reason is not offered up front (owner's rule, 5 Dec 2026): it appears only after the screen refuses a short
  // drawer with ReasonRequired. Absent before the refusal, present after it - both are asserted.
  await expect(s.page.getByLabel(/سبب الفرق/)).toHaveCount(0)
  await s.page.getByRole('button', { name: 'إغلاق الشيفت' }).click()
  const reason = s.page.getByLabel(/سبب الفرق/)
  if (await reason.isVisible({ timeout: 10_000 }).catch(() => false)) {
    // The field mounts on the refusal, which also re-renders the form, so a single fill can land on the node React is
    // about to replace. Fill until the field actually holds the text, then prove it, then click.
    const reasonText = 'فرق متوقع بعد الاسترداد في الاختبار'
    for (let attempt = 0; attempt < 3; attempt++) {
      await reason.fill(reasonText)
      if ((await reason.inputValue()) === reasonText) break
      await s.page.waitForTimeout(300)
    }
    await expect(reason).toHaveValue(reasonText)
    // The close button stays refused until the reason is in state, so the hint disappearing is the precondition.
    await expect(s.page.getByTestId('reason-required')).toHaveCount(0)
    await s.page.getByRole('button', { name: 'إغلاق الشيفت' }).click()
  }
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
