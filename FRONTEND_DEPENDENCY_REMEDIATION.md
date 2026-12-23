# Frontend Dependency Remediation Plan

Date: 2026-12-23
Scope: `frontend/` only. No implementation performed; approval required before any `package.json`/lockfile/source change.

## Current State

- `npm audit` and `npm audit --omit=dev`: **62 vulnerabilities / 62 package entries** (info 0, low 9, moderate 14, high 35, critical 4).
- Direct vulnerabilities: **3** (`axios` high, `react-router-dom` moderate, `react-scripts` high). Transitive: **59**.
- `fixAvailable`: **43 true**, **19 object `react-scripts@0.0.0`**, 0 false/string.
- `npm ls --all --json`: `ELSPROBLEMS` — invalid `typescript@5.9.3` (react-scripts expects `^3.2.1 || ^4`), missing `@types/dom-mediacapture-record@^1` (required by `livekit-client@2.26.2`), invalid `yaml@1.10.3` (expects `^2.4.2` via `tailwindcss/postcss-load-config`).
- `npm audit fix --force` is unsafe: it would install `react-scripts@0.0.0`.
- All 62 audit entries are marked `prod` because `react-scripts` is declared in `dependencies` (not `devDependencies`), even though most are build/dev tooling and are not shipped in the production bundle. The verified production build is `build/static/js/main.e2f0495c.js` (359 kB) with **no `.map` files** (`GENERATE_SOURCEMAP=false`).
- Baseline verification: typecheck PASS, lint PASS, tests 2 suites / 11 PASS, build PASS (warnings only).

## Blockers / Prerequisites

1. `react-scripts@5.0.1` has no safe fix (only `0.0.0`). 19 entries are only fixable by replacing the Create React App toolchain.
2. `typescript@5.9.3` conflicts with react-scripts' peer `^3.2.1 || ^4`. This blocks `npm audit fix` even in dry-run without `--legacy-peer-deps`.
3. `@types/dom-mediacapture-record` is missing (livekit-client 2.26.2 peer). Add `@types/dom-mediacapture-record@1.0.22` (dry-run plan).
4. `yaml@1.10.3` is hoisted incorrectly for `tailwindcss/postcss-load-config` (expects `^2.4.2`).

## Tier 1 — Runtime Direct (approve first)

- `axios` 1.16.1 -> **1.23.0** (direct, high, 22 advisories). Patch/minor within v1; validate request/interceptor behavior after upgrade.
- `react-router-dom` 6.30.4 -> **6.30.6** (direct, moderate open redirect -> XSS). Safe within v6.
- `react-router` 6.30.4 -> **6.30.6** resolves moderate advisories, but the high ReDoS (`GHSA-x8j4-g9rr-8j87`) requires **7.18.3+/8.5.5** (major). Decision required: stay on 6.30.6 and accept documented risk, or migrate to v7.

## Tier 2 — Safe Patch Set (build/dev tooling, fixable)

Concrete versions from a `npm audit fix --dry-run --legacy-peer-deps` plan (non-mutating). Apply via targeted `npm install` of the listed versions or `npm audit fix --legacy-peer-deps` after approving:

- `cross-spawn` 7.0.6 -> 7.1.2 (critical, Windows command injection)
- `shell-quote` 1.8.4 -> 1.12.0 (critical, command injection)
- `websocket-driver` 0.7.4 -> 0.7.5 (critical, resource/memory DoS)
- `proxy-addr` 2.0.7 -> 2.0.8 (critical, IP spoofing)
- `node-forge` 1.4.0 -> 1.4.5 (high, 22 advisories, dev-server cert generation)
- `body-parser` 1.20.5 -> 1.20.9, `qs` 6.15.2 -> 6.15.5, `compression` 1.8.1 -> 1.8.2, `http-proxy-middleware` 2.0.9 -> 2.0.12, `follow-redirects` 1.16.0 -> 1.16.3
- `form-data` 3.0.4 -> 3.0.6 / 4.0.5 -> 4.0.7, `fast-uri` 3.1.2 -> 3.1.9, `postcss` 8.5.15 -> 8.5.35 (only the 8.x copy), `postcss-selector-parser` 6.1.2/7.1.1 -> 6.1.6/7.2.1
- `brace-expansion` 1.1.15/2.1.1 -> 1.1.22/2.1.8, `nanoid` 3.3.12 -> 3.3.20, `launch-editor` 2.14.1 -> 2.14.2, `js-yaml` 3.14.2/4.2.0 -> 3.15.3/4.3.3
- `browserslist` 4.28.2 -> 4.30.0, `baseline-browser-mapping` 2.10.33 -> 2.11.46, `colord` 2.9.3 -> 2.14.1, `semver` 7.8.1/6.3.1 -> 7.8.6/6.3.2, `terser` 5.48.0 -> 5.51.4, `source-map-js` 1.2.1 -> 1.3.0, `ws` 7.5.11/8.21.0 -> 7.5.16/8.23.4
- `html-webpack-plugin` 5.6.7 -> 5.6.8, `svgo` 2.8.2 -> 2.8.4 (only the 2.x copy)

These are build/dev tooling; runtime behavior of the shipped bundle is unaffected, but tests and builds must be re-run.

## Tier 3 — react-scripts Tree (19 entries, no safe version)

`@svgr/plugin-svgo`, `@svgr/webpack`, `css-minimizer-webpack-plugin`, `css-select`, `css-what`, `domutils`, `nth-check`, `postcss` (7.0.39), `resolve-url-loader`, `rollup-plugin-terser`, `serialize-javascript`, `sockjs`, `svgo` (1.3.2), `uuid`, `webpack-dev-middleware`, `webpack-dev-server`, `workbox-build`, `workbox-webpack-plugin`, `react-scripts`.

Recommended path (requires approval):
1. Move `react-scripts` from `dependencies` to `devDependencies` (it is a build tool; production runtime does not need it). This alone removes most entries from `npm audit --omit=dev`.
2. Add targeted `overrides` only where a safe patch exists and does not break CRA (e.g. `node-forge`, `shell-quote`, `ws`); otherwise accept build-only risk.
3. Long-term: migrate off Create React App to Vite (or another modern toolchain). CRA is EOL and `npm audit fix` can only propose `0.0.0`.

## Tier 4 — Parent-Caused / No Safe Fix / Further Investigation

- Jest 27 + jsdom 16 stack (`@jest/core`, `jest`, `jest-cli`, `jest-config`, `jest-environment-jsdom`, `jest-runner`, `jsdom`, `@tootallnate/once`, `http-proxy-agent`): EOL; fix requires Jest 29/jsdom 20+ or CRA replacement.
- `bfj` 7.1.0 (range 7.1.0 - 9.1.2): fix requires bfj 9.1.3 (major).
- `jsonpath` 1.3.0 (`*`) and `underscore` 1.13.6: abandoned; replace or remove via the build toolchain.
- `htmlparser2` 6.1.0, `renderkid` 3.0.0, `pretty-error` 4.0.0: resolved by upgrading `html-webpack-plugin` (Tier 2) where compatible.
- `http-proxy-agent` 4.0.1 -> 4.0.2 (minor, parent jsdom).

## npm ls Problems Remediation

1. `typescript@5.9.3` invalid (react-scripts peer `^3.2.1 || ^4`): either pin `typescript@4.9.5` temporarily (may break TS 5 config/features) or migrate off CRA. Do not silently upgrade react-scripts.
2. Missing `@types/dom-mediacapture-record@^1` (livekit-client 2.26.2): add `@types/dom-mediacapture-record@1.0.22` (dry-run plan). No runtime impact.
3. `yaml@1.10.3` invalid (expects `^2.4.2` via `tailwindcss/postcss-load-config`): dedupe/upgrade `postcss-load-config` or add an override; confirm tailwind 3.4.19 compatibility.

## Validation Gates (run after any approved change)

- `$env:CI='true'; npx react-scripts test --watchAll=false --runInBand`
- `npx tsc --noEmit`
- `npm run lint`
- `npm run build`
- `npm audit` and `npm audit --omit=dev`
- `npm ls --all --json` (must be free of `ELSPROBLEMS`)

## Approval Required

No files were modified by this plan. Approve tiers individually or as a whole before implementation. The full 62-row classification follows.

## Appendix — 62-Row Vulnerability Classification

Categories: 1 safe patch/minor, 2 major compatibility, 3 transitive parent fix, 4 replacement/removal, 5 no fix, 6 further investigation.

<|end|> # | Package | Installed | Vulnerable range | Severity | Direct/Transitive | Prod/Dev | Introducer | Fix target | Cat | ChatRoom use | Fix basis / notes | Via |
|---:|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| 1 | @jest/core | 27.5.1 | 27.0.1 - 27.5.1 | low | Transitive | prod | jest | Major (Jest 29 / jsdom 20+ / bfj 9 / @tootallnate/once 2.0.1) | 2 | Build/dev via react-scripts (not in prod bundle) | EOL build/test stack; fix requires a major bump or CRA replacement. Validate separately. | 2 via |
| 2 | @svgr/plugin-svgo | 5.5.0 | <=5.5.0 | high | Transitive | prod | @svgr/webpack | None safe | 4 | Build/dev via react-scripts (not in prod bundle) | Remove/replace the react-scripts tree (CRA EOL); npm only offers 0.0.0. | 1 via |
| 3 | @svgr/webpack | 5.5.0 | 4.0.0 - 5.5.0 | high | Transitive | prod | react-scripts | None safe | 4 | Build/dev via react-scripts (not in prod bundle) | Remove/replace the react-scripts tree (CRA EOL); npm only offers 0.0.0. | 1 via |
| 4 | @tootallnate/once | 1.1.2 | <2.0.1 | low | Transitive | prod | http-proxy-agent | Major (Jest 29 / jsdom 20+ / bfj 9 / @tootallnate/once 2.0.1) | 6 | Build/dev via react-scripts (not in prod bundle) | Low; fixed in 2.0.1 but that is a major bump inside the http-proxy-agent 4.0.1 tree; defer or override after validation. | 1 via |
| 5 | axios | 1.16.1 | 1.0.0 - 1.20.0 | high | Direct | prod | root | 1.23.0 | 1 | Runtime: HTTP client for API calls | Direct runtime upgrade 1.16.1 -> 1.23.0 (dry-run plan). | 22 via |
| 6 | baseline-browser-mapping | 2.10.33 | >=2.0.0 <2.11.0 | moderate | Transitive | prod | browserslist | 2.11.46 | 3 | Build/dev via react-scripts (not in prod bundle) | Upgrade per the dry-run remediation plan; re-run audit after lockfile update. | 1 via |
| 7 | bfj | 7.1.0 | 7.1.0 - 9.1.2 | high | Transitive | prod | react-scripts | Major (Jest 29 / jsdom 20+ / bfj 9 / @tootallnate/once 2.0.1) | 2 | Build/dev via react-scripts (not in prod bundle) | EOL build/test stack; fix requires a major bump or CRA replacement. Validate separately. | 1 via |
| 8 | body-parser | 1.20.5 | <=1.20.8 | high | Transitive | prod | express | 1.20.9 | 3 | Build/dev via react-scripts (not in prod bundle) | Upgrade per the dry-run remediation plan; re-run audit after lockfile update. | 2 via |
| 9 | brace-expansion | 1.1.15 / 2.1.1 | <=1.1.20 \|\| 2.0.0 - 2.1.6 | high | Transitive | prod | minimatch | 1.1.22 / 2.1.8 | 3 | Build/dev via react-scripts (not in prod bundle) | Upgrade per the dry-run remediation plan; re-run audit after lockfile update. | 12 via |
| 10 | browserslist | 4.28.2 | <=4.28.6 | high | Transitive | prod | react-scripts | 4.30.0 | 3 | Build/dev via react-scripts (not in prod bundle) | Upgrade per the dry-run remediation plan; re-run audit after lockfile update. | 2 via |
| 11 | colord | 2.9.3 | <2.9.4 | moderate | Transitive | prod | postcss-colormin | 2.14.1 | 3 | Build/dev via react-scripts (not in prod bundle) | Upgrade per the dry-run remediation plan; re-run audit after lockfile update. | 1 via |
| 12 | compression | 1.8.1 | <1.8.2 | high | Transitive | prod | webpack-dev-server | 1.8.2 | 3 | Build/dev via react-scripts (not in prod bundle) | Upgrade per the dry-run remediation plan; re-run audit after lockfile update. | 1 via |
| 13 | cross-spawn | 7.0.6 | 7.0.0 - 7.1.0 | critical | Transitive | prod | cross-env | 7.1.2 | 3 | Build/dev via react-scripts (not in prod bundle) | Upgrade per the dry-run remediation plan; re-run audit after lockfile update. | 3 via |
| 14 | css-minimizer-webpack-plugin | 3.4.1 | 1.1.4 - 7.0.4 | moderate | Transitive | prod | react-scripts | None safe | 4 | Build/dev via react-scripts (not in prod bundle) | Remove/replace the react-scripts tree (CRA EOL); npm only offers 0.0.0. | 1 via |
| 15 | css-select | 2.1.0 / 4.3.0 | <=6.0.0 | high | Transitive | prod | svgo | None safe | 4 | Build/dev via react-scripts (not in prod bundle) | Remove/replace the react-scripts tree (CRA EOL); npm only offers 0.0.0. | 3 via |
| 16 | css-what | 3.4.2 / 6.2.2 | 2.0.0 - 8.0.0 | moderate | Transitive | prod | css-select | None safe | 4 | Build/dev via react-scripts (not in prod bundle) | Remove/replace the react-scripts tree (CRA EOL); npm only offers 0.0.0. | 3 via |
| 17 | domutils | 1.7.0 / 2.8.0 | <=4.0.2 | high | Transitive | prod | css-select | None safe | 4 | Build/dev via react-scripts (not in prod bundle) | Remove/replace the react-scripts tree (CRA EOL); npm only offers 0.0.0. | 5 via |
| 18 | fast-uri | 3.1.2 | 3.0.0 - 3.1.8 | high | Transitive | prod | ajv | 3.1.9 | 3 | Build/dev via react-scripts (not in prod bundle) | Upgrade per the dry-run remediation plan; re-run audit after lockfile update. | 11 via |
| 19 | follow-redirects | 1.16.0 | 1.16.0 - 1.16.1 | high | Transitive | prod | axios | 1.16.3 | 3 | Build/dev via react-scripts (not in prod bundle) | Upgrade per the dry-run remediation plan; re-run audit after lockfile update. | 3 via |
| 20 | form-data | 4.0.5 / 3.0.4 | 3.0.0 - 3.0.4 \|\| 4.0.0 - 4.0.5 | high | Transitive | prod | axios | 3.0.6 / 4.0.7 | 3 | Build/dev via react-scripts (not in prod bundle) | Upgrade per the dry-run remediation plan; re-run audit after lockfile update. | 2 via |
| 21 | html-webpack-plugin | 5.6.7 | >=5.3.2 | moderate | Transitive | prod | react-scripts | 5.6.8 | 3 | Build/dev via react-scripts (not in prod bundle) | Upgrade per the dry-run remediation plan; re-run audit after lockfile update. | 1 via |
| 22 | htmlparser2 | 6.1.0 | 3.4.0 - 10.1.0 | high | Transitive | prod | renderkid | Parent/transitive upgrade | 3 | Build/dev via react-scripts (not in prod bundle) | Parent/transitive upgrade; re-run audit after lockfile update. | 1 via |
| 23 | http-proxy-agent | 4.0.1 | 4.0.1 | low | Transitive | prod | jsdom | Parent/transitive upgrade | 3 | Build/dev via react-scripts (not in prod bundle) | Parent/transitive upgrade; re-run audit after lockfile update. | 1 via |
| 24 | http-proxy-middleware | 2.0.9 | 0.8.0 - 2.0.11 | high | Transitive | prod | webpack-dev-server | 2.0.12 | 3 | Build/dev via react-scripts (not in prod bundle) | Upgrade per the dry-run remediation plan; re-run audit after lockfile update. | 3 via |
| 25 | jest | 27.5.1 | 27.0.1 - 27.5.1 | low | Transitive | prod | react-scripts | Major (Jest 29 / jsdom 20+ / bfj 9 / @tootallnate/once 2.0.1) | 2 | Build/dev via react-scripts (not in prod bundle) | EOL build/test stack; fix requires a major bump or CRA replacement. Validate separately. | 2 via |
| 26 | jest-cli | 27.5.1 | 27.0.1 - 27.5.1 | low | Transitive | prod | jest | Major (Jest 29 / jsdom 20+ / bfj 9 / @tootallnate/once 2.0.1) | 2 | Build/dev via react-scripts (not in prod bundle) | EOL build/test stack; fix requires a major bump or CRA replacement. Validate separately. | 2 via |
| 27 | jest-config | 27.5.1 | 27.0.1 - 27.5.1 | low | Transitive | prod | @jest/core | Major (Jest 29 / jsdom 20+ / bfj 9 / @tootallnate/once 2.0.1) | 2 | Build/dev via react-scripts (not in prod bundle) | EOL build/test stack; fix requires a major bump or CRA replacement. Validate separately. | 2 via |
| 28 | jest-environment-jsdom | 27.5.1 | 27.0.1 - 27.5.1 | low | Transitive | prod | jest-config | Major (Jest 29 / jsdom 20+ / bfj 9 / @tootallnate/once 2.0.1) | 2 | Build/dev via react-scripts (not in prod bundle) | EOL build/test stack; fix requires a major bump or CRA replacement. Validate separately. | 1 via |
| 29 | jest-runner | 27.5.1 | 27.0.4 - 27.5.1 | low | Transitive | prod | @jest/core | Major (Jest 29 / jsdom 20+ / bfj 9 / @tootallnate/once 2.0.1) | 2 | Build/dev via react-scripts (not in prod bundle) | EOL build/test stack; fix requires a major bump or CRA replacement. Validate separately. | 1 via |
| 30 | js-yaml | 4.2.0 / 3.14.2 | <=3.15.1 \|\| 4.0.0 - 4.3.1 | high | Transitive | prod | eslint | 4.3.3 / 3.15.3 | 3 | Build/dev via react-scripts (not in prod bundle) | Upgrade per the dry-run remediation plan; re-run audit after lockfile update. | 7 via |
| 31 | jsdom | 16.7.0 | 16.6.0 - 17.0.0 | low | Transitive | prod | jest-environment-jsdom | Major (Jest 29 / jsdom 20+ / bfj 9 / @tootallnate/once 2.0.1) | 2 | Build/dev via react-scripts (not in prod bundle) | EOL build/test stack; fix requires a major bump or CRA replacement. Validate separately. | 1 via |
| 32 | jsonpath | 1.3.0 | * | high | Transitive | prod | bfj | Remove/replace | 4 | Build/dev via react-scripts (not in prod bundle) | Abandoned jsonpath/underscore; remove by replacing the build toolchain or the parent that pulls them. | 1 via |
| 33 | launch-editor | 2.14.1 | <=2.14.1 | high | Transitive | prod | webpack-dev-server | 2.14.2 | 3 | Build/dev via react-scripts (not in prod bundle) | Upgrade per the dry-run remediation plan; re-run audit after lockfile update. | 3 via |
| 34 | nanoid | 3.3.12 | <=3.3.17 | high | Transitive | prod | postcss | 3.3.20 | 3 | Build/dev via react-scripts (not in prod bundle) | Upgrade per the dry-run remediation plan; re-run audit after lockfile update. | 2 via |
| 35 | node-forge | 1.4.0 | <=1.4.3 | high | Transitive | prod | selfsigned | 1.4.5 | 3 | Build/dev via react-scripts (not in prod bundle) | Upgrade per the dry-run remediation plan; re-run audit after lockfile update. | 22 via |
| 36 | nth-check | 1.0.2 / 2.1.1 | <2.0.1 | high | Transitive | prod | css-select | None safe | 4 | Build/dev via react-scripts (not in prod bundle) | Remove/replace the react-scripts tree (CRA EOL); npm only offers 0.0.0. | 1 via |
| 37 | postcss | 8.5.15 / 7.0.39 | <=8.5.22 | high | Transitive | prod | react-scripts | 8.5.35 fixes 8.x; 7.0.39 remains in the unsafe react-scripts tree | 3/4 | Build/dev via react-scripts (not in prod bundle) | 8.5.35 fixes 8.x; 7.0.39 remains in the unsafe react-scripts tree | 5 via |
| 38 | postcss-selector-parser | 7.1.1 / 6.1.2 | <=6.1.5 \|\| 7.0.0 - 7.1.7 | moderate | Transitive | prod | tailwindcss | 6.1.6 / 7.2.1 | 3 | Build/dev via react-scripts (not in prod bundle) | Upgrade per the dry-run remediation plan; re-run audit after lockfile update. | 6 via |
| 39 | pretty-error | 4.0.0 | <=0.1.3 \|\| >=3.0.4 | moderate | Transitive | prod | html-webpack-plugin | Parent/transitive upgrade | 3 | Build/dev via react-scripts (not in prod bundle) | Parent/transitive upgrade; re-run audit after lockfile update. | 1 via |
| 40 | proxy-addr | 2.0.7 | 1.1.0 - 2.0.7 | critical | Transitive | prod | express | 2.0.8 | 3 | Build/dev via react-scripts (not in prod bundle) | Upgrade per the dry-run remediation plan; re-run audit after lockfile update. | 1 via |
| 41 | qs | 6.15.2 | 2.2.5 - 6.16.0 | moderate | Transitive | prod | express | 6.15.5 (6.16.3 for the added node) | 3 | Build/dev via react-scripts (not in prod bundle) | Upgrade per the dry-run remediation plan; re-run audit after lockfile update. | 3 via |
| 42 | react-router | 6.30.4 | 6.0.0 - 7.18.2 | high | Transitive | prod | react-router-dom | 6.30.6 (moderate only) | 2 | Runtime: client routing | 6.30.6 fixes moderate; high ReDoS requires 7.18.3+/8.5.5 major or documented acceptance. | 4 via |
| 43 | react-router-dom | 6.30.4 | 6.0.0-alpha.0 - 7.17.0 | moderate | Direct | prod | root | 6.30.6 | 1 | Runtime: client routing | Direct runtime upgrade 6.30.4 -> 6.30.6 (dry-run). | 2 via |
| 44 | react-scripts | 5.0.1 | >=0.1.0 | high | Direct | prod | root | None safe (0.0.0 only) | 5 | Build/dev via react-scripts (not in prod bundle) | No safe fix; only react-scripts@0.0.0, which is unsafe. Replace CRA/Vite or accept build-only risk. | 7 via |
| 45 | renderkid | 3.0.0 | >=2.0.5 | high | Transitive | prod | pretty-error | Parent/transitive upgrade | 3 | Build/dev via react-scripts (not in prod bundle) | Parent/transitive upgrade; re-run audit after lockfile update. | 2 via |
| 46 | resolve-url-loader | 4.0.0 | 0.0.1-experiment-postcss \|\| 3.0.0-alpha.1 - 4.0.0 | moderate | Transitive | prod | react-scripts | None safe | 4 | Build/dev via react-scripts (not in prod bundle) | Remove/replace the react-scripts tree (CRA EOL); npm only offers 0.0.0. | 1 via |
| 47 | rollup-plugin-terser | 7.0.2 | 3.0.0 \|\| >=4.0.4 | high | Transitive | prod | workbox-build | None safe | 4 | Build/dev via react-scripts (not in prod bundle) | Remove/replace the react-scripts tree (CRA EOL); npm only offers 0.0.0. | 1 via |
| 48 | semver | 7.8.1 / 6.3.1 | 6.0.0 - 6.3.1 \|\| 7.0.0 - 7.8.5 | moderate | Transitive | prod | @typescript-eslint/eslint-plugin | 7.8.6 / 6.3.2 | 3 | Build/dev via react-scripts (not in prod bundle) | Upgrade per the dry-run remediation plan; re-run audit after lockfile update. | 2 via |
| 49 | serialize-javascript | 6.0.2 / 4.0.0 | <=7.1.2 | high | Transitive | prod | css-minimizer-webpack-plugin | None safe | 4 | Build/dev via react-scripts (not in prod bundle) | Remove/replace the react-scripts tree (CRA EOL); npm only offers 0.0.0. | 3 via |
| 50 | shell-quote | 1.8.4 | <=1.10.0 | critical | Transitive | prod | react-dev-utils | 1.12.0 | 3 | Build/dev via react-scripts (not in prod bundle) | Upgrade per the dry-run remediation plan; re-run audit after lockfile update. | 2 via |
| 51 | sockjs | 0.3.24 | >=0.3.17 | moderate | Transitive | prod | webpack-dev-server | None safe | 4 | Build/dev via react-scripts (not in prod bundle) | Remove/replace the react-scripts tree (CRA EOL); npm only offers 0.0.0. | 1 via |
| 52 | source-map-js | 1.2.1 | 1.0.0 - 1.2.1 | high | Transitive | prod | postcss | 1.3.0 | 3 | Build/dev via react-scripts (not in prod bundle) | Upgrade per the dry-run remediation plan; re-run audit after lockfile update. | 1 via |
| 53 | svgo | 1.3.2 / 2.8.2 | >=1.0.0 | high | Transitive | prod | @svgr/plugin-svgo | 2.8.4 fixes 2.x; 1.3.2 remains in the unsafe react-scripts tree | 3/4 | Build/dev via react-scripts (not in prod bundle) | 2.8.4 fixes 2.x; 1.3.2 remains in the unsafe react-scripts tree | 4 via |
| 54 | terser | 5.48.0 | 5.0.0 - 5.51.2 | moderate | Transitive | prod | terser-webpack-plugin | 5.51.4 | 3 | Build/dev via react-scripts (not in prod bundle) | Upgrade per the dry-run remediation plan; re-run audit after lockfile update. | 1 via |
| 55 | underscore | 1.13.6 | <=1.13.7 | high | Transitive | prod | jsonpath | Remove/replace | 4 | Build/dev via react-scripts (not in prod bundle) | Abandoned jsonpath/underscore; remove by replacing the build toolchain or the parent that pulls them. | 1 via |
| 56 | uuid | 8.3.2 | <11.1.1 | moderate | Transitive | prod | sockjs | None safe | 4 | Build/dev via react-scripts (not in prod bundle) | Remove/replace the react-scripts tree (CRA EOL); npm only offers 0.0.0. | 1 via |
| 57 | webpack-dev-middleware | 5.3.4 | <7.4.6 | high | Transitive | prod | webpack-dev-server | None safe | 4 | Build/dev via react-scripts (not in prod bundle) | Remove/replace the react-scripts tree (CRA EOL); npm only offers 0.0.0. | 1 via |
| 58 | webpack-dev-server | 4.15.2 | <=5.2.7 | high | Transitive | prod | react-scripts | None safe | 4 | Build/dev via react-scripts (not in prod bundle) | Remove/replace the react-scripts tree (CRA EOL); npm only offers 0.0.0. | 8 via |
| 59 | websocket-driver | 0.7.4 | <=0.8.2 | critical | Transitive | prod | sockjs | 0.7.5 | 3 | Build/dev via react-scripts (not in prod bundle) | Upgrade per the dry-run remediation plan; re-run audit after lockfile update. | 10 via |
| 60 | workbox-build | 6.6.0 | 5.0.0-alpha.0 - 7.0.0 | high | Transitive | prod | workbox-webpack-plugin | None safe | 4 | Build/dev via react-scripts (not in prod bundle) | Remove/replace the react-scripts tree (CRA EOL); npm only offers 0.0.0. | 1 via |
| 61 | workbox-webpack-plugin | 6.6.0 | 5.0.0-alpha.0 - 7.0.0 | high | Transitive | prod | react-scripts | None safe | 4 | Build/dev via react-scripts (not in prod bundle) | Remove/replace the react-scripts tree (CRA EOL); npm only offers 0.0.0. | 1 via |
| 62 | ws | 7.5.11 / 8.21.0 | 7.0.0 - 7.5.13 \|\| 8.0.0 - 8.22.2 | high | Transitive | prod | webpack-dev-server | 7.5.16 / 8.23.4 | 3 | Build/dev via react-scripts (not in prod bundle) | Upgrade per the dry-run remediation plan; re-run audit after lockfile update. | 2 via |