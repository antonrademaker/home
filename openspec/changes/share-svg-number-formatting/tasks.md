# Tasks

## 1. Shared formatter and build inputs

- [x] 1.1 Before editing any component, save the rendered HTML of `CurrentPriceCard`, `EnergyUsageChart`, `SolarForecastPanel`, `PriceChart`, and the reading sparklines for every synthetic scenario to a temporary location outside the repository. Verify the baseline exists for each component and scenario.
- [x] 1.2 Add `internal static class SvgNumber` in `src/HomeEnergyDashboard.SharedUI/SvgNumber.cs` with `Format(decimal value, int fractionDigits)` and a `double` overload for `PriceChart`: invariant culture, half-away-from-zero rounding, no trailing zeros. Allowlist the file in `.dockerignore` and update `dockerignore_sha256` in `scripts/privacy/reviewed_build_inputs.json`. Verify the build-input review tests pass and a Release build succeeds.

## 2. Adopt the shared formatter

- [x] 2.1 Replace the private formatters in `CurrentPriceCard` (3 digits), `EnergyUsageChart` (3 digits, including `Percent`), `SolarForecastPanel` (2 digits), and `ReadingDisplayValue` (2 digits), and the six inline coordinate calls in `PriceChart` (2 digits), with `SvgNumber.Format`. Keep each precision as a named constant. Verify the existing exact-coordinate component tests pass unchanged.
- [x] 2.2 Confirm component tests cover rounding and trailing-zero removal at both precisions, adding a test only for any gap. Existing tests already cover both: 3 digits (`M14.167,14 L38.5,14`, the price preview) and 2 digits (`L4.47`, the reading sparkline; `width="16.5"` and `width="8.25"`, the price chart). They pass unchanged, so no duplicate test was added.
- [x] 2.3 Search the shared UI for `ToString("0.#`. Verify the only invariant-culture match left is the out-of-scope `data-current-fraction` attribute. The remaining locale-culture matches (`TrendChart`, `DashboardView`, and `EnergyUsageChart.FormatValue`) format visible text, a design non-goal.

## 3. Integration check

- [x] 3.1 Re-render the components from task 1.1 and compare with the baseline. Verify the HTML is identical, or that any difference is only the documented exact-midpoint rounding case. Run the full Release test suite.
