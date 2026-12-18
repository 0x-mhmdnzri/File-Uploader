# Redis

متادیتای نشست‌ها فقط در SQLite نگه‌داری می‌شود. داده فایل‌ها و chunkها در storage provider باقی می‌ماند.

با تنظیم `Redis__ConnectionString`، Redis برای cache و Redis Streams فعال می‌شود. تنظیم `Redis__Database` پیش‌فرض `-1` دارد و از دیتابیس پیش‌فرض اتصال استفاده می‌کند. `Redis__KeyPrefix` باید بین محیط‌های مستقل متفاوت باشد. در Redis Cluster از DB 0 استفاده کنید. Stream به Redis 6.2 یا بالاتر نیاز دارد. lab از Redis 7.4 استفاده می‌کند.

## پردازش رویداد

Stream از consumer group مشترک، reclaim پیام pending پس از پنج دقیقه و تأیید پیام پس از dispatch استفاده می‌کند. پس از تأیید، رکورد از Stream حذف می‌شود. در restart یا خطای تأیید، handler ممکن است رویداد را دوباره ببیند. قرارداد فعلی handlerها ثبت خطای ارسال است و ACK تأیید تحویل موفق به webhook یا RabbitMQ محسوب نمی‌شود. SQLite و Redis تراکنش مشترک ندارند. تکمیل آپلود همچنان از صف داخلی استفاده می‌کند. outbox، retry مقصد و صف پایدار complete در [BACKLOG.md](../BACKLOG.md) هستند.

برای lab مستقل، [docker-compose.multi.yml](../docker-compose.multi.yml) دو API با یک فایل SQLite مشترک روی یک volume محلی و Redis را اجرا می‌کند. تنظیمات lab برای محیط عمومی مناسب نیستند.
