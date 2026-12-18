# حافظه فنی File Uploader

مبنای این نقشه working tree بررسی‌شده در ۲۰۲۶-۱۲-۰۵ است. گراف موجود commit پایه `56daa52` را گزارش می‌کند. مسیرهای تغییرکرده را از سورس فعلی بخوانید. روال توسعه در [agent.md](agent.md) است.

## جریان‌های اجرایی

- **شروع و ازسرگیری.** مرورگر `POST /api/uploads/initiate` را فراخوانی می‌کند. کنترلر ورودی را به `UploadService.InitiateAsync` می‌دهد. سرویس سهمیه، metadata نشست و dedupe را بررسی می‌کند. dedupe از checksum یا fingerprint همراه اندازه به‌عنوان معیار جست‌وجو استفاده می‌کند و پیش از بازگرداندن نتیجه، وجود خروجی را در storage می‌سنجد. resume اطلاعات محلی را با `GET .../status` تطبیق می‌دهد.
- **دریافت chunk.** `PUT .../chunk/{index}` نشست و شماره بخش را بررسی می‌کند، stream درخواست را به provider می‌سپارد و فقط شمارنده متریک را به‌روز می‌کند. کنترلر بسته به مسیر درخواست از decompression، CRC و `PipeReader` استفاده می‌کند. storage تنها مرجع وجود بخش‌هاست.
- **نهایی‌سازی.** `POST .../complete` به `UploadService.CompleteAsync` می‌رسد. ریپازیتوری با CAS نشست را از `Pending` به `Completing` می‌برد. job وارد `ChannelCompleteJobQueue` می‌شود. `CompleteBackgroundService` job را می‌خواند و در scope جداگانه `ProcessCompleteJobAsync` را اجرا می‌کند. سرویس بخش‌ها را بررسی و ادغام می‌کند، اندازه و checksum را طبق سیاست بررسی می‌کند، سپس وضعیت نهایی را با CAS ثبت می‌کند. کلاینت نتیجه را با status دنبال می‌کند.
- **لغو و انقضا.** `DELETE /api/uploads/{uploadId}` مسیر abort را صدا می‌زند. `OrphanCleanupService` نشست‌های منقضی را پیدا می‌کند و فقط برنده CAS اقدام به حذف بخش‌ها می‌کند. بازیابی نشست‌های گیرکرده در `Completing` به انقضا و cleanup متکی است.
- **دانلود.** `GET .../content` فقط ستون‌های لازم برای هدر (`UploadSessionHead`) را می‌خواند، `ETag` و `Last-Modified` را می‌سازد و اگر `If-None-Match` یا `If-Modified-Since` برقرار باشد پیش از بازکردن فایل `304` برمی‌گرداند. در غیر این صورت فایل را از `IFileStorage.OpenFinalFileAsync` با پشتیبانی `Range` می‌فرستد. `HEAD .../content` همین هدرها را بدون بازکردن فایل می‌دهد.
- **وضعیت با هدر.** `HEAD .../status` وضعیت را در `X-Upload-Status` برمی‌گرداند و فقط برای نشست Pending پوشه بخش‌ها را می‌شمارد. `GET .../status` با `If-None-Match` در حالت‌های غیر Pending بدون فهرست‌کردن storage پاسخ `304` می‌دهد. upload.js هنگام complete با HEAD نظرسنجی می‌کند. قرارداد پاسخ‌ها و هدرها در [CLIENT-CONTRACT.md](docs/CLIENT-CONTRACT.md) است.
- **رویداد.** publisher رویداد دامنه را به envelope تبدیل می‌کند و در کانال می‌گذارد. dispatcher آن را به handlerهای logging، webhook و RabbitMQ می‌دهد. صف complete و event bus در حافظه همان پردازه‌اند. دیتابیس مالک وضعیت پایدار نشست است.
- **انتخاب زیرساخت.** `Program.cs` به‌صورت پیش‌فرض SQLite و FileSystem را انتخاب می‌کند. PostgreSQL و S3 گزینه‌های پیکربندی هستند. فعال‌کردن BlobNodes مسیر ذخیره‌سازی را به adapter مربوط می‌برد. وجود connection string Redis پیاده‌سازی cache را عوض می‌کند. multi-instance به CAS دیتابیس مشترک و قابلیت دسترسی نمونه‌ها به داده‌های موردنیاز وابسته است.

## رد روابط Graphify

پیمایش [graph.json](graphify-out/graph.json) با NetworkX انجام شد. گراف ۲٬۹۷۵ گره و ۴٬۷۰۱ یال دارد. CLI روی PATH نبود. شماره خطوط زیر از `source_location` گراف‌اند و ممکن است با تغییرات محلی جابه‌جا شده باشند.

| مبدأ | رابطه و مقصد | شاهد گراف |
| --- | --- | --- |
| UploadController | references IUploadService و IFileStorage | EXTRACTED، [UploadController.cs](WebApi/Controllers/UploadController.cs)، L18 و L20 |
| UploadService | implements IUploadService | EXTRACTED، [UploadService.cs](WebApi/Services/UploadService.cs)، L14 |
| UploadService | references IUploadRepository و IFileStorage | EXTRACTED، [UploadService.cs](WebApi/Services/UploadService.cs)، L16 و L17 |
| EfUploadRepository | implements IUploadRepository و references AppDbContext | EXTRACTED، [EfUploadRepository.cs](WebApi/Repositories/EfUploadRepository.cs)، L8 و L10 |
| ProcessCompleteJobAsync در IUploadService | dispatches_to متد UploadService | INFERRED، [UploadService.cs](WebApi/Services/UploadService.cs)، L14 |
| BlobNodeFileStorage | implements IFileStorage | EXTRACTED، [BlobNodeFileStorage.cs](WebApi/Storages/BlobNodeFileStorage.cs)، L16 |
| UploadEventDispatcherService | references ChannelUploadEventBus | EXTRACTED، [UploadEventDispatcherService.cs](WebApi/Events/UploadEventDispatcherService.cs)، L12 |

ثبت وابستگی‌ها در [Program.cs](WebApi/Program.cs)، ترتیب job در [CompleteBackgroundService.cs](WebApi/BackgroundServices/CompleteBackgroundService.cs) و ترتیب درخواست‌های مرورگر در [upload.js](WebApp/wwwroot/js/upload.js) بررسی شد. این سه فایل برای تفسیر رابطه‌های زمان اجرا کنار گراف خوانده می‌شوند.

## فهرست فایل‌ها

### API و داده

| فایل | مسئولیت |
| --- | --- |
| `WebApi/Program.cs` | ثبت DI، providerها، migration هنگام startup، middleware، Swagger، health و metrics. |
| `WebApi/WebApi.csproj` | هدف net10.0 و وابستگی‌های API، داده، ذخیره‌سازی و ابزارهای runtime. |
| `WebApi/WebApi.http` | درخواست‌های دستی HTTP برای اجرای توسعه. |
| `WebApi/appsettings.json` | تنظیمات پایه API، داده، storage، auth و logging. |
| `WebApi/appsettings.Development.json` | overrideهای API برای Development. |
| `WebApi/Properties/launchSettings.json` | پروفایل‌ها، آدرس‌ها و environment اجرای محلی API. |
| `WebApi/Controllers/UploadController.cs` | تبدیل درخواست HTTP به عملیات سرویس و storage، اعتبارسنجی بدنه، کد پاسخ و دانلود stream. |
| `WebApi/Services/UploadService.cs` | سهمیه، dedupe، lifecycle، complete/abort، بررسی فایل نهایی و انتشار رخدادهای دامنه. |
| `WebApi/Services/ICompleteJobQueue.cs` | قرارداد ارسال و مصرف jobهای نهایی‌سازی. |
| `WebApi/Services/CompleteJob.cs` | داده لازم برای پردازش complete پس از پایان درخواست. |
| `WebApi/Services/ChannelCompleteJobQueue.cs` | پیاده‌سازی صف complete با Channel نامحدود درون‌پردازه‌ای. |
| `WebApi/BackgroundServices/CompleteBackgroundService.cs` | مصرف job، ساخت scope و واگذاری پردازش به سرویس آپلود. |
| `WebApi/BackgroundServices/OrphanCleanupService.cs` | یافتن نشست منقضی و پاک‌سازی داده موقت پس از دریافت مالکیت CAS. |
| `WebApi/Services/SessionCache.cs` | cache محلی snapshot نشست با TTL. |
| `WebApi/Services/RedisSessionCache.cs` | cache اشتراکی snapshot نشست با Redis. |
| `WebApi/Repositories/MongoUploadRepository.cs` | ???????? ?????????? CAS ??????? ? import ?? SQL. |
| `WebApi/Repositories/EfUploadRepository.cs` | پرس‌وجوی نشست، تجمیع سهمیه، dedupe و به‌روزرسانی شرطی وضعیت در دیتابیس. |
| `WebApi/Repositories/InMemoryUploadRepository.cs` | پیاده‌سازی حافظه‌ای قرارداد repository و CAS برای تست و اجرای بدون EF. |
| `WebApi/Data/AppDbContext.cs` | مدل EF، جدول نشست و ایندکس‌های پرس‌وجو. |
| `WebApi/Data/AppDbContextFactory.cs` | ساخت DbContext در design time برای ابزار EF. |
| `WebApi/Data/DatabaseBootstrap.cs` | آماده‌سازی schema و رسیدگی به دیتابیس قدیمی هنگام startup. |
| `WebApi/Data/Migrations/20260815120000_InitialUploadSessions.cs` | migration ایجاد schema اولیه نشست‌ها. |
| `WebApi/Data/Migrations/20260815140000_AddContentFingerprint.cs` | migration اضافه‌کردن fingerprint محتوا و پشتیبانی جست‌وجوی آن. |
| `WebApi/Data/Migrations/AppDbContextModelSnapshot.cs` | snapshot مدل برای محاسبه تغییر migration بعدی. |
| `WebApi/Domain/UploadSession.cs` | metadata نشست، اندازه، شمار بخش‌ها، وضعیت، تاریخ‌ها و شناسه فایل نهایی. |
| `WebApi/Domain/UploadSessionHead.cs` | projection ستون‌های لازم برای HEAD و GET شرطی: وضعیت، نسخه، اندازه، نام فایل نهایی، checksum و زمان‌ها. |
| `WebApi/Domain/UploadStatus.cs` | مقادیر پایدار وضعیت Pending، Completing، Completed، Expired، Aborted و Failed. |
| `WebApi/Domain/InitiateResult.cs` | نتیجه ایجاد یا استفاده از نشست موجود. |
| `WebApi/Domain/CompleteResult.cs` | نتیجه هماهنگی complete برای ترجمه به پاسخ HTTP. |
| `WebApi/Domain/Events/UploadCompletedEvent.cs` | داده رخداد تکمیل. |
| `WebApi/Domain/Events/UploadAbortedEvent.cs` | داده رخداد لغو. |
| `WebApi/Domain/Events/UploadFailedEvent.cs` | داده رخداد شکست. |

### قراردادها و ذخیره‌سازی

| فایل | مسئولیت |
| --- | --- |
| `WebApi/Interfaces/IUploadService.cs` | قرارداد lifecycle آپلود برای کنترلر و worker. |
| `WebApi/Interfaces/IUploadRepository.cs` | قرارداد persistence، سهمیه، dedupe، انقضا و CAS. |
| `WebApi/Interfaces/IFileStorage.cs` | قرارداد نوشتن، حذف، بررسی و ادغام بخش‌ها و بازکردن خروجی نهایی. |
| `WebApi/Interfaces/IBlobNodeClient.cs` | قرارداد object I/O، compose و health گره‌های blob. |
| `WebApi/Interfaces/IFileHasher.cs` | قرارداد SHA-256 روی stream یا مسیر فایل. |
| `WebApi/Interfaces/ISessionCache.cs` | قرارداد cache وضعیت نشست و invalidation. |
| `WebApi/Interfaces/IUploadEventHandler.cs` | قرارداد مصرف رویداد توسط handler. |
| `WebApi/Interfaces/IUploadEventPublisher.cs` | قرارداد انتشار رویدادهای آپلود. |
| `WebApi/Storages/FileSystemStorage.cs` | ذخیره بخش‌ها در فایل، ادغام روی دیسک، بررسی اندازه و مدیریت خروجی. |
| `WebApi/Storages/S3FileStorage.cs` | نگاشت بخش و خروجی به S3، عملیات object و ادغام فایل. |
| `WebApi/Storages/BlobNodeFileStorage.cs` | اجرای IFileStorage روی گره blob و ادغام با compose یا مسیر جایگزین. |
| `WebApi/Storages/HttpBlobNodeClient.cs` | کلاینت HTTP عملیات blob و resolver انتخاب گره برای نشست. |
| `WebApi/Storages/StorageOptions.cs` | مسیرها، محدودیت‌ها، TTL، سیاست checksum و تنظیم‌های عملکرد storage. |
| `WebApi/Storages/ObjectStorageOptions.cs` | endpoint، bucket و تنظیم اتصال object storage. |
| `WebApi/Options/BlobNodeOptions.cs` | فعال‌سازی، فهرست گره‌ها و تنظیم ارتباط blob. |
| `WebApi/Options/RedisOptions.cs` | تنظیم اتصال و cacheهای Redis. |
| `WebApi/Hashing/ContentFingerprint.cs` | محاسبه و نرمال‌سازی fingerprint نمونه ابتدا و انتهای فایل همراه اندازه. |
| `WebApi/Hashing/Sha256FileHasher.cs` | پیاده‌سازی پایه محاسبه SHA-256 فایل و stream. |
| `WebApi/Hashing/HardwareSha256FileHasher.cs` | پیاده‌سازی SHA-256 انتخابی در حالت Hardware. |
| `WebApi/Infrastructure/ChunkCrc32.cs` | محاسبه و مقایسه CRC32 هر بخش. |
| `WebApi/Infrastructure/ChunkDecompression.cs` | بازکردن stream فشرده طبق Content-Encoding پشتیبانی‌شده. |
| `WebApi/Infrastructure/TeeReadStream.cs` | مشاهده بایت‌ها در حین خواندن stream، برای مسیری مانند checksum. |
| `WebApi/Infrastructure/MultiInstanceOptions.cs` | تنظیم‌های حالات اجرای چندنمونه‌ای. |
| `WebApi/Infrastructure/MultiInstanceStartupGuard.cs` | اعتبارسنجی ترکیب تنظیمات چندنمونه‌ای در شروع پردازه. |

### رویداد، دسترسی و مشاهده‌پذیری

| فایل | مسئولیت |
| --- | --- |
| `WebApi/Events/IUploadEventBus.cs` | قرارداد صف انتشار و خواندن envelope. |
| `WebApi/Events/ChannelUploadEventBus.cs` | صف محدود درون‌پردازه‌ای برای ارسال رویداد به dispatcher. |
| `WebApi/Events/ChannelUploadEventPublisher.cs` | publisher ثبت‌شده در DI برای صف‌کردن رخدادها. |
| `WebApi/Events/CompositeUploadEventPublisher.cs` | publisher ترکیبی برای فراخوانی چند پیاده‌سازی انتشار. |
| `WebApi/Events/LoggingUploadEventPublisher.cs` | پیاده‌سازی publisher مبتنی بر لاگ. |
| `WebApi/Events/UploadEventDispatcherService.cs` | مصرف envelope و فراخوانی handlerهای ثبت‌شده. |
| `WebApi/Events/UploadEventEnvelope.cs` | قالب مشترک انتقال داده و نوع رویداد. |
| `WebApi/Events/RabbitMqOptions.cs` | تنظیم اتصال و مقصد انتشار RabbitMQ. |
| `WebApi/Events/Handlers/LoggingUploadEventHandler.cs` | ثبت رخداد پردازش‌شده در لاگ. |
| `WebApi/Events/Handlers/WebhookUploadEventHandler.cs` | ارسال رویداد به webhook و تعریف تنظیم‌های آن. |
| `WebApi/Events/Handlers/RabbitMqUploadEventHandler.cs` | ارسال رویدادهای فعال به RabbitMQ. |
| `WebApi/Auth/ApiKeyMiddleware.cs` | اعمال سیاست API key بر درخواست‌های مشمول. |
| `WebApi/Auth/AuthOptions.cs` | اتصال تنظیمات احراز هویت API key. |
| `WebApi/Audit/IAuditLogger.cs` | قرارداد ثبت اقدامات قابل ممیزی. |
| `WebApi/Audit/SerilogAuditLogger.cs` | ثبت audit با Serilog و فیلدهای ساختاریافته. |
| `WebApi/Metrics/IUploadMetrics.cs` | قرارداد شمارنده و snapshot متریک آپلود. |
| `WebApi/Metrics/UploadMetrics.cs` | جمع‌آوری آمار پردازه برای endpoint متریک. |
| `WebApi/Health/HealthCheckResponseWriter.cs` | قالب پاسخ JSON برای health endpointها. |
| `WebApi/Health/MongoHealthCheck.cs` | ping ?????? MongoDB ???? readiness. |
| `WebApi/Health/StorageHealthCheck.cs` | بررسی دسترسی به storage انتخابی برای readiness. |

### UI

| فایل | مسئولیت |
| --- | --- |
| `WebApp/Program.cs` | راه‌اندازی Razor Pages، خطا، HTTPS و static assets. |
| `WebApp/WebApp.csproj` | تعریف پروژه Razor و هدف net10.0. |
| `WebApp/appsettings.json` | پیکربندی پایه UI از جمله آدرس API. |
| `WebApp/appsettings.Development.json` | تنظیم‌های محیط Development در UI. |
| `WebApp/Properties/launchSettings.json` | پروفایل‌های اجرای محلی UI. |
| `WebApp/Pages/Index.cshtml` | فرم، پیشرفت، کنترل pause/resume و شناسه‌های DOM مورد استفاده اسکریپت. |
| `WebApp/Pages/Index.cshtml.cs` | PageModel صفحه آپلود و تأمین ApiBase از configuration. |
| `WebApp/Pages/Error.cshtml` | نمایش خطای UI و شناسه درخواست. |
| `WebApp/Pages/Error.cshtml.cs` | آماده‌سازی شناسه درخواست برای صفحه خطا. |
| `WebApp/Pages/Privacy.cshtml` | محتوای نمایشی صفحه Privacy. |
| `WebApp/Pages/Privacy.cshtml.cs` | PageModel صفحه Privacy. |
| `WebApp/Pages/_ViewImports.cshtml` | namespace و TagHelperهای مشترک Razor. |
| `WebApp/Pages/_ViewStart.cshtml` | انتخاب layout پیش‌فرض صفحات. |
| `WebApp/Pages/Shared/_Layout.cshtml` | پوسته مشترک، navigation و بارگذاری منابع. |
| `WebApp/Pages/Shared/_Layout.cshtml.css` | سبک ایزوله layout. |
| `WebApp/Pages/Shared/_ValidationScriptsPartial.cshtml` | بارگذاری اسکریپت‌های اعتبارسنجی فرم. |
| `WebApp/wwwroot/css/site.css` | سبک عمومی صفحات. |
| `WebApp/wwwroot/js/site.js` | ورودی جاوااسکریپت عمومی قالب. |
| `WebApp/wwwroot/js/upload.js` | chunk‌بندی، ارسال موازی، پیشرفت، retry، fingerprint، SHA-256، pause/resume و polling. |
| `WebApp/wwwroot/favicon.ico` | آیکن تب مرورگر. |

### تست، اجرا و مستندات

| فایل | مسئولیت |
| --- | --- |
| `FileUploader.sln` | ورودی solution برای IDE و ابزارهای dotnet. |
| `.dockerignore` | ??? ?????????? ???? ? ???? ????? ?? Docker build context. |
| `Dockerfile` | ساخت image سرویس API؛ مرحله `slim` (chiseled، non-root، SQLite، Workstation GC، لاگ فقط stdout) و مرحله پیش‌فرض `final` برای Compose چندنمونه‌ای و CI. |
| `docker-compose.yml` | اجرای تک‌نمونه با کمترین منابع: target `slim`، محدودیت CPU و حافظه، root فقط‌خواندنی و volume داده. |
| `docker-compose.multi.yml` | آزمایش چند API با زیرساخت و ذخیره‌سازی مشترک. |
| `.github/workflows/proofs.yml` | اجرای بررسی‌های خودکار پروژه در GitHub Actions. |
| `.gitignore` | قواعد خروج فایل‌های محلی و تولیدی از tracking. |
| `.vscode/settings.json` | تنظیم‌های workspace در VS Code. |
| `.codex/hooks.json` | تعریف hookهای Codex در این workspace. |
| `skills-lock.json` | ثبت منابع و نسخه نصب مهارت‌ها. |
| `tests/WebApi.Tests/WebApi.Tests.csproj` | پروژه xUnit و وابستگی به API. |
| `tests/WebApi.Tests/CasCoordinationTests.cs` | آزمون complete، رقابت CAS، abort، انقضا و نشست Completing گیرکرده. |
| `tests/WebApi.Tests/MemoryPathTests.cs` | آزمون برابری fingerprint جریانی با تعریف مرجع، مقایسه hex بدون تخصیص، پاک‌سازی SessionCache و نوشتن chunk از خواندن‌های کوچک. |
| `tools/StorageBench/StorageBench.csproj` | پروژه خط فرمان benchmark ذخیره‌سازی. |
| `tools/StorageBench/Program.cs` | اجرای سنجش مسیرهای storage با پارامترهای benchmark. |
| `tools/proofs/http-proofs.sh` | بررسی رفتار HTTP against API در حال اجرا. |
| `README.md` | معرفی، نقشه معماری، راه‌اندازی و اصول سازگاری و صحت داده. |
| `BACKLOG.md` | فهرست کارهای باز و گزینه‌های توسعه. |
| `docs/BENCH.md` | روش اجرای benchmark و تفسیر نتایج. |
| `docs/BLOG-FA.md` | مقاله فارسی درباره معماری و عملکرد پروژه. |
| `docs/CLIENT-CONTRACT.md` | قرارداد API برای کلاینت، ترتیب درخواست، وضعیت‌ها و خطاها. |
| `docs/CONFIG.md` | مرجع تنظیمات و رفتار وابسته به پیکربندی. |
| `docs/MONGODB-REDIS.md` | ?????? ?????? ? rollback metadata ? ???? ?????? Stream. |
| `docs/MIGRATIONS.md` | مسیر migration و وضعیت دیتابیس موجود. |
| `docs/MULTI-INSTANCE.md` | طراحی و اجرای چندنمونه‌ای و شرایط هماهنگی. |
| `docs/OWNED-BLOB-NODES.md` | قرارداد و طراحی گره‌های blob اختصاصی. |
| `docs/PERFORMANCE-ROADMAP.md` | اولویت‌ها و وضعیت بهینه‌سازی‌ها. |
| `docs/PROOFS.md` | ماتریس آزمون‌ها، مراحل اجرا و معیار قبولی. |
| `docs/PROXY.md` | راهنمای reverse proxy برای مسیر آپلود و استقرار. |
| `agent.md` | روال توسعه، انتخاب مهارت و اعتبارسنجی تغییر. |
| `memory.md` | نقشه مسئولیت فایل‌ها و شواهد روابط ماژول‌ها. |

فایل‌های کتابخانه‌ای در `WebApp/wwwroot/lib/` نسخه‌های توزیع، مجوز و source map وابستگی‌های UI هستند. `WebApi/.DS_Store` metadata سیستم‌عامل است. `.agents/skills/` دستورالعمل‌ها و منابع مهارت‌ها را نگه می‌دارد. `.codex/skills/graphify/` راهنمای پیمایش، استخراج، به‌روزرسانی و export گراف را نگه می‌دارد. `graphify-out/` شامل گراف JSON، نمای HTML، گزارش، manifest، برچسب‌ها و cache تولیدشده است. پوشه‌های `.git`، `bin` و `obj` داده Git و خروجی build هستند.
