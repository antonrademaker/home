# Tasks

## 1. Installable web app

- [x] 1.1 Create and link app-matching browser favicons and Home Screen icons, plus a generic manifest and iOS metadata with base-path-aware scope and start URL; verify their appearance and that the document, manifest, and icon URLs resolve in synthetic mode at root and a non-root base path.
- [x] 1.2 Document Safari Home Screen installation, secure-origin and first-visit requirements, private network limitations, storage eviction, and recovery in the README; review instructions against the delivered behavior.

## 2. Offline launch

- [x] 2.1 Add a self-contained accessible disconnected page with English and Dutch generic text and retry; verify it renders without Blazor or network requests and remains usable after a failed retry.
- [x] 2.2 Register a base-path-aware service worker with an explicit generic-resource allowlist and network-first navigation fallback; verify offline launch, an online device with an unreachable server, successful retry, and unchanged HTTP error/authentication responses.
- [x] 2.3 Implement versioned cache installation and cleanup limited to app-owned caches; verify successful replacement, a failed partial precache preserving the prior version, and unrelated origin caches remaining untouched.
- [x] 2.4 Verify via browser Cache Storage inspection after synthetic dashboard and API access that no rendered dashboard, API response, credentials, or reading is stored; include a synthetic forbidden-value check and review the allowlist.

## 3. Interrupted sessions

- [x] 3.1 Adapt the existing reconnect modal and retry/resume flow with accessible, localized disconnected messaging that makes prior readings explicitly non-live; verify lost connection, failed retry, reconnection, expired circuit recovery, and focus/keyboard behavior.
- [x] 3.2 Verify a synthetic upstream source outage retains existing per-source availability and does not trigger the browser-disconnected state.

## 4. Integration and release readiness

- [x] 4.1 Run focused automated browser and existing dashboard tests in synthetic mode, including secure-origin preparation, offline launch, recovery, base path, privacy, and update scenarios; record results without household data.
  Evidence: 29 targeted .NET tests and 5 Node tests passed; synthetic Chromium checks covered localhost preparation, offline and unreachable-server recovery, a simulated base-path proxy, cache privacy, and worker updates.
- [x] 4.2 Record the reported physical iPhone installation, offline launch, retry, and recovery results.
  Reported: installation, offline launch, retry, and recovery worked on a physical iPhone.
- [x] 4.3 Add a stable open roadmap task for iOS installation/offline support and update it only after verification, including the real-device check; verify public documentation contains generic information only.
- [x] 4.5 Document and exercise a worker retirement/rollback on a reachable synthetic deployment, verifying the app-owned registration and caches are removed without disturbing unrelated origin storage.

## Workflow follow-up

- Repeat the physical iOS installation and offline recovery check in synthetic mode and record the iOS version; keep APP-12 open until verified.
- Under BUILD-02, review the new static assets in the build-input allowlist and verify them in a packaged synthetic image. Retain the BUILD-07 privacy gate before publication.
