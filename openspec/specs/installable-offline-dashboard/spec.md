# installable-offline-dashboard Specification

## Purpose

Enable the dashboard to be launched from an iOS Home Screen and explain when the server is unreachable without exposing cached household readings.

## Requirements

### Requirement: iOS Home Screen installation
The dashboard SHALL provide the metadata and app-matching icons required for a user to add it to an iOS Home Screen and launch it as a standalone web app on a supported secure origin.

#### Scenario: Add and launch from Safari
- **WHEN** a user visits the dashboard in supported iOS Safari and adds it to the Home Screen
- **THEN** the Home Screen entry has a recognizable name and icon and launches the dashboard in standalone mode

### Requirement: Browser favicon
The dashboard SHALL provide a browser favicon consistent with the Home Screen icon and the app's visual identity.

#### Scenario: Dashboard is open in a browser
- **WHEN** a user opens the dashboard in a supported browser
- **THEN** its tab displays a recognizable app-matching favicon

### Requirement: Offline launch after preparation
After a successful online visit has prepared offline resources, opening the dashboard without a reachable server SHALL show a self-contained disconnected page with a retry action rather than cached dashboard readings.

#### Scenario: Device has no network
- **GIVEN** offline resources were prepared during an earlier online visit
- **WHEN** the user launches the installed app without network connectivity
- **THEN** the disconnected page explains that the dashboard is unavailable and offers a retry

#### Scenario: Server is unreachable while the device is online
- **GIVEN** offline resources were prepared during an earlier online visit
- **WHEN** the device has network connectivity but the dashboard server cannot be reached
- **THEN** the disconnected page appears and does not claim the dashboard is live

#### Scenario: First visit has not prepared offline resources
- **WHEN** the user first opens the dashboard without reaching the server
- **THEN** offline availability is not promised and the browser's normal network failure can appear

### Requirement: Interrupted live session
When an open dashboard loses its live server connection, it SHALL clearly indicate that readings are no longer live and offer a way to retry without implying that upstream data unavailability alone is a browser connection loss.

#### Scenario: Live connection is lost
- **WHEN** an active dashboard session loses its server connection
- **THEN** a prominent disconnected state identifies the loss and provides a retry action

#### Scenario: A data source fails while the dashboard remains connected
- **WHEN** the dashboard is connected but an upstream data source is unavailable
- **THEN** the dashboard retains its existing per-source availability behavior instead of showing the disconnected page

### Requirement: Recovery
The disconnected experience SHALL allow the user to retry and SHALL recover the live dashboard when the server becomes reachable, without requiring the app to be reinstalled.

#### Scenario: Retry succeeds
- **WHEN** the user retries after the server becomes reachable
- **THEN** the app loads or reconnects to the live dashboard

#### Scenario: Retry fails
- **WHEN** the user retries while the server is still unreachable
- **THEN** the disconnected state remains visible and the user can retry again

#### Scenario: Connection returns during an active session
- **WHEN** an interrupted live session can reconnect or reload successfully
- **THEN** the disconnected state clears and live dashboard operation resumes

### Requirement: Offline data privacy
Offline storage SHALL contain only explicitly selected generic app resources, not dashboard documents, dashboard API responses, credentials, or household readings.

#### Scenario: Dashboard is used online then opened offline
- **WHEN** the user has viewed real or synthetic readings and subsequently opens the app offline
- **THEN** the offline experience does not display saved readings or expose dashboard responses from offline storage

#### Scenario: Server returns an HTTP error or authentication response
- **WHEN** a navigation reaches the server and receives an HTTP error or authentication response
- **THEN** that response is not cached or replaced with a misleading offline success page

### Requirement: Installation and offline guidance
The project SHALL document iOS installation, secure-origin and first-visit requirements, recovery, and the absence of offline readings using generic examples.

#### Scenario: User consults the setup documentation
- **WHEN** a user reads the installation guidance
- **THEN** it explains how to add the app from Safari, that a reachable secure origin and initial successful visit are required, and that offline access does not make a private server reachable
