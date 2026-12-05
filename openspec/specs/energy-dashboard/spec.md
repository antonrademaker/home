# energy-dashboard Specification

## Purpose

Defines the read-only, responsive energy overview and price chart, presenting normalized readings with enough context to distinguish measurements, forecasts, missing data, and stale data.

## Requirements

### Requirement: The overview SHALL present the primary energy readings
The overview SHALL present current and upcoming electricity prices, solar production and forecasts, grid import or export, and vehicle charging information when available, with units and clear distinctions between measurements and forecasts.

#### Scenario: Dashboard data is available
- **WHEN** the overview receives valid data for its supported roles
- **THEN** it presents the corresponding readings with units and identifies forecasts separately from actual measurements

#### Scenario: Optional vehicle reading is missing
- **WHEN** one vehicle reading is unavailable
- **THEN** the overview marks that reading unavailable without replacing it with zero or hiding unrelated readings

### Requirement: The price chart SHALL preserve source intervals and values
The price chart SHALL show published price intervals without changing their boundaries, preserve gaps and negative values, and scale to the displayed data without clipping valid prices.

#### Scenario: Published price series includes a gap or negative value
- **WHEN** the chart renders a series containing missing intervals or negative prices
- **THEN** it shows the gap as unavailable and plots negative values on a scale that does not clip the data

#### Scenario: Display period crosses a daylight-saving transition
- **WHEN** the selected chart period includes a daylight-saving transition
- **THEN** intervals remain ordered by their UTC timestamps and are displayed with unambiguous local-time labels

### Requirement: The chart SHALL provide useful upcoming-price views
The chart SHALL offer a view for the current day and a rolling period of up to 24 hours, default to the rolling period, and identify when the requested horizon includes unpublished prices.

#### Scenario: Rolling price view has an incomplete horizon
- **WHEN** published prices cover less than the selected rolling period
- **THEN** the chart shows the available intervals and explicitly marks the unpublished remainder

#### Scenario: User selects the current-day view
- **WHEN** the user switches to the current-day view
- **THEN** the chart displays only intervals belonging to the current local day

### Requirement: The chart SHALL identify the cheapest eligible upcoming interval
The chart SHALL subtly identify the cheapest remaining published interval in the selected view, compare unrounded values on the same pricing basis, and describe it as the cheapest among known prices when the horizon is incomplete.

#### Scenario: A cheapest interval is available
- **WHEN** the selected view contains one or more eligible published intervals
- **THEN** the cheapest eligible interval is identified, with the earliest interval selected when values tie

#### Scenario: No eligible interval is available
- **WHEN** the selected view contains no remaining published interval
- **THEN** the chart does not identify a cheapest interval

### Requirement: Unavailable and stale readings SHALL be explicit
The overview SHALL distinguish unavailable, stale, and zero readings and SHALL present freshness or age when known without allowing one failed data category to hide other available categories.

#### Scenario: A reading is stale
- **WHEN** the backend marks a reading stale
- **THEN** the overview labels it stale and shows its age when known

#### Scenario: A reading is exactly zero
- **WHEN** a valid source reports a numeric zero
- **THEN** the overview presents zero as a measured value rather than as missing data

### Requirement: The dashboard SHALL adapt to device and locale preferences
The dashboard SHALL remain usable on narrow mobile screens and SHALL format text, dates, and numbers using the configured runtime locale and display timezone.

#### Scenario: Dashboard is opened on a narrow screen
- **WHEN** the dashboard is rendered on a mobile viewport
- **THEN** its readings and chart remain readable and operable without horizontal page scrolling

#### Scenario: Runtime locale or display timezone changes
- **WHEN** valid locale or timezone settings are changed at runtime
- **THEN** localized text, dates, and numbers use the updated settings without changing normalized data values
