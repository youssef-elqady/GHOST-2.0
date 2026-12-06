import { openShiftWithDrawer } from './support/helpers'
import { expect, test } from '@playwright/test'

// Audit rotation 5 (6 Dec 2026), gated: a special price that a later price cut leaves ABOVE the shelf price must never be
// charged. The special-price screen refuses a special price above the normal price when it is set, but nothing looked at
// it again when the normal price moved: shelf 100 with special 70, then the shelf is cut to 50, and a sale with the
// special box ticked charged 70 (more than everyone else) and recorded a negative "special price given", which the uses
// report summed as money given away.
//
// This spec proves the owner's rule on the real API: the special customer pays the shelf price, and the uses report
// never carries a negative difference. Tagged @closes-shift so it runs in the serial pass, which is fast; it closes
// nothing itself.
const pw = process.env.E2E_PASSWORD ?? ''
const API = 'http://localhost:5153'
const H = { 'X-GHOST-Request': '1' }

type SpecialRow = { productId: string; name: string; salePrice: number; specialPrice: number | null }
type SpecialUse = { saleId: string; invoiceNumber: string; total: number; difference: number }

test('@closes-shift a special price left above a cut shelf price charges the shelf price, never more', async ({ request }) => {
  test.setTimeout(180_000)
  const tok = async (u: string) => (await (await request.post(`${API}/api/auth/login`, { data: { username: u, password: pw }, headers: H })).json()).accessToken as string
  const A = { Authorization: `Bearer ${await tok('e2e_admin')}`, ...H }
  const S = { Authorization: `Bearer ${await tok('e2e_staff')}`, ...H }

  // A shift to sell in, opened on the cash the drawer really holds (the owner's rule refuses any other number).
  await request.post(`${API}/api/business-days`, { data: { businessDate: new Date().toISOString().slice(0, 10) }, headers: A })
  let cur = await request.get(`${API}/api/shifts/current`, { headers: S })
  if (cur.status() !== 200) {
    await openShiftWithDrawer(request, S, A)
    cur = await request.get(`${API}/api/shifts/current`, { headers: S })
  }
  expect(cur.status(), 'a shift is open to sell in').toBe(200)
  const shift = await cur.json() as { id: string }

  const unique = Date.now()
  // Shelf 100, stock on the shelf, a customer to be the beneficiary.
  const created = await request.post(`${API}/api/products`, {
    headers: A,
    data: { name: `سعر قديم ${unique}`, category: 'مشروبات', unit: 'قطعة', salePrice: 100 },
  })
  const createdBody = await created.text()
  expect(created.status(), `the product is created: ${createdBody}`).toBeLessThan(300)
  const prod = JSON.parse(createdBody) as { id: string }
  const receipt = await request.post(`${API}/api/stock-receipts`, {
    headers: S,
    data: { shiftId: shift.id, supplierName: 'مورد', idempotencyKey: `stale-r-${unique}`, items: [{ productId: prod.id, quantity: 10, unitCost: 10 }] },
  })
  expect(receipt.status(), `stock for the product: ${await receipt.text()}`).toBeLessThan(300)
  const customerRes = await request.post(`${API}/api/customers`, { headers: S, data: { name: `عميل ${unique}` } })
  expect(customerRes.status(), `the customer is created: ${await customerRes.text()}`).toBeLessThan(300)
  const customer = await customerRes.json() as { id: string }

  // Special 70 while the shelf is 100: accepted, because it is below the shelf.
  const setSpecial = await request.put(`${API}/api/special-prices/products/${prod.id}`, { headers: A, data: { specialPrice: 70 } })
  expect(setSpecial.status(), `a special price of 70 under a shelf of 100 is accepted: ${await setSpecial.text()}`).toBe(200)

  // The admin then cuts the shelf price to 50. The special price of 70 is now stale and ABOVE the shelf price.
  const cut = await request.put(`${API}/api/products/${prod.id}/price`, { headers: A, data: { price: 50, reason: 'تخفيض السعر — فحص السعر الخاص القديم' } })
  expect(cut.status(), `the shelf price is cut to 50: ${await cut.text()}`).toBeLessThan(300)

  // The stale number stays visible on the admin's list, beside the new shelf price: the owner must be able to see it.
  const list = await (await request.get(`${API}/api/special-prices`, { headers: A })).json() as { products: SpecialRow[] }
  const row = (list.products ?? []).find((p) => p.productId === prod.id)
  expect(row, 'the product is still on the special price list').toBeTruthy()
  expect(Number(row!.salePrice), 'the list carries the new shelf price').toBe(50)
  expect(Number(row!.specialPrice), 'the list still shows the stale special price').toBe(70)

  // The sale that used to go wrong: the special box is ticked and the beneficiary is named.
  const sold = await request.post(`${API}/api/sales/checkout`, {
    headers: S,
    data: { shiftId: shift.id, items: [{ productId: prod.id, quantity: 1 }], specialPrice: true, customerId: customer.id, idempotencyKey: `stale-s-${unique}` },
  })
  const soldBody = await sold.text()
  expect(sold.status(), `the special sale completes: ${soldBody}`).toBeLessThan(300)
  const sale = JSON.parse(soldBody) as { id: string; total: number; items: { unitPrice: number; lineTotal: number }[] }
  expect(Number(sale.total), 'the special customer is charged the shelf price 50, not the stale 70').toBe(50)
  expect(Number(sale.items[0]?.unitPrice), 'the invoice line carries 50').toBe(50)

  // The uses report: this sale is on it, with nothing given away, and no row anywhere records a negative difference.
  const uses = await (await request.get(`${API}/api/special-prices/uses`, { headers: A })).json() as { items: SpecialUse[] }
  const items = uses.items ?? []
  const mine = items.find((u) => u.saleId === sale.id)
  expect(mine, 'the special sale is on the uses report').toBeTruthy()
  expect(Number(mine!.difference), 'a sale at the shelf price gives nothing away').toBe(0)
  const negative = items.filter((u) => Number(u.difference) < 0).map((u) => `${u.invoiceNumber}: ${u.difference}`)
  expect(negative, 'no special use records a negative difference, which the report used to read as income').toEqual([])
})
