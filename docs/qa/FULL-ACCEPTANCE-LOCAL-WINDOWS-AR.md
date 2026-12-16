# تشغيل Full Acceptance على جهاز Windows

دليل تشغيل لصاحب المشروع. مبني على `.github/workflows/staging-acceptance.yml` الفعلي: نفس متغيرات البيئة، نفس الـseed،
نفس ترتيب الخطوات، ونفس شكل ملفات الأدلة اللي الـvalidator بيقراها.

**قواعد ثابتة في الدليل ده:**
- مفيش خطوة بتلمس قاعدة إنتاج. كل حاجة على قاعدة scratch اسمها `GHOST_E2E_<أرقام>`.
- مفيش خطوة بتكتب على `main` أو `wip/v2-features`. مفيش push، مفيش deploy.
- **أمر واحد في كل بلوك مرقّم.** فوق كل أمر: النافذة والمجلد. متشغّلش أمرين في سطر واحد.
- الـvalidator هو الحكم: لو الدليل ناقص أو تالف بيقول `NOT PROVEN`، ومش هيعتبر الغياب صفر.

---

## 1) المتطلبات (بأرقام الإصدارات)

| الحاجة | الإصدار المطلوب | التحقق |
|---|---|---|
| Windows | 10/11 64-bit أو Windows Server 2022+ | — |
| .NET SDK | **10.0.x** | `dotnet --version` يبدأ بـ`10.` |
| Node.js | **22.x** | `node --version` يبدأ بـ`v22.` |
| pnpm | **12.3.4** | `pnpm --version` |
| SQL Server | **2022 Developer** أو Docker Desktop بصورة `mcr.microsoft.com/mssql/server:2025-CU11-ubuntu-24.04` | `SELECT @@VERSION` |
| Git | أي إصدار حديث | `git --version` |
| Playwright | بيُثبَّت في الخطوة 6 (`npm install` جوه `e2e`) | — |
| Chromium | بيُثبَّت بأمر واحد (`npx playwright install chromium`) | — |

**مساحة ورام ومنافذ:**
- مساحة: **10 جيجا** حرة على الأقل (build الباك + node_modules + قاعدة scratch + صور الشاشات).
- رام: **8 جيجا** مبدئيًا، و**12 جيجا** مستحسنة (SQL Server + API + Next).
- منافذ لازم تكون فاضية: **1433** (SQL)، **5153** (API)، **3000** (الويب).
  للتحقق: `Get-NetTCPConnection -LocalPort 1433,5153,3000 -ErrorAction SilentlyContinue` — لازم يرجّع فاضي.

**Electron مش مطلوب.** السيناريو بيشتغل على الويب (`next start` على 3000) + API على 5153 + Playwright ضدهم. الـworkflow
نفسه مابيشغّل Electron خالص، والـ13 سيناريو كلهم بيفتحوا صفحات ويب. تشغيل Electron مش هيزود دليل ولا هيمنع واحد.

---

## 2) قاعدة scratch معزولة

**الحرس:** اسم القاعدة لازم يطابق `^GHOST_E2E_[0-9]+$`. أي اسم تاني — وخصوصًا `GHOST2` و`GHOST_AUTH02_IT` — **مرفوض**.
مفيش خطوة في الدليل ده بتكتب على قاعدة تانية، ومفيش خطوة بتاخد connection string من إعداد محفوظ.

### النافذة أ — PowerShell (Administrator) — المجلد: `C:\GHOST`
```powershell
cd C:\GHOST
```

**2.1 اختر رقم التشغيل (أرقام بس)**
```powershell
$RUN = "9001"
```

**2.2 ابنِ اسم القاعدة وتأكد إنه مطابق للنمط (لازم يطبع `OK`)**
```powershell
$DB = "GHOST_E2E_$RUN"; if ($DB -match '^GHOST_E2E_[0-9]+$') { "OK: $DB" } else { throw "REFUSED: $DB" }
```

**2.3 كلمة سر SA للجلسة دي (محلية، مش بتتسجل في أي ملف)**
```powershell
$SQL_PW = "Aa1!$( -join ((48..57) + (65..90) + (97..122) | Get-Random -Count 24 | ForEach-Object { [char]$_ } ))"
```

### النافذة أ — PowerShell (Administrator) — المجلد: `C:\GHOST`
**2.4 شغّل SQL Server (Docker Desktop، نفس الصورة اللي في الـworkflow)**
```powershell
docker run -d --name ghost-sql -e ACCEPT_EULA=Y -e "MSSQL_SA_PASSWORD=$SQL_PW" -p 127.0.0.1:1433:1433 mcr.microsoft.com/mssql/server:2025-CU11-ubuntu-24.04
```

**2.5 استنى لحد ما SQL يرد (لازم يطبع `READY`)**
```powershell
$ok = $false; for ($i=0; $i -lt 60; $i++) { docker exec -e "SQLCMDPASSWORD=$SQL_PW" ghost-sql /opt/mssql-tools18/bin/sqlcmd -C -S localhost -U sa -h -1 -b -Q "SELECT 1" 2>$null; if ($LASTEXITCODE -eq 0) { $ok = $true; break }; Start-Sleep -Seconds 2 }; if ($ok) { "READY" } else { throw "SQL did not answer" }
```

**2.6 أنشئ القاعدة**
```powershell
docker exec -e "SQLCMDPASSWORD=$SQL_PW" ghost-sql /opt/mssql-tools18/bin/sqlcmd -C -S localhost -U sa -b -Q "CREATE DATABASE [$DB]"
```

> **لو Docker مش متاح عنده:** البديل الأقرب هو **SQL Server 2022 Developer** مثبّت native. الفرق الوحيد إنك تنشئ القاعدة
> بـ`sqlcmd -S localhost -U sa -Q "CREATE DATABASE [GHOST_E2E_9001]"` بدل `docker exec`، وباقي الدليل زي ما هو (الـconnection
> string نفسه: `Server=localhost,1433`). **الحرس على اسم القاعدة يفضل زي ما هو** — متسمّيهاش أي اسم تاني.

---

## 3) الـmigrations والـseed

### النافذة أ — نفس النافذة — المجلد: `C:\GHOST`
**3.1 connection string للجلسة**
```powershell
$CS = "Server=127.0.0.1,1433;Database=$DB;User ID=sa;Password=$SQL_PW;Encrypt=True;TrustServerCertificate=True"
```

**3.2 ثبّت أداة dotnet-ef**
```powershell
dotnet tool install --global dotnet-ef --version "10.0.*"
```

**3.3 ضيف أدوات dotnet للمسار**
```powershell
$env:PATH = "$env:USERPROFILE\.dotnet\tools;$env:PATH"
```

**3.4 اعمل build للباك إند (Release)**
```powershell
dotnet build backend/GHOST.slnx --configuration Release
```

**3.5 طبّق الـmigrations على القاعدة المعزولة**
```powershell
dotnet ef database update -p backend/src/GHOST.Infrastructure -s backend/src/GHOST.API --configuration Release --no-build --connection $CS
```

**3.6 اعمل seed لمستخدمي الاختبار (`e2e_admin` و`e2e_staff`)**
```powershell
$env:E2E_PASSWORD = "Zz9#LocalAcceptance2026Qq"
```
```powershell
$env:GHOST_CONNECTION_STRING = $CS
```
```powershell
dotnet run --project backend/tests/GHOST.E2ESeed --configuration Release --no-build
```

> لو الـseed اشتكى إن القاعدة مش بالنمط الصح، **متغيّرش الكود** — راجع `$DB` في 2.2.

**3.7 اطبع الـconnection string (هتحتاجه في النافذة ب، لأن كل نافذة جديدة بتبدأ من غير متغيرات)**
```powershell
Write-Output $CS
```
انسخ السطر اللي هيطلع — ده اللي هتلزقه في 4.1.

---

## 4) تشغيل الستاك (API + الويب)

### النافذة ب — PowerShell — المجلد: `C:\GHOST` (تسيبها مفتوحة)
**4.1 إعدادات الـAPI (نفس اللي في الـworkflow). النافذة دي جديدة، فالصق الـconnection string من 3.7 حرفيًا**
```powershell
$env:Authentication__Jwt__Issuer = "ci"
```
```powershell
$env:Authentication__Jwt__Audience = "ci"
```
```powershell
$env:Authentication__Jwt__SigningKey = "0123456789012345678901234567890123456789"
```
```powershell
$env:Authentication__Jwt__AccessTokenLifetimeMinutes = "10"
```
```powershell
$env:ConnectionStrings__DefaultConnection = "<الصق هنا الـconnection string من 3.7>"
```
```powershell
$env:ASPNETCORE_URLS = "http://localhost:5153"
```
```powershell
$env:GHOST_TEST_CLOCK = "1"
```

**4.2 شغّل الـAPI (يسيب النافذة مفتوحة)**
```powershell
dotnet backend\src\GHOST.API\bin\Release\net10.0\GHOST.API.dll
```

### النافذة ج — PowerShell — المجلد: `C:\GHOST\frontend` (تسيبها مفتوحة)
**4.3 ثبّت الحزم**
```powershell
pnpm install --no-frozen-lockfile
```

**4.4 اعمل build للويب وهو موجّه للـAPI المحلي**
```powershell
$env:NEXT_PUBLIC_GHOST_API_BASE_URL = "http://localhost:5153"
```
```powershell
pnpm build
```

**4.5 شغّل الويب على 3000 (يسيب النافذة مفتوحة)**
```powershell
pnpm exec next start -p 3000
```

### النافذة أ — نفس نافذة الإعداد — المجلد: `C:\GHOST`
**4.6 تأكد إن الاتنين شغالين (كل أمر لازم يطبع `True`)**
```powershell
(Test-NetConnection -ComputerName localhost -Port 5153 -WarningAction SilentlyContinue).TcpTestSucceeded
```
```powershell
(Test-NetConnection -ComputerName localhost -Port 3000 -WarningAction SilentlyContinue).TcpTestSucceeded
```

**4.7 نافذة الفترة (يوم المكان، من نفس قاعدة التطبيق) — لازم يطبع `day=` و`from=` و`to=`**
```powershell
node --experimental-strip-types e2e/staging/support/venue-window.mts
```

**4.8 خُد القيمتين دول من المخرج فوق وحطهم في متغيرات الجلسة دي**
```powershell
$env:STAGING_FROM = "<from من 4.7>"
```
```powershell
$env:STAGING_TO = "<to من 4.7>"
```

**4.9 بيانات دخول السويت**
```powershell
$env:E2E_API_URL = "http://localhost:5153"
```
```powershell
$env:E2E_WEB_URL = "http://localhost:3000"
```
```powershell
$env:E2E_PASSWORD = "Zz9#LocalAcceptance2026Qq"
```
```powershell
$env:STAGING_TRACE = "retain-on-failure"
```

> **الساعة الاختبارية:** الـAPI في 4.2 شغّال بـ`GHOST_TEST_CLOCK=1`، والـendpoint `/api/test/clock` بيتفتح **بس** لو التلاتة
> اتحققوا: المتغير ده + السيرفر loopback + اسم القاعدة `GHOST_E2E_<أرقام>`. تثبيت عادي مش بيحققهم، فالـendpoint مش موجود فيه.

---

## 5) تشغيل الـ13 سيناريو

### النافذة أ — المجلد: `C:\GHOST\e2e`
**5.1 ثبّت حزم الـe2e**
```powershell
npm install
```

**5.2 ثبّت Chromium**
```powershell
npx playwright install chromium
```

**5.3 اتأكد إنه شايف الـ13 (لازم يطبع `Total: 13 tests in 10 files`)**
```powershell
npx playwright test --config=playwright.staging.config.ts --list
```

**5.4 شغّل السويت كامل**
```powershell
npx playwright test --config=playwright.staging.config.ts
```

**5.5 اتأكد إن كلهم اتشغّلوا فعلًا (لازم `expected=13` و`unexpected=0`)**
```powershell
Get-Content staging-results.json | ConvertFrom-Json | ForEach-Object { $_.stats } | Format-List expected,unexpected,skipped,flaky
```

> لو `expected` أقل من 13، السويت مكمّلتش. الـvalidator هيعتبرها `NOT PROVEN` ويسمّي الخطوة الناقصة — متكمّلش قبل ما تفهم ليه.
> تشغيل `--grep-invert "@slow"` (الوضع السريع) **مرفوض** كدليل قبول: الـvalidator بيرفض `suite=quick` صراحة.

---

## 6) استعلام `period.expenses.profit` على نفس القاعدة

الرقم ده هو تعريف شاشة الأرباح للمصروفات (دفتر الكاش)، ومطابق لـ`ReportQueries.cs:60-69`.

### النافذة أ — المجلد: `C:\GHOST`
**6.1 ارجع لمجلد المشروع وخُد الفترة من 4.7 في متغيرين**
```powershell
cd C:\GHOST
```
```powershell
$FROM = $env:STAGING_FROM
```
```powershell
$TO = $env:STAGING_TO
```

**6.2 اكتب الاستعلام في ملف (عشان الاقتباسات)**
```powershell
$sql = "SET NOCOUNT ON; SELECT ISNULL((SELECT SUM(Amount) FROM CashTransactions WHERE Type = 3 AND CreatedAt >= '$FROM' AND CreatedAt < '$TO'),0) - ISNULL((SELECT SUM(Amount) FROM CashTransactions WHERE Type = 10 AND Direction = 1 AND SourceType = 'ExpenseEntry' AND CreatedAt >= '$FROM' AND CreatedAt < '$TO'),0) + ISNULL((SELECT SUM(CASE WHEN ReversalOfId IS NULL THEN Amount ELSE -Amount END) FROM ExpenseEntries WHERE PaidAt >= '$FROM' AND PaidAt < '$TO' AND (Source = 2 OR (Source = 3 AND CashTransactionId IS NULL))),0)"
```
```powershell
Set-Content -Encoding ASCII -Path .\profit-expenses.sql -Value $sql
```

**6.3 جهّز مجلد الأدلة**
```powershell
New-Item -ItemType Directory -Force -Path .\evidence | Out-Null
```

**6.4 نفّذ الاستعلام واحفظ الناتج (الاستعلام بيتنفذ من المتغير مباشرة — PowerShell مابيدعمش `<` لإدخال stdin)**
```powershell
docker exec -e "SQLCMDPASSWORD=$SQL_PW" ghost-sql /opt/mssql-tools18/bin/sqlcmd -C -S localhost -U sa -d $DB -h -1 -W -b -Q $sql | Tee-Object -FilePath .\evidence\profit-expenses-sql.txt
```

> البديل بدون Docker (SQL Server 2022 Developer native): `sqlcmd -S localhost -U sa -d $DB -h -1 -W -b -Q $sql | Tee-Object -FilePath .\evidence\profit-expenses-sql.txt`.

**6.5 الرقم اللي طلع لازم يتطابق مع اللي شاشة الأرباح بتقوله، ومع `statement.operatingExpenses` من الـAPI.** لو مختلفين،
التقرير هيقول `Explained, not judged` بالرقمين — **ده مش فشل**، ده تعريفين مختلفين بيقيسوا حاجتين مختلفتين.

---

## 7) الأدلة والـvalidator

### النافذة أ — المجلد: `C:\GHOST`
**7.1 اجمع الأدلة في مجلد واحد**
```powershell
New-Item -ItemType Directory -Force -Path .\evidence | Out-Null
```
```powershell
Copy-Item .\e2e\staging-results.json .\evidence\ -Force
```
```powershell
Copy-Item .\e2e\staging-numbers.jsonl .\evidence\ -Force
```
```powershell
Copy-Item .\e2e\staging-day.jsonl .\evidence\ -Force
```
```powershell
Copy-Item .\e2e\test-results .\evidence\ -Recurse -Force
```

**7.2 شغّل الـvalidator (هو الحكم) — بيطبع التقرير و`verdict=`**
```powershell
node --experimental-strip-types e2e/staging/support/evidence-cli.mts --numbers evidence/staging-numbers.jsonl --results evidence/staging-results.json --staging-result success --suite full --window "$env:STAGING_FROM .. $env:STAGING_TO" --requested local --ran local --run-id local-9001 --out evidence/staging-report.md --json evidence/verdict.json
```

**7.3 اقرا الحكم في سطر واحد**
```powershell
(Get-Content evidence\verdict.json -Raw | ConvertFrom-Json).verdict
```

**7.4 لو الحكم مش `ACCEPTED`، اقرا الأسباب**
```powershell
(Get-Content evidence\verdict.json -Raw | ConvertFrom-Json).reasons
```

**مجلد الأدلة النهائي (`C:\GHOST\evidence`):**

| الملف | إيه فيه |
|---|---|
| `staging-results.json` | نتيجة كل سيناريو (passed/failed/skipped) |
| `staging-numbers.jsonl` | كل رقم اتقرا، بمصدره (ui/api/sql) |
| `staging-day.jsonl` | كل حركة على الدرج، بمرجعها وشيفتها |
| `test-results\*.png` | صور الشاشات التلاتة + صور خطوات اليوم |
| `profit-expenses-sql.txt` | ناتج استعلام `period.expenses.profit` |
| `staging-report.md` | التقرير النهائي بالحكم والأسباب |
| `verdict.json` | نفس الحكم بشكل مقروء للبرامج |
| `api.log` / `web.log` | لو جمعتهم من نوافذ 4.2 و4.5 |

---

## 8) أعطال متوقعة على Windows وحلولها

| العطل | السبب | الحل |
|---|---|---|
| `docker: command not found` | Docker Desktop مش متثبت أو مش شغال | شغّل Docker Desktop واستنى لحد ما يقول Running، أو استخدم SQL Server 2022 Developer native (البديل في 2.6) |
| `port 1433 is already allocated` | SQL Server تاني شغال | `Get-NetTCPConnection -LocalPort 1433` وشوف مين، أو غيّر المنفذ في `$CS` |
| `The term 'nohup' is not recognized` | أوامر الـworkflow بتاعت Linux | الدليل ده مابيستخدمهاش: كل سيرفر في نافذة لوحده (4.2 و4.5) |
| `The term 'TZ' / 'date -u' not recognized` | حساب الفترة في الـworkflow بـ`date` | بنستخدم 4.7 (`venue-window.mts`) — نفس قاعدة التطبيق وبيشتغل على Windows |
| `SSL connection ... certificate chain` | `Encrypt=True` مع شهادة SQL الذاتية | الـconnection string فيه `TrustServerCertificate=True` — لو لسه، تأكد إنك ناسخه بالكامل من 3.1 |
| `The seed refused the database name` | اسم القاعدة مش مطابق `GHOST_E2E_<أرقام>` | ارجع لـ2.2؛ **متعدّلش الكود** |
| `pnpm: command not found` | pnpm مش متثبت | `corepack enable` بعدين `corepack prepare pnpm@12.3.4 --activate` |
| Playwright: `Executable doesn't exist` | المتصفح مش متثبت | 5.2 تاني |
| السويت بيعدّي 0 تيست | `testDir` أو الـconfig غلط | 5.3 لازم يقول 13؛ ولو مفيش، اتأكد إنك في `C:\GHOST\e2e` |
| الـvalidator بيقول `the movements file is missing` | السويت مكمّلتش لآخر خطوة | شوف 5.5؛ مفيش دليل = مفيش قبول |
| `NOT PROVEN` مع `required step ... did not run` | خطوة وقعت أو اتخطّت | اقرا `reasons` في 7.4 وشوف اسم الخطوة |

---

## 9) إيه اللي تبعتهولي في الآخر

ابعت المجلد `C:\GHOST\evidence` زي ما هو، ومعاه سطر واحد من كل حاجة:

1. **`verdict.json`** — الحكم (`ACCEPTED` / `NOT PROVEN` / `FAILED`) والأسباب.
2. **`staging-results.json`** — أرقام `stats` (expected / unexpected / skipped).
3. **`staging-report.md`** — التقرير الكامل.
4. **`profit-expenses-sql.txt`** — ناتج استعلام 6.4، وأقوله قابل للرقم اللي على شاشة الأرباح ولا لأ.
5. **`staging-numbers.jsonl`** — عايز أشوف فيه: `period.revenue` و`period.discounts` و`period.expenses` من `ui`+`api`+`sql`، و`period.expenses.profit` من التلاتة كمان.
6. **`staging-day.jsonl`** — جدول الحركات: كل حركة، أثرها على الرصيد، ومرجعها.
7. **صور الشاشات** (`test-results\staging-screen-*.png`).
8. **`api.log` و`web.log`** لو فيه أي خطأ في اللوج.

**ولو أي خطوة في الدليل ده مشتغلتش عنده زي ما هي مكتوبة، قولهالي بالخطوة والرسالة** — مش تعديل من عنده، أنا اللي أصلح الدليل.
