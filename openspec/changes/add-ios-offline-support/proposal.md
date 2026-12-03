# Proposal

## Why

The dashboard currently depends on a live Blazor Server connection, so opening it away from its network or losing that connection can leave users without a useful explanation. It should be easy to launch from an iOS Home Screen and clearly explain when the dashboard cannot be reached.

## What Changes

- Create app-matching browser favicons and Home Screen icons, and provide the metadata needed to add the dashboard to an iOS Home Screen and launch it as a standalone web app.
- After an initial successful visit, show a self-contained disconnected page when the app is opened without network access or the dashboard server cannot be reached.
- Make a lost connection in an already open dashboard apparent and offer recovery without presenting stale readings as live; restore the dashboard when connectivity returns or the user retries.
- Cache only generic application assets needed for this experience, never dashboard responses or household data. Document installation, first-visit and HTTPS requirements, and offline limitations.

## Capabilities

### New Capabilities

- `installable-offline-dashboard`: Home Screen installation and a clear, recoverable disconnected experience without offline household readings.

### Modified Capabilities

None.

## Impact

- Web app document, static assets, service worker, and the existing Blazor reconnection UI.
- Synthetic-mode browser tests, iOS Safari/Home Screen validation, public documentation, roadmap, and the image build-input allowlist when packaging is implemented.
- Requires a successful initial visit on a supported secure origin; no public access to a private dashboard is implied.
