using System.Globalization;
using System.Reflection;
using MF2.Formatting;

namespace MF2.BuildingBlocks;

/// <summary>
/// A date/time operand value for the <c>:datetime</c>/<c>:date</c>/<c>:time</c>
/// function family: a wall-clock value plus whether it carries a time zone
/// (offset and/or zone id). Date-only and time-only values report
/// <see cref="HasDate"/>/<see cref="HasTime"/> so handlers can reject the
/// wrong shape for their function.
/// </summary>
public sealed class TemporalValue
{
    private TemporalValue(DateTimeOffset value, bool hasTimeZone, string? zoneId, bool hasDate, bool hasTime)
    {
        Value = value;
        HasTimeZone = hasTimeZone;
        ZoneId = zoneId;
        HasDate = hasDate;
        HasTime = hasTime;
    }

    /// <summary>The wall-clock value (with its offset, which is zero for floating times).</summary>
    public DateTimeOffset Value { get; }

    /// <summary>True when the value carries a time zone offset.</summary>
    public bool HasTimeZone { get; }

    /// <summary>The zone identifier when known (<c>UTC</c> or a <see cref="TimeZoneInfo"/> id), otherwise null.</summary>
    public string? ZoneId { get; }

    /// <summary>True when the value includes date fields.</summary>
    public bool HasDate { get; }

    /// <summary>True when the value includes time fields.</summary>
    public bool HasTime { get; }

    /// <summary>Creates a temporal value from a <see cref="DateTimeOffset"/>.</summary>
    public static TemporalValue FromDateTimeOffset(DateTimeOffset value)
        => new(value, hasTimeZone: true, zoneId: value.Offset == TimeSpan.Zero ? "UTC" : null, hasDate: true, hasTime: true);

    /// <summary>Creates a temporal value from a <see cref="DateTime"/> (Kind decides zone-ness).</summary>
    public static TemporalValue FromDateTime(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => new(new DateTimeOffset(value, TimeSpan.Zero), true, "UTC", true, true),
        DateTimeKind.Local => new(new DateTimeOffset(value, TimeZoneInfo.Local.GetUtcOffset(value)), true, TimeZoneInfo.Local.Id, true, true),
        _ => new(new DateTimeOffset(value, TimeSpan.Zero), false, null, true, true),
    };

    /// <summary>Converts this value into the given zone (same instant, new wall clock).</summary>
    public TemporalValue ToZone(TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        return new TemporalValue(TimeZoneInfo.ConvertTime(Value, zone), true, zone.Id, HasDate, HasTime);
    }

    /// <summary>Converts this value to a fixed UTC offset (same instant, new wall clock).</summary>
    public TemporalValue ToOffset(TimeSpan offset)
        => new(Value.ToOffset(offset), true, offset == TimeSpan.Zero ? "UTC" : null, HasDate, HasTime);

    /// <summary>
    /// Parses the spec's date/time literal shape:
    /// <c>YYYY-MM-DD [T HH:mm:ss [.fraction] [Z | ±HH:mm]]</c>.
    /// </summary>
    public static bool TryParseIso8601(string text, out TemporalValue? value)
    {
        ArgumentNullException.ThrowIfNull(text);
        value = null;

        if (text.Length < 10
            || !ParseDigits(text, 0, 4, out var year) || year == 0
            || text[4] != '-'
            || !ParseDigits(text, 5, 2, out var month) || month < 1 || month > 12
            || text[7] != '-'
            || !ParseDigits(text, 8, 2, out var day) || day < 1 || day > 31)
            return false;

        try
        {
            if (text.Length == 10)
            {
                var dateOnly = new DateTime(year, month, day, 0, 0, 0, DateTimeKind.Unspecified);
                value = new TemporalValue(new DateTimeOffset(dateOnly, TimeSpan.Zero), false, null, true, false);
                return true;
            }

            if (text[10] != 'T' && text[10] != 't') return false;
            if (text.Length < 19
                || !ParseDigits(text, 11, 2, out var hour) || hour > 23
                || text[13] != ':'
                || !ParseDigits(text, 14, 2, out var minute) || minute > 59
                || text[16] != ':'
                || !ParseDigits(text, 17, 2, out var second) || second > 59)
                return false;

            var index = 19;
            var ticks = 0L;
            if (index < text.Length && text[index] == '.')
            {
                index++;
                var fractionStart = index;
                var fraction = 0L;
                var digits = 0;
                while (index < text.Length && text[index] >= '0' && text[index] <= '9')
                {
                    if (digits < 7)
                    {
                        fraction = fraction * 10 + (text[index] - '0');
                        digits++;
                    }
                    index++;
                }
                if (index == fractionStart) return false;
                while (digits < 7) { fraction *= 10; digits++; }
                ticks = fraction;
            }

            var wall = new DateTime(year, month, day, hour, minute, second, DateTimeKind.Unspecified).AddTicks(ticks);

            if (index == text.Length)
            {
                value = new TemporalValue(new DateTimeOffset(wall, TimeSpan.Zero), false, null, true, true);
                return true;
            }

            var marker = text[index];
            if ((marker == 'Z' || marker == 'z') && index + 1 == text.Length)
            {
                value = new TemporalValue(new DateTimeOffset(wall, TimeSpan.Zero), true, "UTC", true, true);
                return true;
            }

            if ((marker == '+' || marker == '-') && index + 6 == text.Length
                && ParseDigits(text, index + 1, 2, out var offsetHour) && offsetHour <= 14
                && text[index + 3] == ':'
                && ParseDigits(text, index + 4, 2, out var offsetMinute) && offsetMinute <= 59)
            {
                var offset = new TimeSpan(offsetHour, offsetMinute, 0);
                if (marker == '-') offset = -offset;
                value = new TemporalValue(new DateTimeOffset(wall, offset), true, offset == TimeSpan.Zero ? "UTC" : null, true, true);
                return true;
            }

            return false;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    /// <summary>
    /// Reads a temporal value from a resolved operand: <see cref="DateTime"/>,
    /// <see cref="DateTimeOffset"/>, <c>DateOnly</c>/<c>TimeOnly</c> (via
    /// reflection so netstandard targets work), or an ISO-8601 string.
    /// </summary>
    public static bool TryFromOperand(ResolvedValue? operand, out TemporalValue? value)
    {
        value = null;
        if (operand is null || operand.IsFallback) return false;

        switch (operand.Unwrapped)
        {
            case DateTimeOffset dto:
                value = FromDateTimeOffset(dto);
                return true;
            case DateTime dt:
                value = FromDateTime(dt);
                return true;
            case string s:
                return TryParseIso8601(s, out value);
            case null:
                return operand.Text is not null && TryParseIso8601(operand.Text, out value);
            default:
                return TryFromDateOnlyOrTimeOnly(operand.Unwrapped, out value);
        }
    }

    private static bool TryFromDateOnlyOrTimeOnly(object unwrapped, out TemporalValue? value)
    {
        value = null;
        var type = unwrapped.GetType();
        try
        {
            if (type.FullName == "System.DateOnly")
            {
                var year = (int)type.GetProperty("Year")!.GetValue(unwrapped)!;
                var month = (int)type.GetProperty("Month")!.GetValue(unwrapped)!;
                var day = (int)type.GetProperty("Day")!.GetValue(unwrapped)!;
                var date = new DateTime(year, month, day, 0, 0, 0, DateTimeKind.Unspecified);
                value = new TemporalValue(new DateTimeOffset(date, TimeSpan.Zero), false, null, true, false);
                return true;
            }
            if (type.FullName == "System.TimeOnly")
            {
                var ticks = (long)type.GetProperty("Ticks")!.GetValue(unwrapped)!;
                var time = new DateTime(1, 1, 1, 0, 0, 0, DateTimeKind.Unspecified).AddTicks(ticks);
                value = new TemporalValue(new DateTimeOffset(time, TimeSpan.Zero), false, null, false, true);
                return true;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or TargetInvocationException)
        {
            return false;
        }
        return false;
    }

    private static bool ParseDigits(string text, int start, int length, out int value)
    {
        value = 0;
        if (start + length > text.Length) return false;
        for (var i = start; i < start + length; i++)
        {
            var c = text[i];
            if (c < '0' || c > '9') return false;
            value = (value * 10) + (c - '0');
        }
        return true;
    }
}
