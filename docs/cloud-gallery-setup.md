# Cloud Gallery Hosting & Setup

LockscreenGif's Cloud Gallery fetches `catalog.json` and media assets over HTTPS from a single configured host (default: `https://lockscreen-gtf-web.morbius.workers.dev`).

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
  -BaseUrl https://lockscreen-gtf-web.morbius.workers.dev `
  -OutputPath ./catalog-dist/catalog.json
```

## 3. Deploy with Cloudflare Workers + R2

A minimal Worker and Wrangler configuration live in `src/worker/index.js` and `src/worker/wrangler.toml`:

1. Create the R2 bucket: `npx wrangler r2 bucket create lockscreengif-cloud-gallery`
2. Upload `items/<id>/*` and `catalog.json` to the bucket.
3. Deploy the Worker from `src/worker/`: `npx wrangler deploy`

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

## 5. Emergency Kill Switch & Schema Rollouts

- Set `"featureEnabled": false` in `catalog.json` to disable the Cloud Gallery immediately in all clients.
- Increment `"schemaVersion"` only when introducing breaking manifest changes; older clients will display `"Update the app to see new content."` instead of failing.
