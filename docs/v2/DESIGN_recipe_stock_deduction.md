# DESIGN: recipes and automatic ingredient stock deduction

STATUS: DESIGN ONLY. No code, no migration, no SQL. Written against git HEAD 1b147af6dda5a1f5e685013d857d84993a37e5d2 (branch wip/v2-features, local).
Evidence level: everything under "What exists today" was read in the code at that HEAD (exists in code, not executed here). Everything else is a proposal.
Gate: design -> his approval -> implement -> tests. Any migration or SQL needs his per-step approval, scratch DBs only.

## 1. Goal (his words, 2 Dec 2:33 and 2:34 PM)
- When a drink is sold, the ingredients it uses are taken out of stock automatically.
- The admin sees, for every raw ingredient (milk, sugar, syrup...), how much came in, how much was used and in which drinks.
- The admin sees, per drink, whether it makes money (cost vs sale price).
- Nothing is taken when someone just opens the preparation screen.

## 2. What exists today (read in code at HEAD)
- `Product` already holds `StockQuantity`, `AvgCost` (weighted average), `TrackStock`, `MinStock/WarningStock`, `Unit`. Stock moves only through `Product.ApplyMovement(...)`, which writes an append-only `StockMovement` (the DB blocks UPDATE/DELETE per the entity comment).
- `StockMovementType.RecipeConsumption = 6` already exists in the enum and in the Arabic label map ("استهلاك مكونات"). It is an OUTBOUND type today (`IsInbound` lists only Purchase, SaleReturn, StaffConsumptionReversal). There is no inbound reversal type for it.
- `ApplyMovement` refuses a result below zero ("Insufficient stock"), quantity must be > 0 with at most 3 decimals, a reason is mandatory.
- A sale deducts product stock in `Sale.cs` (the `StockMovementType.Sale` call) and `RefundAll(..., returnToStock, ...)` adds `SaleReturn` movements when the admin chooses to return to stock. `Sale` and `StockReceipt` carry an `IdempotencyKey`.
- Stock intake (staff and admin), stocktake, waste/expired, alerts for low stock all exist and work on `Product`.
- Session items check stock in `SessionItemsHandler` ("Not enough stock for this product"). WHERE session items deduct (at add or at checkout) must be confirmed in a read-only spike before implementation. The design below deducts at the same moment the product's own stock deducts today, so both behave the same.

## 3. Data model (proposal)
Principle: reuse the stock machinery that already works. An ingredient is a `Product` row that is not for sale.

### 3.1 Ingredients = Products with a kind
- `Product.Kind`: Sellable (default, all existing rows), Ingredient, AddOn.
- Ingredient rows: `TrackStock = true`, never shown in POS, never sold. They use the existing receipts, stocktake, waste, alerts and movements unchanged.
- `Product.BaseUnit` (enum): Gram, Milliliter, Piece. Stock for ingredients is ALWAYS stored in the base unit (3 decimals, matching the existing rule).
- Purchase unit conversion on the ingredient: `PurchaseUnitName` (e.g. "كيلو", "لتر", "علبة 250 مل"), `PurchaseUnitToBase` (1000, 1000, 250) and optional `YieldPercent` (default 100). Stock intake screens accept the purchase unit and convert once, at entry. Example: 1 kg of mango bought, yield 60% of the weight is usable pulp, so the stock goes up by 600 g.
- No automatic gram<->ml conversion (no density guessing). A recipe line must use the ingredient's base unit. The server refuses a mismatch.
- Cost precision: ingredient cost per base unit is tiny (sugar about 0.0355 EGP per gram). Costs must be kept with 6 decimals and rounded to the piaster only when shown or summed for a report. Today's `AvgCost` precision must be checked first (open technical item T1). If it is 2 decimals, ingredients need a wider column. This is why a migration would be needed.

### 3.2 Recipe tables
- `Recipe`: `Id`, `ProductId` (the drink or add-on), `Version` (int), `Status` (Draft / Approved / Suspended, matching his section 12 item 10), `CupsPerBatchMax` (display only, his item 15), `Notes`, `CreatedById`, `CreatedAt`. One Approved version per product at a time. Unique (ProductId, Version).
- `RecipeIngredient`: `RecipeId`, `IngredientProductId`, `Quantity` (base unit, positive, 3 dp), `IsOptional`, `SortOrder`.
- `RecipeStep`: `RecipeId`, `Position`, `Text` (the simple Egyptian Arabic steps from the menu file).
- Editing an Approved recipe creates a NEW version. Old versions are never changed, because sale rows point to them.
- Add-ons: a `Product` with `Kind = AddOn`, its own price and its own recipe. On a sale line they are stored as `SaleItemAddOn(SaleItemId, AddOnProductId, Quantity, UnitPrice)`.

### 3.3 Consumption record (the key table for the reports)
`SaleItemConsumption` (immutable, never updated or deleted, same spirit as `StockMovement`):
`Id`, `SaleItemId` (or session item id, see 4), `AddOnId?`, `IngredientProductId`, `RecipeId`, `RecipeVersion`, `Quantity` (base unit, already x cups), `UnitCostAtSale` (6 dp, the ingredient's weighted average at that moment), `LineCost`, `StockMovementId`, `BusinessDate` (Cairo day), `Kind` (Consume / Reverse), `ReversesId?`, `CreatedAt`.
This one row says: this sale used this much of this ingredient, in this drink, at this cost. Everything in the reports is a sum over it. It also freezes the recipe and cost the sale really used, so changing a recipe or a price later never rewrites history.

## 4. When deduction happens
- ONLY inside the same database transaction that records the confirmed sale line, at the same place where the product's own stock is deducted today. Never on opening a screen, never on "preparation view", never on a draft.
- Per line: for each ingredient of the Approved recipe (plus chosen optional ingredients, plus each add-on's recipe) quantity x cups. Exactly one `StockMovement` (type RecipeConsumption) per ingredient per line, linked by SourceType = "SaleItem", SourceId = line id, and one `SaleItemConsumption` row.
- Packaged products (Pepsi, Red Bull...) have no recipe and keep the current direct deduction. A drink without an Approved recipe sells normally with no ingredient deduction, and appears in a "sold without recipe" admin list so nothing is silently missed.
- Cutover: deduction starts from a go-live moment chosen by the admin, after he has counted the opening ingredient stock through the existing stocktake. No backfill (there is no real data, standing decision).

## 5. Idempotency (never deduct twice)
- Checkout already has the sale `IdempotencyKey`. A replayed checkout returns the existing sale and runs no new deduction.
- Deduction rows are protected by unique indexes, not only by code: unique (SourceType, SourceId, IngredientProductId, Kind, ReversesId) on `SaleItemConsumption`, so even two parallel requests cannot create the same deduction twice.
- Key shape for movements: "recipe:{saleItemId}:{ingredientId}:consume" and "recipe:{saleItemId}:{ingredientId}:reverse:{refundId}".
- Concurrency: two cashiers using the same ingredient at once must not lose an update. The existing `Product` stock update path must be checked for a concurrency token (open technical item T2). If there is none, a row-version column on ingredient products is needed. This is a go/no-go item for implementation.

## 6. Cancel, remove and refund
Rule: a reversal always uses the SNAPSHOT (quantity and cost stored in `SaleItemConsumption`), never today's recipe or today's cost.
- Line removed or sale cancelled BEFORE the drink was made: reverse all its consumption rows (new inbound type `RecipeConsumptionReversal`, to be added to the enum, `IsInbound`, the Arabic label and the guard tests).
- Refund AFTER the drink was made: the milk is gone. Proposed default: money is refunded, ingredients are NOT returned, and the consumption stays (it was really used). The admin can tick "not prepared, return ingredients" which triggers the full reversal. This mirrors the existing `returnToStock` choice on `RefundAll`.
- Partial refund: by line, and by cups on a line (reverse the proportional quantity, rounded to 3 dp, the last cup takes the remainder so the sum is exact).
- Each reversal is its own immutable row with `ReversesId`. A line cannot be reversed more than the quantity consumed (checked by the server and by a unique/sum guard).
- Audit rows are never deleted (existing AuditLog), and every recipe change/approve/suspend writes one. Any new server message or audit action needs the Arabic rule and label, because the two existing guard tests force that.

## 7. Partial stock (ingredient not enough)
Options:
- A. Block the sale (what a normal product does today). Risk: a customer waits and the cashier loses a sale because the count in the system is wrong.
- B. Allow the sale and let the ingredient go negative, record it, warn the admin. 
- C. Allow, but show the cashier a warning that this ingredient is low.
Proposal: B plus C for ingredients only. A drink is never blocked by an ingredient shortage. The negative balance is real information ("we used more than we recorded"), it appears as an alert and in the report, and the next stocktake fixes it. Today `ApplyMovement` refuses negatives for every type, so this needs a narrow exception for RecipeConsumption on Ingredient rows. Packaged products keep blocking (they are physical units that are counted at the counter).
Cost when the balance is zero or negative: use the last known `AvgCost` (never zero).

## 8. Units and quantities
- Recipe quantities are per cup. The POS multiplies by cups. Mixing time is never multiplied (his rule). Batch splitting by blender capacity is only a display on the preparation screen (`CupsPerBatchMax`), it does not change what is deducted.
- 3 decimal places per movement (existing rule). Multiplication is exact decimal, no rounding until a report sums.
- Spoons: shown as help text only after the admin calibrates a level spoon on a scale (his note). The deduction always uses grams or ml.
- Sugar level and size changes (سادة / مظبوط / زيادة, small/large) are NOT in the first version (single recipe per drink). A "sugar level" option can scale only the sugar line later.

## 9. Cost of an ingredient (how a purchase price enters)
Options:
1. Weighted average (already implemented in `Product.ApplyMovement`). Smooth, reacts slowly. 
2. Latest purchase price. Shows today's reality, but one odd invoice swings the margin of every drink.
3. FIFO batches. Most exact, most complex (needs batch tracking). Not proposed.
Proposal: use weighted average for the sale-time snapshot (it is already there and is what accounting expects), and ALSO show "replacement cost" (latest purchase price) in the margin report so the admin can see when prices rose and a drink should be re-priced. Business question 1 below.
The purchase price per purchase unit is entered by the admin only. Staff intake keeps entering quantity only (as today: no price).

## 10. Admin reports (admin only, staff never see costs, stock value or drawer amounts)
All periods use Cairo business days (the same boundary the rest of the system uses).
1. Ingredient consumption: for a period and an ingredient: opening, purchased, used by recipes, waste/expired/adjustments, closing, and "difference vs last count". Expand an ingredient to see the drinks that used it: drink, cups, quantity, share %, cost. Expand a drink to see the sale lines. (Collapsed rows with an expand arrow, same admin style.)
2. Drink margin: per drink and period: cups sold, sales amount, ingredient cost (sum of the snapshots), margin in EGP and %, plus "cost today" (current weighted average) and "cost at replacement price". Sorted by lowest margin so the admin sees the problem drinks first. Add-ons are shown inside the drink and also as their own rows.
3. Ingredient list: current stock, days of cover from the last 14 days of use, low/negative flags.
4. Quality lists: drinks sold without a recipe, ingredients with negative stock, recipes using an ingredient with no purchase price yet.
Money rule: analytics revenue is cash actually collected (his standing rule). The margin report needs an agreed meaning for debts, discounts and special prices (question 6).
Query shape: sums over `SaleItemConsumption` grouped by (BusinessDate, IngredientId) and (BusinessDate, ProductId). Indexes on those two pairs.

## 11. How his section 12 POS rules map onto this
| Section 12 item | Where it lives |
|---|---|
| 1 name AR/EN | Product.Name + new NameEn |
| 2 category | existing sections and categories |
| 3 image | existing ProductImage |
| 4 sale price | existing, admin only |
| 5 cup size | not in v1 (one recipe per drink) |
| 6-7 ingredients, quantities, unit | RecipeIngredient, base unit |
| 8 steps | RecipeStep |
| 9 add-ons | AddOn products, SaleItemAddOn |
| 10 status draft/approved/suspended | Recipe.Status; only Approved deducts and is shown to staff |
| 11 recipe cost | computed from current weighted averages |
| 12 margin | computed, admin only |
| 13 linked stock items | RecipeIngredient -> ingredient Products |
| 14 rounding and multiplication | per cup x cups, 3 dp, section 8 |
| 15 max batch size | Recipe.CupsPerBatchMax, display only |
| Behaviour: 1, 3, 5 cups show totals | preparation view multiplies quantities |
| Behaviour: no deduct on opening | section 4 |
| Behaviour: deduct once | sections 4 and 5 |
| Behaviour: cancel/refund without double deduct | section 6 |

## 12. Permissions (consistent with v2)
- Admin only: create/edit/approve/suspend recipes, add ingredients and add-ons, enter purchase prices, see costs and reports.
- Product creation stays Staff + Admin (his decision of 2 Dec 3:03 PM, reversing the 2:31 PM admin-only idea; matches the current code, `ProductsController.Create = S`). Because staff can add products, the admin must see who added each one, when, and with what quantity and price (audit gap check in progress). Drinks/menu products are separate from supply/invoice stock-in lines.
- Staff: see approved recipe steps and quantities for a drink (no cost), record sales. Everything else unchanged.

## 13. Tests required before anything is called done
- Domain unit tests: consumption quantity for 1, 3, 5 cups; optional ingredients; add-ons; reversal exactness; partial refund remainder; replayed checkout makes no second deduction; negative-stock exception only for ingredients.
- Golden vectors for recipe cost and consumption, computed independently (Python Decimal), same approach as `golden-vectors-salary.json`.
- SQL Server tests on a scratch DB named `GHOST_SCRATCH_<digits>`: unique indexes, parallel checkouts on the same ingredient, migration up/down. NOT possible in my environment (no SQL Server), so this needs his machine and his per-step approval.
- e2e: sell a drink, see consumption, refund, see reversal; staff cannot see costs.
- Reporting labels: backend = "exists in code" until a test has run; "worked" only after API + SQL Server + UI.

## 14. Phasing and honest size (estimates, not measured)
- Phase 1: ingredients as products, purchase-unit conversion, recipes and steps shown to staff, no deduction. Low risk, no accounting effect.
- Phase 2: deduction, idempotency, reversal, negative-stock rule, concurrency. This is the accounting-risk part. Rough estimate 3 to 5 working days with the tests above. 
- Phase 3: reports 1 to 4. Rough estimate 2 to 3 days.
- Phase 4: sizes and sugar levels.
The earlier statement stands: this is the biggest accounting piece. If it must be inside the first handover, delivery moves. If only Phase 1 ships first, nothing in the money logic changes.

## 15. Open technical items (found while writing, not yet checked)
T1. Precision of `Product.AvgCost` and receipt unit cost columns (needs 6 dp for ingredients).
T2. Concurrency token on stock updates.
T3. Where session items deduct (add vs checkout) and how removal from a running session reverses.
T4. How `SaleReturn` sets the unit cost on return, so the reversal follows the same convention.
T5. Whether the menu import (menu-import-draft-v3) should create ingredient products too (needs his decision, see question 9).

## 16. Questions for him (simple Arabic)
1. تكلفة الخامة: نحسبها بمتوسط اللي اشتريته (ثابت وهادي)، ولا بآخر سعر شراء (بيبيّن الغلا فورًا)؟ اقتراحي: المتوسط في الحساب، وآخر سعر يظهر جنبه للمقارنة.
2. لو خامة خلصت في السيستم (مثلا اللبن) والزبون طلب مشروب: نمنع البيع، ولا نبيع والسيستم يسجّل ان اللبن بقى بالسالب ويبلغ الادمن؟ اقتراحي: نبيع ونبلّغ.
3. لو مشروب اتعمل واتسجل وبعدين اتلغى او اتعمل له استرجاع: الخامات ترجع المخزون (لو لسه ماتعملش) ولا تتحسب مستهلكة (لو اتعمل)؟ اقتراحي: الافتراضي مستهلكة، والادمن يختار "لسه ماتعملش" فترجع.
4. مشروب مفيش له وصفة معتمدة: يتباع عادي من غير خصم، وفي قايمة للادمن تقوله ده اتباع من غير وصفة. موافق؟
5. الفاكهة بتتشتري بالكيلو بقشرها، والوصفة بالجرام صافي (مانجو 200 جم لب). نحط نسبة "الصافي" لكل فاكهة (مثلا مانجو 60%) عشان الخصم يبقى صح؟ ولو لأ هنعتمد على جرد.
6. تقرير الربح: الايراد يتحسب ازاي لو الفاتورة فيها خصم او دين او سعر خاص؟ (قاعدتك: الايراد = اللي اتحصّل فعلا.)
7. مين بيسجل سعر شراء الخامة؟ الموظف يسجّل الكمية والمبلغ اللي دفعه وقت الشراء. الأدمن بس هو اللي يعدّل سعر المرجع بعد كده (قرار اتاخد 2 ديسمبر).
8. قبل ما الخصم يشتغل لازم الادمن يجرد كل الخامات (جرد افتتاحي). موافق نبدأ الخصم من تاريخ بعد الجرد، من غير حساب اي حاجة قبله؟
9. الخامات نفسها (لبن، سكر، سيرب...) هتتضاف كمنتجات "خامة" بمعرفة الادمن. نجهز لك قايمة الخامات من المنيو الجديد للمراجعة؟
10. الاحجام (صغير / كبير) ومستوى السكر (سادة / مظبوط / زيادة): في الاصدار الاول ولا بعده؟ اقتراحي بعده.
11. الكميات في الدليل (خصوصا الفانيليا والسحلب والشوكولاتة) تقديرية لحد ما تتعاير. نعتمد الارقام دي كبداية والادمن يعدّلها؟
12. تسليم النسخة الاولى: نسلّم بالوصفات كنص بس (المرحلة 1) وبعدها نضيف الخصم بعد الاختبار، ولا نستنى الخصم كله؟ (قرارك، والتسليم هيتأخر لو استنينا.)

## 13. Ingredient purchases and stock alerts, minimal UI (design only, approved with "no clutter", Dec 2)
- One entry point: the ingredients page (الخامات). Staff taps an ingredient, enters quantity, amount paid, and picks آجل or نقدي. It is always stock intake, never a generic expense. The drawer-withdrawal screen gets NO extra option.
- آجل: supplier name and invoice number required; books a supplier payable (exists in code: OnCredit receipt, supplier balance page). Nothing leaves the drawer.
- نقدي: comes out of the drawer (exists in code for Admin only). For staff it needs a decision: today the API forces credit for staff. Not changed without his OK.
- Stock alerts: one small list, shown only when something is below zero: ingredient name, balance, one button "وارد" that opens the purchase form for that ingredient. Collapsed row, expand arrow, desktop only. Hidden when empty.
- Mis-recorded expense: Admin reverses the expense (exists), then records the intake.
- Ingredient price display (his Q1/Q7, Dec 2): on each ingredient row the admin sees BOTH the weighted-average cost and the last purchase price side by side (not only in the margin report). Admin-only edits the reference price. Needs a "last purchase price" value, taken from the latest stock receipt line (not stored on the product today: new read, design only).

## 14. Drink-margin report: revenue basis (his decision, Dec 2, design only)
- Revenue and profit = cash actually collected (sale paid in cash/card, plus debt payments when collected). Discounted sale counts at the discounted price; special-price sale counts at the special price; debt counts when collected. Ingredient cost counts at the sale.
- The report also shows: (1) uncollected debts, total still out; (2) for the chosen period, the number of discount operations and which cashier made each (Sale has DiscountAmount, DiscountReason, DiscountApprovedById; the cashier is the sale's staff user. Exists in data, not yet in any report).
- Not built. The existing profit report keeps its current definition until he decides to change it.

## 15. Admin: categories, products in a category, ingredients and recipes (his request Dec 2, design only, nothing built)
Goal: simple. Admin creates a drink, adds its components from the ingredient list with quantity + unit, saves. From then on every sale deducts those components and the margin analytics use them.
Screens (admin, collapsed rows with an expand arrow, desktop only):
1. التصنيفات: list of the tiles (name, icon, product count). Add, rename, hide, delete (delete only when empty; a non-empty one asks to move or hide). Icon picked from a fixed set.
2. Inside a category: "إضافة مشروب" form (name, price later by admin rule, category preselected).
3. الخامات: add ingredient (name, unit: جم / مل / قطعة, opening quantity optional, reference price). Optional "داخلة في مشروب" picker right in the same form: choose a drink, quantity, unit; it creates the recipe line.
4. Drink page, "المكونات": rows of ingredient + quantity (unit shown from the ingredient), add / remove, a live cost line (uses the weighted average cost). Save.
Data needed (NOT existing today, needs migration approval per step): Categories (name, icon key, sort, hidden), Recipe lines (ProductId, IngredientId, quantity), and an ingredient flag on stock items. Stock deduction at sale uses the existing RecipeConsumption movement type. Sale.cs is the money path, so the deduction goes behind tests on SQL Server before he relies on it.

## 16. Refunds and ingredients (decided by the owner, 2 Dec 2026)

A refunded sale does NOT return recipe ingredients to stock. Ingredients already consumed for a sale are waste ("هالك"). The refund returns the money (and the product stock only where the existing refund rule says so for stocked products); it never writes a reverse RecipeConsumption movement. This is the behaviour in code at eb20acb: no change was needed. A test that a refund leaves ingredient stock untouched is not written yet (needs the sale handler with recipe fakes or SQL Server).
