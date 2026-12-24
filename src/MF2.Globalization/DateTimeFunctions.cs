using System.Globalization;
using MF2.BuildingBlocks;
using MF2.Formatting;

namespace MF2.Globalization;

/// <summary>
/// The .NET-backed temporal functions (<c>:datetime</c>, <c>:date</c>, <c>:time</c>).
/// Operands may be <see cref="DateTimeOffset"/>, <see cref="DateTime"/>,
/// <c>DateOnly</c>/<c>TimeOnly</c>, a <see cref="TemporalValue"/>, or an
/// ISO-8601 string (the spec's literal shape); formatting is culture-aware via
/// <see cref="System.Globalization.CultureInfo"/>.
/// </summary>
public sealed class DateTimeFunctions
{
    /// <summary>The <c>:datetime</c> function handler.</summary>
    public ResolvedValue DateTime(Mf2FunctionContext context, ResolvedValue? operand, IReadOnlyDictionary<string, ResolvedValue> options)
        => FormatTemporal(context, operand, options, TemporalKind.DateTime, "datetime");

    /// <summary>The <c>:date</c> function handler.</summary>
    public ResolvedValue Date(Mf2FunctionContext context, ResolvedValue? operand, IReadOnlyDictionary<string, ResolvedValue> options)
        => FormatTemporal(context, operand, options, TemporalKind.Date, "date");

    /// <summary>The <c>:time</c> function handler.</summary>
    public ResolvedValue Time(Mf2FunctionContext context, ResolvedValue? operand, IReadOnlyDictionary<string, ResolvedValue> options)
        => FormatTemporal(context, operand, options, TemporalKind.Time, "time");

    private static ResolvedValue FormatTemporal(
        Mf2FunctionContext context, ResolvedValue? operand,
        IReadOnlyDictionary<string, ResolvedValue> options, TemporalKind kind, string functionName)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(options);
        if (operand is null)
            throw new Mf2FunctionException(Mf2ErrorType.BadOperand,
                $"The :{functionName} function requires an operand.");

        // ---- operand coercion (bad = BadOperand) ----
        if (!TryCoerceOperand(operand, out var value) || value is null)
            throw new Mf2FunctionException(Mf2ErrorType.BadOperand,
                $"The :{functionName} function requires a temporal operand.");

        if (kind == TemporalKind.Date && !value.HasDate)
            throw new Mf2FunctionException(Mf2ErrorType.BadOperand,
                "The :date function requires an operand with date fields.");
        if (kind == TemporalKind.Time && !value.HasTime)
            throw new Mf2FunctionException(Mf2ErrorType.BadOperand,
                "The :time function requires an operand with time fields.");
        if (kind == TemporalKind.DateTime && !value.HasDate)
            throw new Mf2FunctionException(Mf2ErrorType.BadOperand,
                "The :datetime function requires an operand with date fields.");

        // ---- option reads (invalid = BadOption, option ignored) ----
        var length = TemporalLengthStyle.Medium;
        var hasLength = false;
        if (kind != TemporalKind.Time
            && TryGetLiteralOption(context, options, "length", functionName, out var lengthText))
        {
            hasLength = true;
            length = lengthText switch
            {
                "full" => TemporalLengthStyle.Full,
                "long" => TemporalLengthStyle.Long,
                "medium" => TemporalLengthStyle.Medium,
                "short" => TemporalLengthStyle.Short,
                _ => ReportBadAnd(context, $"Invalid length '{lengthText}'.", TemporalLengthStyle.Medium),
            };
        }

        var precision = TemporalPrecision.Minute;
        var hasPrecision = false;
        if (kind != TemporalKind.Date
            && TryGetLiteralOption(context, options, "precision", functionName, out var precisionText))
        {
            hasPrecision = true;
            precision = precisionText switch
            {
                "hour" => TemporalPrecision.Hour,
                "minute" => TemporalPrecision.Minute,
                "second" => TemporalPrecision.Second,
                "fractionalSecond" => TemporalPrecision.FractionalSecond,
                _ => ReportBadAnd(context, $"Invalid precision '{precisionText}'.", TemporalPrecision.Minute),
            };
        }

        var hasFields = false;
        var fields = string.Empty;
        if (kind == TemporalKind.DateTime
            && TryGetLiteralOption(context, options, "dateFields", functionName, out var dateFieldsText))
        {
            hasFields = true;
            fields = dateFieldsText;
        }
        else if (kind == TemporalKind.Date
            && TryGetLiteralOption(context, options, "fields", functionName, out var fieldsText))
        {
            hasFields = true;
            fields = fieldsText;
        }

        // Override options (timeZone/hour12/calendar) may be variable-supplied.
        options.TryGetBool("hour12", out var hour12Value);
        var hasHour12 = options.TryGet("hour12", out _) && !ReadOptionFailed(options, "hour12");
        _ = hour12Value;
        string? hour12Text = null;
        if (hasHour12)
            hour12Text = options.GetStringOrNull("hour12");

        var timeZoneText = ReadOverrideOption(context, options, "timeZone", functionName);
        var calendarText = ReadOverrideOption(context, options, "calendar", functionName);

        // ---- timeZone conversion ----
        var display = value;
        string? usedTimeZone = null;
        if (timeZoneText is not null && value.HasTimeZone)
        {
            if (ApplyTimeZone(context, value, timeZoneText, functionName, out var converted))
            {
                display = converted;
                usedTimeZone = converted.ZoneId ?? timeZoneText;
            }
        }
        else if (value.HasTimeZone)
        {
            usedTimeZone = value.ZoneId;
        }

        // ---- formatting ----
        var culture = context.Locale;
        var text = kind switch
        {
            TemporalKind.Date => FormatDate(display, length, fields, culture),
            TemporalKind.Time => FormatTime(display, precision, hour12Text, culture),
            _ => FormatDateTime(display, length, precision, fields, hour12Text, culture),
        };

        // ---- carried resolved options (used options only, normalized) ----
        var carried = new Dictionary<string, ResolvedValue>(StringComparer.Ordinal);
        if (hasLength)
            carried["length"] = ResolvedValue.FromText(SwitchLength(length));
        if (hasPrecision)
            carried["precision"] = ResolvedValue.FromText(SwitchPrecision(precision));
        if (hasFields)
            carried[kind == TemporalKind.DateTime ? "dateFields" : "fields"] = ResolvedValue.FromText(fields);
        if (usedTimeZone is not null)
            carried["timeZone"] = ResolvedValue.FromText(usedTimeZone);
        if (calendarText is not null)
            carried["calendar"] = ResolvedValue.FromText(calendarText);
        if (hour12Text is not null)
            carried["hour12"] = ResolvedValue.FromText(hour12Text);

        return ResolvedValue.FromText(
            text,
            directionality: Mf2Directionality.Ltr,
            unwrapped: value,
            options: carried.Count == 0 ? null : carried,
            matchKey: null,
            betterThanKey: null);
    }

    private static string SwitchLength(TemporalLengthStyle length) => length switch
    {
        TemporalLengthStyle.Full => "full",
        TemporalLengthStyle.Long => "long",
        TemporalLengthStyle.Short => "short",
        _ => "medium",
    };

    private static string SwitchPrecision(TemporalPrecision precision) => precision switch
    {
        TemporalPrecision.Hour => "hour",
        TemporalPrecision.Second => "second",
        TemporalPrecision.FractionalSecond => "fractionalSecond",
        _ => "minute",
    };

    private static bool ReadOptionFailed(IReadOnlyDictionary<string, ResolvedValue> options, string name)
        => options.TryGet(name, out var v) && v is not null && v.IsFallback;

    /// <summary>
    /// Reads an option that must be a literal (length/precision/fields).
    /// Absent → false silently; variable-supplied → BadOption + false.
    /// </summary>
    private static bool TryGetLiteralOption(
        Mf2FunctionContext context, IReadOnlyDictionary<string, ResolvedValue> options,
        string name, string functionName, out string value)
    {
        value = string.Empty;
        if (!options.TryGet(name, out var resolved) || resolved is null)
            return false;
        if (resolved.IsFallback)
        {
            context.ReportError(Mf2ErrorType.BadOption,
                $"Option '{name}' of :{functionName} could not be read from an unresolved variable; option ignored.");
            return false;
        }
        if (!resolved.IsLiteralOptionValue)
        {
            context.ReportError(Mf2ErrorType.BadOption,
                $"Option '{name}' of :{functionName} must be a literal; option ignored.");
            return false;
        }
        value = resolved.Unwrapped is string s ? s : (resolved.Text ?? resolved.FormatToString(CultureInfo.InvariantCulture));
        return true;
    }

    /// <summary>Reads an override option (any readable supply); unreadable → BadOption + null.</summary>
    private static string? ReadOverrideOption(
        Mf2FunctionContext context, IReadOnlyDictionary<string, ResolvedValue> options,
        string name, string functionName)
    {
        if (!options.TryGet(name, out var resolved) || resolved is null)
            return null;
        if (resolved.IsFallback)
        {
            context.ReportError(Mf2ErrorType.BadOption,
                $"Option '{name}' of :{functionName} could not be read from an unresolved variable; option ignored.");
            return null;
        }
        return resolved.Unwrapped is string s ? s : (resolved.Text ?? resolved.FormatToString(CultureInfo.InvariantCulture));
    }

    private static bool TryCoerceOperand(ResolvedValue operand, out TemporalValue? value)
    {
        if (operand.Unwrapped is TemporalValue temporal)
        {
            value = temporal;
            return true;
        }
        return Mf2Operands.TryGetTemporal(operand, out value);
    }

    private static bool ApplyTimeZone(
        Mf2FunctionContext context, TemporalValue value, string timeZoneText,
        string functionName, out TemporalValue converted)
    {
        converted = value;
        if (string.Equals(timeZoneText, "input", StringComparison.Ordinal))
            return true;
        if (string.Equals(timeZoneText, "UTC", StringComparison.OrdinalIgnoreCase))
        {
            converted = value.ToOffset(TimeSpan.Zero);
            return true;
        }
        if (TryParseOffset(timeZoneText, out var offset))
        {
            converted = value.ToOffset(offset);
            return true;
        }
        try
        {
            var zone = TimeZoneInfo.FindSystemTimeZoneById(timeZoneText);
            converted = value.ToZone(zone);
            return true;
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            context.ReportError(Mf2ErrorType.BadOption,
                $"Option 'timeZone' of :{functionName} has invalid value '{timeZoneText}'; option ignored.");
            return false;
        }
    }

    private static bool TryParseOffset(string text, out TimeSpan offset)
    {
        offset = TimeSpan.Zero;
        // ±HH:mm shape (RFC 3339 numeric offset).
        if (text.Length != 6 || (text[0] != '+' && text[0] != '-') || text[3] != ':')
            return false;
        if (!Parse2Digits(text, 1, out var hours) || !Parse2Digits(text, 4, out var minutes))
            return false;
        if (hours > 14 || minutes > 59)
            return false;
        offset = new TimeSpan(hours, minutes, 0);
        if (text[0] == '-') offset = -offset;
        return true;
    }

    private static bool Parse2Digits(string text, int start, out int value)
    {
        value = 0;
        if (start + 2 > text.Length) return false;
        for (var i = start; i < start + 2; i++)
        {
            var c = text[i];
            if (c < '0' || c > '9') return false;
            value = value * 10 + (c - '0');
        }
        return true;
    }

    private static T ReportBadAnd<T>(Mf2FunctionContext context, string message, T fallback)
    {
        context.ReportError(Mf2ErrorType.BadOption, message);
        return fallback;
    }

    private static string FormatDate(TemporalValue value, TemporalLengthStyle length, string? fields, CultureInfo culture)
    {
        var wall = value.Value.DateTime;
        if (string.Equals(fields, "month-day", StringComparison.Ordinal))
            return wall.ToString("M", culture);
        return length switch
        {
            TemporalLengthStyle.Full => wall.ToString("D", culture),
            TemporalLengthStyle.Long => wall.ToString("D", culture),
            _ => wall.ToString("d", culture),
        };
    }

    private static string FormatTime(TemporalValue value, TemporalPrecision precision, string? hour12Text, CultureInfo culture)
    {
        var wall = value.Value.DateTime;
        if (hour12Text is not null)
        {
            var use12 = string.Equals(hour12Text, "true", StringComparison.OrdinalIgnoreCase);
            var pattern = BuildTimePattern(precision, use12);
            return wall.ToString(pattern, culture);
        }
        var standard = precision switch
        {
            TemporalPrecision.Hour => "t",
            TemporalPrecision.Second => "T",
            TemporalPrecision.FractionalSecond => "T",
            _ => "t",
        };
        var text = wall.ToString(standard, culture);
        if (precision == TemporalPrecision.FractionalSecond && !text.Contains('.'))
            text += "." + wall.Millisecond.ToString("000", CultureInfo.InvariantCulture);
        return text;
    }

    private static string BuildTimePattern(TemporalPrecision precision, bool use12)
    {
        var hour = use12 ? "h" : "H";
        var core = precision switch
        {
            TemporalPrecision.Hour => hour,
            TemporalPrecision.Second => hour + ":mm:ss",
            TemporalPrecision.FractionalSecond => hour + ":mm:ss.fff",
            _ => hour + ":mm",
        };
        return use12 ? core + " tt" : core;
    }

    private static string FormatDateTime(
        TemporalValue value, TemporalLengthStyle length, TemporalPrecision precision,
        string? fields, string? hour12Text, CultureInfo culture)
    {
        if (string.Equals(fields, "time", StringComparison.Ordinal))
            return FormatTime(value, precision, hour12Text, culture);
        var datePart = FormatDate(value, length, fields, culture);
        if (string.Equals(fields, "date", StringComparison.Ordinal))
            return datePart;
        return datePart + " " + FormatTime(value, precision, hour12Text, culture);
    }

    private enum TemporalKind { DateTime, Date, Time }
    private enum TemporalLengthStyle { Full, Long, Medium, Short }
    private enum TemporalPrecision { Hour, Minute, Second, FractionalSecond }
}
