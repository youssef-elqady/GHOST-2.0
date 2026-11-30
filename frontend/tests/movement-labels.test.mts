import test from 'node:test'
import assert from 'node:assert/strict'
import { stockMovementLabel } from '../lib/labels.ts'
test('inventory movement types have Arabic labels', () => {
 for (const type of ['Purchase','Sale','SaleReturn','Waste','Expired','RecipeConsumption','StocktakeAdjustment','ManualAdjustment','PurchaseReversal','IntakeCorrection','StaffConsumption','StaffConsumptionReversal']) {
  assert.match(stockMovementLabel(type), /[\u0600-\u06ff]/)
 }
 assert.equal(stockMovementLabel('Unknown'), 'حركة مخزون')
})
