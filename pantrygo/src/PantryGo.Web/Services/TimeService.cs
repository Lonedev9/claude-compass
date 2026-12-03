using Microsoft.Extensions.Options;

namespace PantryGo.Web.Services;

/// <summary>Converts between UTC (stored) and the site's business time zone (displayed / "today").</summary>
public class TimeService
{
    private readonly TimeProvider _clock;
    public TimeZoneInfo Zone { get; }

    public TimeService(IOptions<PantryGoOptions> options, TimeProvider clock)
    {
        _clock = clock;
        var id = options.Value.TimeZone;
        Zone = string.IsNullOrWhiteSpace(id) ? TimeZoneInfo.Local : TimeZoneInfo.FindSystemTimeZoneById(id);
    }

    public DateTime UtcNow => _clock.GetUtcNow().UtcDateTime;

    public DateTime ToLocal(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Zone);

    public DateOnly Today => DateOnly.FromDateTime(ToLocal(UtcNow));

    /// <summary>UTC range [start, end) covering the given local calendar dates inclusive.</summary>
    public (DateTime StartUtc, DateTime EndUtc) UtcRange(DateOnly fromLocal, DateOnly toLocal)
    {
        return (MidnightUtc(fromLocal), MidnightUtc(toLocal.AddDays(1)));
    }

    private DateTime MidnightUtc(DateOnly date)
    {
        var local = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        // Zones that switch DST at midnight have no 00:00 on that day; use the first valid instant.
        while (Zone.IsInvalidTime(local)) local = local.AddMinutes(30);
        return TimeZoneInfo.ConvertTimeToUtc(local, Zone);
    }
}
