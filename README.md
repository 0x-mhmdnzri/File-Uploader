# File Uploader

**S3-inspired, own data-plane file service** for very large uploads — resumable, parallel, multi-instance ready, **integrity-first**.

[![.NET](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![Architecture](https://img.shields.io/badge/architecture-hexagonal-0ea5e9)](#architecture)
[![Integrity](https://img.shields.io/badge/integrity-server%20SHA--256%20always-dc2626)](#consistency-vs-integrity)
[![Multi-instance](https://img.shields.io/badge/multi--instance-CAS%20%2B%20shared%20store-16a34a)](#multi-instance-p4)
[![Client](https://img.shields.io/badge/client-non--blocking%20hash-f59e0b)](#client-performance)
[![Proofs](https://img.shields.io/badge/proofs-unit%20%2B%20HTTP%20%2B%20CI-8b5cf6)](#proofs--quality)
[![Branch](https://img.shields.io/badge/branch-dev-blue)](https://github.com/0x-mhmdnzri/File-Uploader/tree/dev)

> Upload **5 GB – 20 GB+** with chunked parallel transfers, **disk-as-truth** part verification, **SQLite CAS** so only one node merges under a load balancer, and **mandatory server-side SHA-256** so content integrity is never optional — **no sticky sessions required**.

---

## Table of contents

- [تغییرات اخیر: SQLite، فشرده‌سازی و حذف فایل تکراری](#recent-changes)
- [Why this project](#why-this-project)
- [Consistency vs integrity](#consistency-vs-integrity)
- [Feature matrix](#feature-matrix)
- [Architecture](#architecture)
- [Performance engine (server)](#performance-engine-server)
- [Client performance](#client-performance)
- [Multi-instance (P4)](#multi-instance-p4)
- [API surface](#api-surface)
- [Security, quotas & observability](#security-quotas--observability)
- [Quick start](#quick-start)
- [Multi-node lab](#multi-node-lab-docker)
- [Proofs & quality](#proofs--quality)
- [Configuration](#configuration)
- [Documentation map](#documentation-map)
- [Roadmap](#roadmap)

---

<a id="recent-changes"></a>
## تغییرات اخیر: SQLite، فشرده‌سازی و حذف فایل تکراری

همه‌ی این تغییرات روی branch `perf/memory-docker-sqlite` کامیت شده‌اند.

### ۱. حذف MongoDB و PostgreSQL؛ فقط SQLite
- پکیج‌های `MongoDB.Driver` و `Npgsql`، ریپازیتوری و health check مونگو، و مسیر `--import-mongo` حذف شدند.
- `Database:Provider` فقط `Sqlite` را می‌پذیرد؛ هر مقدار دیگری برنامه را موقع شروع متوقف می‌کند.
- حالت multi-instance فقط روی یک میزبان با volume محلی مجاز است و باید `MultiInstance:SqliteSingleHostAcknowledged=true` تنظیم شود.
- Dockerfile، فایل‌های compose، اسکریپت proof و مستندات (از جمله `docs/REDIS.md`) به‌روز شدند.

### ۲. کتابخانه‌ی فشرده‌سازی `Compressor.Core` (از صفر، بدون وابستگی)
در پوشه‌ی [`Compressor/`](Compressor/README.md). این کتابخانه بدون کپی از zlib، zstd یا LZMA SDK نوشته شده.
- **کدک‌ها:** `stored`، `rle`، `huffman` (canonical، با طول محدود به روش package-merge)، `lzss` (hash chain + lazy) و `deflate`.
  خروجی `deflate` با zlib و `System.IO.Compression` در هر دو جهت سازگار است و wrapperهای gzip و zlib هم دارد.
- **کانتینر `.cmpz`:** بلوک‌های مستقل ۱ مگابایتی، هر بلوک با CRC32C، به‌همراه index و footer.
  به همین خاطر Range فقط بلوک‌های لازم را باز می‌کند و فشرده‌سازی موازی ممکن است.
- **حالت `auto`:** فرمت‌های از قبل فشرده (JPEG، PNG، ZIP، MP4 و…) و داده‌ی تصادفی را خام نگه می‌دارد و بقیه را با DEFLATE فشرده می‌کند.
- **ایمنی ورودی:** دیکدر ورودی را خصمانه فرض می‌کند. هر ورودی خراب فقط `InvalidDataException` می‌دهد، و محدودیت خروجی و حافظه جلوی decompression bomb را می‌گیرد.
- **CLI:** `cmp codecs | compress | decompress | pack | unpack`.
- **مستندات:** [FORMAT.md](Compressor/docs/FORMAT.md)، [ALGORITHMS.md](Compressor/docs/ALGORITHMS.md)، [RESULTS.md](Compressor/docs/RESULTS.md).
- **تست:** ۸۱۳ تست شامل round-trip، سازگاری با .NET، ورودی خراب، bomb و property test. اسکریپت `Compressor/build.ps1` (یا `build.sh`) format، build و تست را اجرا می‌کند.
- **هنوز انجام نشده:** range coder، FSE، BWT، LZMA، PPM، context mixing، BT4 match finder و FastCDC.

### ۳. فشرده‌سازی خودکار فایل‌های آپلودشده (worker پس‌زمینه)
- `complete` فقط تکه‌ها را merge و هش می‌کند، پس کاربر سریع `Completed` می‌گیرد.
- سرویس `CompressionBackgroundService` داخل خود برنامه اجرا می‌شود و هر ۱۰ ثانیه فایل‌های فشرده‌نشده را به `.cmpz` تبدیل می‌کند. فایل‌های قدیمی‌تر هم شامل این کار می‌شوند و لازم نیست چیزی را دستی اجرا کنید.
- قبل از جایگزینی، فایل `.cmpz` کامل دیکد می‌شود و طول و SHA-256 آن با دیتابیس مقایسه می‌شود. اگر بررسی رد شود، فایل خام دست‌نخورده می‌ماند.
- اول رکوردهای دیتابیس به نام جدید اشاره می‌کنند (هم فایل اصلی، هم تکراری‌ها). فایل خام بعد از ۱۲۰ ثانیه حذف می‌شود تا دانلودهای در جریان قطع نشوند.
- دانلود، `HEAD`، `Range` و `If-Range` همیشه بایت‌های اصلی را برمی‌گردانند. Content-Length و ETag تغییر نمی‌کنند.
- فایل‌های بالای ۲۵۶ مگابایت با سطح ۱ (سریع‌تر) فشرده می‌شوند.
- این کار بعد از crash از همان‌جا ادامه پیدا می‌کند، و در حالت multi-instance هر فایل با یک قفل فقط توسط یک node فشرده می‌شود.

### ۴. حذف فایل تکراری با امضای دوگانه (سمت سرور)
- **روش:** موقع `complete`، سرور روی بایت‌های دریافتی دو هش مستقل SHA-256 و XXH128 حساب می‌کند. فایل وقتی تکراری است که اندازه و هر دو هش با یک آپلود Completed یکی باشند و فایلش روی دیسک موجود باشد. در این حالت چیزی ذخیره نمی‌شود و تکه‌ها پاک می‌شوند.
- **فایل تا ۲۵۶ مگابایت** (`InlineDedupMaxBytes`): همان درخواست `complete` جواب `200` می‌دهد:
  `{"status":"Completed","duplicate":true,"existingUploadId":"..."}`
- **فایل بزرگ‌تر:** جواب `202` است و بعد `/status` مقدار `duplicateOf` را نشان می‌دهد.
- `/status` برای آپلود کامل‌شده `signatures: {sha256, xxh128}` و `duplicateOf` را هم برمی‌گرداند.
- آپلود تکراری از سهمیه‌ی فضا کم نمی‌کند.
- اگر هش اعلام‌شده توسط کلاینت با هش سرور یکی نباشد، آپلود هرگز تکراری حساب نمی‌شود.
- **هشدار:** dedup قدیمی زمان `initiate` (`DeduplicateByContent`) به هش کلاینت اعتماد می‌کند، و fingerprint نمونه‌ای‌اش ممکن است دو فایل متفاوت را یکی بداند. اگر کلاینت‌ها قابل‌اعتماد نیستند خاموشش کنید.

### ۵. دیتابیس
- دو ستون جدید `ContentXxh128` و `DuplicateOfId` اضافه شد. دیتابیس‌های SQLite قدیمی این ستون‌ها را موقع راه‌اندازی خودکار می‌گیرند.
- migrationهای EF در عمل هیچ‌وقت اجرا نمی‌شدند (ثبت نشده بودند) و schema با `EnsureCreated` ساخته می‌شود. جزئیات در [MIGRATIONS.md](docs/MIGRATIONS.md) است.

### ۶. تنظیمات جدید (`StorageOptions`)
```json
"DeduplicateOnComplete": true,
"InlineDedupMaxBytes": 268435456,
"Compression": {
  "Enabled": true, "Background": true, "SweepIntervalSeconds": 10, "BatchSize": 16,
  "SupersededGraceSeconds": 120, "MaxPauseSeconds": 30, "Codec": "auto", "Level": 1,
  "LargeFileThresholdBytes": 268435456, "LargeFileLevel": 1,
  "BlockSizeBytes": 1048576, "MaxDegreeOfParallelism": 1
}
```
توضیح هر گزینه در [CONFIG.md](docs/CONFIG.md) و [STORAGE-COMPRESSION-DEDUP.md](docs/STORAGE-COMPRESSION-DEDUP.md) است.

### ۷. نتایج اندازه‌گیری‌شده
روی Xeon E5-2650 v2 و .NET 10، تک‌رشته‌ای، میانه‌ی ۵ اجرا:

| داده | اندازه‌ی اصلی (بایت) | `.cmpz auto` (بایت) | `DeflateStream` با `SmallestSize` (بایت) |
|---|---|---|---|
| متن سورس | 1,031,291 | 324,437 | 321,970 |
| فایل DLL | 7,788,368 | 3,450,669 | 3,425,116 |
| داده‌ی تصادفی | 4,194,304 | 4,194,449 | 4,195,584 |

- **نقطه‌ضعف سرعت است:** فشرده‌سازی در سطح ۶ حدود ۱۰ مگابایت بر ثانیه است، یعنی ۲ تا ۳ برابر کندتر از .NET. چون کار در پس‌زمینه انجام می‌شود، زمان `complete` را زیاد نمی‌کند.
- **تست زنده:** یک فایل متنی ۲,۰۶۲,۵۸۲ بایتی ۶.۶ ثانیه بعد از `Completed` خودکار به `.cmpz` با حجم ۶۴۹,۶۶۹ بایت تبدیل شد و دانلودش درست بود.
- **تست‌های WebApi:** ۴۱ تست پاس شد.

### محدودیت‌ها
- فشرده‌سازی و dedup جدید فقط برای storage نوع FileSystem هستند و S3/blob-node تغییری نکرده‌اند.
- Dockerfile به‌روز شده، ولی در این محیط Docker نصب نبود و image ساخته و تست نشده.

---

## Why this project

Most “chunked upload” demos break under real conditions:

| Pain | What we do instead |
|------|---------------------|
| Lost chunk marks under concurrency | **Disk is source of truth**; in-memory is only a hint |
| Merge serializes on a global lock | **Pre-allocate + parallel offset writes** |
| Client hash blocks multi-GB start / end | **Non-blocking client hash**; **server always digests** |
| Skipping client hash skips integrity | **`AlwaysComputeFullChecksum`** — server SHA never optional |
| “HA” = sticky LB | **Shared metadata + shared parts + CAS** |
| Two nodes complete at once | `Pending → Completing → Completed/Failed` **CAS** |
| In-process locks as “distributed” | Explicit **non-goals** + fail-fast startup guard |

This is an **owned file service** (product plane = your volume / future blob nodes), not a thin wrapper around public S3 as the system of record.

---

## Consistency vs integrity

These are **two different guarantees**. Confusing them is how systems either race under a load balancer or silently accept corrupted bytes.

```mermaid
flowchart LR
  subgraph Consistency["Distributed consistency"]
    CAS[DB CAS lease]
    DISK[Shared parts + disk listing]
    IDEM[Idempotent PUT]
  end

  subgraph Integrity["Content integrity"]
    VER[Parallel part verify]
    MERGE[Single-pass merge]
    SHA[Server SHA-256 always]
  end

  PUT[Chunk PUTs] --> IDEM --> DISK
  COMPLETE[POST /complete] --> CAS
  CAS -->|one winner| VER --> MERGE --> SHA
  SHA --> DONE[Completed + stored digest]
```

### What each layer protects

| Layer | Mechanism | Failure mode if removed |
|-------|-----------|-------------------------|
| **Coordination** | CAS `Pending → Completing` (only one node wins) | Two nodes merge the same upload → torn final file / double-write |
| **Part truth** | Shared volume + list/verify on disk | Node-local memory says “all chunks here” when they are not |
| **Idempotent PUT** | Existence check before rewrite | Retry storms corrupt or thrash the same part |
| **Byte integrity** | **Server full-file SHA-256 on every complete** | Bit flips, truncated parts, silent garbage accepted as `Completed` |
| **Optional cross-check** | Client checksum compared when present | Weaker early detection only — **never** a substitute for server hash |

### Rules of the system

1. **CAS answers:** *Who is allowed to merge right now?*  
2. **Disk answers:** *Are all parts present and sized correctly?*  
3. **SHA-256 answers:** *Is the assembled object the intended bitstream?*  
4. **Client hash answers (optional):** *Did the browser’s view of the file match?* — useful cross-check for small files, **not** the distributed control plane.

### Why client SHA is not the multi-node safety net

- Standard **SHA-256 is sequential**. You cannot shard a single digest across cores and get the same official hash without changing the algorithm (Merkle trees ≠ SHA-256 of the whole file).
- Waiting for a browser to hash **7 GB+** after a fast parallel upload creates a multi-minute **“Verifying…”** stall that is pure client CPU — while the cluster already has the parts on shared storage.
- **Failover / LB races are prevented by CAS + shared store**, not by the browser finishing `subtle.digest`.

### Server policy (authoritative)

| Setting | Default | Meaning |
|---------|---------|--------|
| **`AlwaysComputeFullChecksum`** | **`true`** | Complete **always** runs full-file SHA-256, even if the client sent no checksum |
| **`SinglePassMergeAndHash`** | **`true`** | Merge and hash in one ordered disk pass (avoid reading the final object twice) |
| **`Hasher`** | `Hardware` | Prefer OS / hardware crypto on the server |

If the client **does** send a checksum and it disagrees with the server digest → complete **fails**, final object is deleted, session → `Failed` (`checksum_mismatch`).

> **Lab only:** set `AlwaysComputeFullChecksum: false` to skip digest for speed tests. Never do that in multi-instance production.

---

## Feature matrix

### Upload core

| Feature | Status | Notes |
|---------|--------|--------|
| Chunked upload (default **16 MB**) | ✅ | Client + server aligned |
| Parallel workers (browser) | ✅ | Adaptive 2–6 from throughput |
| Resume / status from disk listing | ✅ | `GET /status` → `received[]` |
| Idempotent chunk PUT | ✅ | `{ idempotent: true }` if part exists |
| Optional Content-Encoding | ✅ | `gzip` / `deflate` / `br` per chunk |
| Optional per-chunk CRC32 / SHA-256 | ✅ | CRC32 via lookup **table**; chunk SHA via WebCrypto |
| Client full-file SHA (≤512 MB) | ✅ | WebCrypto; **never blocks complete** |
| Client full-file SHA (>512 MB) | ✅ **skipped** | Server is authoritative; avoids end-of-upload stall |
| **Server full-file SHA on complete** | ✅ **always** | `AlwaysComputeFullChecksum` |
| Single-pass merge + hash | ✅ | Default on |
| Pre-allocated parallel merge mode | ✅ | Config alternative to single-pass |
| Orphan / TTL cleanup | ✅ | Cluster-safe CAS claim |
| Abort | ✅ | CAS `Pending → Aborted` |

### Multi-instance (P4.0–P4.5)

| Feature | Status | Notes |
|---------|--------|--------|
| Shared session metadata (EF + SQLite) | ✅ | Same-host replicas on one local volume when MultiInstance on |
| Optimistic concurrency (`Version`) | ✅ | |
| Complete lease CAS | ✅ | One node merges |
| Stable part key `{uploadId}/part/{index}` | ✅ | Shared volume friendly |
| Shared part store gate | ✅ | `SharedPartStoreConfigured` |
| Startup non-goals enforcement | ✅ | NG1 / NG2 / NG3 |
| Liveness / readiness probes | ✅ | `/health/live`, `/health/ready` |
| Client contract (no sticky) | ✅ | [docs/CLIENT-CONTRACT.md](docs/CLIENT-CONTRACT.md) |
| Unit + HTTP + two-node CI proofs | ✅ | [docs/PROOFS.md](docs/PROOFS.md) |
| Owned blob nodes design | ✅ design | [docs/OWNED-BLOB-NODES.md](docs/OWNED-BLOB-NODES.md) |
| EF migrations + bootstrap safety net | ✅ | [docs/MIGRATIONS.md](docs/MIGRATIONS.md) |
| At-rest compression (.cmpz) + two-signature dedup on complete | ✅ | [docs/STORAGE-COMPRESSION-DEDUP.md](docs/STORAGE-COMPRESSION-DEDUP.md) |

### Platform & DX

| Feature | Status |
|---------|--------|
| Hexagonal ports | ✅ |
| FileSystem product plane / S3 lab adapter | ✅ |
| API key auth + anonymous health | ✅ |
| Quotas, Serilog, audit, metrics, events | ✅ |
| Dev CORS any `localhost` / `127.0.0.1` | ✅ |
| WebApp `ApiBase` → `http://localhost:5073` | ✅ |

---

## Architecture

```mermaid
flowchart TB
  subgraph Clients
    Browser[Browser / SDK]
    OptHash[Optional client hash ≤512MB]
    Up[Parallel chunk PUT]
  end

  subgraph Edge
    LB[Load balancer<br/>no sticky required]
  end

  subgraph API["API nodes"]
    A1[API A]
    A2[API B]
  end

  subgraph Data plane
    PG[(SQLite<br/>session CAS)]
    VOL[Shared volume<br/>parts + finals]
  end

  Browser --> OptHash
  Browser --> Up
  OptHash -.->|optional cross-check| Up
  Up --> LB
  LB --> A1
  LB --> A2
  A1 --> PG
  A2 --> PG
  A1 --> VOL
  A2 --> VOL
```

**Complete path (winner node only)**

```mermaid
sequenceDiagram
  participant C as Client
  participant API as Winning API node
  participant DB as SQLite
  participant FS as Shared store

  C->>API: POST /complete (checksum optional)
  API->>DB: CAS Pending → Completing
  alt lost CAS
    API-->>C: conflict — poll status
  else won lease
    API->>FS: parallel verify all parts
    API->>FS: single-pass merge + SHA-256
    opt client sent checksum
      API->>API: compare digests
    end
    API->>DB: CAS Completing → Completed + store digest
    API-->>C: 200 + path
  end
```

**Ports & adapters**

| Port | Adapter(s) |
|------|------------|
| `IUploadRepository` | `EfUploadRepository` (SQLite) |
| `IFileStorage` | `FileSystemStorage` (product), `S3FileStorage` (lab) |
| `IFileHasher` | `HardwareSha256FileHasher` / `Sha256FileHasher` |
| `IUploadEventPublisher` | Channel bus → logging / webhook / RabbitMQ |

**Part layout**

```text
{TempPath}/{uploadId:N}/part/0
{TempPath}/{uploadId:N}/part/1
...
{FinalPath}/{fileName}
```

---

## Performance engine (server)

### Results (indicative)

| File size | Naive / early design | Current engine |
|-----------|----------------------|----------------|
| ~1 GB | ~90–120 s | **~25–40 s** |
| ~7 GB | ~20–30 min | **~6–10 min** transfer; complete dominated by **merge+hash IO** |
| 12 GB+ | Unstable / failed | **Stable** (limits permitting) |

*End-of-upload time on multi-GB files is intentionally mostly **server disk + SHA**, not browser JavaScript.*

### C# primitives

| Primitive | Role |
|-----------|------|
| **`Parallel.ForEachAsync`** | Parallel part verify / optional parallel merge |
| **`ConcurrentBag`** | Missing indexes without caller locks |
| **`Interlocked`** | Atomic on-disk byte totals |
| **`ConcurrentDictionary`** | Lock-free received hints (not truth) |
| **`SemaphoreSlim`** | Global disk IO gate |
| **`ArrayPool` + `Memory`/`Span`** | Lower GC on hot path |
| **EF CAS (`ExecuteUpdateAsync`)** | Cross-node complete / abort / expire |
| **Hardware hasher** | Full-file digest on complete |

---

## Client performance

Browser uploader: `WebApp/wwwroot/js/upload.js`.

### Full-file hash policy (current)

| File size | Client behavior | Why |
|-----------|-----------------|-----|
| **≤ 512 MB** | Optional **WebCrypto** one-shot in parallel with upload | Fast, hardware-backed when the browser allows |
| **> 512 MB** | **No client full-file SHA** | Sequential hash would stall the UI after a fast parallel upload |
| **At `complete`** | **Never awaits** an unfinished client hash | Sends checksum only if already ready; otherwise server-only digest |

Per-chunk integrity (when enabled by server):

- **CRC32** — classic **256-entry lookup table** (hash table) for O(1) per byte  
- **SHA-256** — prefers `crypto.subtle` over pure JS

### Upload workers

- Chunk size **16 MB**  
- **2–6** concurrent workers, adapted from measured MB/s  
- Pause / resume / cancel + `localStorage` resume + `GET /status`

### Dev wiring

| Setting | Value |
|---------|--------|
| WebApp `ApiBase` | `http://localhost:5073` |
| WebApi CORS (Development) | Any `localhost` / `127.0.0.1` origin |
| Profiles | API `http://localhost:5073` · App `http://localhost:5074` |

---

## Multi-instance (P4)

### Non-goals (`MultiInstance:Enabled=true`)

| ID | Non-goal |
|----|----------|
| **NG1** | In-process locks as cross-node coordination |
| **NG2** | Sticky LB as HA |
| **NG3** | External S3/MinIO as product data plane |

### Coordination

| Operation | CAS |
|-----------|-----|
| Complete | `Pending → Completing` → merge+hash → `Completed` / `Failed` |
| Abort | `Pending → Aborted` |
| Orphan cleanup | Expired claim → `Expired` (one winner deletes parts) |

### Health

| Endpoint | Meaning |
|----------|--------|
| `/health/live` | Process up |
| `/health/ready` | DB + storage writable |
| `/health` | Aggregate |

---

## API surface

| Method | Path | Purpose |
|--------|------|--------|
| `POST` | `/api/uploads/initiate` | Create session |
| `PUT` | `/api/uploads/{id}/chunk/{index}` | Idempotent part upload |
| `GET` | `/api/uploads/{id}/status` | Disk-backed progress |
| `POST` | `/api/uploads/{id}/complete` | CAS → verify → merge → **always SHA** → finish |
| `DELETE` | `/api/uploads/{id}` | Abort |
| `GET` | `/health/live` · `/health/ready` · `/health` | Probes |
| `GET` | `/api/metrics` | Snapshot |

### Client contract

1. Any healthy node may handle any step for an `uploadId`.  
2. Retry chunk PUT on 502/503/timeout.  
3. Rebuild progress from `GET /status`.  
4. On complete CAS conflict, poll until terminal.  
5. Client full-file checksum is **optional**; **server digest is mandatory**.  
6. If both exist and differ → complete fails (integrity).

---

## Security, quotas & observability

- API key middleware; `/health*` anonymous by default  
- Extension allow/block lists; max file / chunk size  
- Quotas: pending per IP; stored bytes global & per IP  
- Serilog + audit; domain events (log / webhook / RabbitMQ)  
- Health: database + storage probes  

---

متادیتا فقط در SQLite ذخیره می‌شود. برای فعال‌سازی Redis به [راهنمای Redis](docs/REDIS.md) مراجعه کنید.

## Quick start

```bash
git clone https://github.com/0x-mhmdnzri/File-Uploader.git
cd File-Uploader
git checkout dev

dotnet run --project WebApi --launch-profile http
# other terminal
dotnet run --project WebApp --launch-profile http
```

Open **http://localhost:5074** → API **http://localhost:5073**.

> Boot applies **EF migrations** (with schema safety net). Broken lab DB → delete `uploads.db` or see [docs/MIGRATIONS.md](docs/MIGRATIONS.md).

```bash
dotnet test tests/WebApi.Tests/WebApi.Tests.csproj -v n
chmod +x tools/proofs/http-proofs.sh && BASE=http://localhost:5073 ./tools/proofs/http-proofs.sh
```

---

## Multi-node lab (Docker)

From the project root, start the stack in PowerShell:

```powershell
docker compose -f docker-compose.multi.yml up --build --wait
```

If Docker Hub is unreachable, run these two commands in the same PowerShell session to use the Chabokan mirror:

```powershell
$env:UPLOADER_DOCKERHUB_PREFIX = "mirror2.chabokan.net/"
docker compose -f docker-compose.multi.yml up --build --wait
```

This prefix applies to the NGINX, Redis, and Python (proof seeding) images. The API build pulls its
.NET base images from Microsoft Container Registry.

NGINX listens at `http://localhost:5073`. Compose starts two API replicas by default.

To scale the API to four replicas, run:

```powershell
docker compose -f docker-compose.multi.yml up -d --scale api=4
```

NGINX refreshes the API addresses through Docker DNS and balances by least connections.

To run the integration and end-to-end proofs:

```bash
python3 tools/proofs/multi-node.py
```

The integration proof reaches both replicas directly using their dynamically allocated loopback ports.
The end-to-end proof uses NGINX, stops each replica in turn, and verifies upload resume, download, and recovery of a persisted completion.

All replicas require the same temp and final storage. The shared filesystem must support cross-node
exclusive file locks and atomic rename in the part directory. The Compose lab uses a single Docker
host, NGINX, Redis and a shared volume holding both the SQLite file and the parts. Production availability across host failures requires
redundant ingress, a replicated metadata database, and highly available shared storage.

CI runs the proof in `.github/workflows/proofs.yml`.

---

## Proofs & quality

| Layer | Proves |
|-------|--------|
| xUnit CAS | One winner for complete / abort / expire |
| `http-proofs.sh` | Happy path, idempotent PUT, double-complete |
| Docker two-node | Shared volume, shared SQLite, and failover through NGINX |
| GitHub Actions | Gate on `dev` / `main` |

---

## Configuration

```json
{
  "Database": { "Provider": "Sqlite" },
  "ConnectionStrings": { "Default": "Data Source=uploads.db" },
  "MultiInstance": {
    "Enabled": false,
    "SharedPartStoreConfigured": false,
    "SqliteSingleHostAcknowledged": false,
    "ForbidExternalObjectStoreAsProductPlane": true
  },
  "StorageOptions": {
    "Provider": "FileSystem",
    "TempPath": "temp",
    "FinalPath": "uploads",
    "MaxFileSizeBytes": 21474836480,
    "MaxConcurrentDiskIo": 8,
    "MergeParallelism": 4,
    "SinglePassMergeAndHash": true,
    "AlwaysComputeFullChecksum": true,
    "Hasher": "Hardware"
  },
  "Auth": {
    "Enabled": false,
    "ApiKey": "",
    "AnonymousPathPrefixes": [ "/health", "/swagger" ]
  }
}
```

| Key | Production guidance |
|-----|---------------------|
| `AlwaysComputeFullChecksum` | **Keep `true`** |
| `SinglePassMergeAndHash` | `true` when complete is hash/IO bound |
| `MultiInstance:Enabled` | Requires same-host replicas on one local SQLite volume + shared part store |

WebApp: `"ApiBase": "http://localhost:5073"`.

---

## Documentation map

| Doc | Content |
|-----|--------|
| [MULTI-INSTANCE.md](docs/MULTI-INSTANCE.md) | Non-goals, CAS, shared store, LB |
| [CLIENT-CONTRACT.md](docs/CLIENT-CONTRACT.md) | Retries, status, complete |
| [PROXY.md](docs/PROXY.md) | nginx / Caddy / k8s |
| [PROOFS.md](docs/PROOFS.md) | Proof runbook |
| [MIGRATIONS.md](docs/MIGRATIONS.md) | EF migrate |
| [OWNED-BLOB-NODES.md](docs/OWNED-BLOB-NODES.md) | Future data plane |
| [CONFIG.md](docs/CONFIG.md) | Settings |
| [STORAGE-COMPRESSION-DEDUP.md](docs/STORAGE-COMPRESSION-DEDUP.md) | Compression at rest, duplicate uploads |
| [BACKLOG.md](BACKLOG.md) | Checklist |

---

## Design principles

1. **Disk is truth** for parts; **CAS is truth** for who may merge.  
2. **Server SHA-256 is mandatory** for completed objects (`AlwaysComputeFullChecksum`).  
3. **Client hash is optional UX**, never the distributed control plane, and must **not block** complete.  
4. **Bound concurrency** — parallelism without an IO gate regresses p99.  
5. **No sticky LB for correctness.**  
6. **Fail fast at boot** when multi-instance is claimed without prerequisites.  
7. **Prove it** — unit CAS, HTTP scripts, two-node compose, CI.

---

## Roadmap

| Item | Status |
|------|--------|
| Blob node implementation (D8) | Future |
| WASM client hash for medium files | Optional |
| Provider-split EF migrations | Only if needed |

---

**Maintainer:** Mohammad Nazari  
**.NET 10 · high-throughput IO · CAS coordination · mandatory content integrity**

```bash
git checkout dev && dotnet run --project WebApi --launch-profile http
```
