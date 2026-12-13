# Cloud Gallery Content & Licensing Guidelines

All assets published to the LockscreenGif Cloud Gallery must be safe, properly licensed, and compatible with the existing lockscreen pipeline.

## 1. Licensing Requirements

Every item in `catalog.json` must carry an explicit, redistributable license:
- **Allowed**: `CC0-1.0`, `CC-BY-4.0`, `CC-BY-SA-4.0`, public domain, or explicit written creator permission allowing redistribution in LockscreenGif.
- **Required fields**: `author`, `license`, and (when applicable) `licenseUrl` and `sourceUrl`.
- **Not allowed**: uncredited rips, watermarked stock previews, or copyrighted clips without redistribution rights.

## 2. Technical Specifications

- **Allowed media formats**: `gif`, `mp4`, `webm`, `mkv`.
- **Maximum variant size**: `150 MB` (`157,286,400` bytes). Prefer `10-40 MB` for fast downloads and smooth lockscreen conversion.
- **Recommended resolutions**: `1920x1080` (landscape), `1080x1920` (portrait), or `2560x1440` (QHD).
- **Duration & FPS**: `3-15` seconds seamless loops at `24-30 fps`.
- **Thumbnails**: `webp`, `jpg`, `png`, or `gif` (recommended `360-640px` wide).
- **File signatures**: every asset must match its declared format's magic bytes (`GIF87a`/`GIF89a`, MP4 `ftyp`, WebM/MKV EBML header `1A 45 DF A3`).

## 3. Moderation & Takedown

- Every item exposes a **Report content** action in the details dialog (defaulting to `mailto:crygenesis11@gmail.com` or the item's `reportUrl`).
- Reported items can be removed from `catalog.json` or globally paused via `"featureEnabled": false` without requiring an app update.
