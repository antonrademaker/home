# Tasks

## 1. Price preview and marker

- [x] 1.1 Add the stepped 12-hour SVG to `CurrentPriceCard` using existing price data and `PriceColorScale`. Add component tests for unequal durations, clipping at both preview boundaries, a newer interval after a gap, negative and zero prices, and a flat series.
- [x] 1.2 Reuse the footer's cheapest two-hour window for the bracket. Verify with component tests that the bracket matches the footer's range when fully visible, stays open at a clipped edge, and is omitted for an offscreen or missing window without hiding a valid footer.
- [x] 1.3 Add localised preview labels and incomplete/stale notices in English and Dutch. Verify with component tests that future rates can render without a current rate, unknown spans do not gain a price, and stale preview data is labelled independently of the current rate.

## 2. Navigation and layout

- [x] 2.1 Wrap the preview and marker in a single link to `#price-panel-title` outside the details control. Add a visible focus style and verify via component tests that the link has a localised accessible name and its destination still exists.
- [x] 2.2 Verify the complete card with synthetic data at desktop and narrow mobile widths. Check there is no horizontal page overflow, the footer and marker remain distinct, and click, touch, and keyboard activation reach Electricity Prices without toggling the summary. Run the Release test suite.
