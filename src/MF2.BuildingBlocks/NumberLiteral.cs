using System.Globalization;
using MF2.Formatting;

namespace MF2.BuildingBlocks;

/// <summary>
/// Strict parsing for the MF2 <c>number-literal</c> production:
/// <c>["-"] ("0" / ("1"-"9" *DIGIT)) ["." 1*DIGIT] [eE ["-"/"+"] 1*DIGIT]</c>.
/// This is the grammar the <c>:number</c>/<c>:integer</c> functions require of
/// literal operands (unquoted <c>00</c> is a valid MF2 literal but not a valid
/// number literal, and must produce a <c>bad-operand</c> error).
/// Validation is allocation-free; parsing delegates to the invariant parser
/// once the shape is known good.
/// </summary>
public static class Mf2NumberLiteral
{
    /// <summary>True when <paramref name="text"/> matches <c>number-literal</c> exactly.</summary>
    public static bool IsValid(ReadOnlySpan<char> text)
    {
        var i = 0;
        if (i < text.Length && text[i] == '-') i++;
        if (i >= text.Length) return false;

        // Integer part: "0" alone, or [1-9][0-9]*
        if (text[i] == '0')
        {
            i++;
        }
        else if (text[i] >= '1' && text[i] <= '9')
        {
            i++;
            while (i < text.Length && IsDigit(text[i])) i++;
        }
        else
        {
            return false;
        }

        // Optional fraction: "." 1*DIGIT
        if (i < text.Length && text[i] == '.')
        {
            i++;
            var start = i;
            while (i < text.Length && IsDigit(text[i])) i++;
            if (i == start) return false;
        }

        // Optional exponent: [eE] ["-"/"+"] 1*DIGIT
        if (i < text.Length && (text[i] == 'e' || text[i] == 'E'))
        {
            i++;
            if (i < text.Length && (text[i] == '-' || text[i] == '+')) i++;
            var start = i;
            while (i < text.Length && IsDigit(text[i])) i++;
            if (i == start) return false;
        }

        return i == text.Length;
    }

    /// <summary>True when <paramref name="text"/> matches <c>number-literal</c> exactly.</summary>
    public static bool IsValid(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return IsValid(text.AsSpan());
    }

    /// <summary>
    /// Parses a valid number literal as a <see cref="decimal"/> (exact for the
    /// overwhelming majority of message operands). Returns false for invalid
    /// shapes and for magnitudes outside <see cref="decimal"/> range; use
    /// <see cref="TryParseDouble(string, out double)"/> as a fallback there.
    /// </summary>
    public static bool TryParseDecimal(ReadOnlySpan<char> text, out decimal value)
    {
        value = 0m;
        if (!IsValid(text)) return false;
        // Shape is proven; the invariant parser only has to provide range checks.
        return decimal.TryParse(
            text.ToString(),
            NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent,
            CultureInfo.InvariantCulture,
            out value);
    }

    /// <summary>Parses a valid number literal as a <see cref="decimal"/>.</summary>
    public static bool TryParseDecimal(string text, out decimal value)
    {
        ArgumentNullException.ThrowIfNull(text);
        return TryParseDecimal(text.AsSpan(), out value);
    }

    /// <summary>Parses a valid number literal as a <see cref="double"/> (finite results only).</summary>
    public static bool TryParseDouble(ReadOnlySpan<char> text, out double value)
    {
        value = 0d;
        if (!IsValid(text)) return false;
        if (!double.TryParse(
                text.ToString(),
                NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent,
                CultureInfo.InvariantCulture,
                out value))
            return false;
        return !double.IsNaN(value) && !double.IsInfinity(value);
    }

    /// <summary>Parses a valid number literal as a <see cref="double"/> (finite results only).</summary>
    public static bool TryParseDouble(string text, out double value)
    {
        ArgumentNullException.ThrowIfNull(text);
        return TryParseDouble(text.AsSpan(), out value);
    }

    private static bool IsDigit(char c) => c >= '0' && c <= '9';
}

/// <summary>
/// The <c>digit-size-option</c> production: <c>"0" / ("1"-"9" [DIGIT])</c> —
/// a small non-negative integer (0–99) written without leading zeros.
/// </summary>
public static class Mf2DigitSize
{
    /// <summary>True when <paramref name="text"/> matches <c>digit-size-option</c>.</summary>
    public static bool IsValid(ReadOnlySpan<char> text)
    {
        if (text.Length == 1) return IsDigit(text[0]);
        if (text.Length == 2) return text[0] >= '1' && text[0] <= '9' && IsDigit(text[1]);
        return false;
    }

    /// <summary>True when <paramref name="text"/> matches <c>digit-size-option</c>.</summary>
    public static bool IsValid(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return IsValid(text.AsSpan());
    }

    /// <summary>
    /// Reads a digit-size value from a resolved option value: numeric values in
    /// [0, 99] are accepted directly; string values must match the
    /// <c>digit-size-option</c> production exactly (so <c>"02"</c> and
    /// <c>"foo"</c> are rejected, as the spec requires).
    /// </summary>
    public static bool TryParseValue(ResolvedValue? value, out int result)
    {
        result = 0;
        if (value is null || value.IsFallback) return false;

        if (Mf2Operands.TryGetDecimal(value, out var number)
            && number == decimal.Truncate(number)
            && number >= 0m && number <= 99m)
        {
            result = (int)number;
            return true;
        }

        var text = value.Text;
        if (text is not null && IsValid(text.AsSpan()))
        {
            result = text.Length == 1 ? text[0] - '0' : (text[0] - '0') * 10 + (text[1] - '0');
            return true;
        }

        return false;
    }

    private static bool IsDigit(char c) => c >= '0' && c <= '9';
}
