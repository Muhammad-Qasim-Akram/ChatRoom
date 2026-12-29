# Frontend Asset Path Compatibility Verification (Phase 9.24)

Date: 2026-12-29
Scope: read-only assessment/verification of the ChatRoom Vite production build and asset URLs against the intended single-deployment topology, with focus on absolute `/assets/` paths.
Constraints honored: no source/Vite/deployment/Docker/proxy modifications; no `base` change; no dependency upgrades; no commits/pushes; existing untracked reports and user changes preserved.

## 1. Executive summary

- The effective Vite `base` is `/` (not set in `vite.config.ts`, so the `/` default). The build therefore emits **root-absolute** asset URLs (`/assets/<hash>.js|css|wasm`) and the FFmpeg core/WASM/worker are referenced the same way.
- For a **domain-root** single deployment (`https://example.com/`), the current configuration is correct and runtime-verified: every emitted asset returns 200 with correct MIME types (including `application/wasm` and worker JavaScript).
- For **subpath** hosting (`https://example.com/chatroom/`), the current build is **not** compatible: the HTML and chunks request `/assets/...` at the origin root, which 404s, while `/chatroom/assets/...` exists. This requires a Vite `base` change (to `/chatroom/`) or an equivalent proxy rewrite — neither of which is present or permitted in this phase.
- Frontend/API separation by subdomain (`api.example.com`) does **not** affect frontend asset paths (they are same-origin `/assets/` when the frontend is at root); it affects API/WS config and CORS, which are absolute external URLs in `src/env.ts`.
- FFmpeg core JS/WASM/worker are self-hosted and correctly emitted with correct MIME; they share the same root-absolute path assumption and have no special path requirement beyond a correct `base`.
- Runtime verification was performed with a static HTTP server, **not** a full deployment (no TLS, reverse proxy, real SPA fallback, browser, or FFmpeg execution). See §7.

**Final verdict: PASS WITH LIMITATIONS** — PASS for the intended domain-root topology (asset serving verified); LIMITATIONS: absolute `/assets/` breaks subpath hosting without a `base` change, and runtime evidence is static-HTTP only (full deployment/FFmpeg execution not tested).

## 2. Current Vite asset configuration

- `frontend/vite.config.ts`: `root: '.'`, `build.outDir: 'dist'`, `build.sourcemap: false`, `server.port: 3000`, React plugin. **No `base` key → effective base is `/`.**
- `frontend/index.html` (Vite entry; there is **no** `public/index.html`): favicon `./logo.svg` (relative), `<meta name="referrer" content="no-referrer">`, Google Fonts preconnect/link (absolute `https://`), `<link rel="stylesheet" href="./fonts/noto-emoji.css">` (relative, public asset), and `<script type="module" src="/src/index.tsx">` (dev-time; rewritten at build to `/assets/index-CyyPZ3Ny.js`).
- `frontend/public/` (copied verbatim to `dist/` root): `fonts/`, `images/`, `emoji-data.json`, `logo.svg`. No `index.html`.
- `frontend/src/env.ts`: `API_BASE`/`WS_BASE` are absolute external URLs (`https`/`wss`, no localhost in production) — not root-relative, so they are independent of Vite `base`.
- Source contains **no hardcoded `/assets/` strings**. `/assets/` URLs are Vite-generated from the default `base`. The hash worker is created via `new URL('../workers/hash.worker.ts', import.meta.url)` (relative; Vite emits `/assets/hash.worker-<hash>.js`).
- Dynamic imports: `@ffmpeg/ffmpeg` and `@ffmpeg/util` (lazy, in `src/api/files.ts`) and `emoji-picker-element` (lazy) produce separate chunks. `files.ts` passes `coreURL`/`wasmURL` (absolute `/assets/…`) to `ffmpeg.load()` and does **not** pass `workerURL`/`classWorkerURL`, so FFmpeg uses its bundled default worker (`/assets/worker-BAOIWoxA.js`), referenced absolutely inside the FFmpeg ESM chunk.

## 3. Production build evidence

`npm run build` (Vite 6.4.6) — PASS, 25.62s. Emitted (`frontend/dist/`):

| File | Size (bytes) |
|---|---|
| `index.html` | 1,135 |
| `assets/index-CyyPZ3Ny.js` | 1,276,489 |
| `assets/index-BKwncMlS.css` | 129,109 |
| `assets/ffmpeg-core-D7VZX-aa.js` | 114,494 |
| `assets/ffmpeg-core-Cbz6om2n.wasm` | 32,129,114 |
| `assets/worker-BAOIWoxA.js` | 2,526 |
| `assets/hash.worker-4PEfhl6d.js` | 18,443 |
| `assets/esm-2s2JVvo1.js` | 1,877 |
| `assets/esm-BWXEABTF.js` | 4,141 |
| `assets/emoji-picker-element-fk_e22bl.js` | 38,754 |
| `logo.svg`, `emoji-data.json` (public, dist root) | 343 / 441,321 |
| `fonts/noto-emoji.css`, `fonts/OFL.txt` (public) | 7,482 / 4,406 |

- 0 source maps emitted (`GENERATE_SOURCEMAP=false` + `sourcemap:false`).
- Build warnings: one chunk >500 kB (`index-CyyPZ3Ny.js`, 1.27 MB — code-splitting suggestion, not a path issue); `./fonts/noto-emoji.css doesn't exist at build time… resolved at runtime` (it is a public asset copied to `dist/fonts/`).
- All FFmpeg assets are present; no missing-asset build errors.

## 4. Asset URL analysis

Built `dist/index.html` references:
- `/assets/index-CyyPZ3Ny.js` and `/assets/index-BKwncMlS.css` — root-absolute (Vite, default base).
- `./logo.svg` and `./fonts/noto-emoji.css` — root-relative (public assets, copied to `dist/`).

Inside chunks, FFmpeg core JS/WASM and the FFmpeg worker are referenced as `/assets/ffmpeg-core-D7VZX-aa.js`, `/assets/ffmpeg-core-Cbz6om2n.wasm`, `/assets/worker-BAOIWoxA.js` (root-absolute). The hash worker is `/assets/hash.worker-4PEfhl6d.js`.

External: Google Fonts (`https://fonts.googleapis.com`, `https://fonts.gstatic.com`) and API/WS (absolute external from `env.ts`).

A read-only reference checker over `dist/index.html` + all `dist/assets/*.js|css` (`/assets/<name>` and `url(...)`) found **8 local references, 0 missing** against **9 asset files** — no broken build-time references.

## 5. Deployment scenario compatibility matrix

| Scenario | Frontend served at | Asset behavior (current build) | Verdict |
|---|---|---|---|
| A. Domain root | `https://example.com/` | `/assets/...` resolve to origin root → all 200, correct MIME | **PASS** (static HTTP verified) |
| B. Subpath | `https://example.com/chatroom/` | HTML/relative public assets serve, but `/assets/...` 404 at root; `/chatroom/assets/...` 200 → bundle fails to load | **FAIL as-is**; needs `base: '/chatroom/'` (or `/assets/*` rewrite) |
| C. Frontend root + API subdomain | `https://example.com/` + `https://api.example.com/` | Frontend assets behave as A (root) → PASS; API/WS are absolute external, unaffected by asset paths | **PASS for asset paths** (CORS/WS config is separate) |

- Scenario B would also require router basename (if any) and SPA fallback under the subpath. A proxy that prefixes the frontend with a subpath triggers B's problem even if the frontend itself is built for root.
- Scenario C: if the reverse proxy instead serves both under one origin with `/api` and `/ws` routed, then `API_BASE`/`WS_BASE` should be same-origin/relative and the proxy must route them; asset paths remain root-based and fine at the root.

## 6. FFmpeg asset and worker path analysis

- Self-hosted (not CDN): core JS `/assets/ffmpeg-core-D7VZX-aa.js` (114,494 B), core WASM `/assets/ffmpeg-core-Cbz6om2n.wasm` (32,129,114 B), worker `/assets/worker-BAOIWoxA.js` (2,526 B). All root-absolute.
- All three are fetched as absolute `/assets/` paths and therefore share the subpath fragility. There is no separate/special FFmpeg path treatment beyond a correct `base`.
- The worker is a module worker; MIME `application/javascript` is correct/acceptable for it. The WASM must be served as `application/wasm` (verified). `files.ts` does not override `workerURL`, so the bundled default worker is used.
- Operational note (ties to Phase 9.19): a strict CSP must allow the module worker (`worker-src`, e.g. `'self' blob:`) and WASM compilation (`script-src 'wasm-unsafe-eval'`), otherwise FFmpeg will be blocked independent of path correctness.

## 7. Runtime verification evidence

Static HTTP serving only (`python -m http.server`), NOT a full deployment:

Scenario A — root server (port 8097, serving `dist/` at `/`), HEAD requests:

| Path | Status | Content-Type |
|---|---|---|
| `/` | 200 | text/html |
| `/assets/index-CyyPZ3Ny.js` | 200 | application/javascript |
| `/assets/index-BKwncMlS.css` | 200 | text/css |
| `/assets/ffmpeg-core-D7VZX-aa.js` | 200 | application/javascript |
| `/assets/ffmpeg-core-Cbz6om2n.wasm` | 200 | application/wasm |
| `/assets/worker-BAOIWoxA.js` | 200 | application/javascript |
| `/assets/hash.worker-4PEfhl6d.js` | 200 | application/javascript |
| `/assets/esm-2s2JVvo1.js` | 200 | application/javascript |
| `/assets/esm-BWXEABTF.js` | 200 | application/javascript |
| `/assets/emoji-picker-element-fk_e22bl.js` | 200 | application/javascript |
| `/fonts/noto-emoji.css` | 200 | text/css |
| `/logo.svg` | 200 | image/svg+xml |
| `/chatroom/assets/index-CyyPZ3Ny.js` | 404 | (root server; expected) |

Scenario B — subpath server (port 8096, temp root with `chatroom` junction → `dist`), HEAD requests:

| Path | Status | Content-Type | Meaning |
|---|---|---|---|
| `/chatroom/` | 200 | text/html | HTML serves under subpath |
| `/assets/index-CyyPZ3Ny.js` | 404 | text/html | build's absolute root ref → BROKEN under subpath |
| `/chatroom/assets/index-CyyPZ3Ny.js` | 200 | application/javascript | correct subpath path (would work with `base:'/chatroom/'`) |
| `/chatroom/assets/index-BKwncMlS.css` | 200 | text/css | ok |
| `/chatroom/assets/ffmpeg-core-Cbz6om2n.wasm` | 200 | application/wasm | ok |
| `/chatroom/assets/worker-BAOIWoxA.js` | 200 | application/javascript | ok |
| `/chatroom/fonts/noto-emoji.css` | 200 | text/css | relative public asset ok |
| `/chatroom/logo.svg` | 200 | image/svg+xml | relative favicon ok |
| `/assets/ffmpeg-core-Cbz6om2n.wasm` | 404 | text/html | root ref broken under subpath |

SPA fallback (host-level, not provided by a static file server): `/some/deep/route` → 404 (8097); `/chatroom/deep/route` → 404 (8096); `/chatroom` (no slash) → 301 to `/chatroom/`. Real deployments must configure SPA fallback; it was not exercised behind a real proxy.

Static reference check: REF_COUNT 8, MISSING_COUNT 0, ASSETS_FILE_COUNT 9.

Limitations of this evidence: no TLS, no reverse proxy/routing, no real SPA fallback, no authentication, no real browser execution, and **no FFmpeg execution** (asset serving verified; actual compression/worker runtime would require backend auth plus a real video). MIME is as served by `python http.server`; a proxy/CDN must preserve `application/javascript` and `application/wasm` and must not alter module-worker behavior.

## 8. Risks and limitations

- Absolute `/assets/` (base `/`) couples the build to domain-root serving; subpath deployment breaks (demonstrated 404s).
- Relative public assets (`./fonts/...`, `./logo.svg`) work under a subpath only if the HTML is served with a trailing slash / normalized (the `/chatroom` → 301 behavior helps), but they do not fix the absolute bundle refs.
- SPA fallback, TLS/HSTS, proxy routing, and CORS/WS are not configured/verified here (host/infra concerns; see Phase 9.19 and deployment docs).
- No `.env.production` exists (only `.env.production.example`), so a production build without `VITE_APP_API_URL`/`VITE_APP_WS_URL` would fail fast at runtime (`src/env.ts`) — a runtime-readiness note separate from asset paths.
- The 1.27 MB entry chunk exceeds the 500 kB advisory (code-splitting opportunity, not a path defect); the 32 MB WASM is self-hosted and large by nature.
- Static MIME may differ under a real proxy/CDN; module workers and WASM MIME must be preserved.

## 9. Recommended configuration (not implemented)

- Intended domain-root single deployment: keep `base: '/'` (current). No change needed; verified.
- If subpath hosting is ever required: set `base: '/chatroom/'` (and align router basename/SPA fallback under the subpath), or configure a proxy rewrite of `/assets/*` → `/chatroom/assets/*` (less clean). Not done; outside this phase.
- Reverse proxy: serve the frontend at the root (do not prefix with a subpath unless `base` changes). If API/WS are same-origin behind the proxy, use same-origin/relative `API_BASE`/`WS_BASE` and route `/api` and `/ws`; if separate subdomain, keep absolute external URLs and ensure CORS allows the frontend origin and `wss` reaches the API.
- FFmpeg: no special path treatment beyond a correct `base`; ensure WASM `application/wasm`, module-worker execution, and CSP allowances (`worker-src`, `script-src 'wasm-unsafe-eval'`). Preserve self-hosting (no CDN).
- Do not change `base` or configs now (per constraints).

## 10. Files changed

None in source, Vite config, deployment config, Docker files, or proxy settings. The requested production build regenerated gitignored `frontend/dist/` (build output). This report is the only new file (explicitly requested). Pre-existing untracked reports and user changes were preserved.

## Final verdict

**PASS WITH LIMITATIONS.** The current root-absolute (`/assets/`) asset configuration is correct and runtime-verified for the intended domain-root single deployment (scenario A: all assets 200 with correct MIME, including WASM and workers). It is **not** compatible with subpath hosting without a Vite `base` change or proxy rewrite (scenario B: `/assets/...` 404 while `/chatroom/assets/...` 200). FFmpeg core/WASM/worker are self-hosted and correctly served with no special path treatment beyond a correct `base`. Runtime evidence is static-HTTP only; full deployment runtime (TLS/proxy/browser/FFmpeg execution/SPA fallback) was not tested.
