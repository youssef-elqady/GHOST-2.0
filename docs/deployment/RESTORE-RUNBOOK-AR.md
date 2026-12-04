# استعادة النسخة الاحتياطية — صفحة واحدة

اقرأ الصفحة دي لما تحتاج ترجّع بيانات قديمة (حدف بالغلط، جهاز باظ، أو نقل لجهاز جديد).
النسخة الاحتياطية بتتاخد لوحدها كل يوم الساعة ٣ الفجر، وبعد كل إغلاق شيفت، وبتتحفظ في `C:\GHOST\data\backup`
(آخر ٧ نسخ، ونسخة على الفلاشة لو الفلاشة موصولة).

## قبل ما تبدأ
- اعرف أحدث نسخة: افتح فولدر `C:\GHOST\data\backup` وشوف أحدث ملف `.bak` وتاريخه.
- وقّف البرنامج: الخدمة **GHOST API**، والتاسك **GHOST Frontend**. من PowerShell كمسؤول:
  ```powershell
  Stop-Service 'GHOST API'; Stop-ScheduledTask -TaskName 'GHOST Frontend'
  ```
- خد نسخة من الوضع الحالي الأول (احتياطي قبل الاستعادة) من SQL Server Management Studio:
  كليك يمين على قاعدة `GHOST` ← Tasks ← Back up.

## الاستعادة (الطريقة الأسهل: SQL Server Management Studio)
1. افتح SSMS واتصل بـ `.\SQLEXPRESS`.
2. كليك يمين على **Databases** ← **Restore Database...**
3. اختار **Device** ← الزرار `...` ← **Add** ← اختار ملف الـ `.bak` الأحدث ← OK.
4. من **Options**: علّم **Overwrite the existing database (WITH REPLACE)**.
5. اتأكد إن **Recovery state** = **RESTORE WITH RECOVERY**، وبعدين OK.
6. استنى رسالة `RESTORE DATABASE successfully processed`.

## الاستعادة بالأوامر (لو مفيش SSMS)
```powershell
# 1) اعرف أسماء الملفات اللي جوه النسخة
sqlcmd -S .\SQLEXPRESS -E -Q "RESTORE FILELISTONLY FROM DISK='C:\GHOST\data\backup\GHOST_20261204.bak'"
# 2) رجّع (بدّل مسارات MOVE بمسارات قاعدة GHOST الحالية)
sqlcmd -S .\SQLEXPRESS -E -Q "RESTORE DATABASE GHOST FROM DISK='C:\GHOST\data\backup\GHOST_20261204.bak' WITH REPLACE, RECOVERY, MOVE 'GHOST' TO 'C:\GHOST\data\GHOST.mdf', MOVE 'GHOST_log' TO 'C:\GHOST\data\GHOST_log.ldf'"
```

## بعد الاستعادة
1. شغّل الخدمة والتاسك تاني:
   ```powershell
   Start-Service 'GHOST API'; Start-ScheduledTask -TaskName 'GHOST Frontend'
   ```
2. اتأكد إن كل حاجة تمام: `Check-GHOST.ps1` (لازم كل سطر يطلع OK)، وافتح `http://localhost:5153/health/ready`
   ولازم يقول `Ready` و`migrationsApplied: true`. لو `migrationsApplied: false`، قاعدة البيانات أقدم من النسخة
   الحالية: **متعملش أي تحديث قبل موافقة صاحب المحل المكتوبة**.
3. دخّل بحساب مدير وجرّب: شيفت مفتوح، فاتورة تجريبية، وتقرير مبيعات اليوم. لو الأرقام مظبوطة، خلصت.

## اختبار إن النسخة تنفع فعلًا (مرة كل شهر)
```powershell
powershell -ExecutionPolicy Bypass -File C:\GHOST\installer\Test-BackupRestore.ps1
```
السكربت بيرجّع أحدث نسخة في قاعدة مؤقتة اسمها `GHOST_RestoreTest`، يعدّ الجداول والصفوف، وبعدين يمسحها.
**قاعدة `GHOST` نفسها مش بتتلمس.** لو أي سطر طلع FAIL، النسخة دي مش مضمونة: بلّغ المسؤول فورًا.

## لو حصلت مشكلة
- الخدمة مش بتقوم: `Check-GHOST.ps1` وابعت النتيجة للمسؤول، وشوف `C:\GHOST\logs\api-*.log`.
- الشاشة بتقول «قاعدة البيانات محتاجة تحديث»: ده مش عطل شبكة، قاعدة البيانات محتاجة ترقية بموافقة صاحب المحل.
- التاسك **GHOST API Watchdog** بيحاول يشغّل الخدمة كل دقيقتين لو وقعت (بحد أقصى ٥ محاولات في الساعة)، وبيسجّل في `C:\GHOST\logs\watchdog-*.log`.
