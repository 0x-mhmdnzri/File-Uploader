# Configuration reference

SQLite تنها دیتابیس متادیتا است. Redis در [راهنمای Redis](REDIS.md) توضیح داده شده است.

## StorageOptions (merge / IO / integrity / quotas)

```json
"StorageOptions": {
  "Provider": "FileSystem",
  "TempPath": "temp",
  "FinalPath": "uploads",
  "PendingTtlHours": 24,
  "CleanupIntervalMinutes": 60,
  "MaxFileSizeBytes": 21474836480,
  "MaxChunkSizeBytes": 33554432,
  "MaxPendingSessionsPerIp": 5,
  "MaxTotalStoredBytes": 214748364800,
  "MaxStoredBytesPerIp": 53687091200,
  "MaxConcurrentDiskIo": 8,
  "MergeParallelism": 4,
  "SinglePassMergeAndHash": false,
  "RequireChunkCrc32": false,
  "RequireChunkSha256": false,
  "SessionCacheTtlSeconds": 30,
  "Hasher": "Hardware",
  "DeduplicateOnComplete": true,
  "InlineDedupMaxBytes": 268435456,
  "Compression": {
    "Enabled": true,
    "Background": true,
    "SweepIntervalSeconds": 10,
    "BatchSize": 16,
    "SupersededGraceSeconds": 120,
    "MaxPauseSeconds": 30,
    "Codec": "auto",
    "Level": 1,
    "LargeFileThresholdBytes": 268435456,
    "LargeFileLevel": 1,
    "BlockSizeBytes": 1048576,
    "MaxDegreeOfParallelism": 1
  },
  "AllowedExtensions": [],
  "BlockedExtensions": [ "exe", "bat", "cmd", "com", "msi", "scr", "ps1", "vbs", "js", "jar", "dll", "sh" ]
}
```

| Knob | Role |
|------|------|
| `Provider` | `FileSystem` or `S3` |
| `MaxConcurrentDiskIo` | Global gate for chunk write / merge workers. Raise until disk util is high but p99 stable. |
| `MergeParallelism` | Degree of parallel offset writes / verify. |
| `SinglePassMergeAndHash` | `true` if **complete() hash** dominates (one ordered pass). `false` (default) on **fast SSD** when assemble time dominates. Measure with `tools/StorageBench`. |
| `RequireChunkCrc32` | Require `X-Chunk-CRC32`; delete part on mismatch. |
| `RequireChunkSha256` | Require `X-Chunk-SHA256`; stronger, more CPU. |
| `SessionCacheTtlSeconds` | Hot-path session cache TTL. |
| `Hasher` | `Hardware` (OS crypto / IncrementalHash) or `Cpu` (`SHA256` stream helper). |
| `MaxTotalStoredBytes` / `MaxStoredBytesPerIp` | Quota (Completed + active Pending). `0` = unlimited. Duplicates (`duplicateOf` set) store nothing and do not count. |
| `DeduplicateOnComplete` | Server-side duplicate detection at complete (FileSystem). Same size + SHA-256 + XXH128, both computed by the server, and the stored file still exists → the upload completes as a pointer to it; nothing is written. See [STORAGE-COMPRESSION-DEDUP.md](STORAGE-COMPRESSION-DEDUP.md). |
| `InlineDedupMaxBytes` | Uploads up to this size are hashed inside `complete`, so a duplicate gets `200 Completed` with `existingUploadId` at once. Larger ones return `202`; status then shows `duplicateOf`. `0` = always background. |
| `Compression.Enabled` | Store new final files as `.cmpz` (Compressor.Core). Reads, Range and HEAD always see the original bytes. Existing uncompressed files keep working. |
| `Compression.Background` | `true` (default): the in-process `CompressionBackgroundService` compresses stored files after completion (and older plain files). `false`: compress during the merge in the complete job. |
| `Compression.SweepIntervalSeconds` / `BatchSize` | How often the worker looks for plain files, and how many it compresses per pass. |
| `Compression.SupersededGraceSeconds` | Delay before a replaced plain file is deleted, so in-flight downloads keep working. |
| `Compression.MaxPauseSeconds` | Background compression waits while an upload is completing on this instance, at most this long per file. `0` = never wait. |
| `Compression.Codec` | `auto` (skips JPEG/PNG/ZIP/MP4/… and random data, DEFLATE for the rest) or a codec name (`deflate`, `lzss`, `huffman`, `rle`, `stored`). |
| `Compression.Level` / `LargeFileLevel` / `LargeFileThresholdBytes` | 1 fastest … 9 smallest. Uploads above the threshold use `LargeFileLevel` so multi-GB files do not hold a core for minutes. |
| `Compression.BlockSizeBytes` | Unit of random access for Range (4 KiB … 64 MiB). A range read decodes only the blocks it touches. |
| `Compression.MaxDegreeOfParallelism` | Blocks compressed in parallel per merge. Memory ≈ 2 × this × block size. Keep 1 on the 256 MiB container. |

### Merge mode choice

- Prefer **`SinglePassMergeAndHash: true`** if complete() is hash-bound on your disk.
- Prefer **parallel merge (default `false`)** on fast SSD when assemble dominates.

```bash
dotnet run -c Release --project tools/StorageBench -- --size-mb 256 --chunk-mb 16 --parallelism 4 --rounds 3
```

## ObjectStorage (when Provider=S3)

```json
"ObjectStorage": {
  "ServiceUrl": "http://127.0.0.1:9000",
  "Region": "us-east-1",
  "Bucket": "uploads",
  "AccessKey": "minioadmin",
  "SecretKey": "minioadmin",
  "TempPrefix": "temp/",
  "FinalPrefix": "files/",
  "ForcePathStyle": true
}
```

MinIO: set `ServiceUrl` + `ForcePathStyle: true`. AWS: leave `ServiceUrl` empty.

## Auth

```json
"Auth": { "Enabled": true, "ApiKey": "<secret>", "HeaderName": "X-Api-Key" }
```

## RabbitMq

```json
"RabbitMq": { "Enabled": true, "HostName": "localhost", "Exchange": "fileuploader.events" }
```

## Kestrel HTTP/2

```json
"Kestrel": { "EndpointDefaults": { "Protocols": "Http1AndHttp2" } }
```

See `docs/PROXY.md`.


## Integrity policy (`AlwaysComputeFullChecksum`)

| Value | Meaning |
|-------|---------|
| `true` (default) | Complete **always** runs full-file SHA-256 on the server. Production safe. |
| `false` | Digest is skipped unless the client sent a checksum. **Lab / StorageBench only.** |

When `false`, the process logs a warning at startup. Never disable in multi-instance production — silent bit-rot acceptance is the failure mode.
