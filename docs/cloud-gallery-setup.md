# Cloud Gallery Hosting & Setup

LockscreenGif's Cloud Gallery fetches `catalog.json` and media assets over HTTPS from a single configured host (default: `https://lockscreengtf.morbius.workers.dev`).

## 1. Source Folder Layout

Organize each curated item in its own folder named by its lowercase ID (`^[a-z0-9-]{1,64}$`):

```text
catalog-source/
  aurora-loop/
    item.json
    thumb.webp
    aurora-1080p.mp4
    aurora-720p.gif
```

Example `item.json`:

```json
{
  "id": "aurora-loop",
  "title": "Aurora Loop",
  "author": "Creator Name",
  "license": "CC0-1.0",
  "licenseUrl": "https://creativecommons.org/publicdomain/zero/1.0/",
  "sourceUrl": "https://example.com/aurora-loop",
  "category": "Nature",
  "tags": ["aurora", "night", "sky"],
  "durationSeconds": 8.0,
  "fps": 30,
  "aspect": "16:9",
  "added": "2026-12-13T00:00:00Z",
  "thumbnail": "thumb.webp",
  "variants": [
    { "label": "1080p MP4", "width": 1920, "height": 1080, "file": "aurora-1080p.mp4" },
    { "label": "720p GIF", "width": 1280, "height": 720, "file": "aurora-720p.gif" }
  ]
}
```

## 2. Generate `catalog.json`

Run `tools/build-catalog.ps1` to validate IDs, sizes (`<= 150 MB`), formats (`gif`, `mp4`, `webm`, `mkv`), compute SHA-256 digests, and emit Schema v1 `catalog.json`:

```powershell
pwsh -NoProfile -File ./tools/build-catalog.ps1 `
  -SourceDir ./catalog-source `
  -BaseUrl https://lockscreengtf.morbius.workers.dev `
  -OutputPath ./catalog-dist/catalog.json
```

## 3. Deploy with Cloudflare Workers + Private Backblaze B2 Bucket

A read-only Cloudflare Worker proxy lives in `src/worker/index.js` and `src/worker/wrangler.toml`:
- Only `GET` and `HEAD` requests to `catalog.json` and `items/*` are allowed (`405 Method Not Allowed` for uploads/deletes).
- Your Backblaze B2 `keyID` and `applicationKey` stay encrypted in Cloudflare Worker secrets (never in the Windows app or GitHub).
- Make sure your B2 Application Key has **`readFiles` capability only**.

1. Set your bucket name in `src/worker/wrangler.toml` (`B2_BUCKET_NAME`).
2. Store your B2 credentials as Worker secrets from `src/worker/`:
   ```powershell
   npx wrangler login
   npx wrangler secret put B2_KEY_ID
   npx wrangler secret put B2_APP_KEY
   npx wrangler deploy
   ```
3. Upload your generated `catalog.json` and `items/<id>/*` files to your private Backblaze B2 bucket (via the Backblaze Web UI or `b2` CLI) matching the paths:
   - `catalog.json`
   - `items/<id>/<filename>`

The Worker supports:
- `ETag` / `If-None-Match` (`304 Not Modified`) for `catalog.json`
- HTTP `Range` (`206 Partial Content`) for resumable `.part` downloads
- `X-Content-Type-Options: nosniff` and HTTPS-only delivery

## 4. Testing Against a Staging Host

To test against another HTTPS host without rebuilding the app, edit `%LocalAppData%\LockscreenGif\cloud-settings.json`:

```json
{
  "ShowCloudSection": true,
  "CatalogBaseUrlOverride": "https://your-staging-host.example.com",
  "MaxCacheBytes": 524288000
}
```

## 6. Announcing a lockscreen before it is ready

You can list an upcoming lockscreen in the gallery before its video file is uploaded by omitting `variants` in `item.json` (or setting `"status": "coming_soon"`):

```json
{
  "id": "neon-city-soon",
  "title": "Neon City",
  "category": "Urban",
  "availableFrom": "2027-01-15T00:00:00Z",
  "comingSoonNote": "Rendering final 60fps loop"
}
```

- `tools/build-catalog.ps1` automatically emits `"status": "coming_soon"` when `variants` is omitted (only `id`, `title`, and `category` are required).
- Once you upload the video file(s), add `author`, `license`, and `variants` to `item.json`, remove `"status": "coming_soon"` (or set `"status": "available"`), re-run `tools/build-catalog.ps1 -Verify`, and upload the updated `catalog.json`. Users who click **Refresh** see the card flip to **Available** in place.

## 5. Starter Samples ("Try a sample")

- Add `"starter": true` to an `item.json` entry to offer it in the **"No video? Try a sample"** picker (up to 4 items shown on Home and in the empty Lockscreen drop zone).
- Starter items must be `available`, include `author` and `license`, and have at least one variant **≤ 5 MB** (`5242880` bytes). Items exceeding 5 MB are ignored by the starter picker.

## 6. Emergency Kill Switch & Schema Rollouts

- Set `"featureEnabled": false` in `catalog.json` to disable the Cloud Gallery immediately in all clients.
- Increment `"schemaVersion"` only when introducing breaking manifest changes; older clients will display `"Update the app to see new content."` instead of failing.
