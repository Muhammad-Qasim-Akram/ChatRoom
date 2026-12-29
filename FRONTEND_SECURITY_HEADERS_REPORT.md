# Frontend Security Headers & Hosting Assessment (Phase 9.19)

Date: 2026-12-29
Scope: read-only assessment of the ChatRoom frontend and its deployment path for security response headers (CSP, HSTS, `X-Content-Type-Options`, `Referrer-Policy`, `Permissions-Policy`, `frame-ancestors`/`X-Frame-Options`, COOP/CORP/COEP).
Status: assessment complete; **no changes made**. Header configuration is an infrastructure/hosting responsibility, and backend changes are out of scope for this phase. This corresponds to audit finding S11 in `FRONTEND_AUDIT.md`.

## Result summary

- No security response headers are configured anywhere in the repository (application, middleware, or hosting config).
- There is no reverse-proxy or static-host configuration in the repo, so proxy-level TLS/HSTS/redirect/SpaFallback behavior is **NOT VERIFIED**.
- The frontend is a static Vite build (`frontend/dist`). The ASP.NET API does not serve static files, so headers must be set by whatever host/CDN serves the SPA — or by ASP.NET only if that serving topology changes.

## Method

Searched backend (`Program.cs`, `appsettings*.json`), frontend (`index.html`, `src/**`), and the repo for hosting/proxy config (`web.config`, `nginx.conf`, `_headers`, `.htaccess`, `Caddyfile`, `.conf`) and for header middleware/API usage (`UseHsts`, `UseHttpsRedirection`, `UseXContentTypeOptions`, `UseFrameOptions`, `UseSecurityHeaders`, `HeaderNames`, `AddHeader`, `Content-Security-Policy`, `Strict-Transport-Security`, `X-Content-Type-Options`, `frame-ancestors`, `Permissions-Policy`). Confirmed absence of all of them.

## Current state (evidence)

| Header / policy | Configured? | Evidence |
|---|---|---|
| Content-Security-Policy | No | No CSP in `Program.cs`/`appsettings*.json`/`index.html`; no `<meta http-equiv="Content-Security-Policy">` |
| Strict-Transport-Security (HSTS) | No | No `UseHsts`/HSTS configuration |
| X-Content-Type-Options: nosniff | No | No `UseXContentTypeOptions`/nosniff; only a comment in `Storage/S3FileStorage.cs:167` noting a presigned URL cannot emit it (S3 limitation) |
| Referrer-Policy | No header | `public/index.html` sets `<meta name="referrer" content="no-referrer">` (meta is not a substitute for the header and is not a full policy) |
| Permissions-Policy | No | Not configured |
| X-Frame-Options / frame-ancestors | No | Not configured |
| COOP / CORP / COEP | No | Not configured |
| CORS | Configured separately | `app.UseCors("AllowFrontend")`; origins empty in prod (fail-fast). CORS is not a substitute for the headers above |

## Hosting matrix (where headers would be set)

Because there is no in-repo proxy config, the SPA is served by an external host. Options:

- **IIS (Windows):** `web.config` `<customHeaders>` / URL Rewrite / ARR; enforce HTTPS and HSTS at server or rewrite layer.
- **Azure App Service:** `web.config` `customHeaders`, or ARR/proxy; HTTPS-only and TLS settings via Configuration; headers via `web.config` or deployment.
- **Nginx:** `add_header ... always;` (note `always` is required to emit on error/non-2xx statuses), include HSTS.
- **Apache:** `.htaccess` `Header always set ...`.
- **Caddy:** `header` directive (`Strict-Transport-Security`, etc.).
- **Cloudflare / CDN:** Transform Rules (response header modification) or similar; note CDN behavior may strip/override headers.
- **Direct Kestrel** (only if it ever serves static): `UseHsts`, `UseHttpsRedirection`, `UseXContentTypeOptions`, `UseCors`, plus custom middleware for the rest — but the current API does not serve the SPA static build.

In all cases the SPA fallback (serve `index.html` for routes) and HTTPS/WSS redirect must be configured on the same host; these are unverified.

## Content-Security-Policy proposal (report-only first)

Constraints the app imposes:

- **Google Fonts:** preconnect plus font/CSS from `fonts.googleapis.com` / `fonts.gstatic.com` (per `index.html`).
- **Inline styles:** React inline styles / `style` attributes; prefer reducing these, otherwise `'unsafe-inline'` or hashes/nonces.
- **Workers/blob:** LiveKit uses a dedicated worker (`worker-src 'blob'` or self); FFmpeg uses a module worker (`/assets/worker-BAOIWoxA.js`) and WASM (`wasm-unsafe-eval`; `script-src` `'wasm-unsafe-eval'`/`'wasm-eval'` depending on browser).
- **Media/WebRTC:** `media-src 'self' https: blob:` for WebRTC; `connect-src` must include `wss:` for realtime; `frame-src 'none'` unless embedding.
- **Self-hosted assets:** scripts/styles/fonts/workers from `'self'` (`/assets/`).

Illustrative starting CSP (report-only, then enforce — validate against real flows):

```
default-src 'self';
base-uri 'self';
object-src 'none';
frame-ancestors 'self';
script-src 'self' 'wasm-unsafe-eval' 'blob';
style-src 'self' 'unsafe-inline';
font-src 'self' https://fonts.gstatic.com https://fonts.googleapis.com;
img-src 'self' data: https:;
connect-src 'self' https: wss:;
media-src 'self' https: blob:;
worker-src 'self' blob:;
manifest-src 'self';
frame-src 'none';
```

Caveat: validate in report-only against chat, LiveKit, FFmpeg, and markdown/image flows before enforcing. Do not add a blind policy. Inline styles may require `'unsafe-inline'` or a nonce/hash strategy; prefer reducing inline styles.

## Other headers

- **HSTS:** only after HTTPS is confirmed end-to-end and all subdomains are known; start with a short `max-age`, no `includeSubDomains`/`preload` until validated. HSTS is host/proxy-level.
- **X-Content-Type-Options: nosniff:** set on all responses including static assets. Note S3 presigned URL responses cannot carry it (`S3FileStorage.cs:167`), so direct S3 object access is outside this policy.
- **Referrer-Policy:** set the header (e.g. `strict-origin-when-cross-origin` or `no-referrer`) in addition to the existing meta `no-referrer`.
- **Permissions-Policy:** disable unused features (camera/mic/geo/etc.) except those genuinely used by LiveKit/calls.
- **X-Frame-Options / frame-ancestors:** use `frame-ancestors 'self'` (CSP) and/or `DENY`/`SAMEORIGIN` (XFO) for legacy; adjust only if embedding is required.
- **COOP/CORP/COEP:** evaluate carefully. `COEP: require-corp` can break cross-origin subresources; current assets are self-hosted, but Google Fonts are cross-origin and would need `crossorigin`/CORP handling — do not enable COEP blindly.

## Implementation options & ownership

- **Primary:** hosting/CDN response-header configuration, since the SPA is served externally and no proxy config exists.
- **Alternative:** ASP.NET middleware if the API is changed to serve or proxy the SPA — a backend change, out of scope here.
- Recommend documenting the target host config, deploying headers, validating, then optionally adding CSP report-only collection.

## Validation

- `curl -sSI https://<host>/` and key asset URLs; confirm each header on HTML, JS/WASM, and error responses.
- securityheaders.com / observatory; CSP report-only collection (`report-to`/`report-uri`) in staging; check the browser console for violations across chat, LiveKit, FFmpeg, and markdown.
- Confirm HTTPS redirect and HSTS behavior; confirm SPA fallback returns `index.html` with correct headers.

## Residual risks / notes

- S6 (tokens in browser storage) raises the impact of XSS; CSP is a mitigating control but not a substitute for the backend httpOnly cookie/BFF recommendation.
- S3 presigned URL responses cannot carry `nosniff` (S3 limitation) — direct object URLs are outside the header policy.
- No proxy config exists, so TLS/HSTS/redirect/SpaFallback at the edge cannot be verified.
- No changes were made; this is an assessment/infrastructure recommendation.

## Conclusion

Security headers are entirely absent. The concrete work is host/CDN configuration (or backend middleware if the serving topology changes). Recommend report-only CSP, then enforce, plus the standard headers, validated against all real-time/media/FFmpeg flows. Backend/infra changes remain outside this phase's allowed scope.
