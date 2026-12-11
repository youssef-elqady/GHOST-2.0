import { expect, type APIRequestContext } from '@playwright/test'
import { API, pw } from './helpers'

// Fixtures for the frontend audit captures (11 Dec 2026). Test tooling only: every row is written through the public
// API with the same admin the suite already uses. Nothing here touches app code, CSS or an assertion.
// Every step is idempotent, because the suite can run more than once against one database: a row is created only when
// a row of that name is not already there.

const H = { 'X-GHOST-Request': '1' }

/** A bearer token for seeding, from the same seeded admin the suite logs in with. */
async function adminHeaders(api: APIRequestContext): Promise<Record<string, string>> {
  const r = await api.post(`${API}/api/auth/login`, { data: { username: 'e2e_admin', password: pw }, headers: H })
  expect(r.status(), 'admin login for the audit seed').toBeLessThan(300)
  return { Authorization: `Bearer ${(await r.json()).accessToken as string}`, ...H }
}

// name, category, unit, price, low-stock threshold. A zero threshold keeps a row to one badge; a positive one adds
// the low stock badge, which is the state that wraps the row.
const PRODUCTS: [string, string, string, number, number][] = [
  ['بيبسي', 'مشروبات', 'زجاجة', 15, 0],
  ['كوكاكولا', 'مشروبات', 'زجاجة', 15, 12],
  ['شاي', 'مشروبات', 'كوب', 10, 0],
  ['قهوة تركي', 'مشروبات', 'كوب', 15, 0],
  ['موهيتو', 'مشروبات', 'كوب', 35, 0],
  ['ريد بول', 'مشروبات', 'زجاجة', 40, 6],
  ['شيبسي', 'سناكس', 'كيس', 10, 0],
  ['بسكويت أوريو', 'سناكس', 'علبة', 20, 10],
  ['إندومي', 'إندومي', 'كيس', 18, 0],
  ['إندومي بالجبنة', 'إندومي', 'كيس', 25, 20],
  ['كيك شوكولاتة', 'حلويات', 'قطعة', 30, 0],
  ['آيس كريم', 'حلويات', 'قطعة', 12, 0],
]

// name, category, single rate, multi rate, movie rate
const DEVICES: [string, string, number, number, number?][] = [
  ['جهاز 1', 'عادي', 30, 40],
  ['جهاز 2', 'عادي', 30, 40],
  ['جهاز 3', 'عادي', 30, 40],
  ['غرفة 1', 'غرفة', 45, 60, 50],
  ['غرفة 2', 'غرفة', 45, 60],
  ['VIP 1', 'VIP', 50, 60],
  ['VIP 2', 'VIP', 50, 60],
]

// supplier, invoice reference, notes, [product name, quantity, unit cost]
const RECEIPTS: [string | null, string | null, string | null, [string, number, number][]][] = [
  ['شركة البيبسي', 'INV-8841', null, [['بيبسي', 48, 9.5], ['كوكاكولا', 24, 8.2]]],
  ['سوق الجملة', null, 'دفعة سناكس', [['شيبسي', 60, 6], ['بسكويت أوريو', 24, 10.8]]],
  ['مورد الإندومي', 'IND-221', null, [['إندومي', 80, 6], ['إندومي بالجبنة', 40, 9]]],
  [null, null, 'رصيد افتتاحي', [['شاي', 100, 2.5], ['قهوة تركي', 80, 3], ['موهيتو', 40, 19]]],
]

export async function seedAuditData(api: APIRequestContext): Promise<void> {
  const admin = await adminHeaders(api)

  // Products: only the names that are missing.
  const before = await (await api.get(`${API}/api/products?includeIngredients=true`, { headers: admin })).json() as { name: string }[]
  const have = new Set(before.map((p) => p.name))
  for (const [name, category, unit, salePrice, minStock] of PRODUCTS) {
    if (have.has(name)) continue
    const made = await api.post(`${API}/api/products`, { headers: admin, data: { name, category, unit, salePrice, minStock, trackStock: true } })
    expect(made.status(), `create product ${name}`).toBeLessThan(300)
  }

  // Devices: only the names that are missing. One is switched off so the screen shows a stopped row too.
  const devices = await (await api.get(`${API}/api/devices`, { headers: admin })).json() as { id: string; name: string; isActive: boolean }[]
  const deviceNames = new Set(devices.map((d) => d.name))
  for (const [name, category, single, multi, movie] of DEVICES) {
    if (deviceNames.has(name)) continue
    const rates = [{ playType: 'Single', hourlyRate: single }, { playType: 'Multi', hourlyRate: multi }]
    if (movie) rates.push({ playType: 'Movie', hourlyRate: movie })
    const made = await api.post(`${API}/api/devices`, { headers: admin, data: { name, category, rates } })
    expect(made.status(), `create device ${name}`).toBeLessThan(300)
  }
  const after = await (await api.get(`${API}/api/devices`, { headers: admin })).json() as { id: string; name: string; isActive: boolean }[]
  const stopped = after.find((d) => d.name === 'VIP 2' && d.isActive)
  if (stopped) await api.post(`${API}/api/devices/${stopped.id}/deactivate`, { headers: admin })

  // Receipts need an open shift, and only one set of them: the opening balance line is the marker.
  const receipts = await (await api.get(`${API}/api/stock-receipts`, { headers: admin })).json() as { notes: string | null }[]
  if (receipts.some((r) => r.notes === 'رصيد افتتاحي')) return

  let openShift = (await (await api.get(`${API}/api/shifts?status=Open&pageSize=20`, { headers: admin })).json()).items?.[0] as { id: string } | undefined
  if (!openShift) {
    const currentDay = await (await api.get(`${API}/api/business-days/current`, { headers: admin })).json() as { businessDayId: string } | null
    const day = currentDay ?? await (await api.post(`${API}/api/business-days`, { headers: admin, data: { businessDate: new Date().toISOString().slice(0, 10) } })).json() as { businessDayId: string }
    const users = await (await api.get(`${API}/api/users?pageSize=100`, { headers: admin })).json() as { items: { id: string; roles?: string[] }[] }
    const staff = users.items.find((u) => (u.roles ?? []).includes('Staff')) ?? users.items[0]
    const opened = await api.post(`${API}/api/business-days/${day.businessDayId}/shifts`, { headers: admin, data: { staffUserId: staff.id, openingCash: 1100 } })
    expect(opened.status(), 'open a shift for the receipts').toBeLessThan(300)
    openShift = { id: ((await opened.json()) as { shiftId: string }).shiftId }
  }

  const catalog = await (await api.get(`${API}/api/products?includeIngredients=true`, { headers: admin })).json() as { id: string; name: string }[]
  const idOf = new Map(catalog.map((p) => [p.name, p.id]))
  // No receipt here moves money. The three deliveries are credit purchases and the last line is the opening balance,
  // and neither takes cash out of the drawer: only a cash purchase does, and the domain refuses one the drawer cannot
  // cover ("The drawer does not hold enough cash for this movement"). A fixture that raises stock has no business
  // betting on a drawer balance it never reads. Stock is all the photographs need.
  for (let i = 0; i < RECEIPTS.length; i++) {
    const [supplierName, invoiceReference, notes, lines] = RECEIPTS[i]
    const items = lines.map(([name, quantity, unitCost]) => ({ productId: idOf.get(name), quantity, unitCost }))
    expect(items.every((l) => l.productId), `every receipt line has a product (${supplierName ?? notes})`).toBe(true)
    const isOpening = notes === 'رصيد افتتاحي'
    const made = await api.post(`${API}/api/stock-receipts`, {
      headers: admin,
      data: {
        shiftId: openShift.id, supplierName, invoiceReference, notes, items,
        idempotencyKey: `a0000000-0000-4000-8000-00000000000${i}`,
        // A credit purchase is owed to a named supplier and an opening balance is the owner's own count: neither is cash.
        onCredit: !isOpening,
        isOpening,
      },
    })
    // The server's own words, not just the status: a refusal here names its rule, and a blind 400 costs a full run.
    expect(made.status(), `create receipt ${supplierName ?? notes}: ${await made.text()}`).toBeLessThan(300)
  }
}
