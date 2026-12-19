# Compression at rest and duplicate detection

Both features apply to the `FileSystem` storage provider (the default). S3 and blob-node storage keep
their previous behavior.

## Flow at complete

```
complete ──► CAS Pending→Completing
            │
            ├─ size ≤ InlineDedupMaxBytes?  hash parts now (SHA-256 + XXH128, one read, nothing written)
            │      └─ duplicate found? ──► Completed, duplicateOf = original, parts deleted ──► 200 + existingUploadId
            │
            └─ enqueue job ──► 202
                   job: hash parts (unless the request already did)
                        ├─ duplicate found? ──► Completed as pointer, parts deleted
                        └─ else: merge parts ──► {id}_{name} (plain) ──► Completed
                                          (Compression.Background = false: parts ──► .cmpz directly)

CompressionBackgroundService (in-process, every SweepIntervalSeconds = 10 s):
    oldest Completed rows whose file is not .cmpz (BatchSize = 16 per pass)
      ──► {file}.cmpz.pending ──► decode it again, check length + SHA-256 ──► rename to {file}.cmpz
      ──► UPDATE every row with FinalFileName = {file} (originals and duplicates) ──► {file}.cmpz
    later pass, after SupersededGraceSeconds (120 s) and no row names it: delete the plain {file}
```

## Background compression worker

Compression runs inside the API process as a hosted service (`WebApi/BackgroundServices/CompressionBackgroundService.cs`),
started automatically with the app; nothing has to be run by hand. Completion therefore costs only merge + hash, and
the client sees `Completed` before compression starts. The worker also compresses files stored by older builds.

- **Verified before use.** The new container is decoded completely and its length and SHA-256 must equal the row's
  values before it replaces anything. A file that fails (for example, changed on disk) stays plain, is logged as an
  error, and is skipped until restart.
- **No broken downloads.** Rows are repointed first; the plain file is deleted only after the grace period, so a
  download that already read the old name still opens it. Plain files are opened with `FileShare.Delete`; if a delete
  still fails it is retried on the next pass.
- **Crash-safe.** Every step can be repeated: a leftover `.pending` is deleted after 6 hours, a finished `.cmpz` whose
  rows were not yet repointed is verified and reused, and a plain file with a `.cmpz` sibling is deleted once unreferenced.
- **Multi-instance.** A per-file lock on the shared volume lets only one node compress a given file.
- **Yields to completions.** It runs on its own thread and waits while this instance is completing an upload, at most
  `MaxPauseSeconds` (30 s) per file. It gives up its disk slot while waiting.
- **Cost.** One file at a time, single-threaded by default (`MaxDegreeOfParallelism = 1`), about 21–27 MB/s at
  level 1 (the default) and 6–10 MB/s at level 6 on the measured machine. Until a file is compressed
  it is served plain, so nothing waits for the worker.

**Duplicate** = a Completed upload with the same `TotalSize`, the same server-computed SHA-256 **and** the same
server-computed XXH128, whose stored file still exists (for `.cmpz`, the container's recorded original length
must also equal the size). Two unrelated functions must both collide for a false match. A duplicate:

- stores nothing (no final file; its parts are deleted),
- gets `FinalFileName` = the original's file and `DuplicateOfId` = the original upload (never a duplicate's id),
- does not count against `MaxTotalStoredBytes` / `MaxStoredBytesPerIp`.

If the client declared a SHA-256 (at initiate or complete) and it differs from what the server computed, the upload
is never treated as a duplicate; the normal path then fails it with `checksum_mismatch`.

The pre-existing initiate-time dedup (`DeduplicateByContent`) is separate: it trusts a hash the *client* sends before
uploading, and its sample fingerprint (`contentFingerprint`, first and last 1 MiB + size) can match files that differ
in the middle. Complete-time dedup has neither weakness. Turn the initiate-time one off if clients are untrusted.

## Storage format

New final files are `.cmpz` containers written by `Compressor.Core` (see
`Compressor/docs/FORMAT.md`): independent blocks (default 1 MiB) each with a CRC32C, an index and a footer.

- `codec = auto`: blocks that start like JPEG/PNG/ZIP/MP4/… or have near-random byte entropy are stored as-is;
  the rest are DEFLATE-compressed; any block that does not shrink is stored raw.
- `GET /content` wraps the file in a seekable decompressing stream whose `Length` is the original size, so
  `Range`, `If-Range` and `HEAD` behave exactly as before. A range read decodes only the blocks it overlaps.
- Every block's CRC32C is checked when it is read; a corrupt block fails the read instead of serving wrong bytes.
- Files stored before this change (no `.cmpz` suffix) are served unchanged.

Memory per merge ≈ `MaxDegreeOfParallelism × 2 × BlockSizeBytes` + under 1 MB of DEFLATE state per worker; per
download ≈ two blocks. Neither depends on file size.

Measured on one machine (Xeon E5-2650 v2, .NET 10, single thread; full table in
`Compressor/docs/RESULTS.md`), `.cmpz auto` level 6 stored 1,031,291 bytes of source text in 324,437 bytes and a
7,788,368-byte .NET DLL in 3,450,669 bytes; 4 MiB of random bytes grew by 145 bytes. Compression speed at level 6
was about 6–10 MB/s, which is why level 1 is the default (about 21–27 MB/s on the same files, ratio 2.88
instead of 3.18 on the text). Raise `Compression.Level` to trade CPU for disk space.

## Schema

Two nullable columns on `UploadSessions`: `ContentXxh128` (hex) and `DuplicateOfId`. A database created by an
older build gets them at startup (`DatabaseBootstrap` adds missing columns; idempotent). The schema is created
with `EnsureCreated`: the EF migrations in `WebApi/Data/Migrations` are not registered with `AppDbContext`
(no `[DbContext]` attribute) and are never applied.
