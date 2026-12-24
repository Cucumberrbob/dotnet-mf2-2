using System.Globalization;
using System.Text;
using System.Numerics;
using MF2.Formatting;

namespace MF2.BuildingBlocks;

/// <summary>Shared NFC helper: name/key equality in MF2 is canonical-equivalence equality.</summary>
internal static class Mf2Normalization
{
    internal static string Nfc(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        try { return value.Normalize(NormalizationForm.FormC); }
        catch (ArgumentException) { return value; } // unpaired surrogates etc.: compare verbatim
    }
}

/// <summary>
/// Operand coercion helpers for function handlers: unwrap a resolved operand
/// into the primitive shapes functions require (decimal, string, temporal,
/// currency/unit amounts), following the spec's _numeric operand_ rules —
/// numeric primitives and strict number-literal strings are accepted,
/// everything else is a <c>bad-operand</c> for the handler to raise.
/// </summary>
public static class Mf2Operands
{
    /// <summary>
    /// Tries to read the operand as a <see cref="decimal"/>: numeric primitives
    /// convert directly; strings must match the MF2 <c>number-literal</c>
    /// production exactly (so <c>"4.2"</c> works and <c>"04.2"</c>/<c>"foo"</c>
    /// are bad operands).
    /// </summary>
    public static bool TryGetDecimal(ResolvedValue? operand, out decimal value)
    {
        value = 0m;
        if (operand is null || operand.IsFallback) return false;

        switch (operand.Unwrapped)
        {
            case decimal d: value = d; return true;
            case double db: return TryFromDouble(db, out value);
            case float f: return TryFromDouble(f, out value);
            case sbyte or byte or short or ushort or int or uint or long or ulong:
                try { value = Convert.ToDecimal(operand.Unwrapped, CultureInfo.InvariantCulture); return true; }
                catch (OverflowException) { return false; }
            case BigInteger big:
                try { value = (decimal)big; return true; }
                catch (OverflowException) { return false; }
            case string s:
                return Mf2NumberLiteral.TryParseDecimal(s, out value);
            case char c:
                return Mf2NumberLiteral.TryParseDecimal(c.ToString(), out value);
            case null:
                return operand.Text is not null && Mf2NumberLiteral.TryParseDecimal(operand.Text, out value);
            default:
                return false;
        }
    }

    /// <summary>Tries to read the operand as an integral <see cref="long"/>.</summary>
    public static bool TryGetInt64(ResolvedValue? operand, out long value)
    {
        value = 0;
        if (!TryGetDecimal(operand, out var number)) return false;
        if (number != decimal.Truncate(number) || number < long.MinValue || number > long.MaxValue) return false;
        value = (long)number;
        return true;
    }

    /// <summary>
    /// Tries to read the operand as a string: string operands pass through
    /// verbatim; anything else is rendered with <paramref name="culture"/>
    /// (the <c>:string</c> function's conversion rule).
    /// </summary>
    public static bool TryGetString(ResolvedValue? operand, CultureInfo culture, out string value)
    {
        ArgumentNullException.ThrowIfNull(culture);
        value = string.Empty;
        if (operand is null || operand.IsFallback) return false;
        if (operand.Unwrapped is string s)
        {
            value = s;
            return true;
        }
        value = operand.FormatToString(culture);
        return true;
    }

    /// <summary>Tries to read the operand as a currency amount (see <see cref="Mf2CurrencyAmount"/>).</summary>
    public static bool TryGetCurrencyAmount(ResolvedValue? operand, out Mf2CurrencyAmount amount)
    {
        amount = default;
        if (operand is null || operand.IsFallback) return false;
        if (operand.Unwrapped is Mf2CurrencyAmount currency)
        {
            amount = currency;
            return true;
        }
        return false;
    }

    /// <summary>Tries to read the operand as a unit amount (see <see cref="Mf2UnitAmount"/>).</summary>
    public static bool TryGetUnitAmount(ResolvedValue? operand, out Mf2UnitAmount amount)
    {
        amount = default;
        if (operand is null || operand.IsFallback) return false;
        if (operand.Unwrapped is Mf2UnitAmount unit)
        {
            amount = unit;
            return true;
        }
        return false;
    }

    /// <summary>Tries to read the operand as a temporal value (dates, times, datetimes).</summary>
    public static bool TryGetTemporal(ResolvedValue? operand, out TemporalValue? value)
        => TemporalValue.TryFromOperand(operand, out value);

    private static bool TryFromDouble(double value, out decimal result)
    {
        result = 0m;
        if (double.IsNaN(value) || double.IsInfinity(value)) return false;
        try { result = Convert.ToDecimal(value); return true; }
        catch (OverflowException) { return false; }
    }
}

/// <summary>A numeric amount with a Unicode currency code (e.g. <c>USD</c>), for <c>:currency</c> operands.</summary>
public readonly record struct Mf2CurrencyAmount(decimal Value, string Currency)
{
    /// <summary>Creates an amount, validating and upper-casing the currency code.</summary>
    public static Mf2CurrencyAmount Create(decimal value, string currency)
    {
        ArgumentNullException.ThrowIfNull(currency);
        if (!IsWellFormedCurrencyCode(currency.AsSpan()))
            throw new ArgumentException("A currency code must be exactly three ASCII letters.", nameof(currency));
        return new Mf2CurrencyAmount(value, currency.ToUpperInvariant());
    }

    /// <summary>True for a Unicode Currency Identifier: exactly three ASCII letters.</summary>
    public static bool IsWellFormedCurrencyCode(ReadOnlySpan<char> code)
    {
        if (code.Length != 3) return false;
        foreach (var c in code)
        {
            if (!((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z'))) return false;
        }
        return true;
    }
}

/// <summary>A numeric amount with a Unicode unit identifier (e.g. <c>kilometer-per-hour</c>), for <c>:unit</c> operands.</summary>
public readonly record struct Mf2UnitAmount(decimal Value, string Unit)
{
    /// <summary>Creates an amount, validating the unit identifier is non-empty.</summary>
    public static Mf2UnitAmount Create(decimal value, string unit)
    {
        ArgumentNullException.ThrowIfNull(unit);
        ArgumentException.ThrowIfNullOrEmpty(unit, nameof(unit));
        return new Mf2UnitAmount(value, unit);
    }
}
