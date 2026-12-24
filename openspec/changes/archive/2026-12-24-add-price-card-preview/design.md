# Design

## Context

`CurrentPriceCard` already receives the price intervals, current time, display locale and timezone, and the same colour cutoff passed to the detailed `PriceChart`. Its expandable summary shows the current rate; its `ReadingOutlook` footer shows the cheapest continuous two-hour window from `EnergyOutlookBuilder`. The detailed chart already has a stable `#price-panel-title` destination. See [the proposal](proposal.md) for motivation.

## Goals / Non-Goals

**Goals:**

- Fit the preview into the existing row of current-reading cards and keep it useful on narrow screens.
- Draw prices and the window marker on the same elapsed-time axis without introducing another price calculation or fetch.

**Non-Goals:**

- Change the solar sparkline, the cheapest-window calculation, or the detailed chart's selected period.
- Add chart controls, tooltips per interval, or dependencies.

## Decisions

1. **Render a compact SVG in the current-price card.** Reuse the solar sparkline's visual footprint, not its power-sampling model. Clip the published intervals for display to `[now, now + 12h)` and use their elapsed UTC durations for X coordinates. Scale Y from the visible values (centre a flat series), colour each flat run using `PriceColorScale`, and connect steps only when valid intervals touch. This preserves price changes at their real boundaries; a resampled or smoothed trend could invent rates or hide short intervals.
2. **Use the footer's existing result for the bracket.** Compute the outlook once per render and use the same window for both. Reserve a small track below the graph for a high-contrast bracket in a dedicated cheapest-window colour, distinct from the price colours. Use end ticks at actual window boundaries, and leave an end open where the preview clips it. Place the bracket using the same X scale as the rate segments. An arrow alone would indicate a point rather than the two-hour duration. Keep the existing footer and its full times, average, and stale or partial-horizon labels. Replace the footer's clock icon with a euro sign and small downward arrow in the same colour, linking the footer to the bracket.
3. **Use a native link, separate from the details toggle.** Put the graph and marker in a single anchor outside `<summary>` and before the footer. Reuse the existing section fragment and give the link a localised accessible name and visible focus. Keep the existing details link so users can still reach the full chart when there is no drawable preview. Wrapping the entire card would conflict with its details control.
4. **Describe data state in text as well as geometry.** Leave uncovered spans blank and show a small localised notice for incomplete 12-hour coverage. Show staleness when the area or any displayed interval is stale, even if the current rate is missing. Reuse existing status wording where appropriate, but do not use the footer's 24-hour coverage warning to describe the preview: those horizons can differ.

## Risks / Trade-offs

- **A clipped bracket could look like a shorter offer.** Open the clipped end and retain the footer's exact times and average.
- **Small screens or long translated text can crowd the card.** Keep the graph full width without a separate axis-label row, keep a visible focus outline, and check narrow and desktop layouts.
- **Local clock changes can distort a wall-clock plot.** Keep geometry in elapsed UTC; retain the footer's local-time formatting and offset for ambiguous times.

## Migration Plan

No data, configuration, or deployment migration. The existing card returns unchanged if the UI change is reverted.
