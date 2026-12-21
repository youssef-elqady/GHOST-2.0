import assert from 'node:assert/strict'
import test from 'node:test'
import { categoryToAdopt } from '../lib/products-panel.ts'

// Suppression 7 of 7, components/admin-products.tsx:96 (21 Dec 2026). The add-product form's category comes from the
// server's own catalogue. A category the form is holding that the catalogue does not have is replaced by the first real
// one, so a product is never created against a category the venue no longer has.

test('a category the server has is left exactly as the admin chose it', () => {
  assert.equal(categoryToAdopt('مشروبات غازية', ['مشروبات غازية', 'سناكس']), null)
})

test('a category the server does not have is replaced by the first real one', () => {
  assert.equal(categoryToAdopt('فئة قديمة', ['مشروبات غازية', 'سناكس']), 'مشروبات غازية')
})

test('an empty catalogue adopts nothing: the form keeps what it has', () => {
  assert.equal(categoryToAdopt('مشروبات غازية', []), null)
})

test('the replacement happens once, not on every render', () => {
  const options = ['مشروبات غازية', 'سناكس']
  const adopted = categoryToAdopt('فئة قديمة', options)
  assert.equal(adopted, 'مشروبات غازية')
  assert.equal(categoryToAdopt(adopted as string, options), null)
})
