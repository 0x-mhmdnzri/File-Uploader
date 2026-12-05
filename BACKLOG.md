# بک‌لاگ File Uploader API

تاریخ ۲۰۲۶-۱۲-۰۵. دامنه کار، API، ذخیره‌سازی، بهینه‌سازی و عملیات سرویس است. WebApp کلاینت تست است.

## P0 — مهاجرت و آمادگی انتشار

| شناسه | کار | معیار پذیرش |
| --- | --- | --- |
| MIG-01 | اجرای import روی snapshot واقعی SQL و MongoDB مقصد | تعداد نشست‌ها و metadata مطابق باشد. نمونه‌های pending، completed و expired از مسیر API بررسی شوند. اجرای مجدد بدون تغییر منبع موفق باشد و تعارض گزارش شود. |
| MIG-02 | تمرین cutover و بازیابی | writer قدیمی قبل از cutover متوقف شود. بکاپ metadata و فایل‌ها restore شود. روش بازگرداندن تغییرات پس از cutover پیش از انتشار مشخص باشد. |
| OPS-01 | اجرای proof دو نمونه با MongoDB و Redis واقعی | upload، دانلود، CAS، crash worker و بازیابی pending بررسی شوند. نتیجه جداگانه برای MongoDB و Redis ثبت شود. |
| PERF-01 | ثبت خط پایه و مقایسه قبل و بعد | throughput، p50/p95/p99 برای initiate و chunk/status، Redis RTT، MongoDB explain، CPU و RAM در بار یکسان ثبت شوند. |

## P0 — امنیت پیش از دسترسی بیرونی

موارد زیر از مراحل threat model، کنترل پلتفرم، بازبینی کد و اثبات دفاعی مهارت [hamkara-api-security](.agents/skills/hamkara-api-security/SKILL.md) استخراج شده‌اند. وضعیت همه موارد این بخش باز است.

| شناسه | مرجع مهارت | کار و معیار پذیرش |
| --- | --- | --- |
| SEC-01 | 03، 05 | مالکیت نشست را در chunk، complete، status، content و abort با هویت معتبر enforce کنید. دو هویت مصنوعی را از مسیر عادی API بررسی کنید و نبود تغییر داده پس از رد درخواست را اثبات کنید. |
| SEC-02 | 10، 12، 14 | MongoDB و Redis روی شبکه خصوصی با TLS و هویت مجزا اجرا شوند. حساب runtime و حساب import/index تفکیک شوند. ACL Redis به namespace و فرمان‌های لازم محدود شود. دسترسی با حساب فاقد مجوز در محیط تست رد شود. |
| SEC-03 | 09، 10، 14 | secret را از config متنی و image خارج کنید. چرخش API key، MongoDB، Redis، webhook و RabbitMQ را مستند و تمرین کنید. لاگ‌ها URI، credential و هدر محرمانه را ثبت نکنند. |
| SEC-04 | 02، 06، 08 | سقف بایت پس از decompression، طول metadata، حجم کل و شمار عملیات همزمان را در API و storage اعمال کنید. ورودی مصنوعی بیش از حد با status تعریف‌شده رد شود و chunk ناقص باقی نماند. |
| SEC-05 | 02، 05، 08 | سیاست dedupe را به محدوده مالکیت و اثبات صحت محتوا محدود کنید. fingerprint نمونه‌ای فقط برای یافتن کاندید و SHA-256 کامل برای تأیید سیاست مصوب استفاده شود. |
| SEC-06 | 10، 12، 13 | ingress، forwarded headers فقط از پراکسی معتبر، TLS، Host allowlist و CORS مقصد واقعی را تنظیم کنید. دسترسی بیرونی به metrics، Swagger و جزئیات readiness بررسی شود. |
| SEC-07 | 09، 11، 15 | خطاهای بیرونی عمومی و audit با فیلدهای ساختاریافته محدود باشد. correlation ID، هشدار خطاهای اعتبارسنجی/مجوز و retention با لاگ مصنوعی اثبات شود. |
| SEC-08 | 06، 10، 14 | مقصد webhook را به endpointهای مجاز محدود کنید. دسترسی شبکه خروجی، TLS verification و چرخش رمز را با تنظیمات و تست پذیرش بررسی کنید. |
| SEC-09 | 10، 15، 16 | NuGet و imageها را در CI برای وابستگی‌های آسیب‌پذیر و پشتیبانی runtime بررسی کنید. اسکن secret و build غیر root را به بررسی انتشار اضافه کنید. |

## P1 — پایداری و عملکرد

| شناسه | کار | معیار پذیرش |
| --- | --- | --- |
| REL-01 | outbox MongoDB برای رویداد lifecycle | رویداد با metadata ثبت شود. قطعی میان CAS و XADD، restart و مصرف تکراری با کلید idempotency آزموده شوند. |
| REL-02 | تحویل قابل ردیابی به webhook و RabbitMQ | موفقیت هر handler ثبت شود. retry محدود، dead-letter، هشدار lag و سقف ظرفیت stream به سیاست مصوب متصل شوند. |
| REL-03 | صف پایدار complete | انتقال به صف مشترک پس از طراحی claim و fencing برای عملیات merge و پاک‌سازی فایل. در crash بین CAS و enqueue و پس از نوشتن فایل، نتیجه بدون ادغام همزمان بازیابی شود. |
| REL-04 | بکاپ و بازیابی مستقل MongoDB، فایل‌ها و Redis | RPO/RTO با restore آزمایشی و سنجش قابلیت دانلود ثبت شود. Redis stream سیاست persistence و eviction مناسب داشته باشد. |
| PERF-02 | کاهش هزینه quota و listing | با داده نماینده explain و پروفایل I/O ثبت شود. در صورت غالب بودن quota، شمارنده اتمیک با آزمون رقابت طراحی شود. |
| PERF-03 | ظرفیت‌سنجی Redis | latency، pending، lag، اندازه stream و consumerهای بدون مصرف اندازه‌گیری شوند. سیاست پاک‌سازی consumer و کنترل ظرفیت با آزمون بار بررسی شود. |
| STORE-01 | عملیاتی‌کردن BlobNodes | proof compose، خرابی گره و بازیابی فایل با دو نمونه ارائه شود. |
