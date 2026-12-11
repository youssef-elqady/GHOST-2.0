# تصميم ٣: مستحقاتك لما تدفع من جيبك

Approved by the owner on 11 Dec 2026 (design 3 of the three on the approval page). Implemented on `wip/v2-features`
in this branch's payables commits. Nothing here is applied to a real database: the migration is created and tested on
`GHOST_SCRATCH_*` / `GHOST_IT_*` / CI only.

## القاعدة

- المصروف المدفوع من بره الدرج مصروف على المكان زي ما هو، والمكان مدين لصاحبه بيه. المستحق سجل منفصل جنب المصروف،
  مربوط بيه، مش بديل عنه.
- السداد من الخزنة على نفس مسار التسوية الموجود: محكوم باللي في الخزنة، وممكن يكون جزئي.
- كل سداد بيقول الفلوس خرجت إزاي: حركة في درج الشيفت المفتوح، أو سحب من الخزنة والشيفت مقفول. واحد من الاتنين، مش الاتنين
  ولا ولا واحد.
- عكس المصروف المدفوع من بره بيلغي المستحق. لو اترد منه أي حاجة، العكس بيترفض وكتب مفيش: الفلوس اللي رجعت إيده مش
  هتترجع بعكس المصروف، والمستحق مينفعش ينزل تحت الصفر.
- تقرير واحد: دفعت كام، اترد كام، فاضل كام.

## الجداول (ترحيل `V2X_AdminPayables`)

`AdminPayables`

| العمود | النوع | ملاحظة |
| --- | --- | --- |
| Id | uniqueidentifier | المفتاح |
| Amount | decimal(18,2) | أكبر من صفر |
| SettledAmount | decimal(18,2) | `0 <= SettledAmount <= Amount` بقيد في قاعدة البيانات |
| Reason | nvarchar(500) | إلزامي: ملاحظة المصروف، أو بنده لو مفيش ملاحظة |
| ExpenseEntryId | uniqueidentifier NULL | المصروف اللي اتدفع من جيبه، فريد لكل مصروف |
| IncurredAt | datetimeoffset | يوم الدفع |
| CreatedById | uniqueidentifier | اللي اتدفع من جيبه |
| IdempotencyKey | nvarchar(64) NULL | فريد |
| RowVersion | rowversion | يمنع سدادين قارين نفس الرصيد إنهم يتحفظوا الاتنين |

`AdminPayableSettlements`

| العمود | النوع | ملاحظة |
| --- | --- | --- |
| Id | uniqueidentifier | المفتاح |
| PayableId | uniqueidentifier | المستحق اللي بيترد |
| Amount | decimal(18,2) | أكبر من صفر |
| CashTransactionId | uniqueidentifier NULL | حركة الدرج لما الشيفت مفتوح |
| DrawId | uniqueidentifier NULL | سحب الخزنة لما الشيفت مقفول |
| PaidAt | datetimeoffset | وقت الردّ |
| IdempotencyKey | nvarchar(64) NULL | فريد: الضغط مرتين بيسدد مرة |

قيد `CK_AdminPayableSettlements_Cash`: واحد من `CashTransactionId` أو `DrawId` بالظبط.

### إضافات على الجدولين اللي في صفحة الموافقة

- `SettledAmount` + `RowVersion` في `AdminPayables`: من غيرهم، سدادين في نفس اللحظة ممكن يعدّوا سقف المستحق. القيد في
  قاعدة البيانات هو اللي بيمنع، مش الحساب في الكود. نفس نمط `ManualDebts`.
- `IdempotencyKey` في `AdminPayableSettlements`: التصميم حط المفتاح على المستحق بس، والسداد هو اللي بيطلّع فلوس، فالمفتاح
  عليه هو اللي بيمنع دفع مرتين من ضغطة واحدة.
- مفيش عمود حالة: «مسدّد» و«ملغي» بيتقروا من الصفوف (`SettledAmount == Amount`، وعكس المصروف اللي في `ExpenseEntries`).

## الترحيل والرجوع

- `V2X_AdminPayables`: جدولين جداد بس، مفيش أي صف قديم بيتغير، ومفيش عمود على جدول قديم.
- الرجوع: مسح الجدولين. لو اتسجلت صفوف قبل الرجوع، تتمسح الأول وبعدين يترجع — وهيتقال قبل ما يحصل.
- الأثر: مفيش تغيير في الأسعار ولا الشيفتات ولا الدرج ولا أي بيانات قديمة. المستحقات بتبدأ من يوم الموافقة.

## الاختبارات

- `GHOST.Tests/Payables` — قواعد المستحق، السداد الجزئي، الرفض فوق المتبقي، الرفض فوق رصيد الخزنة، نفس المفتاح مرتين،
  المستحق اللي مصروفه اتعكس، والمسار كامل على قاعدة واحدة (مصروف من بره ← مستحق ← سداد ← عكس مرفوض).
- `GHOST.Tests/Reports/ShiftReportColumnsTests` — السداد بيتحسب في عمود التسويات، فأعمدة تقرير الشيفت لسه بترجع
  المتوقع من الدرج.
- `GHOST.SqlServer.Tests/AdminPayablesSqlServerTests` — نفس المسار على SQL Server، قيد `SettledAmount`، وسدادين في
  نفس اللحظة (بيتشغل في CI على قاعدة `GHOST_SCRATCH_*`/`GHOST_IT_*`).

## مفتوح (مش مبني هنا)

- عكس السداد نفسه (ترجيع الفلوس من الأدمن للخزنة): محتاج «دخل خزينة من غير شيفت» بتاع تصميم ١، وهو شغل مسار تاني.
  لحد ما يتبني، عكس مصروف اترد منه جزء بيترفض وبيقول السبب.
- السداد بيظهر في تصدير تقرير الشيفت جوّه عمود «التسويات» مش في عمود باسمه. عمود لوحده محتاجش دلوقتي، ولو عايزه
  يتقال في التقرير بنفسه ده تغيير صغير على التقرير.
