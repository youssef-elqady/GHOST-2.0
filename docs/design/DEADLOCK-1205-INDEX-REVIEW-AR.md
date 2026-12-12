# مراجعة الفهارس لـ 1205 — اقتراح، مش تنفيذ
الحالة: مقترح مكتوب فقط. مفيش فهرس اتضاف، ومفيش migration، ومفيش قاعدة بيانات اتلمست.
السبب: طلب المالك (12 Dec 2026): «راجع الفهارس: ممكن استعلام بيعمل scan على جدول كبير وماسك أقفال أكتر من حاجته».
ملاحظة قياس: مفيش SQL Server على جهاز التنفيذ، فالـbefore/after plan **ما اتقاسوش**. الأرقام هنا مبنية على شكل الاستعلام والفهارس الموجودة، والقياس يتعمل على قاعدة scratch عند المالك أو في CI.

## 1) الاستعلامات المشتبه فيها
| # | الاستعلام | الفهرسة الحالية | ما يتوقع | الاقتراح |
|---|---|---|---|---|
| 1 | `Shifts WHERE OpenedAt >= @from AND OpenedAt < @to` (صفحة المرتبات، كل شهر) | مفيش فهرس على `OpenedAt` | scan على `Shifts` | `IX_Shifts_OpenedAt` |
| 2 | `CashTransactions WHERE SourceType = @t AND SourceId = @id` (عكس الدفعات، تسوية الخزينة) | مفيش | scan | `IX_CashTransactions_SourceType_SourceId` مفلتر `WHERE [SourceType] IS NOT NULL` |
| 3 | بحث الفواتير `InvoiceNumber.Contains(@term)` | `UX_Sales_InvoiceNumber` فريد | `LIKE '%x%'` مش sargable: الفهرس مش هيساعد | إعادة كتابة: بحث بالبداية (`StartsWith`) + استخدام الفهرس |
| 4 | `ShiftRepository.GetWithCashAsync` (كل حركات كاش الشيفت) | `IX_CashTransactions_ShiftId_CreatedAt` | seek، بس بيقرأ الدفتر كله تحت الأقفال | اتشال من مسار البيع في هذا الشغل: الشيفت لوحده + فحص مفتاح التكرار على `UX_CashTransactions_ShiftId_IdempotencyKey` |
| 5 | `GetOpenShiftsWithCashAsync` (`Status = Open`) | `IX_Shifts_Status` + فريد مفلتر `Status = 1` | seek | مفيش تغيير |
| 6 | فحص مفاتيح التكرار (بيع، استلام، كاش) | فهارس فريدة مفلترة | seek | مفيش تغيير |

## 2) لو المالك وافق على الفهرسين
```sql
CREATE INDEX [IX_Shifts_OpenedAt] ON [dbo].[Shifts] ([OpenedAt]);
CREATE INDEX [IX_CashTransactions_SourceType_SourceId]
    ON [dbo].[CashTransactions] ([SourceType], [SourceId])
    WHERE [SourceType] IS NOT NULL;
```
- الأثر: كتابة أبطأ قليلًا على `Shifts` (صف لكل شيفت) و`CashTransactions` (كل حركة كاش)؛ مساحة صغيرة.
- الرجوع: `DROP INDEX` على نفس الجدول، من غير أي فقد بيانات.
- قبل التنفيذ: نسخة كاملة + استرجاع متحقق (نفس بوابة النسخ في خطة الـmigrations).

## 3) اللي ما ينفعش يتحل بفهرس
البحث بـ`Contains` على رقم الفاتورة: أي فهرس B-tree مش هيخدم `%x%`. الحل إعادة كتابة الاستعلام للبحث بالبداية، وده تغيير سلوك بحث بسيط يُعرض على المالك قبل تنفيذه.
