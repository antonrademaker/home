# Design

## Context

The web project renders the dashboard with Blazor Interactive Server. `App.razor` loads the server-rendered routes and the existing reconnect modal; the home component refreshes its server-side snapshot every five seconds. A new navigation cannot render when the server is unreachable, and a live circuit can fail independently of an upstream Home Assistant data source. See the proposal and capability spec for the intended behavior.

## Goals / Non-Goals

**Goals:**
- Support both an offline launch and loss of an established circuit, including an unreachable private server when the device itself is online.
- Keep the offline path independent of Blazor, runtime configuration, and household data.
- Preserve current dashboard behavior and distinguish circuit failures from source availability.

**Non-Goals:**
- Offline access to past readings, background data synchronization, native app distribution, or making a private service publicly reachable.
- Promising offline operation on a first visit, after browser storage eviction, or where service workers are unavailable.

## Decisions

1. **Installable shell.** Add a generic web app manifest, browser favicons, appropriately sized Home Screen icons, and iOS-specific metadata to the web document. Create a cohesive energy-dashboard icon using the app's dark, mint, and green palette, with formats and sizes appropriate for browser tabs and iOS. Use a scope and start URL based on the app's base path, not a deployment hostname. Verify actual iOS Safari and standalone behavior rather than assuming manifest metadata alone is sufficient. A native wrapper is unnecessary for this read-only scenario.

2. **Network-first navigation with a static fallback.** Register a same-origin service worker from the web app. Precache a small, explicit, versioned set of generic offline HTML and any assets it needs, so the fallback works without Blazor or another network request. For in-scope app navigations, attempt the network and serve the offline document only on network failure; return reachable server responses, including authentication and HTTP errors, unchanged. Do not rely on `navigator.onLine`, which does not establish server reachability. Normal online navigation remains network-first rather than serving a cached server-rendered page.

3. **No runtime data caching.** Do not store navigation responses, API responses, SignalR traffic, runtime configuration, or arbitrary fetched resources. Only the reviewed static fallback assets belong in Cache Storage. Use versioned caches, install a new version only after all required resources are cached, and remove only this application's obsolete cache versions on activation. Account for app base paths and updates without intercepting unrelated paths or origins. Compared with caching a full app shell or dashboard snapshot, this trades offline readings for a smaller privacy and freshness boundary.

4. **Connection state and recovery.** Adapt the existing reconnect modal and its Blazor reconnect/resume flow to clearly identify disconnected readings and provide retry. Retain the framework's handling of rejected or expired circuits and resume behavior; do not treat a failed data source as a disconnected browser. The static offline page retries a network-first navigation; on a failed retry it stays usable. Automatic reconnection can continue while the page is active, but background execution on iOS is not guaranteed. Provide accessible status, focus, and controls and generic localized fallback text for the supported English and Dutch locales; offline text cannot depend on runtime locale configuration.

5. **Verification and delivery.** Exercise synthetic mode in browser tests with network disabled, a reachable network but unreachable application, an interrupted circuit, and server error responses. Inspect Cache Storage after a dashboard response and test version replacement, including an incomplete precache. Validate actual Home Screen installation and offline launch on iOS Safari; emulation alone is not evidence of installation. Document secure-origin, initial preparation, private network, storage eviction, and recovery limitations. Coordinate static file inclusion with the existing deny-all `.dockerignore` and the separate packaging work; maintain its reviewed allowlist and BUILD-07 privacy gate rather than widening the build context.

## Risks / Trade-offs

- **[iOS service worker lifecycle or storage eviction]** Offline preparation can be lost or background retries suspended. Explain that another successful online visit may be needed and always provide manual retry.
- **[Previously rendered readings remain visible under an overlay]** They can be mistaken for live data. The disconnected state must be prominent and make their stale status unambiguous until recovery.
- **[Cached private responses]** Server-rendered HTML can contain household data. Cache only the explicitly enumerated generic resources and test that navigations, APIs, and error responses are absent.
- **[Failed or stale asset update]** A partially cached version could break offline launch. Install atomically, retain the previous working version on failure, and test upgrades and removal of only owned caches.
- **[Unavailable iOS hardware]** Browser automation cannot prove Home Screen behavior. Leave the corresponding verification and roadmap checkbox open until an actual supported iOS device is tested.

## Migration Plan

Deploy the static resources and service worker together, then verify online preparation and offline launch in synthetic mode before marking the roadmap task complete. A rollback must unregister or retire the worker and clean up its owned caches in a subsequent reachable deployment; removing the registration script alone does not remove a previously installed worker. Do not clear unrelated origin storage.
