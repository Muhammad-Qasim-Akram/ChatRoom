# Frontend Vite / Dependency Upgrade Path (Phase 9.8) — Current State

Date: 2026-12-29
Scope: `frontend/` only. Read-only assessment; no dependency/lockfile/source changes.
Constraints: preserve TypeScript 5.9.3; no `--legacy-peer-deps`, no `--force`, no unrelated upgrades; no backend changes.
Note: this current-state report supersedes the CRA-era `FRONTEND_DEPENDENCY_REMEDIATION.md` for present purposes; that older document describes the pre-migration baseline.

## Result summary

- The current stack is supported and audit-clean: `npm audit` and `npm audit --omit=dev` both report **0 vulnerabilities**.
- No upgrade is required for security. Elective major upgrades (Vite 7/8, Vitest 4/6) are deferred by decision; the current verified stack is kept.
- Correction: the earlier "10 remaining vulnerabilities / Vite 5.4.21 unsupported" reflects the pre-migration baseline. The Vite migration and the existing `overrides` already resolved them.

## Current state (verified)

| Package | Version | Notes |
|---|---|---|
| vite (dev) | 6.4.6 | 6.4.x supported line |
| vitest (dev) | 5.1.2 | current, audit-clean |
| @vitejs/plugin-react (dev) | 4.3.4 | compatible with Vite 6 |
| typescript (dev) | 5.9.3 | preserved (constraint) |
| jsdom (dev) | 31.3.0 | test environment |
| react / react-dom | 18.3.1 | runtime |
| react-router-dom | 7.18.8 | already on v7 (separate migration; no change here) |
| axios | 1.23.0 | overridden `form-data` 4.0.7 |
| @ffmpeg/ffmpeg | ^0.12.15 | FFmpeg wrapper |
| @ffmpeg/core | 0.12.6 | pinned core |
| @ffmpeg/util | ^0.12.2 | utilities |
| livekit-client | 2.26.2 | realtime |
| @livekit/components-react | 2.9.26 | UI |
| react-markdown | ^10.1.0 | markdown |
| remark-gfm | ^4.0.1 | GFM |
| emoji-picker-element | ^1.30.2 | emoji |
| hash-wasm | ^4.13.0 | hashing |
| lucide-react | ^1.86.0 | icons |

Scripts: `build` = `cross-env GENERATE_SOURCEMAP=false vite build`; `typecheck` = `tsc --noEmit`; `lint` = `eslint src --ext .js,.jsx,.ts,.tsx`; `test` = `vitest run`; `start` = `vite`.

Build config (`vite.config.ts`): root `.`, outDir `dist`, `sourcemap: false`, dev server port 3000, React plugin.

## Audit status

- `npm audit`: **0 vulnerabilities**.
- `npm audit --omit=dev`: **0 vulnerabilities**.
- Overrides are effective in `package-lock.json`, e.g. `cross-spawn` 7.1.2, `shell-quote` 1.12.0, `websocket-driver` 0.8.3, `node-forge` 1.4.5, `body-parser` 1.20.9, `follow-redirects` 1.16.3, `fast-uri` 3.1.9, `nanoid` 3.3.20, `browserslist` 4.30.0, `baseline-browser-mapping` 2.11.46, `colord` 2.14.1, `terser` 5.51.4, `source-map-js` 1.3.0, `qs` 6.16.3, and `axios` → `form-data` 4.0.7.
- The advisories noted in the earlier snapshot (10 entries) are resolved by the Vite migration (removal of the `react-scripts` tree) and these overrides; no remaining advisory requires a major bump.

## Verification results (current)

- `npm ci`: clean install from the lockfile (reproducible).
- `typecheck` (`tsc --noEmit`): PASS.
- `lint` (`eslint`): PASS.
- `test` (`vitest run`): 11 tests PASS.
- `build` (`vite build`, sourcemaps off): PASS; **0 source maps** emitted.
- Assets emitted: `ffmpeg-core-D7VZX-aa.js` (114,494 B), `ffmpeg-core-Cbz6om2n.wasm` (32,129,114 B), `worker-BAOIWoxA.js` (2,526 B), plus a hash worker and entry chunks. FFmpeg core/WASM/worker are referenced as absolute `/assets/...` — a **domain-root deployment (or matching Vite `base`) constraint**.
- ESM chunks resolved: `esm-BWXEABTF.js` (FFmpeg class) and `esm-2s2JVvo1.js` (`@ffmpeg/util`); the FFmpeg worker is bundled.

## Candidate matrix (reference / future)

| Option | Stack | Risk | Notes |
|---|---|---|---|
| Current (kept) | Vite 6.4.6 + Vitest 5.1.2 + plugin-react 4.3.4 + TS 5.9.3 | Low | Supported, 0 vulns, fully verified. Recommended now |
| Elective A | Vite 7 + Vitest 4 (+ plugin-react 5.x) | Medium | Breaking config/plugin changes; re-verify FFmpeg/Vitest/jsdom |
| Elective B | Vite 8 + Vitest 6 | Higher | Newest breaking changes; only if a driver (advisory/EOL) appears |
| React Router | already v7.18.8 | — | Separate from Vite upgrades; no change here |

Note: jsdom 31 aligns with Vitest 5; changing Vitest majors may require an environment/jsdom review.

## Decision

Skip elective majors (per decision). Keep the current verified stack. Re-evaluate only on a security advisory or support deadline.

## If a future upgrade is approved (implementation phases)

1. Isolated branch/worktree; update `vite`/`vitest`/`@vitejs/plugin-react` (and `jsdom` if needed) in `package.json`; regenerate the lockfile with `npm install` (no `--force`/`--legacy-peer-deps`).
2. `npm ci`; resolve any peer/lock issues minimally.
3. Run `typecheck`, `lint`, `test` (vitest), and `build` (confirm 0 source maps).
4. Re-run `npm audit` and `npm audit --omit=dev` (expect 0).
5. Verify FFmpeg assets/worker/core/WASM are still emitted and load (domain-root constraint); smoke-test chat/LiveKit/FFmpeg if feasible.
6. Merge only after all green; keep TypeScript 5.9.3 unless explicitly changed.

## Rollback

- Revert `package.json`/`package-lock.json` to the verified commit (`be7b58e`) and re-run `npm ci` + build/test, or restore from the lockfile. For a tooling-only bump with green tests/build, runtime behavior should be unchanged.

## Final recommendation

No action now: the current stack is supported, audit-clean, and fully verified (build/tests/typecheck/lint). Keep the overrides and `GENERATE_SOURCEMAP=false`. Document the FFmpeg `/assets/` domain-root deployment constraint. Revisit majors only if a driver appears, in an isolated phase with full re-verification.
