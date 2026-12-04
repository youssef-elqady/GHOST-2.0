import { test } from 'node:test'
import assert from 'node:assert/strict'
import { SETTING_LABELS, settingLabel, hasArabic } from '../lib/setting-labels.ts'

// Reviewer #2, 4 Dec 2026: some settings showed their English key on the Arabic settings screen. These tests keep every
// key the server accepts named in Arabic, and keep an unknown key from reaching the screen as raw English.

// Mirrors GHOST.Application/Settings/SettingsCatalog.cs. A new setting there needs a name here and a line in this list.
const CATALOG_KEYS = [
  'Sessions:CancelWindowSeconds',
  'Alerts:WithdrawalAmount',
  'Alerts:CashShortageAmount',
  'Alerts:DiscountPercent',
  'Alerts:CancellationsPerShift',
  'Alerts:StocktakeLossValue',
  'Alerts:PausedSessionMinutes',
  'Sales:MaxProductDiscountPercent',
  'Sales:MaxGamingDiscountPercent',
  'Sales:AllowZeroTotalInvoice',
  'Sales:AllowStaffDiscount',
]

test('every setting the server accepts has an Arabic name and explanation', () => {
  const missing = CATALOG_KEYS.filter((k) => !SETTING_LABELS[k])
  assert.deepEqual(missing, [], `settings with no Arabic name: ${missing.join(', ')}`)
  for (const key of CATALOG_KEYS) {
    const [name, hint] = SETTING_LABELS[key]
    assert.ok(hasArabic(name), `${key} name is not Arabic: ${name}`)
    assert.ok(hasArabic(hint), `${key} explanation is not Arabic: ${hint}`)
    assert.ok(!name.includes(':'), `${key} name still looks like a key: ${name}`)
  }
})

test('the label map has no key the server would reject', () => {
  const extra = Object.keys(SETTING_LABELS).filter((k) => !CATALOG_KEYS.includes(k))
  assert.deepEqual(extra, [], `labels for settings the server does not accept: ${extra.join(', ')}`)
})

test('an unknown key never reaches the screen as a raw key', () => {
  const [name, hint] = settingLabel('Something:NewSetting')
  assert.ok(hasArabic(name))
  assert.ok(!name.includes(':') && !name.includes('Something'))
  assert.ok(hasArabic(hint))
})

test('a known key returns its own name', () => {
  assert.equal(settingLabel('Sales:AllowStaffDiscount')[0], 'السماح للموظف بالخصم')
})
