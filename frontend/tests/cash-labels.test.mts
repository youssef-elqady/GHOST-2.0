import test from 'node:test'
import assert from 'node:assert/strict'
import { cashCategoryLabel, cashReasonLabel } from '../lib/labels.ts'

test('cash categories never show English enum names', () => {
  for (const c of ['Debt', 'Refund', 'Sale', 'StockPurchase', 'StockPurchaseReversal', 'WorkerWithdrawal', 'WorkerWithdrawalReversal', 'Advance', 'Other']) {
    assert.match(cashCategoryLabel(c), /^[\u0600-\u06FF ]+$/, c)
  }
  assert.equal(cashCategoryLabel(null), '—')
})

test('cash reasons are Arabic and keep invoice numbers', () => {
  assert.equal(cashReasonLabel('Stock receipt'), 'إيصال مخزون')
  assert.equal(cashReasonLabel('Sale GS-2026-00003'), 'بيع GS-2026-00003')
  assert.equal(cashReasonLabel('Refund of GS-2026-00003: خطأ'), 'استرداد GS-2026-00003: خطأ')
  assert.equal(cashReasonLabel('Receipt rejected: سعر'), 'رفض إيصال: سعر')
  assert.equal(cashReasonLabel(null), '—')
})

import { backupStatusLabel, backupTypeLabel } from '../lib/labels.ts'
test('backup type and status are Arabic', () => {
  for (const t of ['Manual', 'Scheduled', 'ShiftClose']) assert.match(backupTypeLabel(t), /[\u0600-\u06FF]/)
  for (const s of ['Succeeded', 'Failed']) assert.match(backupStatusLabel(s), /[\u0600-\u06FF]/)
})
