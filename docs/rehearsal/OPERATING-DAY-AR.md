# يوم تشغيل كامل كاختبار — خطة التنفيذ
الحالة: **مكتوب، ما اشتغلش.** مفيش SQL Server ولا API شغال على جهاز التنفيذ، فالأرقام تحت هي المتوقع من الكود مش مقاسة.

## فين يتشغّل
على جهاز فيه SQL Server و الـAPI (جهازه أو scratch على السيرفر). الترتيب كله عبر الـAPI (`http://localhost:5153`) بنفس الهيدر `X-GHOST-Request: 1` وبـBearer token.

## الخطوات، وكل خطوة بنفس ترتيبه
| # | الخطوة | النداء | الرقم اللي يتسجل قبل | الرقم اللي يتسجل بعد | العلاقة اللي لازم تتحقق |
|---|---|---|---|---|---|
| 1 | فتح يوم عمل | `POST /api/business-days` | — | `businessDate` | يوم واحد مفتوح |
| 2 | فتح شيفت بمبلغ افتتاحي | `POST /api/business-days/{id}/shifts` بجسم `{ staffUserId, openingCash }` | `GET /api/shifts/expected-opening` | `GET /api/shifts/current` → `expectedCash` | `expectedCash = openingCash` |
| 3 | بدء جلسة على جهاز | `POST /api/sessions` (deviceId + playType) | `GET /api/sessions/active` = 0 | = 1 | جلسة واحدة مفتوحة |
| 4 | بيع منتجات كافيه | `POST /api/sales/checkout` بجسم فيه `shiftId`, `lines`, `idempotencyKey` | `GET /api/shifts/current`.expectedCash | بعد البيع | `expectedCash` زاد بقيمة الفاتورة نقدًا، وعدد الفواتير +1 |
| 5 | إيقاف الجلسة واستئنافها | `POST /api/sessions/{id}/pause` ثم `/resume` | مدة الجلسة المحسوبة | بعد الاستئناف | الوقت الموقوف مش داخل في المحاسبة |
| 6 | إنهاء الجلسة وفوترتها | `POST /api/sessions/{id}/complete` ثم checkout فيه `sessionId` | عدد الفواتير | +1 | سطر gaming واحد، ومفيش سطر مكرر |
| 7 | تسجيل توريد مخزون | `POST /api/stock-receipts` (then `/approve` لو محتاج موافقة) | `GET /api/products/{id}` → stock | بعد التوريد | المخزون زاد بالكمية المستلمة، والدرج نقص بمبلغ التوريد **لو** دُفع من الدرج (الافتراضي آجل — لازم `onCredit`) |
| 8 | تسجيل مصروف | `POST /api/expenses` بند «مستلزمات» `source: Drawer` | `expectedCash` | بعد | `expectedCash` نقص بالمبلغ |
| 9 | سحب للعامل | `POST /api/worker-withdrawals` | رصيد العامل | بعد | السحب اتسجل، والرصيد نقص |
| 10 | عكس شيء قابل للعكس | `POST /api/expenses/{id}/reverse` بالسبب | `expectedCash` بعد الخطوة 8 | بعد العكس | رجع لنفس القيمة اللي قبل الخطوة 8، ومفيش صف اتمسح |
| 11 | إغلاق الشيفت بعدّ نقدي | `POST /api/shifts/{id}/close` بجسم فيه `actualCash` | `expectedCash` | `actualCash` والفرق | الفرق = المعدود − المتوقع، ولو صفر يبقى متوازن |
| 12 | قراءة التقارير | `GET /api/reports/dashboard?from=&to=` و`/api/reports/profit` | — | الإيراد، المصروفات، المسحوبات | الإيراد = مجموع الفواتير في الفترة، والمصروفات = صفوف المصروفات، والمسحوبات = السحوبات |

## الأرقام اللي لازم تتحفظ كدليل
- مبلغ الافتتاح، وقيمة كل فاتورة، ومبلغ المصروف، ومبلغ السحب، ومبلغ العكس، والمعدود، والفرق.
- عدد الصفوف في: `Sales`, `CashTransactions`, `ExpenseEntries`, `WorkerWithdrawals`, `StockMovements` قبل وبعد كل خطوة مالية.
- بعد الخطوة 11: `expectedCash` النهائي لازم يساوي صفر أو المبلغ المتبقي المعلن، والفرق مسجّل على الشيفت.

## اللي مش متأكد منه قبل التشغيل
- أجسام الطلبات بالحرف (أسماء الحقول) لازم تتنقل من الـcontroller قبل أول تشغيل؛ الخطوات اللي فيها `bodies` مكتوبة بالوصف مش بالحقل الحرفي.
- التوريد الافتراضي آجل؛ لو اتسجل نقدًا بياخد المبلغ كله من الدرج — ده سلوك مقصود ومكتوب في مكان تاني، ولازم الخطوة تحدد أي نوع عايزة.
- الخطوة 4 و6 محتاجين مفتاح idempotency مختلف لكل فاتورة.
