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

### Requirement: The current-price card SHALL preview the next 12 hours
The current-price card SHALL display a compact stepped price graph from now through the next 12 elapsed hours when usable price data is available. The preview SHALL use the same price colours as the detailed chart and show missing or unpublished periods as gaps without compressing time.

#### Scenario: Tariff intervals have different durations and prices
- **WHEN** published tariffs overlap the preview
- **THEN** the preview shows each rate as a flat segment for its duration inside the preview
- **AND** zero and negative rates are shown as values using the same colours as in the detailed chart

#### Scenario: Only part of the preview is known
- **WHEN** there is a gap between usable intervals or publication ends before the 12-hour boundary
- **THEN** the preview leaves the corresponding time blank, retains its full 12-hour scale, and indicates that coverage is incomplete

#### Scenario: Upcoming prices are known but the current price is unavailable
- **WHEN** the current interval has no usable rate but later intervals in the preview do
- **THEN** the card shows the known upcoming prices without replacing the unavailable current rate with zero

#### Scenario: Preview prices are stale
- **WHEN** the preview uses stale price data
- **THEN** the preview indicates that those prices are stale

#### Scenario: Preview prices are unavailable
- **WHEN** there are no usable prices in the preview
- **THEN** the card does not draw a price line or imply a zero rate

### Requirement: The preview SHALL mark the card's cheapest two-hour window
The preview SHALL mark the visible portion of the same cheapest two-hour window shown in the card footer with a bracket positioned by time. The marker SHALL be distinguishable without relying on colour alone and SHALL NOT recalculate the cheapest window using only the 12-hour preview.

#### Scenario: The cheapest window is wholly within the preview
- **WHEN** both boundaries of the cheapest window are visible
- **THEN** the bracket spans the full window and the footer gives its local times and average rate

#### Scenario: The cheapest window crosses the preview boundary
- **WHEN** the cheapest window partially overlaps the preview
- **THEN** only the visible portion is marked and the footer still gives the full window

#### Scenario: The cheapest window is beyond the preview
- **WHEN** the cheapest window does not overlap the preview
- **THEN** there is no bracket and the footer still shows the window

#### Scenario: The cheapest window cannot be determined
- **WHEN** no eligible two-hour window exists
- **THEN** the preview does not show a cheapest-window marker

### Requirement: The preview SHALL link to the Electricity Prices section
The price graph and its marker SHALL form one localised, keyboard- and touch-operable link to the Electricity Prices section. This link SHALL remain independent of the current-price details control.

#### Scenario: A user opens the full price chart from the preview
- **WHEN** a user clicks, taps, or activates the focused preview link
- **THEN** the same page navigates to the Electricity Prices section without toggling the current-price details
