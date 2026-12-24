# Design

## Context

See `proposal.md` for the motivation. Each chart currently formats its SVG numbers with the invariant culture, but in its own way:

| Component | Current helper | Precision |
| --- | --- | --- |
| `CurrentPriceCard.razor` | `Format`: `decimal.Round(value, 3)`, then `0.###` | 3 |
| `EnergyUsageChart.razor` | `Format`: `0.###` (also used by `Percent`) | 3 |
| `SolarForecastPanel.razor` | `Coordinate`: `0.##` | 2 |
| `PriceChart.razor` | six inline `ToString("0.##", …)` calls | 2 |
| `ReadingDisplayValue.cs` | `Number`: `0.##` (used by `Point`) | 2 |

Shared UI helpers are `internal static` classes (`PriceColorScale` and `PriceFormatting` in `PriceDisplay.cs`), and the test project cannot see internal types. Existing component tests check several exact coordinates in the rendered markup.

## Goals / Non-Goals

**Goals:**
- Give every chart one formatter, so coordinate output works the same way everywhere.
- Keep each component's rendered SVG markup unchanged.

**Non-Goals:**
- Unifying precision across charts. Each chart keeps 2 or 3 decimals.
- Changing locale-aware text such as axis labels (`N1`), `string.Format` messages, or parsing code.
- Changing `SolarForecastPanel`'s `data-current-fraction` attribute (`0.######`). It is a fraction read by client script, not a drawing coordinate.

## Decisions

1. **Add one internal static class, `SvgNumber`, in a new file `SvgNumber.cs`.**
   - It has `Format(decimal value, int fractionDigits)` and `Format(double value, int fractionDigits)`. Both write the invariant-culture form with a `0.##`-style custom format, which rounds half away from zero and drops trailing zeros.
   - The `double` overload exists because `PriceChart` lays out its axes and bars in `double`. Converting to `decimal` first could change rounding at some edges (a `double` holding 0.145 is really 0.14499…), so each type is formatted directly, exactly as before.
   - This follows the shared-helper pattern used by `PriceFormatting`.
   - *Alternative:* adding the method to `PriceDisplay.cs` would avoid a build-input change, but coordinate formatting isn't about prices.
   - *Alternative:* a component base class would force inheritance onto unrelated components.

2. **Pass each call site's current precision instead of choosing one global precision.**
   - Unifying to 2 or 3 decimals would change markup and test expectations, and would mix a refactor with a visual change.
   - Each component keeps a small named constant for its precision, so the intent stays readable.

3. **Let the format string do the rounding.**
   - Custom format strings already round half away from zero, so components that formatted directly are unaffected.
   - `CurrentPriceCard` previously applied banker's rounding before formatting. Its output could differ only when a value lands exactly halfway at the fourth decimal; the preview's coordinates from 15-minute intervals don't land there.

4. **Verify through rendered components.**
   - Keep the existing exact-coordinate tests unchanged as regression checks. They already cover rounding and trailing-zero removal at both precisions, so no duplicate test is added.
   - Before and after the refactor, compare the rendered HTML for each changed component in the synthetic scenarios.

## Risks / Trade-offs

- **Rendered markup changes unintentionally.** → Unchanged existing coordinate tests and a before/after HTML comparison across the synthetic scenarios.
- **The new source file is left out of the image build or the privacy review.** → Allowlist it explicitly in `.dockerignore`, update the reviewed `dockerignore_sha256`, and run the build-input review tests.
- **A copy-paste call site keeps a private formatter.** → Finish with a search for `ToString("0.#` in the shared UI. Only the non-goal `data-current-fraction` attribute may remain.
