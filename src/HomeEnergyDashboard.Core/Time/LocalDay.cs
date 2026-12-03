namespace HomeEnergyDashboard.Core.Time;

internal static class LocalDay
{
    public static DateTimeOffset StartUtc(DateOnly date, TimeZoneInfo timeZone)
    {
        var localBoundary = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        while (timeZone.IsInvalidTime(localBoundary))
        {
            localBoundary = localBoundary.AddMinutes(1);
        }

        if (timeZone.IsAmbiguousTime(localBoundary))
        {
            var earliestOffset = timeZone.GetAmbiguousTimeOffsets(localBoundary).Max();
            return new DateTimeOffset(localBoundary, earliestOffset).ToUniversalTime();
        }

        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(localBoundary, timeZone), TimeSpan.Zero);
    }
}
