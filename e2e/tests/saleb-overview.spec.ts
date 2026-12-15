import { expect, test } from '@playwright/test'

// Runs after sale.spec (alphabetical, one worker): the overview must show real numbers that match the reports API.
const pw = process.env.E2E_PASSWORD ?? ''
const API = 'http://localhost:5153'
const day = (d: Date) => new Date(d.getFullYear(), d.getMonth(), d.getDate())
test('admin overview: chart totals reconcile with the reports', async ({ page, request }) => {
  test.setTimeout(90_000)
  const problems: string[] = []
  page.on('pageerror', (e) => problems.push(e.message))
  page.on('response', (r) => { if (r.url().includes('/api/') && r.status() >= 400 && r.status() !== 401 && !(r.status() === 404 && /\/current$/.test(new URL(r.url()).pathname))) problems.push(`${r.status()} ${new URL(r.url()).pathname}`) })
  await page.goto('/admin/login')
  await page.getByPlaceholder('اسم المستخدم').fill('e2e_admin'); await page.getByPlaceholder('كلمة المرور').fill(pw)
  await page.getByRole('button', { name: 'تسجيل الدخول' }).click(); await page.waitForURL(/\/admin$/)
  await expect(page.getByTestId('chart-total')).toBeVisible()
  await page.waitForTimeout(1500)
  await page.screenshot({ path: 'test-results/overview-1-day.png', fullPage: true })

  const tok = (await (await request.post(`${API}/api/auth/login`, { data: { username: 'e2e_admin', password: pw }, headers: { 'X-GHOST-Request': '1' } })).json()).accessToken as string
  const H = { Authorization: `Bearer ${tok}` }
  const t0 = day(new Date()); const t1 = new Date(t0); t1.setDate(t1.getDate() + 1); const f = new Date(t0); f.setDate(f.getDate() - 13)
  const q = (a: Date, b: Date) => `from=${encodeURIComponent(a.toISOString())}&to=${encodeURIComponent(b.toISOString())}`
  const daily = await (await request.get(`${API}/api/reports/daily?${q(f, t1)}`, { headers: H })).json() as { revenue: number; gamingRevenue: number; productRevenue: number; discounts: number }[]
  const dash = await (await request.get(`${API}/api/reports/dashboard?${q(f, t1)}`, { headers: H })).json() as { grossRevenue: number }
  const sum = (k: 'revenue' | 'gamingRevenue' | 'productRevenue' | 'discounts') => Math.round(daily.reduce((s, r) => s + r[k], 0) * 100) / 100
  // 1) reports API is self-consistent: daily rows add up to the dashboard for the same 14 days
  expect(sum('revenue')).toBeCloseTo(dash.grossRevenue, 2)
  // The item columns carry the prices before the discount, so the discount is what closes the gap to the recorded
  // revenue. Asserting the two columns alone equal revenue was only true on a period with no discount (15 Dec 2026).
  expect(sum('gamingRevenue') + sum('productRevenue') - sum('discounts')).toBeCloseTo(sum('revenue'), 2)
  // 2) the chart shows exactly those numbers
  const el = page.getByTestId('chart-total')
  expect(Number(await el.getAttribute('data-total'))).toBeCloseTo(sum('revenue'), 2)
  expect(Number(await el.getAttribute('data-gaming'))).toBeCloseTo(sum('gamingRevenue'), 2)
  expect(Number(await el.getAttribute('data-products'))).toBeCloseTo(sum('productRevenue'), 2)
  expect(sum('revenue'), 'earlier specs made a sale, so revenue must be above zero').toBeGreaterThan(0)
  // 3) switching period works and the monthly total includes today's revenue
  for (const [name, shot] of [['أسبوعي', 'overview-2-week'], ['شهري', 'overview-3-month']] as const) {
    await page.getByRole('tab', { name }).click(); await page.waitForTimeout(800)
    expect(Number(await el.getAttribute('data-total'))).toBeGreaterThanOrEqual(sum('revenue') - 0.01)
    await page.screenshot({ path: `test-results/${shot}.png`, fullPage: true })
  }
  await expect(page.getByTestId('stat-today')).toContainText('ج.م')
  expect(problems).toEqual([])
})
