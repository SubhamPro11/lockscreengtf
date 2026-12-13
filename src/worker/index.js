// Read-only Cloudflare Worker proxy for a private Backblaze B2 bucket.
// Secrets (set via `wrangler secret put`, NEVER committed):
//   - B2_KEY_ID
//   - B2_APP_KEY
// Vars (in wrangler.toml):
//   - B2_BUCKET_NAME

let cachedAuth = null;

async function authorizeB2(env, forceRefresh = false) {
  const now = Date.now();
  if (!forceRefresh && cachedAuth && now < cachedAuth.expiresAt) {
    return cachedAuth;
  }

  const credentials = btoa(`${env.B2_KEY_ID}:${env.B2_APP_KEY}`);
  const resp = await fetch("https://api.backblazeb2.com/b2api/v3/b2_authorize_account", {
    method: "GET",
    headers: {
      Authorization: `Basic ${credentials}`,
    },
  });

  if (!resp.ok) {
    throw new Error(`B2 auth failed: HTTP ${resp.status}`);
  }

  const data = await resp.json();
  const downloadUrl = data?.apiInfo?.storageApi?.downloadUrl;
  const authToken = data?.authorizationToken;
  if (!downloadUrl || !authToken) {
    throw new Error("B2 auth response missing downloadUrl or authorizationToken.");
  }

  cachedAuth = {
    downloadUrl: downloadUrl.replace(/\/+$/, ""),
    authToken,
    // B2 tokens are valid for 24h; refresh after 12h.
    expiresAt: now + 12 * 60 * 60 * 1000,
  };
  return cachedAuth;
}

function isAllowedKey(key) {
  if (!key || key.includes("..") || key.startsWith(".") || key.includes("\\")) {
    return false;
  }
  return key === "catalog.json" || key.startsWith("items/");
}

export default {
  async fetch(request, env) {
    // Read-only: block all uploads, overwrites, and deletes.
    if (request.method !== "GET" && request.method !== "HEAD") {
      return new Response("Method Not Allowed", {
        status: 405,
        headers: { Allow: "GET, HEAD" },
      });
    }

    if (!env.B2_KEY_ID || !env.B2_APP_KEY || !env.B2_BUCKET_NAME) {
      return new Response("Cloud gallery storage is not configured.", { status: 503 });
    }

    const url = new URL(request.url);
    const key = url.pathname.replace(/^\/+/, "") || "catalog.json";
    if (!isAllowedKey(key)) {
      return new Response("Not Found", { status: 404 });
    }

    const encodePath = key
      .split("/")
      .map((segment) => encodeURIComponent(segment))
      .join("/");

    let auth = await authorizeB2(env);
    let b2Url = `${auth.downloadUrl}/file/${encodeURIComponent(env.B2_BUCKET_NAME)}/${encodePath}`;

    const upstreamHeaders = new Headers();
    upstreamHeaders.set("Authorization", auth.authToken);

    const range = request.headers.get("Range");
    if (range) {
      upstreamHeaders.set("Range", range);
    }

    const ifNoneMatch = request.headers.get("If-None-Match");
    if (ifNoneMatch) {
      upstreamHeaders.set("If-None-Match", ifNoneMatch);
    }

    let b2Resp = await fetch(b2Url, {
      method: request.method,
      headers: upstreamHeaders,
    });

    // Retry once if B2 token expired early.
    if (b2Resp.status === 401) {
      auth = await authorizeB2(env, true);
      b2Url = `${auth.downloadUrl}/file/${encodeURIComponent(env.B2_BUCKET_NAME)}/${encodePath}`;
      upstreamHeaders.set("Authorization", auth.authToken);
      b2Resp = await fetch(b2Url, {
        method: request.method,
        headers: upstreamHeaders,
      });
    }

    if (b2Resp.status === 404) {
      return new Response("Not Found", { status: 404 });
    }

    const headers = new Headers();
    const passthrough = ["Content-Type", "Content-Length", "Content-Range", "ETag", "Last-Modified"];
    for (const name of passthrough) {
      const val = b2Resp.headers.get(name);
      if (val) {
        headers.set(name, val);
      }
    }

    if (!headers.has("ETag")) {
      const sha1 = b2Resp.headers.get("x-bz-content-sha1");
      if (sha1) {
        headers.set("ETag", `"${sha1}"`);
      }
    }

    headers.set("X-Content-Type-Options", "nosniff");
    headers.set("Accept-Ranges", "bytes");

    if (key === "catalog.json") {
      headers.set("Content-Type", "application/json; charset=utf-8");
      headers.set("Cache-Control", "public, max-age=300");
    } else {
      headers.set("Cache-Control", "public, max-age=31536000, immutable");
    }

    if (b2Resp.status === 304) {
      return new Response(null, { status: 304, headers });
    }

    return new Response(request.method === "HEAD" ? null : b2Resp.body, {
      status: b2Resp.status,
      headers,
    });
  },
};
