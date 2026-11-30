import test from 'node:test'
import assert from 'node:assert/strict'
import { readdirSync, readFileSync, statSync } from 'node:fs'
import { join } from 'node:path'
import { ALL_AUDIT_KEYS, auditActionLabel, entityTypeLabel } from '../lib/labels.ts'

const walk = (d: string): string[] =>
  readdirSync(d).flatMap((f) => {
    const p = join(d, f)
    if (/\/(bin|obj|Migrations)$/.test(p)) return []
    return statSync(p).isDirectory() ? walk(p) : p.endsWith('.cs') ? [p] : []
  })

test('every audit action written by the backend has an Arabic label', () => {
  const entities = ['Admin', 'Authentication', 'Backup', 'Product', 'Sale', 'Session', 'Setting', 'Shift', 'Stock', 'StockReceipt', 'Stocktake', 'System', 'User', 'StaffTask', 'Device', 'SupplierPayment', 'Expense', 'StaffConsumption', 'Debt', 'Supplier', 'Cash', 'BusinessDay']
  const found = new Set<string>()
  for (const f of walk('../backend/src')) {
    for (const m of readFileSync(f, 'utf8').matchAll(/"((?:[A-Z][A-Za-z]+)\.[A-Z][A-Za-z]+(?:\.[A-Z][A-Za-z]+)?)"/g)) {
      if (entities.includes(m[1].split('.')[0])) found.add(m[1])
    }
  }
  assert.ok(found.size > 20, 'scan found the backend actions')
  const missing = [...found].filter((a) => auditActionLabel(a) === a)
  assert.deepEqual(missing, [])
})

test('staff task, setting and backup entity types are in Arabic', () => {
  for (const t of ['StaffTask', 'SystemSetting', 'BackupRecord', 'ExpenseEntry', 'SupplierPayment', 'StaffConsumption', 'CustomerDebt', 'Device', 'Sale']) assert.notEqual(entityTypeLabel(t), t)
  assert.ok(ALL_AUDIT_KEYS.includes('StaffTask.Done'))
})
