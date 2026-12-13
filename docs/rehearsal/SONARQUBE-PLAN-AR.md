# SonarQube Community — المتطلبات والخطة
الحالة: **خطة فقط. مفيش أي تنزيل ولا تثبيت.** المالك وافق على Community Build على درايف E، مش على جهاز المكان، وبعد التأكد من المساحة والذاكرة، ومن غير أي استئجار ولا رفع للسحابة.

## 1) المتطلبات
- **الإصدار:** SonarQube Community Build (مجاني، self-hosted، كل حاجة على الجهاز).
- **Java:** 17 (الـzip بتاع السيرفر بييجي ومعاه JRE، فمش لازم تنزّل Java لو استخدمت الـzip).
- **الذاكرة:** السيرفر محتاج ~2 جيجا رام متاحة له (الافتراضي 512 ميجا مش كفاية لمشروع بالحجم ده). Elasticsearch اللي جوه السيرفر بياخد النصيب الأكبر.
- **المساحة:** السيرفر نفسه ~500 ميجا، وفهرس التحليل ~1–2 جيجا لمشروع زي GHOST. خلي **5 جيجا فاضية على E:** كحد أدنى.
- **قاعدة البيانات:** H2 المدمجة تنفع للتجربة المحلية بس ومش مدعومة للإنتاج. لو عايزه يبقى مرجع دائم، PostgreSQL محلي.
- **قبل التثبيت يتأكد على جهازه:**
  ```powershell
  Get-PSDrive E | Select-Object Used,Free
  Get-CimInstance Win32_OperatingSystem | Select-Object TotalVisibleMemorySize,FreePhysicalMemory
  ```
  لو المساحة الفاضية أقل من 5 جيجا أو الرام المتاحة أقل من 4 جيجا، يتأجل.

## 2) إزاي بيتشغّل
- السيرفر: `StartSonar.bat` من مجلد التثبيت على E، وبيفتح على `http://localhost:9000`.
- **الباك إند (C#):** `dotnet-sonarscanner`:
  ```
  dotnet tool install --global dotnet-sonarscanner
  dotnet sonarscanner begin /k:"GHOST" /d:sonar.host.url="http://localhost:9000" /d:sonar.token="<token>"
  dotnet build backend/GHOST.sln
  dotnet sonarscanner end /d:sonar.token="<token>"
  ```
- **الفرونت (TS/React):** تحليل عادي بالـscanner على مجلد `frontend` (JS/TS مدعوم في Community). التغطية (coverage) مش في النسخة الأولى؛ محتاجة تصدير lcov من `node --test --experimental-test-coverage` وربطه، وده شغل لاحق.

## 3) اللي هيغطيه واللي لأ — بصراحة
**هيغطي:** تكرار الكود، تعقيد الدوال، الـcode smells، مشاكل الموثوقية في C# وTS، ومقاييس الحجم.
**مش هيغطي:**
- تحليل الثغرات الأمنية المتقدم (taint analysis) — ده في النسخ المدفوعة.
- تحليل فروع وPull Requests — محتاج Developer Edition.
- ضمان تغطية CSS: مش مضمون في Community، يتأكد بعد التثبيت، ومش هيعتمد عليه.
- أي رفع للسحابة: التحليل كله محلي، والسيرفر على localhost.

## 4) الحدود اللي مش هتتعدى
- مش على جهاز المكان.
- مفيش استئجار ولا رفع كود لـSonarCloud.
- مفيش تثبيت قبل ما يتأكد المساحة والذاكرة.
