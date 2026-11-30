import { expect, test } from '@playwright/test'
import { API, pw } from './support/helpers'

// Real API, throwaway DB (CI only). Money and report endpoints are admin only: a staff token gets 403 on every one,
// a request with no token gets 401, and the admin gets through. Locks the policies the code review confirmed by reading.
const H = { 'X-GHOST-Request': '1' }
const ZERO = '00000000-0000-0000-0000-000000000001'

const reads = [
  '/api/salaries',
  '/api/expenses',
  '/api/expenses/categories',
  '/api/supplier-payments/balances',
  '/api/suppliers',
  '/api/suppliers/detail',
  '/api/reports/profit',
  '/api/reports/margins',
  '/api/reports/dashboard',
  '/api/reports/daily',
  '/api/reports/shifts',
  '/api/reports/employees',
]

const writes: [string, string][] = [
  ['POST', '/api/expenses'],
  ['POST', `/api/expenses/${ZERO}/reverse`],
  ['PUT', `/api/salaries/${ZERO}`],
  ['POST', '/api/supplier-payments'],
  ['POST', `/api/supplier-payments/${ZERO}/reverse`],
  ['POST', `/api/staff-consumptions/${ZERO}/reverse`],
]

test('staff get 403 on every money and report endpoint, anonymous get 401, admin gets through', async ({ request }) => {
  test.setTimeout(120_000)
  const tok = async (u: string) => (await (await request.post(`${API}/api/auth/login`, { data: { username: u, password: pw }, headers: H })).json()).accessToken as string
  const S = { Authorization: `Bearer ${await tok('e2e_staff')}`, ...H }
  const A = { Authorization: `Bearer ${await tok('e2e_admin')}`, ...H }

  for (const path of reads) {
    expect((await request.get(`${API}${path}`, { headers: S })).status(), `staff GET ${path}`).toBe(403)
    expect((await request.get(`${API}${path}`, { headers: H })).status(), `anonymous GET ${path}`).toBe(401)
  }
  for (const [method, path] of writes) {
    expect((await request.fetch(`${API}${path}`, { method, headers: S, data: {} })).status(), `staff ${method} ${path}`).toBe(403)
    expect((await request.fetch(`${API}${path}`, { method, headers: H, data: {} })).status(), `anonymous ${method} ${path}`).toBe(401)
  }

  // admin is not blocked by the policy (a plain read must be 200)
  for (const path of ['/api/salaries', '/api/expenses', '/api/reports/profit', '/api/supplier-payments/balances']) {
    expect((await request.get(`${API}${path}`, { headers: A })).status(), `admin GET ${path}`).toBe(200)
  }
})
