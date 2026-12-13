export default {
  async fetch(request, env) {
    if (request.method !== "GET" && request.method !== "HEAD") {
      return new Response("Method Not Allowed", { status: 405 });
    }

    const url = new URL(request.url);
    const key = url.pathname.replace(/^\/+/, "") || "catalog.json";

    if (key.includes("..") || key.startsWith(".")) {
      return new Response("Bad Request", { status: 400 });
    }

    const rangeHeader = request.headers.get("Range");
    const object = await env.GALLERY_BUCKET.get(key, {
      onlyIf: request.headers,
      range: rangeHeader ? request.headers : undefined,
    });

    if (object === null) {
      return new Response("Not Found", { status: 404 });
    }

    const headers = new Headers();
    object.writeHttpMetadata(headers);
    headers.set("ETag", object.httpEtag);
    headers.set("X-Content-Type-Options", "nosniff");
    headers.set("Accept-Ranges", "bytes");

    if (key === "catalog.json") {
      headers.set("Content-Type", "application/json; charset=utf-8");
      headers.set("Cache-Control", "public, max-age=300");
    } else {
      headers.set("Cache-Control", "public, max-age=31536000, immutable");
    }

    // R2 returns no body when onlyIf (If-None-Match) matches
    if (!("body" in object) || object.body === null) {
      return new Response(null, { status: 304, headers });
    }

    const status = object.range ? 206 : 200;
    if (object.range) {
      const start = object.range.offset ?? 0;
      const len = object.range.length ?? 0;
      const end = start + len - 1;
      headers.set("Content-Range", `bytes ${start}-${end}/${object.size}`);
      headers.set("Content-Length", String(len));
    } else {
      headers.set("Content-Length", String(object.size));
    }

    return new Response(request.method === "HEAD" ? null : object.body, { status, headers });
  },
};
