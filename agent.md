# راهنمای توسعه File Uploader

برای پیدا کردن مسئولیت هر فایل و دنبال کردن جریان‌های اجرایی، [memory.md](memory.md) را بخوانید. قرارداد HTTP در [CLIENT-CONTRACT.md](docs/CLIENT-CONTRACT.md) و پیکربندی در [CONFIG.md](docs/CONFIG.md) ثبت شده است.

## شروع کار

1. ابتدا وضعیت working tree و تغییرات موجود را بررسی کنید. تغییرات توسعه‌دهنده را حفظ کنید.
2. برای سؤال معماری، گراف موجود را با نام‌های دقیق نمادهای C# بپیمایید. رابطه را با سورس فعلی و ثبت DI در [WebApi/Program.cs](WebApi/Program.cs) تطبیق دهید.
3. تغییر را در لایه صاحب رفتار اعمال کنید. قرارداد HTTP در کنترلر، هماهنگی در سرویس، CAS در ریپازیتوری و عملیات بایت‌ها در storage adapter قرار دارد.
4. هنگام تغییر قرارداد، کلاینت مرورگر، مثال HTTP و مستند قرارداد را با هم بررسی کنید. هنگام تغییر storage، رفتار سه adapter و وضعیت ناقص پس از خطا را بررسی کنید.
5. کوچک‌ترین بررسی مرتبط را اجرا کنید. نتیجه اجرا، موارد اجرا نشده و دلیل آن‌ها را گزارش کنید. اگر مسئولیت فایل یا مسیر اصلی عوض شد، نقشه [memory.md](memory.md) را هم به‌روز کنید.

## مرزهای تغییر

| ناحیه | نقطه ورود | مواردی که بررسی می‌شوند |
| --- | --- | --- |
| HTTP و مرورگر | UploadController و upload.js | retry، resume، پاسخ complete، status polling و رفتار دانلود |
| هماهنگی | UploadService و IUploadRepository | CAS، رقابت complete/abort/cleanup، idempotency و پاک‌سازی داده‌های موقت |
| داده | AppDbContext، migration و DatabaseBootstrap | ارتقای دیتابیس موجود، SQLite و PostgreSQL، ترتیب rollout و بازیابی |
| ذخیره‌سازی | IFileStorage و adapterها | قرارداد chunk/final، اندازه، checksum، stream و پاک‌سازی پس از خطا |
| انتشار رویداد | ChannelUploadEventPublisher و dispatcher | تنظیم handlerها، شکست ارسال و محدودیت صف درون‌پردازه‌ای |
| اجرا | Program.cs، appsettings و Compose | DI، انتخاب provider، readiness، CORS، احراز هویت و عدم درج secret در مستندات |

## اجرای محلی

پروژه‌های اصلی روی .NET 10 هستند. API و UI را در دو ترمینال اجرا کنید.

```powershell
dotnet run --project WebApi --launch-profile http
dotnet run --project WebApp --launch-profile http
dotnet test tests/WebApi.Tests/WebApi.Tests.csproj -v n
```

سناریوهای HTTP و آزمایش دو نمونه در [PROOFS.md](docs/PROOFS.md) هستند. آزمایش دو نمونه از `docker-compose.multi.yml` استفاده می‌کند. مسیرهای استقرار، حجم داده و هدرهای پراکسی را با [PROXY.md](docs/PROXY.md) و [MULTI-INSTANCE.md](docs/MULTI-INSTANCE.md) تطبیق دهید.

## استفاده از Graphify

```text
graphify query "UploadController UploadService IUploadRepository"
graphify query "CompleteBackgroundService ProcessCompleteJobAsync IFileStorage" --dfs
graphify path "EfUploadRepository" "AppDbContext"
```

گراف در [graph.json](graphify-out/graph.json)، گزارش در [GRAPH_REPORT.md](graphify-out/GRAPH_REPORT.md) و نمای تعاملی در [graph.html](graphify-out/graph.html) است. اگر CLI در PATH نبود، همین JSON را با NetworkX بپیمایید. یک مسیر کوتاه گراف می‌تواند از نوع مشترک یا وابستگی غیرمستقیم بگذرد. برای ترتیب اجرا، call site و DI را بخوانید. برچسب‌های `EXTRACTED` و `INFERRED` را در استناد حفظ کنید.

## انتخاب مهارت‌های مخزن

راهنمای هر مهارت در `.agents/skills/<name>/SKILL.md` است. پیش از استفاده راهنمای همان مهارت را بخوانید.

| نوع کار | مهارت‌ها و زمان استفاده |
| --- | --- |
| شناخت و بررسی | `caveman-explore` برای مکان‌یابی گسترده، `cavecrew` برای واگذاری نقش‌های بررسی یا ساخت طبق راهنمای خودش، `investigate-first` برای علت نامشخص |
| ساخت و نگهداری | `lean-build` برای قابلیت جدید، `surgical-patch` برای اصلاح محدود، `safe-refactor` برای تغییر ساختار، `migration` برای انتقال سازگار، `ponytail` برای راه‌حل کم‌حجم |
| بازبینی و اثبات | `verify-and-stop` برای تأیید متمرکز، `caveman-review` برای یافته‌های کوتاه، `ponytail-review` برای بررسی تغییر، `ponytail-audit` برای ممیزی کامل، `ponytail-debt` برای فهرست میان‌برهای ثبت‌شده، `hamkara-api-security` برای سخت‌سازی دفاعی تغییر مرتبط با API |
| طراحی | `brand` برای هویت و لحن، `design` برای خروجی بصری، `design-system` برای توکن و مؤلفه، `banner-design` برای بنر، `slides` برای ارائه |
| Git | `senior-git-flow` برای تاریخچه و گردش کار Git، `caveman-commit` برای متن Conventional Commit |
| لحن و راهنما | `caveman` برای پاسخ کوتاه، `ultracave` برای فشرده‌ترین پاسخ، `megacave` برای حالت چینی کلاسیک، `caveman-help` و `ponytail-help` برای راهنمای فرمان‌ها |
| اندازه‌گیری عامل | `caveman-discover` برای شناسایی جریان‌های LLM، `caveman-setup` برای یکپارچه‌سازی، `caveman-evidence-review` برای شواهد، `caveman-learn` برای تحلیل مصرف، `caveman-optimize` و `caveman-manage` برای آزمایش، `caveman-stats` برای آمار نشست، `ponytail-gain` برای نتایج benchmark خود مهارت |
| حافظه | `caveman-compress` برای فشرده‌سازی فایل حافظه در صورت درخواست، با توجه به اینکه جریان این مهارت متن فایل را به ارائه‌دهنده مدل می‌فرستد |

برای مستندسازی فعلی، پیمایش Graphify، خواندن سورس و بررسی پوشش فایل‌ها کافی بود. اجرای مهارت‌های طراحی، تغییر کد، Git و عملیات Cloud به کار متناظر در مخزن وابسته است.
