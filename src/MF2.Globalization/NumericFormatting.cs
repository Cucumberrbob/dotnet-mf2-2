using System.Globalization;
using System.Text;

namespace MF2.Globalization;

/// <summary>
/// Decimal rounding/formatting primitives shared by the numeric function
/// handlers: MF2 rounding modes/increments, significant-digit rounding,
/// grouping control (including <c>min2</c>), minimum integer digits, and
/// trailing-zero trimming — the parts <see cref="NumberFormatInfo"/> cannot
/// express on its own.
/// </summary>
internal static class NumericFormatting
{
    internal static decimal Pow10(int exponent)
    {
        if (exponent > 28) exponent = 28;
        if (exponent < -28) exponent = -28;
        var result = 1m;
        if (exponent >= 0)
        {
            for (var i = 0; i < exponent; i++) result *= 10m;
        }
        else
        {
            for (var i = 0; i < -exponent; i++) result /= 10m;
        }
        return result;
    }

    /// <summary>Rounds a scaled value (already multiplied by the scale factor) to an integer by mode.</summary>
    internal static decimal RoundIntegerByMode(decimal scaled, RoundingModeKind mode)
    {
        switch (mode)
        {
            case RoundingModeKind.Ceil: return decimal.Ceiling(scaled);
            case RoundingModeKind.Floor: return decimal.Floor(scaled);
            case RoundingModeKind.Trunc: return decimal.Truncate(scaled);
            case RoundingModeKind.Expand:
                return scaled > 0 ? decimal.Ceiling(scaled) : decimal.Floor(scaled);
        }

        // Half modes: compare the fractional part against 1/2 exactly (decimal arithmetic is exact here).
        var truncated = decimal.Truncate(scaled);
        var diff = scaled - truncated; // in (-1, 1), sign follows scaled
        if (diff == 0m) return truncated;
        var absDiff = Math.Abs(diff);
        if (absDiff < 0.5m) return truncated;
        var sign = scaled > 0 ? 1m : -1m;
        if (absDiff > 0.5m) return truncated + sign;

        // Exact tie.
        return mode switch
        {
            RoundingModeKind.HalfExpand => truncated + sign,
            RoundingModeKind.HalfTrunc => truncated,
            RoundingModeKind.HalfEven => truncated % 2m == 0m ? truncated : truncated + sign,
            RoundingModeKind.HalfCeil => scaled > 0 ? truncated + 1m : truncated,
            RoundingModeKind.HalfFloor => scaled > 0 ? truncated : truncated - 1m,
            _ => truncated + sign,
        };
    }

    /// <summary>Rounds to <paramref name="fractionDigits"/> fraction digits (and optionally to an increment).</summary>
    internal static decimal RoundToFractionDigits(decimal value, int fractionDigits, RoundingModeKind mode, decimal increment)
    {
        if (increment != 1m)
        {
            var steps = RoundIntegerByMode(value / increment, mode);
            value = steps * increment;
            // A value snapped to an increment multiple needs no fraction rounding
            // beyond what the increment already implies; still respect tiny digit counts.
            if (fractionDigits >= 28) return value;
        }
        else if (fractionDigits >= 28)
        {
            return value;
        }

        var scale = Pow10(fractionDigits);
        return RoundIntegerByMode(value * scale, mode) / scale;
    }

    /// <summary>Rounds to <paramref name="maxSignificantDigits"/> significant digits.</summary>
    internal static decimal RoundSignificant(decimal value, int maxSignificantDigits, RoundingModeKind mode)
    {
        if (value == 0m || maxSignificantDigits <= 0) return value;
        if (maxSignificantDigits > 28) maxSignificantDigits = 28;

        var exponent = FloorLog10(Math.Abs(value));
        var shift = maxSignificantDigits - 1 - exponent;
        if (shift >= 0)
        {
            if (shift > 28) return value;
            var scale = Pow10(shift);
            return RoundIntegerByMode(value * scale, mode) / scale;
        }
        var divisor = Pow10(-shift);
        return RoundIntegerByMode(value / divisor, mode) * divisor;
    }

    internal static int FloorLog10(decimal absoluteValue)
    {
        var exponent = 0;
        var t = absoluteValue;
        while (t >= 10m) { t /= 10m; exponent++; }
        while (t < 1m && t != 0m) { t *= 10m; exponent--; }
        return exponent;
    }

    /// <summary>
    /// Formats |value| with the culture's separators: exactly
    /// <paramref name="maxFractionDigits"/> fraction digits are produced then
    /// trailing zeros are trimmed down to <paramref name="minimumFractionDigits"/>,
    /// grouping follows <paramref name="grouping"/>, and the integer part is
    /// zero-padded to <paramref name="minimumIntegerDigits"/> (then re-grouped).
    /// Returns the unsigned text; callers add the sign (per signDisplay).
    /// </summary>
    internal static string FormatPlain(
        decimal value, NumberFormatInfo sourceFormat,
        int minFractionDigits, int maxFractionDigits,
        int minimumIntegerDigits, GroupingKind grouping)
    {
        var clone = (NumberFormatInfo)sourceFormat.Clone();
        clone.NumberDecimalDigits = maxFractionDigits;
        clone.NumberGroupSizes = ResolveGroupSizes(sourceFormat.NumberGroupSizes, grouping, CountIntegerDigits(value));

        var text = Math.Abs(value).ToString("N" + maxFractionDigits.ToString(CultureInfo.InvariantCulture), clone);
        text = TrimFractionZeros(text, clone.NumberDecimalSeparator, minFractionDigits);

        var decimalSeparator = clone.NumberDecimalSeparator;
        var split = decimalSeparator.Length == 0 ? -1 : text.IndexOf(decimalSeparator, StringComparison.Ordinal);
        var intPart = split < 0 ? text : text.Substring(0, split);
        var fracPart = split < 0 ? string.Empty : text.Substring(split);

        var digits = clone.NumberGroupSeparator.Length == 0
            ? intPart
            : intPart.Replace(clone.NumberGroupSeparator, string.Empty);
        if (digits.Length < minimumIntegerDigits)
            digits = digits.PadLeft(minimumIntegerDigits, '0');

        return Regroup(digits, clone.NumberGroupSizes, clone.NumberGroupSeparator) + fracPart;
    }

    /// <summary>Formats a value rounded to significant digits, padding with zeros to <paramref name="minSignificantDigits"/>.</summary>
    internal static string FormatSignificantPlain(
        decimal rounded, int minSignificantDigits, int maxSignificantDigits,
        NumberFormatInfo fmt, int minimumIntegerDigits, GroupingKind grouping)
    {
        if (rounded == 0m)
        {
            var fraction = Math.Max(0, minSignificantDigits - 1);
            return FormatPlain(0m, fmt, fraction, fraction, minimumIntegerDigits, grouping);
        }

        var exponent = FloorLog10(Math.Abs(rounded));
        var fractionDigits = Math.Max(0, maxSignificantDigits - 1 - exponent);
        var text = FormatPlain(rounded, fmt, 0, fractionDigits, minimumIntegerDigits, grouping);

        // Count significant digits (group/decimal separators and leading zeros excluded).
        var digitsOnly = text
            .Replace(fmt.NumberGroupSeparator, string.Empty)
            .Replace(fmt.NumberDecimalSeparator, string.Empty)
            .TrimStart('0');
        var significant = digitsOnly.Length;
        if (significant < minSignificantDigits)
        {
            var pad = new string('0', minSignificantDigits - significant);
            text = text.IndexOf(fmt.NumberDecimalSeparator, StringComparison.Ordinal) < 0
                ? text + fmt.NumberDecimalSeparator + pad
                : text + pad;
        }
        return text;
    }

    internal static string TrimFractionZeros(string formatted, string decimalSeparator, int minFractionDigits)
    {
        if (decimalSeparator.Length == 0) return formatted;
        var split = formatted.LastIndexOf(decimalSeparator, StringComparison.Ordinal);
        if (split < 0) return formatted;

        var intPart = formatted.Substring(0, split);
        var fraction = formatted.Substring(split + decimalSeparator.Length);
        while (fraction.Length > minFractionDigits && fraction.EndsWith("0", StringComparison.Ordinal))
            fraction = fraction.Substring(0, fraction.Length - 1);

        return fraction.Length == 0 ? intPart : intPart + decimalSeparator + fraction;
    }

    internal static int CountFractionDigits(string formatted, string decimalSeparator)
    {
        if (decimalSeparator.Length == 0) return 0;
        var split = formatted.LastIndexOf(decimalSeparator, StringComparison.Ordinal);
        if (split < 0) return 0;
        var count = 0;
        for (var i = split + decimalSeparator.Length; i < formatted.Length; i++)
        {
            if (char.IsDigit(formatted[i])) count++;
        }
        return count;
    }

    /// <summary>The culture-neutral plain form (invariant decimal point, no grouping) of a formatted absolute number.</summary>
    internal static string ToPlainInvariant(string formatted, NumberFormatInfo fmt)
    {
        var sb = new StringBuilder(formatted.Length);
        var i = 0;
        while (i < formatted.Length)
        {
            if (fmt.NumberDecimalSeparator.Length > 0
                && i + fmt.NumberDecimalSeparator.Length <= formatted.Length
                && string.CompareOrdinal(formatted, i, fmt.NumberDecimalSeparator, 0, fmt.NumberDecimalSeparator.Length) == 0)
            {
                sb.Append('.');
                i += fmt.NumberDecimalSeparator.Length;
            }
            else if (fmt.NumberGroupSeparator.Length > 0
                && i + fmt.NumberGroupSeparator.Length <= formatted.Length
                && string.CompareOrdinal(formatted, i, fmt.NumberGroupSeparator, 0, fmt.NumberGroupSeparator.Length) == 0)
            {
                i += fmt.NumberGroupSeparator.Length;
            }
            else
            {
                sb.Append(formatted[i]);
                i++;
            }
        }
        return sb.ToString();
    }

    internal static string SignPrefix(decimal value, SignDisplayKind signDisplay, NumberFormatInfo fmt)
    {
        if (value < 0m)
            return signDisplay == SignDisplayKind.Never ? string.Empty : NegativeSign(fmt);
        if (value > 0m)
            return signDisplay is SignDisplayKind.Always or SignDisplayKind.ExceptZero ? PositiveSign(fmt) : string.Empty;
        return signDisplay == SignDisplayKind.Always ? PositiveSign(fmt) : string.Empty;
    }

    internal static string PositiveSign(NumberFormatInfo fmt)
        => fmt.PositiveSign.Length > 0 ? fmt.PositiveSign : "+";

    internal static string NegativeSign(NumberFormatInfo fmt)
        => fmt.NegativeSign.Length > 0 ? fmt.NegativeSign : "-";

    internal static int[] ResolveGroupSizes(int[]? template, GroupingKind grouping, int integerDigits)
    {
        var sizes = template is { Length: > 0 } ? template : new[] { 3 };
        var hasGrouping = false;
        foreach (var s in sizes)
        {
            if (s > 0) { hasGrouping = true; break; }
        }
        return grouping switch
        {
            GroupingKind.Never => [0],
            GroupingKind.Always => hasGrouping ? sizes : [3],
            GroupingKind.Min2 => integerDigits >= 2 && hasGrouping ? sizes : [0],
            _ => sizes,
        };
    }

    internal static string Regroup(string digits, int[] sizes, string separator)
    {
        if (sizes.Length == 0 || separator.Length == 0 || (sizes.Length == 1 && sizes[0] == 0))
            return digits;

        var parts = new List<string>();
        var end = digits.Length;
        var index = 0;
        while (end > 0)
        {
            var size = sizes[Math.Min(index, sizes.Length - 1)];
            if (size <= 0)
            {
                parts.Add(digits.Substring(0, end));
                end = 0;
                break;
            }
            var start = Math.Max(0, end - size);
            parts.Add(digits.Substring(start, end - start));
            end = start;
            index++;
        }
        parts.Reverse();
        return string.Join(separator, parts);
    }

    internal static int CountIntegerDigits(decimal value)
    {
        var t = decimal.Truncate(Math.Abs(value));
        if (t == 0m) return 1;
        var digits = 0;
        while (t >= 1m)
        {
            t /= 10m;
            digits++;
        }
        return digits;
    }
}
