# Spec Delta

## ADDED Requirements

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
