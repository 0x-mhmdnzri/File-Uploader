# انتقال metadata به MongoDB

MongoDB پایگاه پیش‌فرض API است. API روی میزبان به `127.0.0.1:27017` وصل می‌شود. در صورت نیاز به حساب، URI کامل را با تنظیم امن محیط اجرا در `MongoDb__ConnectionString` قرار دهید. `MongoDb__Database` به‌صورت پیش‌فرض `file_uploader` است. ایجاد و بررسی ایندکس در startup انجام می‌شود. داده فایل‌ها و chunkها در storage provider باقی می‌ماند.

با تنظیم `Redis__ConnectionString`، Redis برای cache و Redis Streams فعال می‌شود. تنظیم `Redis__Database` پیش‌فرض `-1` دارد و از دیتابیس پیش‌فرض اتصال استفاده می‌کند. `Redis__KeyPrefix` باید بین محیط‌های مستقل متفاوت باشد. در Redis Cluster از DB 0 استفاده کنید. Stream به Redis 6.2 یا بالاتر نیاز دارد. lab از Redis 7.4 استفاده می‌کند.

## انتقال از SQLite یا PostgreSQL

1. از دیتابیس SQL و مسیرهای فایل بکاپ بگیرید. ورودی‌های جدید را متوقف کنید و اجازه دهید jobهای complete تمام شوند. در طول import نویسنده SQL و MongoDB فعال نباشد.
2. `MongoDb__ImportSourceProvider` را روی `Sqlite` یا `Postgres` بگذارید. `ConnectionStrings__Default` باید به منبع موجود اشاره کند. SQLite با حالت read-only باز می‌شود. برای PostgreSQL از حساب فقط خواندنی استفاده کنید. منبع باید schema فعلی پروژه را داشته باشد.
3. `Database__Provider=MongoDb` و تنظیمات مقصد را اعمال کنید و دستور زیر را اجرا کنید.

```powershell
dotnet run --project WebApi -- --import-mongo
```

هر نشست با همان ID، وضعیت و نسخه منتقل می‌شود. اجرای مجدد رکورد همسان را قبول می‌کند و روی تعارض متوقف می‌شود. تعداد نشست‌های تأییدشده در لاگ پایان ثبت می‌شود. شکست ممکن است مقصد را با import جزئی باقی بگذارد. پس از رفع خطا، روی همان snapshot دوباره اجرا کنید. قبل از باز کردن ترافیک، تعداد، وضعیت‌ها و دانلود نمونه را با منبع تطبیق دهید و همان storage را در دسترس نگه دارید.

برای rollback پیش از اولین نوشتن در MongoDB، `Database__Provider` را به provider قبلی برگردانید. پس از نوشتن، انتقال تغییرات تازه از MongoDB به SQL به برنامه جداگانه نیاز دارد. تغییر صرف provider باعث می‌شود داده‌های جدید برای مسیر SQL قابل مشاهده نباشند.

## پردازش رویداد

Stream از consumer group مشترک، reclaim پیام pending پس از پنج دقیقه و تأیید پیام پس از dispatch استفاده می‌کند. پس از تأیید، رکورد از Stream حذف می‌شود. در restart یا خطای تأیید، handler ممکن است رویداد را دوباره ببیند. قرارداد فعلی handlerها ثبت خطای ارسال است و ACK تأیید تحویل موفق به webhook یا RabbitMQ محسوب نمی‌شود. MongoDB و Redis تراکنش مشترک ندارند. تکمیل آپلود همچنان از صف داخلی استفاده می‌کند. outbox، retry مقصد و صف پایدار complete در [BACKLOG.md](../BACKLOG.md) هستند.

برای lab مستقل، [docker-compose.multi.yml](../docker-compose.multi.yml) دو API، MongoDB و Redis را اجرا می‌کند. برای MongoDB موجود روی میزبان، API را مستقیم با URI همان نمونه اجرا کنید. تنظیمات lab برای محیط عمومی مناسب نیستند.
