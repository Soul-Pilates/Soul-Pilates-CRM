# Soul Pilates — Object Storage (RustFS)

We use **[RustFS](https://github.com/rustfs/rustfs)** — a Rust-based, S3-compatible object store — for all admin-uploaded media (class images, instructor photos, muscle illustrations).

Because it's S3-compatible, we integrate via `AWSSDK.S3` with `ForcePathStyle=true`. The same code runs against AWS S3 / Cloudflare R2 / MinIO if we ever switch.

## Local Development

```powershell
# 1. Bring up the stack (Mongo + Redis + RustFS on non-default ports)
docker compose up -d

# 2. Bootstrap the public bucket (creates if missing, sets anonymous read)
.\scripts\bootstrap-buckets.ps1

# 3. RustFS web console:  http://localhost:9101
#    S3 API endpoint:     http://localhost:9100
#    Access key:          rustfsadmin
#    Secret key:          rustfsadmin123
```

## Bucket Layout

| Bucket | Visibility | Purpose |
| --- | --- | --- |
| `soulpilates-public` | anonymous read | All admin-uploaded marketing/profile images embedded in the public booking flow |

### Key conventions

| Prefix | What | Example |
| --- | --- | --- |
| `class-images/{blueprintId}.webp` | Hero image per class blueprint | `class-images/65f1abc….webp` |
| `muscle-images/{blueprintId}.webp` | Anatomical illustration override | `muscle-images/65f1abc….webp` |
| `instructor-photos/{staffId}.webp` | Instructor profile portrait | `instructor-photos/65f1bbb….webp` |

Keys are deterministic — the same entity owns the same key forever; replace-on-upload deletes-then-writes the same key.

## Image Pipeline

All uploads go through `IMediaStorage.UploadImageAsync` (see [`MediaStorageService`](file:///c:/Users/darks/Documents/Source/SoulPilatesCRM/SoulPilates.Services/MediaStorageService.cs)):

1. Validate content-type, extension, magic bytes (max 10 MB raw input).
2. Decode via `SixLabors.ImageSharp`.
3. Strip EXIF metadata (privacy + size).
4. Resize with `Resize(Mode = Max)` to the configured max dimension.
5. Re-encode to **WebP** at quality 80.
6. PUT to the configured bucket with `Cache-Control: public, max-age=31536000, immutable`.

> WebP is supported by 97%+ of browsers globally and yields ~30% smaller payloads than JPEG q85 at equivalent visual quality. AVIF will be revisited when ImageSharp adds encoder support.

## Production

Production runs the same RustFS image inside [`docker-compose.prod.yml`](file:///c:/Users/darks/Documents/Source/SoulPilatesCRM/docker-compose.prod.yml). RustFS bucket contents (`data/rustfs/`) are backed up nightly to Backblaze B2 via [`deploy/backup/run-nightly.sh`](file:///c:/Users/darks/Documents/Source/SoulPilatesCRM/deploy/backup/run-nightly.sh) — see [`deploy/RUNBOOK.md §11`](file:///c:/Users/darks/Documents/Source/SoulPilatesCRM/deploy/RUNBOOK.md) for the full procedure including restore drills and disaster recovery.

`StorageSettings.PublicUrlBase` should be set to a real domain (e.g. `https://media.soulpilates.com/soulpilates-public`) once a reverse proxy / TLS termination is in place.
