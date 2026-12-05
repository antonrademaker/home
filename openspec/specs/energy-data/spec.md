# energy-data Specification

## Purpose

Defines provider-independent energy data and configurable mappings so the application can present consistent readings without embedding entity identifiers or supplier assumptions.

## Requirements

### Requirement: Semantic roles SHALL map to configured source entities
The application SHALL resolve energy data through runtime-configured mappings from semantic roles to source entities and SHALL NOT depend on household entity identifiers embedded in application defaults.

#### Scenario: A role has a configured mapping
- **WHEN** the application reads a semantic role with a valid runtime mapping
- **THEN** it retrieves the mapped source and returns the role's normalized data

#### Scenario: A role has no mapping
- **WHEN** a requested semantic role has no configured mapping
- **THEN** that role is reported as unavailable without substituting another entity

### Requirement: Measurements SHALL include value, unit, and availability
Each measurement SHALL represent its value and unit together with availability, source, retrieval time, and source timestamp when the provider supplies one; unavailable data SHALL remain distinct from a numeric zero.

#### Scenario: A numeric measurement is available
- **WHEN** a mapped source returns a valid numeric measurement
- **THEN** the normalized measurement preserves its unit and source and records retrieval time and any available source timestamp

#### Scenario: A source reports a missing value
- **WHEN** a mapped source reports an unknown, unavailable, or otherwise non-numeric state
- **THEN** the normalized measurement is marked unavailable and is not converted to zero

### Requirement: Forecasts SHALL describe the predicted quantity and period
Each forecast SHALL identify the predicted quantity and unit, the period it covers, its source, and its generation or update time when available.

#### Scenario: Forecast data is returned
- **WHEN** a forecast is available from a configured source
- **THEN** the normalized forecast distinguishes predicted energy from instantaneous power and identifies its forecast period

#### Scenario: Forecast metadata is incomplete
- **WHEN** the source omits an optional generation or update timestamp
- **THEN** the forecast remains usable while the omitted metadata is represented as unavailable

### Requirement: Price data SHALL preserve interval and pricing basis
Each price SHALL include its value, currency, pricing basis, and explicit UTC start and end timestamps; fixed charges SHALL NOT be represented as per-unit interval prices.

#### Scenario: A price interval is normalized
- **WHEN** a configured price source returns an interval
- **THEN** the normalized interval preserves its exact boundaries, currency, and whether it represents an applicable retail price or another pricing basis

#### Scenario: Price intervals contain gaps or negative values
- **WHEN** source data includes a missing interval or a negative price
- **THEN** the normalized series preserves the gap or negative value without fabricating a price

### Requirement: Source freshness SHALL be distinct from value changes
The application SHALL represent retrieval time and source freshness separately from whether a source value changed, and SHALL NOT treat an unchanged value alone as proof that the source is fresh.

#### Scenario: A value remains unchanged
- **WHEN** repeated reads return the same value but source freshness cannot be established
- **THEN** the application does not mark the source fresh solely because the value is unchanged

#### Scenario: Data is refreshed
- **WHEN** a source read completes
- **THEN** retrieval time is updated independently of the source timestamp and value-change time
