# Client contract (P4.4)

This is the **supported** behavior between browser/SDK clients, the load balancer, and any API node.

## Topology assumptions

```
Client ──► LB (no session affinity) ──► API node A|B|C
                                      │
                      SQLite (sessions + CAS)
                      Shared volume (parts + finals)
```

1. **Any healthy node** may handle any request for a given `uploadId`.
2. **Sticky / affinity is not required** and must not be treated as correctness (NG2).
3. LB must only send traffic to instances that pass **`GET /health/ready`**.

## API sequence

| Step | Method | Idempotent? | Notes |
|------|--------|-------------|--------|
| 1 | `POST /api/uploads/initiate` | No (new id each time) | Returns `uploadId`, `totalChunks`, `chunkSize` |
| 2 | `PUT /api/uploads/{id}/chunk/{i}` | **Yes** | Retry on network error; `{ idempotent: true }` if part already on shared store |
| 3 | `GET /api/uploads/{id}/status` | Yes | `received[]` from **disk listing**, not a single-node memory cache |
| 3b | `HEAD /api/uploads/{id}/status` | Yes | Headers only: `X-Upload-Status`, `ETag`, and `X-Upload-Received-Count` while Pending. Use it to poll during complete |
| 4 | `POST /api/uploads/{id}/complete` | Soft | CAS: only one node merges; already `Completed` returns path; concurrent complete → retry status. A duplicate of stored content returns `200` with `duplicate: true` and `existingUploadId` (see below) |
| 5 | `DELETE /api/uploads/{id}` | Soft | CAS abort; safe if already terminal |

## Duplicate uploads

The server hashes every completed upload with two independent functions (SHA-256 and XXH128).
If an upload has the same size and both digests as one already stored, it is completed **without storing a
new copy**:

```json
POST /api/uploads/{id}/complete  →  200
{ "uploadId": "…", "status": "Completed", "duplicate": true,
  "existingUploadId": "<upload that owns the stored file>", "path": "…" }
```

- Uploads up to `InlineDedupMaxBytes` (default 256 MiB) get this answer from `complete` itself.
  Larger uploads get the usual `202`; `GET /status` then shows `status: "Completed"` and `duplicateOf`.
- `GET /status` of a completed upload includes `signatures: { sha256, xxh128 }` and `duplicateOf` (null for an original).
- Both upload ids serve the same bytes from `/content`. The client still sends the chunks; the check runs on
  what the server received, so a client cannot claim content it does not have.

## Read completed content

`GET /api/uploads/{id}/content` returns the completed file as a byte stream.
The response has a server-selected media type and a content length.
It returns `404` if the upload is incomplete or the stored file is missing.
The route uses the same API key as other upload routes.

`HEAD /api/uploads/{id}/content` returns the same headers without the body and without opening the file.
It reads only the session columns the headers need. It does not check that the stored file still exists; `GET` does.

## Conditional requests and ranges

These headers reduce bytes on the network. The server answers `304` before it lists parts or opens the file.

| Resource | Validators | Cache-Control | Notes |
|----------|------------|---------------|-------|
| `/status` | weak `ETag` (changes with every state transition, part count and expiry) | `no-cache` | Send `If-None-Match`; browsers do this automatically for `fetch` |
| `/content` | strong `ETag` = `"<sha256>"` (or `"<uploadId>"` when no checksum), `Last-Modified` = completion time | `private, max-age=31536000, immutable` | `If-None-Match` takes precedence over `If-Modified-Since` |

- `Range: bytes=a-b` on `GET /content` returns `206` with `Content-Range`; use `If-Range: "<etag>"` to resume a broken download safely.
  Files are stored compressed (`.cmpz`, independent 1 MiB blocks), but lengths and ranges always refer to the original bytes.
- While Pending, computing the status `ETag` still lists the part directory. A `304` saves bytes, not that listing.
- Cross-origin clients can read `ETag`, `X-Upload-Status`, `X-Upload-Received-Count`, `Accept-Ranges`, `Content-Range` and `Location` (CORS exposed headers). Preflights are cached for one hour.

## Retry rules (client)

| Response | Action |
|----------|--------|
| Network / timeout / 502 / 503 | Retry same request with exponential backoff + jitter (especially chunk PUT) |
| 400 on chunk (CRC/SHA mismatch) | Re-upload that chunk only |
| 400 on complete “missing chunks” | `GET status`, upload missing indexes, complete again |
| 400 “already being completed” / CAS lost | Poll `HEAD status` until `X-Upload-Status` is `Completed` or `Failed`, then `GET status` once |
| 409 initiate (rate/quota) | Back off; do not spin |

Do **not** assume the same TCP connection or the same backend instance between steps.

## Progress source of truth

- Prefer `GET /status` → `received` / `receivedCount` for UI progress after reconnect.
- Local client counters are a hint only; after a crash, rebuild the missing set from status.

## Auth

When `Auth:Enabled=true`, send `X-Api-Key` (or configured header) on all API routes.  
Health endpoints under `/health` remain anonymous by default (`AnonymousPathPrefixes`).

## What clients must not rely on

- In-process events or caches on a specific node.
- Sticky cookie / IP hash for resume correctness.
- Ordering of parallel chunk completions (only the final set of parts matters).
