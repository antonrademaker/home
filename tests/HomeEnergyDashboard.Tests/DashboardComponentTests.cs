using HomeEnergyDashboard.Core.Contracts;
using HomeEnergyDashboard.SharedUI;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Globalization;
using System.Net;

namespace HomeEnergyDashboard.Tests;

public sealed class DashboardComponentTests
{
    [Fact]
    public async Task Reading_card_renders_zero_as_a_measured_value_with_its_unit()
    {
        var retrievedAt = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var measurement = new Measurement(
            EnergyRole.GridImportPower,
            0m,
            MeasurementUnit.Watt,
            MeasurementAvailability.Available,
            "synthetic",
            retrievedAt,
            retrievedAt);

        var html = await RenderAsync<ReadingCard>(new Dictionary<string, object?>
        {
            [nameof(ReadingCard.Title)] = "Grid import",
            [nameof(ReadingCard.Measurement)] = measurement,
            [nameof(ReadingCard.AreaAvailability)] = AreaAvailability.Available,
            [nameof(ReadingCard.NowUtc)] = retrievedAt,
            [nameof(ReadingCard.Locale)] = "en-US"
        });

        Assert.Contains("0", html);
        Assert.Contains(">W</span>", html);
        Assert.DoesNotContain("reading-detail", html);
        Assert.DoesNotContain("Unavailable", html);
    }

    [Fact]
    public async Task Reading_card_marks_cached_values_stale_and_shows_their_age()
    {
        var retrievedAt = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var measurement = new Measurement(
            EnergyRole.SolarProductionPower,
            1250m,
            MeasurementUnit.Watt,
            MeasurementAvailability.Available,
            "synthetic",
            retrievedAt,
            retrievedAt);

        var html = await RenderAsync<ReadingCard>(new Dictionary<string, object?>
        {
            [nameof(ReadingCard.Title)] = "Solar",
            [nameof(ReadingCard.Measurement)] = measurement,
            [nameof(ReadingCard.AreaAvailability)] = AreaAvailability.Stale,
            [nameof(ReadingCard.RetrievedAtUtc)] = retrievedAt,
            [nameof(ReadingCard.NowUtc)] = retrievedAt.AddMinutes(30),
            [nameof(ReadingCard.Locale)] = "en-US"
        });

        Assert.Contains("1,250", html);
        Assert.Contains("Stale", html);
        Assert.Contains("Updated 30 minutes ago", html);
    }

    [Fact]
    public async Task Reading_card_does_not_render_unavailable_data_as_zero()
    {
        var html = await RenderAsync<ReadingCard>(new Dictionary<string, object?>
        {
            [nameof(ReadingCard.Title)] = "Vehicle battery",
            [nameof(ReadingCard.AreaAvailability)] = AreaAvailability.Unavailable,
            [nameof(ReadingCard.Locale)] = "nl-NL"
        });

        Assert.Contains("Niet beschikbaar", html);
        Assert.DoesNotContain("0", html);
    }

    [Fact]
    public async Task Reading_card_does_not_render_a_history_sparkline_when_every_bucket_is_unknown()
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var html = await RenderAsync<ReadingCard>(new Dictionary<string, object?>
        {
            [nameof(ReadingCard.Title)] = "Solar",
            [nameof(ReadingCard.Measurement)] = Measurement(
                EnergyRole.SolarProductionPower, 100m, MeasurementUnit.Watt, now),
            [nameof(ReadingCard.History)] = Enumerable.Range(0, 60)
                .Select(index => new PowerSample(now.AddMinutes(index - 59), null)).ToArray(),
            [nameof(ReadingCard.AreaAvailability)] = AreaAvailability.Available,
            [nameof(ReadingCard.NowUtc)] = now,
            [nameof(ReadingCard.Locale)] = "en-US"
        });

        Assert.Contains("Reading history unavailable", html);
        Assert.DoesNotContain("reading-sparkline", html);
    }

    [Fact]
    public async Task Current_cards_include_the_price_window_and_peak_available_solar_hour()
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 30, 0, TimeSpan.Zero);
        var prices = new PriceAreaData(
            Enumerable.Range(0, 24).Select(hour => new PriceInterval(
                now.AddHours(hour), now.AddHours(hour + 1), hour is 2 or 3 ? 0.1m : 0.5m,
                "EUR", PricingBasis.ApplicableRetail, MeasurementAvailability.Available,
                "Synthetic", now, now)).ToArray(),
            now.AddHours(24), now.AddHours(24));
        var solar = new SolarAreaData(
            Measurement(EnergyRole.SolarProductionPower, 100m, MeasurementUnit.Watt, now),
            [
                new(EnergyRole.SolarProductionForecast, ForecastQuantity.Energy, 0.8m,
                    MeasurementUnit.KilowattHour, now.AddHours(4), now.AddHours(5), "Synthetic", now, now),
                new(EnergyRole.SolarProductionForecast, ForecastQuantity.Energy, 1.2m,
                    MeasurementUnit.KilowattHour, now.AddHours(5), now.AddHours(6), "Synthetic", now, now)
            ]);

        var snapshot = new DashboardSnapshot(
            new(prices, AreaAvailability.Available, now),
            new(solar, AreaAvailability.Available, now),
            new(null, AreaAvailability.Unavailable, null),
            new(null, AreaAvailability.Unavailable, null));
        var html = WebUtility.HtmlDecode(await RenderAsync<DashboardView>(new Dictionary<string, object?>
        {
            [nameof(DashboardView.Snapshot)] = snapshot,
            [nameof(DashboardView.NowUtc)] = now,
            [nameof(DashboardView.DisplayTimeZone)] = TimeZoneInfo.Utc,
            [nameof(DashboardView.Locale)] = "en-US"
        }));

        var solarCard = html[..html.IndexOf("</article>", StringComparison.Ordinal)];
        var priceCardStart = html.IndexOf("<article class=\"reading-card current-price-card\"", StringComparison.Ordinal);
        var priceCard = html[priceCardStart..html.IndexOf("</article>", priceCardStart, StringComparison.Ordinal)];
        Assert.Contains("Cheapest 2h", priceCard);
        Assert.Contains("<table class=\"reading-outlook\"", priceCard);
        Assert.Contains("scope=\"row\"", priceCard);
        Assert.True(priceCard.IndexOf("</details>", StringComparison.Ordinal) <
                    priceCard.IndexOf("<table", StringComparison.Ordinal));
        Assert.Contains("aria-hidden=\"true\">2h", priceCard);
        Assert.DoesNotContain("Cheapest 2h ·", priceCard);
        Assert.Contains("12:30–14:30", priceCard);
        Assert.Contains("€0.100/kWh", priceCard);
        Assert.DoesNotContain("24h prices incomplete", priceCard);
        Assert.Contains("href=\"#price-panel-title\"", html);
        Assert.Contains("Forecast peak", solarCard);
        Assert.Contains("<table class=\"reading-outlook\"", solarCard);
        Assert.Contains("<svg", solarCard);
        Assert.True(solarCard.IndexOf("</details>", StringComparison.Ordinal) <
                    solarCard.IndexOf("<table", StringComparison.Ordinal));
        Assert.DoesNotContain("Forecast peak ·", solarCard);
        Assert.Contains("15:30–16:30", solarCard);
        Assert.Contains("1.2 kWh", solarCard);
        Assert.DoesNotContain("next-up", html);
    }

    [Fact]
    public async Task Current_cards_label_partial_prices_and_stale_solar_forecast_near_their_values()
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 30, 0, TimeSpan.Zero);
        var prices = new PriceAreaData(
            [
                new(now, now.AddHours(1), 0.2m, "EUR", PricingBasis.ApplicableRetail,
                    MeasurementAvailability.Available, "Synthetic", now, now),
                new(now.AddHours(1), now.AddHours(2), 0.3m, "EUR", PricingBasis.ApplicableRetail,
                    MeasurementAvailability.Available, "Synthetic", now, now)
            ], now.AddHours(24), now.AddHours(2));
        var solar = new SolarAreaData(
            Measurement(EnergyRole.SolarProductionPower, 100m, MeasurementUnit.Watt, now),
            [
                new(EnergyRole.SolarProductionForecast, ForecastQuantity.Energy, 1.2m,
                    MeasurementUnit.KilowattHour, now.AddHours(1), now.AddHours(2), "Synthetic", now, now)
            ])
        {
            Issues = ["SolarForecastIssue"]
        };

        var snapshot = new DashboardSnapshot(
            new(prices, AreaAvailability.Available, now),
            new(solar, AreaAvailability.Stale, now),
            new(null, AreaAvailability.Unavailable, null),
            new(null, AreaAvailability.Unavailable, null));
        var html = WebUtility.HtmlDecode(await RenderAsync<DashboardView>(new Dictionary<string, object?>
        {
            [nameof(DashboardView.Snapshot)] = snapshot,
            [nameof(DashboardView.NowUtc)] = now,
            [nameof(DashboardView.DisplayTimeZone)] = TimeZoneInfo.Utc,
            [nameof(DashboardView.Locale)] = "en-US"
        }));

        var solarCard = html[..html.IndexOf("</article>", StringComparison.Ordinal)];
        Assert.Contains("Cheapest known 2h", html);
        Assert.Contains("24h prices incomplete", html);
        Assert.Contains("Forecast incomplete", solarCard);
        Assert.Contains("class=\"outlook-warning\">Stale", solarCard);
    }

    [Fact]
    public async Task Forecast_card_shows_period_and_localized_unit_without_repeating_section_label()
    {
        var start = new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero);
        var forecast = new Forecast(
            EnergyRole.SolarProductionForecast,
            ForecastQuantity.Energy,
            1.25m,
            MeasurementUnit.KilowattHour,
            start,
            start.AddHours(1),
            "synthetic",
            start,
            start);

        var html = await RenderAsync<ForecastCard>(new Dictionary<string, object?>
        {
            [nameof(ForecastCard.Forecast)] = forecast,
            [nameof(ForecastCard.DisplayTimeZone)] = TimeZoneInfo.Utc,
            [nameof(ForecastCard.Locale)] = "nl-NL"
        });

        Assert.DoesNotContain("Verwachting", html);
        Assert.Contains("10:00", html);
        Assert.Contains("11:00", html);
        Assert.Contains("1,25", html);
        Assert.Contains("kWh", html);
    }

    [Fact]
    public async Task Dashboard_shows_failed_area_without_hiding_other_readings_or_diagnostic_details()
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var solar = new SolarAreaData(
            Measurement(EnergyRole.SolarProductionPower, 1250m, MeasurementUnit.Watt, now),
            []);
        var grid = new GridAreaData(
            Measurement(EnergyRole.GridImportPower, 300m, MeasurementUnit.Watt, now),
            Measurement(EnergyRole.GridExportPower, 0m, MeasurementUnit.Watt, now));
        var snapshot = new DashboardSnapshot(
            new AreaSnapshot<PriceAreaData>(null, AreaAvailability.Unavailable, null, "synthetic-private-provider-detail"),
            new AreaSnapshot<SolarAreaData>(solar, AreaAvailability.Available, now),
            new AreaSnapshot<GridAreaData>(grid, AreaAvailability.Stale, now.AddMinutes(-20)),
            new AreaSnapshot<VehicleAreaData>(null, AreaAvailability.Loading, null));

        var html = await RenderAsync<DashboardView>(new Dictionary<string, object?>
        {
            [nameof(DashboardView.Snapshot)] = snapshot,
            [nameof(DashboardView.NowUtc)] = now,
            [nameof(DashboardView.DisplayTimeZone)] = TimeZoneInfo.Utc,
            [nameof(DashboardView.Locale)] = "nl-NL"
        });

        var visibleText = WebUtility.HtmlDecode(html);
        Assert.Contains("Niet beschikbaar", html);
        Assert.Contains("<h1>Energiemonitor</h1>", html);
        Assert.DoesNotContain("class=\"eyebrow\"", html);
        Assert.DoesNotContain("Actuele metingen en gepubliceerde elektriciteitsprijzen", visibleText);
        Assert.Contains("1.250", html);
        Assert.Contains("+300", visibleText);
        Assert.Contains("Netafname", visibleText);
        Assert.DoesNotContain("+ = netafname", visibleText);
        Assert.Contains("<h2 id=\"current-readings-heading\">Actueel</h2>", html);
        Assert.DoesNotContain("card-expand", html);
        Assert.Contains("<h3>Huidige prijs</h3>", html);
        Assert.DoesNotContain("<h3>Teruglevering</h3>", html);
        Assert.Contains("Verouderd", html);
        Assert.Contains("Laden", html);
        Assert.Contains("<h2 id=\"forecast-heading\">Zonneverwachting</h2>", html);
        Assert.DoesNotContain("Stroomrichting", html);
        Assert.DoesNotContain("power-flow-card", html);
        Assert.DoesNotContain("next-up-heading", html);
        Assert.DoesNotContain("next-up", html);
        Assert.DoesNotContain("<p class=\"eyebrow\">Verwachting</p>", html);
        Assert.DoesNotContain("<p class=\"eyebrow\">Voertuig</p>", html);
        Assert.DoesNotContain("Elektriciteitsstroom", html);
        Assert.DoesNotContain("Unavailable", html);
        Assert.DoesNotContain("Stale", html);
        Assert.DoesNotContain("Loading", html);
        Assert.DoesNotContain("synthetic-private-provider-detail", html);
        Assert.True(html.IndexOf("id=\"current-readings-heading\"", StringComparison.Ordinal) <
                    html.IndexOf("class=\"overview-grid\"", StringComparison.Ordinal));
        Assert.True(html.IndexOf("class=\"overview-grid\"", StringComparison.Ordinal) <
                    html.IndexOf("class=\"price-panel\"", StringComparison.Ordinal));
        Assert.True(html.IndexOf("class=\"price-panel\"", StringComparison.Ordinal) <
                    html.IndexOf("vehicle-section", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Dashboard_status_shows_source_names_only_for_available_areas_and_the_image_version()
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var solar = new SolarAreaData(Measurement(EnergyRole.SolarProductionPower, 500m, MeasurementUnit.Watt, now), []);
        var grid = new GridAreaData(
            Measurement(EnergyRole.GridImportPower, 300m, MeasurementUnit.Watt, now),
            Measurement(EnergyRole.GridExportPower, 0m, MeasurementUnit.Watt, now));
        var snapshot = new DashboardSnapshot(
            new(new PriceAreaData([Price(now, now.AddHours(1), 0.1m)], now.AddHours(1), now.AddHours(1)),
                AreaAvailability.Available, now),
            new(solar, AreaAvailability.Available, now),
            new(grid, AreaAvailability.Stale, now),
            new(null, AreaAvailability.Loading, null))
        {
            Weather = new(null, AreaAvailability.Unavailable, null)
        };
        var html = await RenderAsync<DashboardView>(new Dictionary<string, object?>
        {
            [nameof(DashboardView.Snapshot)] = snapshot,
            [nameof(DashboardView.NowUtc)] = now,
            [nameof(DashboardView.SourceNames)] = new Dictionary<EnergyArea, string>
            {
                [EnergyArea.Prices] = "Example & provider",
                [EnergyArea.Grid] = "Old source",
                [EnergyArea.Vehicle] = "Loading source"
            },
            [nameof(DashboardView.ImageVersion)] = "v9.8.7",
            [nameof(DashboardView.Locale)] = "nl-NL"
        });
        var status = html.Split("<section class=\"area-status\"", StringSplitOptions.None)[1];

        Assert.Contains("aria-label=\"Beschikbaar: Example &amp; provider\">Example &amp; provider", status);
        Assert.Contains("aria-label=\"Beschikbaar: Synthetic\">Synthetic", status);
        Assert.Contains("aria-label=\"Verouderd\">Verouderd", status);
        Assert.Contains("aria-label=\"Laden\">Laden", status);
        Assert.Contains("aria-label=\"Niet beschikbaar\">Niet beschikbaar", status);
        Assert.DoesNotContain("Old source", status);
        Assert.DoesNotContain("Loading source", status);
        Assert.Contains("Versie: v9.8.7", status);
    }

    [Fact]
    public async Task Weather_attributions_appear_beside_the_forecast_and_in_the_status_section()
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var solar = new SolarAreaData(
            Measurement(EnergyRole.SolarProductionPower, 500m, MeasurementUnit.Watt, now),
            [new Forecast(EnergyRole.SolarProductionForecast, ForecastQuantity.Energy, 0.5m,
                MeasurementUnit.KilowattHour, now, now.AddHours(1), "Synthetic", null, now)])
        {
            Weather = [new SolarWeatherHour(now, 10m, "cloudy", 42m)],
            WeatherAttribution = new ForecastAttribution(
                "Example primary", new Uri("https://primary.example/"), new Uri("https://primary.example/licence")),
            CloudAttribution = new ForecastAttribution(
                "Example weather", new Uri("https://weather.example/"), new Uri("https://weather.example/licence"))
        };
        var snapshot = new DashboardSnapshot(
            new(null, AreaAvailability.Unavailable, null),
            new(solar, AreaAvailability.Available, now),
            new(null, AreaAvailability.Unavailable, null),
            new(null, AreaAvailability.Unavailable, null));
        var html = await RenderAsync<DashboardView>(new Dictionary<string, object?>
        {
            [nameof(DashboardView.Snapshot)] = snapshot,
            [nameof(DashboardView.NowUtc)] = now,
            [nameof(DashboardView.Locale)] = "nl-NL"
        });
        var forecast = html.Split("<section class=\"forecast-section\"", StringSplitOptions.None)[1]
            .Split("</section>", StringSplitOptions.None)[0];
        var status = html.Split("<section class=\"area-status\"", StringSplitOptions.None)[1];

        foreach (var section in new[] { forecast, status })
        {
            Assert.Contains("href=\"https://primary.example/\"", section);
            Assert.Contains("href=\"https://primary.example/licence\"", section);
            Assert.Contains("Example primary", section);
            Assert.Contains("eenheden en weergave waar nodig aangepast", section);
            Assert.Contains("href=\"https://weather.example/\"", section);
            Assert.Contains("href=\"https://weather.example/licence\"", section);
            Assert.Contains("Example weather", section);
            Assert.Contains("samengevoegd met de primaire weersverwachting", section);
        }

        var withoutOverlay = await RenderAsync<DashboardView>(new Dictionary<string, object?>
        {
            [nameof(DashboardView.Snapshot)] = snapshot with
            {
                Solar = snapshot.Solar with { Data = solar with { WeatherAttribution = null, CloudAttribution = null } }
            },
            [nameof(DashboardView.NowUtc)] = now
        });
        Assert.DoesNotContain("source-attribution", withoutOverlay);
    }

    [Fact]
    public async Task Dashboard_shows_export_as_negative_net_power_and_normalizes_kilowatts()
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var grid = new GridAreaData(
            Measurement(EnergyRole.GridImportPower, 0m, MeasurementUnit.Watt, now),
            Measurement(EnergyRole.GridExportPower, 0.546m, MeasurementUnit.Kilowatt, now));
        var snapshot = new DashboardSnapshot(
            new AreaSnapshot<PriceAreaData>(null, AreaAvailability.Unavailable, null),
            new AreaSnapshot<SolarAreaData>(null, AreaAvailability.Unavailable, null),
            new AreaSnapshot<GridAreaData>(grid, AreaAvailability.Available, now),
            new AreaSnapshot<VehicleAreaData>(null, AreaAvailability.Unavailable, null));

        var html = await RenderAsync<DashboardView>(new Dictionary<string, object?>
        {
            [nameof(DashboardView.Snapshot)] = snapshot,
            [nameof(DashboardView.NowUtc)] = now,
            [nameof(DashboardView.DisplayTimeZone)] = TimeZoneInfo.Utc,
            [nameof(DashboardView.Locale)] = "nl-NL"
        });
        var visibleText = WebUtility.HtmlDecode(html);

        Assert.Contains("-546", visibleText);
        Assert.Contains("Teruglevering", visibleText);
        Assert.DoesNotContain("− = teruglevering", visibleText);
    }

    [Fact]
    public async Task Power_flow_indicator_points_from_grid_when_import_is_positive()
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var html = await RenderAsync<PowerFlowIndicator>(new Dictionary<string, object?>
        {
            [nameof(PowerFlowIndicator.GridData)] = new GridAreaData(
                Measurement(EnergyRole.GridImportPower, 300m, MeasurementUnit.Watt, now),
                Measurement(EnergyRole.GridExportPower, 0m, MeasurementUnit.Watt, now)),
            [nameof(PowerFlowIndicator.GridAvailability)] = AreaAvailability.Available,
            [nameof(PowerFlowIndicator.SolarProduction)] = Measurement(
                EnergyRole.SolarProductionPower, 1250m, MeasurementUnit.Watt, now),
            [nameof(PowerFlowIndicator.SolarAvailability)] = AreaAvailability.Available,
            [nameof(PowerFlowIndicator.Locale)] = "en-US"
        });

        Assert.Contains("flow-drawingfromgrid", html);
        Assert.Contains("Flow direction", html);
        Assert.DoesNotContain("Electricity flow", html);
        Assert.Contains("Drawing from grid", html);
        Assert.Contains("Grid", html);
        Assert.Contains("Home", html);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    public async Task Power_flow_indicator_keeps_export_above_solar_without_inferring_household_use(
        int solarSampleAgeSeconds)
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var solar = new Measurement(EnergyRole.SolarProductionPower, 0.125m, MeasurementUnit.Kilowatt,
            MeasurementAvailability.Available, "Synthetic", now, now.AddSeconds(-solarSampleAgeSeconds));
        var html = await RenderAsync<PowerFlowIndicator>(new Dictionary<string, object?>
        {
            [nameof(PowerFlowIndicator.GridData)] = new GridAreaData(
                Measurement(EnergyRole.GridImportPower, 300m, MeasurementUnit.Watt, now),
                Measurement(EnergyRole.GridExportPower, 0.546m, MeasurementUnit.Kilowatt, now)),
            [nameof(PowerFlowIndicator.GridAvailability)] = AreaAvailability.Available,
            [nameof(PowerFlowIndicator.SolarProduction)] = solar,
            [nameof(PowerFlowIndicator.SolarAvailability)] = AreaAvailability.Available,
            [nameof(PowerFlowIndicator.Locale)] = "en-US"
        });

        Assert.Contains("flow-exportingtogrid", html);
        Assert.Contains("<dt>Solar production</dt><dd>125 W</dd>", html);
        Assert.Contains("<dt>Grid import</dt><dd>300 W</dd>", html);
        Assert.Contains("<dt>Grid export</dt><dd>546 W</dd>", html);
        Assert.DoesNotContain("Estimated home use", html);
    }

    [Fact]
    public async Task Power_flow_indicator_shows_local_solar_when_grid_exchange_is_zero()
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var html = await RenderAsync<PowerFlowIndicator>(new Dictionary<string, object?>
        {
            [nameof(PowerFlowIndicator.GridData)] = new GridAreaData(
                Measurement(EnergyRole.GridImportPower, 0m, MeasurementUnit.Watt, now),
                Measurement(EnergyRole.GridExportPower, 0m, MeasurementUnit.Watt, now)),
            [nameof(PowerFlowIndicator.GridAvailability)] = AreaAvailability.Available,
            [nameof(PowerFlowIndicator.SolarProduction)] = Measurement(
                EnergyRole.SolarProductionPower, 1250m, MeasurementUnit.Watt, now),
            [nameof(PowerFlowIndicator.SolarAvailability)] = AreaAvailability.Available,
            [nameof(PowerFlowIndicator.Locale)] = "nl-NL"
        });

        Assert.Contains("flow-localsupply", html);
        Assert.Contains("Lokale zonne-energie", html);
        Assert.Contains("Zon", html);
        Assert.Contains("Woning", html);
    }

    [Fact]
    public async Task Solar_chart_shows_hourly_weather_and_only_completed_actuals_without_inventing_baselines()
    {
        var start = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var solar = new SolarAreaData(
            Measurement(EnergyRole.SolarProductionPower, 500m, MeasurementUnit.Watt, start),
            [new Forecast(EnergyRole.SolarProductionForecast, ForecastQuantity.Energy, 0.72m,
                MeasurementUnit.KilowattHour, start, start.AddHours(1), "Synthetic", null, start)])
        {
            RemainingTodayKilowattHours = 1.25m,
            TomorrowKilowattHours = 3.5m,
            Weather = [new SolarWeatherHour(start, 8m, "cloudy", 80m)],
            ForecastRetrievedAtUtc = start,
            ActualEnergy =
            [
                new SolarEnergyHour(start.AddHours(-1), start, 0.4m),
                new SolarEnergyHour(start, start.AddHours(1), 999m)
            ],
            Issues = ["SolarBaselineIssue"]
        };
        var html = WebUtility.HtmlDecode(await RenderAsync<SolarForecastPanel>(new Dictionary<string, object?>
        {
            [nameof(SolarForecastPanel.Data)] = solar,
            [nameof(SolarForecastPanel.Availability)] = AreaAvailability.Available,
            [nameof(SolarForecastPanel.NowUtc)] = start.AddMinutes(30),
            [nameof(SolarForecastPanel.Locale)] = "nl-NL"
        }));

        Assert.Contains("Vandaag resterend", html);
        Assert.Contains("1,25", html);
        Assert.Contains("3,50", html);
        Assert.Contains("Bewolkt", html);
        Assert.Contains("Bewolking 80%", html);
        Assert.Contains("8,0 °C", html);
        Assert.Contains("0,72 kWh", html);
        Assert.Contains("Werkelijk 0,40 kWh", html);
        Assert.DoesNotContain("999", html);
        Assert.DoesNotContain("solar-history", html);
        Assert.DoesNotContain("Verwachting opgehaald", html);
        Assert.DoesNotContain("Ontbrekende gegevens zijn geen nul", html);
        Assert.Contains("class=\"overview-grid solar-summary\"", html);
        Assert.Equal(2, html.Split("class=\"reading-card\"", StringSplitOptions.None).Length - 1);
        Assert.Contains("Het archief met vaste voorspellingen is nog niet beschikbaar", html);
        Assert.Contains("role=\"button\" tabindex=\"0\"", html);
        Assert.Contains("aria-pressed=\"true\">Vandaag", html);
        Assert.Contains("aria-pressed=\"false\">Morgen", html);
        var desktop = html.Split("class=\"solar-plot chart-mobile\"", StringSplitOptions.None)[0];
        Assert.Equal(24, desktop.Split("class=\"solar-hour\"", StringSplitOptions.None).Length - 1);
        Assert.Single(desktop.Split("class=\"solar-actual-bar\"", StringSplitOptions.None).Skip(1));
        Assert.Contains("data-current-fraction=\"0.4375\"", html);
    }

    [Fact]
    public async Task Solar_comparison_history_remains_available_without_explanatory_text()
    {
        var start = new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);
        var capturedAt = start.AddHours(-4);
        var baseline = new Forecast(EnergyRole.SolarProductionForecast, ForecastQuantity.Energy, 10m,
            MeasurementUnit.KilowattHour, start.AddHours(10), start.AddHours(11), "Synthetic", null, capturedAt);
        var solar = new SolarAreaData(
            Measurement(EnergyRole.SolarProductionPower, 0m, MeasurementUnit.Watt, start), [])
        {
            ActualEnergy = Enumerable.Range(0, 24)
                .Select(hour => new SolarEnergyHour(start.AddHours(hour), start.AddHours(hour + 1), 0.5m)).ToArray(),
            Baselines = [new SolarForecastSnapshot(DateOnly.FromDateTime(start.Date), capturedAt, [baseline])]
        };
        var html = WebUtility.HtmlDecode(await RenderAsync<SolarForecastPanel>(new Dictionary<string, object?>
        {
            [nameof(SolarForecastPanel.Data)] = solar,
            [nameof(SolarForecastPanel.Availability)] = AreaAvailability.Available,
            [nameof(SolarForecastPanel.NowUtc)] = start.AddDays(1),
            [nameof(SolarForecastPanel.Locale)] = "nl-NL"
        }));

        Assert.Contains("solar-history", html);
        Assert.Contains("<table class=\"interval-table\">", html);
        Assert.Contains("+2,00", html);
        Assert.Contains("+20,0", html);
        Assert.DoesNotContain("Vergelijking met de vastgelegde", html);
        Assert.DoesNotContain("Verzamel eerst meerdere weken", html);
    }

    [Fact]
    public async Task Price_chart_marks_negative_and_cheapest_prices_and_localizes_controls()
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var current = new PriceInterval(
            now.AddHours(-1),
            now.AddHours(1),
            0.125m,
            "EUR",
            PricingBasis.Wholesale,
            MeasurementAvailability.Available,
            "synthetic",
            now,
            now);
        var cheapest = new PriceInterval(
            now.AddHours(1),
            now.AddHours(2),
            -0.125m,
            "EUR",
            PricingBasis.Wholesale,
            MeasurementAvailability.Available,
            "synthetic",
            now,
            now);
        var other = new PriceInterval(
            now.AddHours(2),
            now.AddHours(3),
            0.15m,
            "EUR",
            PricingBasis.Wholesale,
            MeasurementAvailability.Available,
            "synthetic",
            now,
            now);
        var prices = new PriceAreaData([current, cheapest, other], now.AddHours(24), now.AddHours(3));

        var html = await RenderAsync<PriceChart>(new Dictionary<string, object?>
        {
            [nameof(PriceChart.Data)] = prices,
            [nameof(PriceChart.Availability)] = AreaAvailability.Available,
            [nameof(PriceChart.NowUtc)] = now,
            [nameof(PriceChart.DisplayTimeZone)] = TimeZoneInfo.Utc,
            [nameof(PriceChart.Locale)] = "nl-NL"
        });

        Assert.Contains("Groothandelsprijs (indicatie)", html);
        Assert.Contains("Komende 24 uur", html);
        Assert.Contains("--price-bar-color: #58a6ff", html);
        Assert.Matches("<button[^>]*aria-pressed=\"true\"[^>]*>\\s*Komende 24 uur", html);
        Assert.Matches("<button[^>]*aria-pressed=\"false\"[^>]*>\\s*Vandaag", html);
        Assert.Contains("role=\"button\"", html);
        Assert.Contains("role=\"region\" tabindex=\"0\"", html);
        Assert.Matches("y1=\"[0-9]+\\.[0-9]+\"", html);
        Assert.DoesNotContain("price-legend", html);
        Assert.DoesNotContain("price-scale-gradient", html);
        Assert.Contains("Goedkoopste bekend 11-12", html);
        Assert.Contains("Prijs om 11:00", html);
        Assert.DoesNotContain("<p class=\"eyebrow\">", html);
        Assert.Contains("Prijzen ontbreken voor: 03-12-2026 13:00 - 04-12-2026 10:00", html);
        Assert.Contains("<table class=\"interval-table\">", html);
        Assert.Contains("<th scope=\"col\">Vanaf</th>", html);
        Assert.Contains("<th scope=\"col\">Tot</th>", html);
        Assert.Contains("<th scope=\"col\">Prijs</th>", html);
        var visibleText = WebUtility.HtmlDecode(html);
        Assert.Contains("Prijs (€/kWh)", visibleText);
        Assert.Contains("€", visibleText);
        Assert.Contains("0,125", visibleText);
        Assert.Contains("-0,125", visibleText);
    }

    [Fact]
    public async Task Price_chart_lists_each_missing_range_in_the_display_time_zone()
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var intervals = new[]
        {
            Price(now.AddHours(1), now.AddHours(2), 0.1m),
            new PriceInterval(
                now.AddHours(2), now.AddHours(3), null, "EUR", PricingBasis.Wholesale,
                MeasurementAvailability.Unavailable, "synthetic", now, now),
            Price(now.AddHours(3), now.AddHours(24), 0.2m)
        };
        var html = await RenderAsync<PriceChart>(new Dictionary<string, object?>
        {
            [nameof(PriceChart.Data)] = new PriceAreaData(intervals, now.AddHours(24), now.AddHours(24)),
            [nameof(PriceChart.Availability)] = AreaAvailability.Available,
            [nameof(PriceChart.NowUtc)] = now,
            [nameof(PriceChart.DisplayTimeZone)] = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin"),
            [nameof(PriceChart.Locale)] = "nl-NL"
        });

        Assert.Contains(
            "Prijzen ontbreken voor: 03-12-2026 11:00 - 03-12-2026 12:00; 03-12-2026 13:00 - 03-12-2026 14:00",
            html);
        Assert.Contains("Goedkoopste bekend 12-13", html);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Price_chart_only_reports_missing_ranges_when_coverage_is_incomplete(bool hasPrices)
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var intervals = hasPrices
            ? new[]
            {
                Price(now.AddHours(1), now.AddHours(24), 0.2m),
                Price(now.AddHours(-1), now.AddHours(2), 0.1m)
            }
            : Array.Empty<PriceInterval>();
        var html = await RenderAsync<PriceChart>(new Dictionary<string, object?>
        {
            [nameof(PriceChart.Data)] = new PriceAreaData(intervals, now.AddHours(23), now.AddHours(24)),
            [nameof(PriceChart.Availability)] = AreaAvailability.Available,
            [nameof(PriceChart.NowUtc)] = now,
            [nameof(PriceChart.DisplayTimeZone)] = TimeZoneInfo.Utc,
            [nameof(PriceChart.Locale)] = "nl-NL"
        });

        if (hasPrices)
        {
            Assert.DoesNotContain("incomplete-notice", html);
            Assert.Contains("Goedkoopste 9-12", html);
        }
        else
        {
            Assert.Contains("Prijzen ontbreken voor: 03-12-2026 10:00 - 04-12-2026 10:00", html);
        }
    }

    [Fact]
    public async Task Price_chart_disambiguates_missing_ranges_during_repeated_local_hours()
    {
        var now = new DateTimeOffset(2026, 10, 25, 0, 0, 0, TimeSpan.Zero);
        var intervals = new[] { Price(now.AddHours(1), now.AddHours(24), 0.1m) };
        var html = await RenderAsync<PriceChart>(new Dictionary<string, object?>
        {
            [nameof(PriceChart.Data)] = new PriceAreaData(intervals, now.AddHours(24), now.AddHours(24)),
            [nameof(PriceChart.Availability)] = AreaAvailability.Available,
            [nameof(PriceChart.NowUtc)] = now,
            [nameof(PriceChart.DisplayTimeZone)] = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin"),
            [nameof(PriceChart.Locale)] = "nl-NL"
        });

        Assert.Contains(
            "Prijzen ontbreken voor: 25-10-2026 02:00 +02:00 - 25-10-2026 02:00 +01:00",
            WebUtility.HtmlDecode(html));
    }

    [Fact]
    public async Task Price_chart_uses_continuous_absolute_colors_and_keeps_negative_prices_blue()
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var values = new[] { -0.1m, 0.1m, 0.2m, 0.3m, 0.4m, 0.5m, 0.6m };
        var intervals = values
            .Select((value, index) => Price(now.AddHours(index), now.AddHours(index + 1), value))
            .ToArray();
        var html = await RenderAsync<PriceChart>(new Dictionary<string, object?>
        {
            [nameof(PriceChart.Data)] = new PriceAreaData(intervals, now.AddHours(24), now.AddHours(7)),
            [nameof(PriceChart.Availability)] = AreaAvailability.Available,
            [nameof(PriceChart.NowUtc)] = now,
            [nameof(PriceChart.DisplayTimeZone)] = TimeZoneInfo.Utc,
            [nameof(PriceChart.Locale)] = "nl-NL"
        });

        var desktop = html.Split("class=\"price-chart chart-mobile\"", StringSplitOptions.None)[0];
        var colors = desktop.Split("--price-bar-color: ", StringSplitOptions.None)
            .Skip(1)
            .Select(fragment => fragment[..7])
            .ToArray();

        Assert.Equal(values.Length, colors.Length);
        Assert.Equal(values.Length, colors.Distinct(StringComparer.Ordinal).Count());
        Assert.Contains("#58a6ff", colors);
        Assert.Contains("#31c4b8", colors);
        Assert.Contains("#efc84a", colors);
        Assert.Contains("#f28c28", colors);
    }

    [Fact]
    public async Task Current_price_card_uses_blue_for_negative_prices()
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var intervals = new[]
        {
            Price(now.AddHours(-1), now.AddHours(1), -0.1m),
            Price(now.AddHours(1), now.AddHours(2), 0.1m),
            Price(now.AddHours(2), now.AddHours(3), 0.2m),
            Price(now.AddHours(3), now.AddHours(4), 0.3m)
        };
        var html = await RenderAsync<CurrentPriceCard>(new Dictionary<string, object?>
        {
            [nameof(CurrentPriceCard.Data)] = new PriceAreaData(intervals, now.AddHours(24), now.AddHours(4)),
            [nameof(CurrentPriceCard.Availability)] = AreaAvailability.Available,
            [nameof(CurrentPriceCard.NowUtc)] = now,
            [nameof(CurrentPriceCard.Locale)] = "nl-NL"
        });

        Assert.Contains("style=\"--price-color: #58a6ff\"", html);
        Assert.DoesNotContain("Verouderd", html);
        Assert.Contains("<span class=\"reading-unit\">/kWh</span>", html);
        Assert.Contains("0,100", html);
    }

    [Fact]
    public async Task Current_price_card_uses_a_continuous_price_color()
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var intervals = new[]
        {
            Price(now.AddHours(-1), now.AddHours(1), 0.1m),
            Price(now.AddHours(1), now.AddHours(2), 0.2m),
            Price(now.AddHours(2), now.AddHours(3), 0.3m)
        };
        var html = await RenderAsync<CurrentPriceCard>(new Dictionary<string, object?>
        {
            [nameof(CurrentPriceCard.Data)] = new PriceAreaData(intervals, now.AddHours(24), now.AddHours(3)),
            [nameof(CurrentPriceCard.Availability)] = AreaAvailability.Available,
            [nameof(CurrentPriceCard.NowUtc)] = now,
            [nameof(CurrentPriceCard.Locale)] = "nl-NL"
        });

        Assert.Contains("style=\"--price-color: #42c699\"", html);
    }

    [Theory]
    [InlineData(AreaAvailability.Stale, MeasurementAvailability.Available)]
    [InlineData(AreaAvailability.Available, MeasurementAvailability.Stale)]
    public async Task Current_price_card_keeps_stale_warnings_without_a_price_caption(
        AreaAvailability areaAvailability,
        MeasurementAvailability intervalAvailability)
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var interval = new PriceInterval(
            now.AddHours(-1),
            now.AddHours(1),
            0.1m,
            "EUR",
            PricingBasis.Wholesale,
            intervalAvailability,
            "synthetic",
            now,
            now);
        var html = await RenderAsync<CurrentPriceCard>(new Dictionary<string, object?>
        {
            [nameof(CurrentPriceCard.Data)] = new PriceAreaData([interval], now.AddHours(24), now.AddHours(1)),
            [nameof(CurrentPriceCard.Availability)] = areaAvailability,
            [nameof(CurrentPriceCard.NowUtc)] = now,
            [nameof(CurrentPriceCard.Locale)] = "nl-NL"
        });

        Assert.Contains("<p class=\"reading-detail\">Verouderd</p>", html);
        Assert.DoesNotContain("current-price-band", html);
        Assert.Contains("style=\"--price-color: #42c699\"", html);
    }

    [Fact]
    public async Task Current_price_card_uses_the_configured_cutoff_for_purple()
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var intervals = new[] { Price(now.AddHours(-1), now.AddHours(1), 1.25m) };
        var data = new PriceAreaData(intervals, now.AddHours(24), now.AddHours(1));
        var parameters = new Dictionary<string, object?>
        {
            [nameof(CurrentPriceCard.Data)] = data,
            [nameof(CurrentPriceCard.Availability)] = AreaAvailability.Available,
            [nameof(CurrentPriceCard.NowUtc)] = now,
            [nameof(CurrentPriceCard.Locale)] = "nl-NL"
        };

        var defaultCutoffHtml = await RenderAsync<CurrentPriceCard>(parameters);
        parameters[nameof(CurrentPriceCard.ExpensivePriceCutoff)] = 1.5m;
        var customCutoffHtml = await RenderAsync<CurrentPriceCard>(parameters);

        Assert.Contains("style=\"--price-color: #9055d6\"", defaultCutoffHtml);
        Assert.Contains("style=\"--price-color: #b351b5\"", customCutoffHtml);
    }

    [Fact]
    public async Task Price_chart_preserves_a_missing_interval_as_a_visible_gap()
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var availableBeforeGap = Price(now.AddHours(1), now.AddHours(2), 0.1m);
        var gap = new PriceInterval(
            now.AddHours(2),
            now.AddHours(3),
            null,
            "USD",
            PricingBasis.Wholesale,
            MeasurementAvailability.Unavailable,
            "synthetic",
            now,
            now);
        var availableAfterGap = Price(now.AddHours(3), now.AddHours(4), 0.2m);

        var html = await RenderAsync<PriceChart>(new Dictionary<string, object?>
        {
            [nameof(PriceChart.Data)] = new PriceAreaData(
                [availableBeforeGap, gap, availableAfterGap],
                now.AddHours(24),
                now.AddHours(24)),
            [nameof(PriceChart.Availability)] = AreaAvailability.Available,
            [nameof(PriceChart.NowUtc)] = now,
            [nameof(PriceChart.DisplayTimeZone)] = TimeZoneInfo.Utc,
            [nameof(PriceChart.Locale)] = "en-US"
        });

        Assert.Equal(4, html.Split("<rect ", StringSplitOptions.None).Length - 1);
        Assert.Contains("Unavailable", html);
    }

    [Fact]
    public async Task Price_chart_disambiguates_repeated_local_times_with_the_utc_offset()
    {
        var now = new DateTimeOffset(2026, 10, 25, 0, 0, 0, TimeSpan.Zero);
        var repeatedHour = Price(now, now.AddHours(1), 0.1m);

        var html = await RenderAsync<PriceChart>(new Dictionary<string, object?>
        {
            [nameof(PriceChart.Data)] = new PriceAreaData(
                [repeatedHour],
                now.AddHours(24),
                now.AddHours(24)),
            [nameof(PriceChart.Availability)] = AreaAvailability.Available,
            [nameof(PriceChart.NowUtc)] = now,
            [nameof(PriceChart.DisplayTimeZone)] = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin"),
            [nameof(PriceChart.Locale)] = "nl-NL"
        });

        var visibleText = WebUtility.HtmlDecode(html);
        Assert.Contains("02:00 +02:00", visibleText);
        Assert.Contains("02:00 +01:00", visibleText);
    }

    [Fact]
    public async Task Current_price_preview_draws_stepped_rates_and_leaves_unknown_spans_blank()
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var html = await RenderPriceCardAsync(now,
            Price(now.AddHours(-1), now.AddHours(1), 0.3m),
            Price(now.AddHours(1), now.AddHours(1.5), 0.1m),
            Price(now.AddHours(1.5), now.AddHours(3), -0.1m),
            Price(now.AddHours(4), now.AddHours(13), 0m));

        Assert.Equal(
            [
                ("M2,2 L14.167,2", "#efc84a"),
                ("M14.167,2 L14.167,14 L20.25,14", "#42c699"),
                ("M20.25,14 L20.25,26 L38.5,26", "#58a6ff"),
                ("M50.667,20 L148,20", "#53c77a")
            ],
            PreviewSteps(html));
        Assert.Contains("Prijzen 12 uur onvolledig", html);
    }

    [Fact]
    public async Task Current_price_preview_centres_a_flat_series_without_an_incomplete_notice()
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var html = await RenderPriceCardAsync(now, Price(now.AddHours(-1), now.AddHours(13), 0.2m));

        Assert.Equal([("M2,14 L148,14", "#31c4b8")], PreviewSteps(html));
        Assert.DoesNotContain("Prijzen 12 uur onvolledig", html);
    }

    [Theory]
    [InlineData(3, "M38.5,36 L62.833,36 M38.5,31 L38.5,36 M62.833,31 L62.833,36", "13:00–15:00")]
    [InlineData(11, "M135.833,36 L148,36 M135.833,31 L135.833,36", "21:00–23:00")]
    [InlineData(20, null, "06:00–08:00")]
    public async Task Current_price_preview_brackets_the_visible_part_of_the_footer_window(
        int cheapestHour, string? expectedPath, string footerRange)
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var intervals = Enumerable.Range(0, 24)
            .Select(hour => Price(now.AddHours(hour), now.AddHours(hour + 1),
                hour == cheapestHour || hour == cheapestHour + 1 ? 0.1m : 0.5m))
            .ToArray();

        var html = await RenderPriceCardAsync(now, intervals);

        var bracket = System.Text.RegularExpressions.Regex.Match(html, "class=\"price-preview-window\" d=\"([^\"]+)\"");
        Assert.Equal(expectedPath, bracket.Success ? bracket.Groups[1].Value : null);
        Assert.Contains(footerRange, html);
    }

    [Fact]
    public async Task Current_price_preview_omits_the_bracket_when_no_two_hour_window_exists()
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var html = await RenderPriceCardAsync(now, Price(now.AddHours(-1), now.AddHours(1), 0.2m));

        Assert.Contains("class=\"price-preview-step\"", html);
        Assert.DoesNotContain("price-preview-window", html);
        Assert.DoesNotContain("reading-outlook", html);
    }

    [Fact]
    public async Task Current_price_preview_shows_future_rates_when_the_current_rate_is_unavailable()
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var missingCurrent = Price(now.AddHours(-1), now.AddHours(1), null, MeasurementAvailability.Unavailable);
        var html = await RenderPriceCardAsync(now, missingCurrent, Price(now.AddHours(1), now.AddHours(3), 0.2m));

        Assert.Contains("<p class=\"reading-value unavailable\">Niet beschikbaar</p>", html);
        Assert.Equal([("M14.167,14 L38.5,14", "#31c4b8")], PreviewSteps(html));
        Assert.Contains("Prijzen 12 uur onvolledig", html);
    }

    [Fact]
    public async Task Current_price_preview_labels_stale_future_rates_without_duplicating_a_stale_current_rate()
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var staleFuture = Price(now.AddHours(1), now.AddHours(13), 0.2m, MeasurementAvailability.Stale);

        var freshCurrent = await RenderPriceCardAsync(now, Price(now.AddHours(-1), now.AddHours(1), 0.2m), staleFuture);
        var staleCurrent = await RenderPriceCardAsync(now,
            Price(now.AddHours(-1), now.AddHours(1), 0.2m, MeasurementAvailability.Stale),
            staleFuture);

        Assert.DoesNotContain("<p class=\"reading-detail\">Verouderd</p>", freshCurrent);
        Assert.Contains("price-preview-warnings\"><span class=\"outlook-warning\">Verouderd</span>", freshCurrent);
        Assert.Contains("<p class=\"reading-detail\">Verouderd</p>", staleCurrent);
        Assert.DoesNotContain("price-preview-warnings", staleCurrent);
    }

    [Fact]
    public async Task Current_price_preview_links_to_the_price_chart_outside_the_details_control()
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var prices = new PriceAreaData([Price(now.AddHours(-1), now.AddHours(13), 0.2m)], now.AddHours(24), now.AddHours(13));
        var snapshot = new DashboardSnapshot(
            new(prices, AreaAvailability.Available, now),
            new(null, AreaAvailability.Unavailable, null),
            new(null, AreaAvailability.Unavailable, null),
            new(null, AreaAvailability.Unavailable, null));

        var html = await RenderAsync<DashboardView>(new Dictionary<string, object?>
        {
            [nameof(DashboardView.Snapshot)] = snapshot,
            [nameof(DashboardView.NowUtc)] = now,
            [nameof(DashboardView.Locale)] = "en-US"
        });

        var cardStart = html.IndexOf("<article class=\"reading-card current-price-card\"", StringComparison.Ordinal);
        var card = html[cardStart..html.IndexOf("</article>", cardStart, StringComparison.Ordinal)];
        var link = "<a class=\"price-preview\" href=\"#price-panel-title\" aria-label=\"Prices for the next 12 hours; show electricity prices\">";
        Assert.Contains(link, card);
        Assert.True(card.IndexOf("</details>", StringComparison.Ordinal) < card.IndexOf(link, StringComparison.Ordinal));
        Assert.Contains("<h2 id=\"price-panel-title\">", html);
    }

    private static Task<string> RenderPriceCardAsync(DateTimeOffset now, params PriceInterval[] intervals) =>
        RenderAsync<CurrentPriceCard>(new Dictionary<string, object?>
        {
            [nameof(CurrentPriceCard.Data)] = new PriceAreaData(intervals, now.AddHours(24), intervals.Max(interval => interval.EndUtc)),
            [nameof(CurrentPriceCard.Availability)] = AreaAvailability.Available,
            [nameof(CurrentPriceCard.NowUtc)] = now,
            [nameof(CurrentPriceCard.DisplayTimeZone)] = TimeZoneInfo.Utc,
            [nameof(CurrentPriceCard.Locale)] = "nl-NL"
        });

    private static (string Path, string Color)[] PreviewSteps(string html) =>
        System.Text.RegularExpressions.Regex.Matches(html,
                "class=\"price-preview-step\" d=\"([^\"]+)\" style=\"stroke: ([^\"]+)\"")
            .Select(match => (match.Groups[1].Value, match.Groups[2].Value))
            .ToArray();

    private static PriceInterval Price(DateTimeOffset start, DateTimeOffset end, decimal value) =>
        Price(start, end, value, MeasurementAvailability.Available);

    private static PriceInterval Price(
        DateTimeOffset start, DateTimeOffset end, decimal? value, MeasurementAvailability availability) =>
        new(
            start,
            end,
            value,
            "USD",
            PricingBasis.Wholesale,
            availability,
            "synthetic",
            start,
            start);

    [Fact]
    public async Task Price_chart_mobile_bars_are_half_width_and_labels_keep_local_block_minutes()
    {
        var now = new DateTimeOffset(2026, 12, 3, 5, 30, 0, TimeSpan.Zero);
        var intervals = new[]
        {
            Price(now, now.AddMinutes(30), 0.3m),
            Price(now.AddMinutes(30), now.AddHours(2.5), 0.1m),
            Price(now.AddHours(2.5), now.AddHours(3.5), 0.2m)
        };
        var html = WebUtility.HtmlDecode(await RenderAsync<PriceChart>(new Dictionary<string, object?>
        {
            [nameof(PriceChart.Data)] = new PriceAreaData(intervals, now.AddHours(24), now.AddHours(24)),
            [nameof(PriceChart.Availability)] = AreaAvailability.Available,
            [nameof(PriceChart.NowUtc)] = now,
            [nameof(PriceChart.DisplayTimeZone)] = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin"),
            [nameof(PriceChart.Locale)] = "nl-NL"
        }));

        Assert.Contains("Prijs om 7:00", html);
        Assert.Contains("Goedkoopste bekend 7-9", html);
        var desktop = html.Split("class=\"price-chart chart-mobile\"", StringSplitOptions.None)[0];
        var mobile = html.Split("class=\"price-chart chart-mobile\"", StringSplitOptions.None)[1];
        Assert.Contains("viewBox=\"0 0 900 300\"", desktop);
        Assert.Contains("viewBox=\"0 0 450 300\"", mobile);
        Assert.Contains("width=\"16.5\"", desktop);
        Assert.Contains("width=\"8.25\"", mobile);
        Assert.Contains("x1=\"44\"", mobile);
    }

    [Fact]
    public async Task Reading_sparkline_and_expanded_trend_show_the_entire_hour_in_dutch()
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var html = await RenderAsync<ReadingCard>(new Dictionary<string, object?>
        {
            [nameof(ReadingCard.Title)] = "Net power",
            [nameof(ReadingCard.Measurement)] = Measurement(EnergyRole.GridImportPower, 0m, MeasurementUnit.Watt, now),
            [nameof(ReadingCard.AreaAvailability)] = AreaAvailability.Available,
            [nameof(ReadingCard.Locale)] = "nl-NL",
            [nameof(ReadingCard.Expandable)] = true,
            [nameof(ReadingCard.History)] = Enumerable.Range(0, 60)
                .Select(index => new PowerSample(now.AddMinutes(index - 59), index switch
                {
                    0 => -100m,
                    59 => 100m,
                    _ => 0m
                })).ToArray()
        });

        Assert.Contains("aria-label=\"Laatste uur\"", html);
        Assert.Contains("<h4>Laatste uur</h4>", html);
        Assert.Contains("<path d=\"M2,28 L4.47,15", html);
        Assert.Contains("L148,2", html);
        Assert.Contains("03-12 09:01", html);
        Assert.Contains("03-12 10:00", html);
        Assert.DoesNotContain("circle", html);
    }

    [Fact]
    public async Task Reading_sparkline_shows_zero_as_a_flat_line_and_history_failure_keeps_current_value()
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var parameters = new Dictionary<string, object?>
        {
            [nameof(ReadingCard.Title)] = "Solar",
            [nameof(ReadingCard.Measurement)] = Measurement(EnergyRole.SolarProductionPower, 0m, MeasurementUnit.Watt, now),
            [nameof(ReadingCard.AreaAvailability)] = AreaAvailability.Available,
            [nameof(ReadingCard.Locale)] = "en-US",
            [nameof(ReadingCard.History)] = new[] { new PowerSample(now.AddMinutes(-1), 0m), new PowerSample(now, 0m) }
        };
        var html = await RenderAsync<ReadingCard>(parameters);
        Assert.Contains("aria-label=\"Last hour\"", html);
        Assert.Contains("d=\"M2,15 L148,15\"", html);

        parameters[nameof(ReadingCard.HistoryUnavailable)] = true;
        var failedHistory = await RenderAsync<ReadingCard>(parameters);
        Assert.Contains("Reading history unavailable", failedHistory);
        Assert.Contains("0 <span class=\"reading-unit\">W", failedHistory);
        Assert.DoesNotContain("reading-sparkline", failedHistory);
    }

    [Fact]
    public async Task Grid_card_uses_net_value_when_phases_import_and_export_simultaneously()
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var snapshot = new DashboardSnapshot(
            new(null, AreaAvailability.Unavailable, null),
            new(null, AreaAvailability.Unavailable, null),
            new(new GridAreaData(Measurement(EnergyRole.GridImportPower, 421m, MeasurementUnit.Watt, now),
                Measurement(EnergyRole.GridExportPower, 231m, MeasurementUnit.Watt, now)), AreaAvailability.Available, now),
            new(null, AreaAvailability.Unavailable, null));

        var html = WebUtility.HtmlDecode(await RenderAsync<DashboardView>(new Dictionary<string, object?>
        {
            [nameof(DashboardView.Snapshot)] = snapshot,
            [nameof(DashboardView.NowUtc)] = now
        }));

        Assert.Contains("+190", html);
        Assert.Contains("Netafname", html);
        Assert.DoesNotContain("power-flow-card", html);
    }

    [Fact]
    public async Task Mapped_net_sensor_drives_grid_card_and_export_colour_instead_of_import_minus_export()
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var grid = new GridAreaData(Measurement(EnergyRole.GridImportPower, 421m, MeasurementUnit.Watt, now),
            Measurement(EnergyRole.GridExportPower, 0m, MeasurementUnit.Watt, now))
        {
            NetPower = new Measurement(EnergyRole.GridNetPower, -0.3m, MeasurementUnit.Kilowatt,
                MeasurementAvailability.Stale, "Synthetic", now, now),
            ExportCompensation = [new(now.AddMinutes(-5), now.AddMinutes(5), 0.12m)]
        };
        var snapshot = new DashboardSnapshot(
            new(null, AreaAvailability.Unavailable, null),
            new(null, AreaAvailability.Unavailable, null),
            new(grid, AreaAvailability.Available, now),
            new(null, AreaAvailability.Unavailable, null));

        var html = WebUtility.HtmlDecode(await RenderAsync<DashboardView>(new Dictionary<string, object?>
        {
            [nameof(DashboardView.Snapshot)] = snapshot,
            [nameof(DashboardView.NowUtc)] = now,
            [nameof(DashboardView.Locale)] = "en-US"
        }));

        Assert.Contains("-300", html);
        Assert.DoesNotContain("+421", html);
        Assert.Contains("Grid export", html);
        Assert.Contains("Stale", html);
        Assert.Contains("--reading-color: #53c77a; --reading-value-color: #53c77a", html);
    }

    [Fact]
    public async Task Unavailable_mapped_net_sensor_does_not_fall_back_to_import_minus_export()
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var grid = new GridAreaData(Measurement(EnergyRole.GridImportPower, 421m, MeasurementUnit.Watt, now),
            Measurement(EnergyRole.GridExportPower, 0m, MeasurementUnit.Watt, now))
        {
            NetPower = new Measurement(EnergyRole.GridNetPower, null, MeasurementUnit.Watt,
                MeasurementAvailability.Unavailable, "Synthetic", now, null)
        };
        var snapshot = new DashboardSnapshot(
            new(null, AreaAvailability.Unavailable, null),
            new(null, AreaAvailability.Unavailable, null),
            new(grid, AreaAvailability.Available, now),
            new(null, AreaAvailability.Unavailable, null));

        var html = WebUtility.HtmlDecode(await RenderAsync<DashboardView>(new Dictionary<string, object?>
        {
            [nameof(DashboardView.Snapshot)] = snapshot,
            [nameof(DashboardView.NowUtc)] = now,
            [nameof(DashboardView.Locale)] = "en-US"
        }));

        Assert.DoesNotContain("+421", html);
        Assert.Contains("Unavailable", html);
        Assert.DoesNotContain("power-flow-card", html);
    }

    [Theory]
    [InlineData(0, "#53c77a")]
    [InlineData(10, "#efc84a")]
    [InlineData(20, "#ef6b63")]
    [InlineData(30, "var(--muted)")]
    [InlineData(-1, "var(--muted)")]
    public async Task Current_grid_export_uses_only_the_applicable_compensation(int minute, string color)
    {
        var start = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var now = start.AddMinutes(minute);
        var price = Price(start.AddHours(-1), start.AddHours(1), 0.50m);
        var grid = new GridAreaData(Measurement(EnergyRole.GridImportPower, 0m, MeasurementUnit.Watt, now),
            Measurement(EnergyRole.GridExportPower, 400m, MeasurementUnit.Watt, now))
        {
            ExportCompensation =
            [
                new(start, start.AddMinutes(10), 0.12m),
                new(start.AddMinutes(10), start.AddMinutes(20), 0m),
                new(start.AddMinutes(20), start.AddMinutes(30), -0.02m)
            ]
        };
        var snapshot = new DashboardSnapshot(
            new(new PriceAreaData([price], now.AddHours(24), price.EndUtc), AreaAvailability.Available, now),
            new(null, AreaAvailability.Unavailable, null),
            new(grid, AreaAvailability.Available, now),
            new(null, AreaAvailability.Unavailable, null));

        var html = await RenderAsync<DashboardView>(new Dictionary<string, object?>
        {
            [nameof(DashboardView.Snapshot)] = snapshot,
            [nameof(DashboardView.NowUtc)] = now
        });

        Assert.Contains($"--reading-color: {color}; --reading-value-color: {color}", html);
    }

    [Fact]
    public async Task Grid_history_splits_both_charts_at_tariff_and_direction_transitions()
    {
        var start = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var now = start.AddMinutes(40);
        var price = Price(start, now.AddHours(1), 0.50m);
        var grid = new GridAreaData(Measurement(EnergyRole.GridImportPower, 200m, MeasurementUnit.Watt, now),
            Measurement(EnergyRole.GridExportPower, 0m, MeasurementUnit.Watt, now))
        {
            NetPowerHistory =
            [
                new(start, 200m),
                new(start.AddMinutes(10), -200m),
                new(start.AddMinutes(20), -200m),
                new(start.AddMinutes(30), -200m),
                new(now, 200m)
            ],
            ExportCompensation =
            [
                new(start, start.AddMinutes(15), 0.12m),
                new(start.AddMinutes(15), start.AddMinutes(20), 0m),
                new(start.AddMinutes(20), start.AddMinutes(32), -0.02m)
            ]
        };
        var snapshot = new DashboardSnapshot(
            new(new PriceAreaData([price], now.AddHours(24), price.EndUtc), AreaAvailability.Available, now),
            new(null, AreaAvailability.Unavailable, null),
            new(grid, AreaAvailability.Available, now),
            new(null, AreaAvailability.Unavailable, null));
        var html = await RenderAsync<DashboardView>(new Dictionary<string, object?>
        {
            [nameof(DashboardView.Snapshot)] = snapshot,
            [nameof(DashboardView.NowUtc)] = now
        });

        var gridHtml = html[..html.IndexOf("current-price-card", StringComparison.Ordinal)];
        foreach (var color in new[] { "#f28c28", "#53c77a", "#efc84a", "#ef6b63", "var(--muted)" })
        {
            Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(gridHtml,
                System.Text.RegularExpressions.Regex.Escape($"style=\"stroke: {color}\"")).Count);
        }

        Assert.Contains("M2,2 L20.25,15", html);
        Assert.Contains("M20.25,15 L38.5,28 M38.5,28 L56.75,28\" style=\"stroke: #53c77a\"", html);
        Assert.Contains("M56.75,28 L75,28\" style=\"stroke: #efc84a\"", html);
        Assert.Contains("L129.75,15\" style=\"stroke: var(--muted)\"", html);
        Assert.Contains("--reading-value-color: #f28c28", html);
    }

    [Fact]
    public async Task Overview_exposes_touch_details_and_grid_colour_matches_current_price()
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var price = new PriceInterval(now, now.AddHours(1), 0.412m, "EUR",
            PricingBasis.ApplicableRetail, MeasurementAvailability.Available, "Synthetic", now, now);
        var snapshot = new DashboardSnapshot(
            new(new PriceAreaData([price], now.AddHours(24), price.EndUtc), AreaAvailability.Available, now),
            new(new SolarAreaData(Measurement(EnergyRole.SolarProductionPower, 100m, MeasurementUnit.Watt, now), []), AreaAvailability.Available, now),
            new(new GridAreaData(Measurement(EnergyRole.GridImportPower, 300m, MeasurementUnit.Watt, now),
                Measurement(EnergyRole.GridExportPower, 0m, MeasurementUnit.Watt, now)), AreaAvailability.Available, now),
            new(null, AreaAvailability.Unavailable, null));

        var html = await RenderAsync<DashboardView>(new Dictionary<string, object?>
        {
            [nameof(DashboardView.Snapshot)] = snapshot,
            [nameof(DashboardView.NowUtc)] = now
        });

        var priceColour = System.Text.RegularExpressions.Regex.Match(html, "--price-color: ([^\\\"]+)").Groups[1].Value;
        Assert.NotEmpty(priceColour);
        Assert.Contains($"--reading-color: {priceColour}; --reading-value-color: {priceColour}", html);
        Assert.Equal(4, System.Text.RegularExpressions.Regex.Matches(html, "class=\"card-details\"").Count);
        Assert.Contains("<span class=\"calculated-badge\">Berekend</span>", html);
        Assert.Contains("Berekend advies uit Home Assistant", html);
        Assert.DoesNotContain("energy-today", html);

        var withEnergy = await RenderAsync<DashboardView>(new Dictionary<string, object?>
        {
            [nameof(DashboardView.Snapshot)] = snapshot with
            {
                Grid = snapshot.Grid with
                {
                    Data = snapshot.Grid.Data! with
                    {
                        EnergyTodayConfigured = true,
                        EnergyToday =
                        [
                            new(now.AddHours(-2), 0.4m, 0m, 0.1m),
                            new(now, 0.1m, 0.3m, 0.5m)
                        ]
                    }
                }
            },
            [nameof(DashboardView.NowUtc)] = now
        });
        var energyText = WebUtility.HtmlDecode(withEnergy);
        Assert.Contains("Energie vandaag", energyText);
        Assert.Contains("<span>Van net</span> <strong>0,5 kWh</strong>", energyText);
        Assert.Contains("<span>Zon direct gebruikt</span> <strong>0,3 kWh</strong>", energyText);
        Assert.Contains("<span>Teruggeleverd</span> <strong>0,3 kWh</strong>", energyText);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(withEnergy, "class=\"energy-bar-export\"").Count);
        Assert.Contains($"class=\"energy-bar-import\" style=\"fill: {priceColour}\"", withEnergy);
        Assert.DoesNotContain("class=\"energy-bar-export\" style=", withEnergy);
        Assert.Contains("class=\"energy-bar-import\" x=", withEnergy);
        Assert.Contains("€ 0,412/kWh", energyText);

        var explained = await RenderAsync<DashboardView>(new Dictionary<string, object?>
        {
            [nameof(DashboardView.Snapshot)] = snapshot,
            [nameof(DashboardView.NowUtc)] = now,
            [nameof(DashboardView.CoolingAdviceExplanation)] = "Synthetic rule <b>"
        });
        Assert.Contains("Synthetic rule &lt;b&gt;", explained);
        Assert.DoesNotContain("Berekend advies uit Home Assistant", explained);

        var withInputs = await RenderAsync<DashboardView>(new Dictionary<string, object?>
        {
            [nameof(DashboardView.Snapshot)] = snapshot with
            {
                Weather = new(new WeatherAreaData(
                    Measurement(EnergyRole.OutsideTemperature, 12m, MeasurementUnit.Celsius, now),
                    Measurement(EnergyRole.RainRate, 0m, MeasurementUnit.MillimetersPerHour, now),
                    Measurement(EnergyRole.OpenWindowsForCooling, 0m, MeasurementUnit.State, now))
                {
                    CoolingAdviceInputs = [new("Indoor", "22.4", "°C"), new("Forecast", "on", null), new("Alert", null, null)]
                }, AreaAvailability.Available, now)
            },
            [nameof(DashboardView.NowUtc)] = now
        });
        Assert.Contains("Actuele waarden", withInputs);
        Assert.Contains("<dt>Indoor</dt><dd>22,4 °C</dd>", WebUtility.HtmlDecode(withInputs));
        Assert.Contains("<dt>Forecast</dt><dd>Aan</dd>", withInputs);
        Assert.Contains("<dt>Alert</dt><dd>Niet beschikbaar</dd>", withInputs);
        Assert.Equal(5, System.Text.RegularExpressions.Regex.Matches(html, "class=\"trend-panel").Count);
        Assert.Contains("--reading-color: var(--generation)", html);
        Assert.Contains("href=\"#price-panel-title\"", html);
        Assert.Contains("Actueel", html);
    }

    [Theory]
    [InlineData(2026, 3, 29, 21, "96.087", "3.478", "26.087", "07:00")]
    [InlineData(2026, 10, 25, 22, "96.4", "3.2", "24", "05:00")]
    public async Task Energy_chart_uses_actual_day_length_and_local_tick_labels_at_daylight_saving_changes(
        int year, int month, int day, int hour, string x, string width, string tickPosition, string tickLabel)
    {
        var start = new DateTimeOffset(year, month, day, hour, 0, 0, TimeSpan.Zero);
        var html = await RenderAsync<EnergyUsageChart>(new Dictionary<string, object?>
        {
            [nameof(EnergyUsageChart.Data)] = EnergyChartGrid(new EnergyUsageHour(start, 0.4m, 0m, null)),
            [nameof(EnergyUsageChart.DisplayTimeZone)] = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin")
        });

        Assert.Contains($"class=\"energy-bar-import\" x=\"{x}\" width=\"{width}\"", html);
        Assert.Contains($"style=\"left: {tickPosition}%\">{tickLabel}</span>", html);
    }

    [Fact]
    public async Task Energy_chart_distinguishes_repeated_local_hours()
    {
        var start = new DateTimeOffset(2026, 10, 25, 0, 0, 0, TimeSpan.Zero);
        var html = WebUtility.HtmlDecode(await RenderAsync<EnergyUsageChart>(new Dictionary<string, object?>
        {
            [nameof(EnergyUsageChart.Data)] = EnergyChartGrid(
                new EnergyUsageHour(start, 0.4m, 0m, null), new EnergyUsageHour(start.AddHours(1), 0.5m, 0m, null)),
            [nameof(EnergyUsageChart.DisplayTimeZone)] = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin")
        }));

        Assert.Contains("02:00 +02:00", html);
        Assert.Contains("02:00 +01:00", html);
    }

    [Fact]
    public async Task Energy_chart_weights_subhourly_prices_by_their_duration()
    {
        var start = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var prices = new PriceAreaData(
        [
            new(start, start.AddMinutes(45), 0.2m, "USD", PricingBasis.ApplicableRetail,
                MeasurementAvailability.Available, "Synthetic", start, start),
            new(start.AddMinutes(45), start.AddHours(1), 0.8m, "USD", PricingBasis.ApplicableRetail,
                MeasurementAvailability.Available, "Synthetic", start, start)
        ], start.AddDays(1), start.AddHours(1));
        var html = WebUtility.HtmlDecode(await RenderAsync<EnergyUsageChart>(new Dictionary<string, object?>
        {
            [nameof(EnergyUsageChart.Data)] = EnergyChartGrid(new EnergyUsageHour(start, 0.4m, 0m, null)),
            [nameof(EnergyUsageChart.Prices)] = prices,
            [nameof(EnergyUsageChart.Locale)] = "en-US"
        }));

        Assert.Contains("US$0.350/kWh", html);
        Assert.DoesNotContain("US$0.500/kWh", html);
    }

    [Fact]
    public async Task Energy_chart_keeps_export_distinct_when_grid_import_has_a_negative_price()
    {
        var start = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var prices = new PriceAreaData(
        [
            new(start, start.AddHours(1), -0.02m, "EUR", PricingBasis.ApplicableRetail,
                MeasurementAvailability.Available, "Synthetic", start, start)
        ], start.AddDays(1), start.AddHours(1));
        var html = WebUtility.HtmlDecode(await RenderAsync<EnergyUsageChart>(new Dictionary<string, object?>
        {
            [nameof(EnergyUsageChart.Data)] = EnergyChartGrid(new EnergyUsageHour(start, 0.4m, 0.3m, 0.5m)),
            [nameof(EnergyUsageChart.Prices)] = prices
        }));

        Assert.Contains("class=\"energy-bar-import\" style=\"fill: #58a6ff\"", html);
        Assert.Contains("class=\"energy-bar-solar\" x=", html);
        Assert.Contains("class=\"energy-bar-export\" x=", html);
        Assert.Contains("<li class=\"energy-export\"><span>Teruggeleverd</span> <strong>0,3 kWh</strong></li>", html);
        Assert.Contains("<button type=\"button\" class=\"energy-hour-target\"", html);
        Assert.Contains("aria-label=\"10:00 · Van net: 0,4 kWh · Zon direct gebruikt: 0,2 kWh · Teruggeleverd: 0,3 kWh", html);
    }

    [Fact]
    public async Task Energy_chart_marks_an_hour_with_incomplete_price_coverage_unavailable()
    {
        var start = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var prices = new PriceAreaData(
        [
            new(start, start.AddMinutes(30), 0.2m, "USD", PricingBasis.ApplicableRetail,
                MeasurementAvailability.Available, "Synthetic", start, start)
        ], start.AddDays(1), start.AddMinutes(30));
        var html = WebUtility.HtmlDecode(await RenderAsync<EnergyUsageChart>(new Dictionary<string, object?>
        {
            [nameof(EnergyUsageChart.Data)] = EnergyChartGrid(new EnergyUsageHour(start, 0.4m, 0m, null)),
            [nameof(EnergyUsageChart.Prices)] = prices,
            [nameof(EnergyUsageChart.Locale)] = "en-US"
        }));

        Assert.Contains("Price: Unavailable", html);
        Assert.Contains("class=\"energy-bar-import\" x=", html);
        Assert.DoesNotContain("US$0.200/kWh", html);
    }

    [Fact]
    public async Task Energy_chart_shows_hourly_meter_coverage_gaps_and_last_complete_hour()
    {
        var dayStart = new DateTimeOffset(2026, 12, 3, 0, 0, 0, TimeSpan.Zero);
        var now = dayStart.AddHours(9).AddMinutes(30);
        var html = WebUtility.HtmlDecode(await RenderAsync<EnergyUsageChart>(new Dictionary<string, object?>
        {
            [nameof(EnergyUsageChart.Data)] = EnergyChartGrid(
                new EnergyUsageHour(dayStart.AddHours(7), 0.4m, 0m, null),
                new EnergyUsageHour(dayStart.AddHours(8), 0.5m, 0m, null),
                new EnergyUsageHour(dayStart.AddHours(9), 0.2m, 0m, null)) with
                {
                    EnergyTodayObservedThroughUtc = now
                },
            [nameof(EnergyUsageChart.NowUtc)] = now,
            [nameof(EnergyUsageChart.Locale)] = "en-US"
        }));

        Assert.Contains("2 of 9 completed hours have complete grid-meter data", html);
        Assert.Contains("Last complete hour: 08:00-09:00", html);
        Assert.Contains("Today's totals include an incomplete hour", html);
        Assert.Equal(7, System.Text.RegularExpressions.Regex.Matches(html, "class=\"energy-bar-gap\"").Count);
    }

    [Fact]
    public async Task Energy_chart_does_not_count_a_cached_partial_hour_as_complete_after_time_advances()
    {
        var dayStart = new DateTimeOffset(2026, 12, 3, 0, 0, 0, TimeSpan.Zero);
        var fetchedAt = dayStart.AddHours(9).AddMinutes(30);
        var html = WebUtility.HtmlDecode(await RenderAsync<EnergyUsageChart>(new Dictionary<string, object?>
        {
            [nameof(EnergyUsageChart.Data)] = EnergyChartGrid(
                new EnergyUsageHour(dayStart.AddHours(9), 0.2m, 0m, null)) with
                {
                    EnergyTodayObservedThroughUtc = fetchedAt
                },
            [nameof(EnergyUsageChart.NowUtc)] = dayStart.AddHours(10),
            [nameof(EnergyUsageChart.Locale)] = "en-US"
        }));

        Assert.Contains("0 of 10 completed hours have complete grid-meter data", html);
        Assert.Contains("No complete hour yet", html);
        Assert.Contains("Today's totals include an incomplete hour", html);
    }

    [Fact]
    public async Task Energy_chart_shows_stale_warning_with_the_energy_totals()
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var html = WebUtility.HtmlDecode(await RenderAsync<EnergyUsageChart>(new Dictionary<string, object?>
        {
            [nameof(EnergyUsageChart.Data)] = EnergyChartGrid(new EnergyUsageHour(now.AddHours(-1), 0.4m, 0m, null)),
            [nameof(EnergyUsageChart.Availability)] = AreaAvailability.Stale,
            [nameof(EnergyUsageChart.NowUtc)] = now,
            [nameof(EnergyUsageChart.RetrievedAtUtc)] = now.AddMinutes(-30),
            [nameof(EnergyUsageChart.Locale)] = "en-US"
        }));

        var sectionStart = html.IndexOf("<section class=\"energy-today\"", StringComparison.Ordinal);
        var warningIndex = html.IndexOf("class=\"stale-notice\"", sectionStart, StringComparison.Ordinal);
        var totalsIndex = html.IndexOf("From grid", sectionStart, StringComparison.Ordinal);
        Assert.True(warningIndex >= sectionStart && warningIndex < totalsIndex);
        // ICU and Windows differ in the space before AM/PM, so format with the same culture data.
        Assert.Contains($"Updated {now.AddMinutes(-30).ToString("g", CultureInfo.GetCultureInfo("en-US"))}", html);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Energy_chart_rejects_overlapping_or_mixed_currency_prices(bool overlapping)
    {
        var start = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var prices = new PriceAreaData(
        [
            new(start, start.AddMinutes(overlapping ? 45 : 30), 0.2m, "USD", PricingBasis.ApplicableRetail,
                MeasurementAvailability.Available, "Synthetic", start, start),
            new(start.AddMinutes(30), start.AddHours(1), 0.8m, overlapping ? "USD" : "EUR",
                PricingBasis.ApplicableRetail, MeasurementAvailability.Available, "Synthetic", start, start)
        ], start.AddDays(1), start.AddHours(1));
        var html = WebUtility.HtmlDecode(await RenderAsync<EnergyUsageChart>(new Dictionary<string, object?>
        {
            [nameof(EnergyUsageChart.Data)] = EnergyChartGrid(new EnergyUsageHour(start, 0.4m, 0m, null)),
            [nameof(EnergyUsageChart.Prices)] = prices,
            [nameof(EnergyUsageChart.Locale)] = "en-US"
        }));

        Assert.Contains("Price: Unavailable", html);
        Assert.Contains("class=\"energy-bar-import\" x=", html);
    }

    [Fact]
    public async Task Energy_chart_marks_incomplete_solar_totals_unavailable()
    {
        var start = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var html = WebUtility.HtmlDecode(await RenderAsync<EnergyUsageChart>(new Dictionary<string, object?>
        {
            [nameof(EnergyUsageChart.Data)] = EnergyChartGrid(
                new EnergyUsageHour(start, 0.4m, 0.1m, 0.5m),
                new EnergyUsageHour(start.AddHours(1), 0.4m, 0m, null)),
            [nameof(EnergyUsageChart.Locale)] = "en-US"
        }));

        Assert.Contains("<span>Solar used directly</span> <strong>Unavailable</strong>", html);
        Assert.Contains("Solar used directly: Unavailable", html);
    }

    [Fact]
    public async Task Trend_chart_uses_elapsed_time_and_breaks_line_at_unavailable_measurements()
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var html = await RenderAsync<TrendChart>(new Dictionary<string, object?>
        {
            [nameof(TrendChart.Title)] = "Battery",
            [nameof(TrendChart.Unit)] = "%",
            [nameof(TrendChart.Samples)] = new MeasurementSample[]
            {
                new(now.AddHours(-24), 0m), new(now.AddHours(-23), 100m),
                new(now.AddHours(-22), null), new(now, 50m)
            },
            [nameof(TrendChart.Locale)] = "en-US"
        });

        Assert.Contains("M65,98 L78.54,18 M390,58", html);
        Assert.Contains("Unavailable", html);
        Assert.Contains("Battery (%)", WebUtility.HtmlDecode(html));
    }

    private static GridAreaData EnergyChartGrid(params EnergyUsageHour[] hours) =>
        new(Measurement(EnergyRole.GridImportPower, 0m, MeasurementUnit.Watt, hours[0].StartUtc),
            Measurement(EnergyRole.GridExportPower, 0m, MeasurementUnit.Watt, hours[0].StartUtc))
        {
            EnergyTodayConfigured = true,
            EnergyTodayObservedThroughUtc = hours[^1].StartUtc.AddHours(1),
            EnergyToday = hours
        };

    private static Measurement Measurement(EnergyRole role, decimal value, MeasurementUnit unit, DateTimeOffset at) =>
        new(role, value, unit, MeasurementAvailability.Available, "Synthetic", at, at);

    private static async Task<string> RenderAsync<TComponent>(Dictionary<string, object?> parameters)
        where TComponent : IComponent
    {
        var services = new ServiceCollection();
        services.AddLogging();
        using var serviceProvider = services.BuildServiceProvider();
        var loggerFactory = serviceProvider.GetRequiredService<ILoggerFactory>();
        await using var renderer = new HtmlRenderer(serviceProvider, loggerFactory);

        return await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var output = await renderer.RenderComponentAsync<TComponent>(
                ParameterView.FromDictionary(parameters));
            return output.ToHtmlString();
        });
    }
}
