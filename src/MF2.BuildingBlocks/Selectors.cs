using System.Globalization;

namespace MF2.BuildingBlocks;

/// <summary>
/// The Match/BetterThan operations of a resolved selector value, ready to pass
/// to <c>ResolvedValue.FromText(..., matchKey: selector.Match, betterThanKey: selector.BetterThan)</c>.
/// Keys arrive NFC-normalized by the formatter.
/// </summary>
public readonly record struct Mf2Selector(Func<string, bool> Match, Func<string, string, bool> BetterThan);

/// <summary>Number selection mode (the <c>select</c> option of the number functions).</summary>
public enum Mf2NumberSelectMode
{
    /// <summary>Exact numeric keys, then the CLDR cardinal category.</summary>
    Plural,
    /// <summary>Exact numeric keys, then the CLDR ordinal category.</summary>
    Ordinal,
    /// <summary>Only exact numeric keys match.</summary>
    Exact,
}

/// <summary>Selector factories implementing the spec's <c>:string</c> and numeric selection operations.</summary>
public static class Mf2Selectors
{
    private static readonly string[] Keywords = ["zero", "one", "two", "few", "many", "other"];

    /// <summary>The <c>:string</c> selector: exact (NFC-insensitive) string equality; no key is better than another.</summary>
    public static Mf2Selector ForString(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var compare = Mf2Normalization.Nfc(value);
        return new Mf2Selector(
            Match: key => string.Equals(compare, Mf2Normalization.Nfc(key), StringComparison.Ordinal),
            BetterThan: static (_, _) => false);
    }

    /// <summary>
    /// The numeric selector for a resolved number: exact numeric keys match
    /// code-point-for-code-point against <see cref="SerializeExact(decimal)"/>;
    /// keyword keys match the selected CLDR category (unless mode is
    /// <see cref="Mf2NumberSelectMode.Exact"/>); anything else is a bad variant
    /// key (reported once via <paramref name="onBadVariantKey"/> when supplied).
    /// </summary>
    public static Mf2Selector ForNumber(
        decimal value,
        Mf2NumberSelectMode mode,
        Mf2PluralOperands operands,
        IMf2PluralRules? pluralRules,
        Action<string>? onBadVariantKey = null)
        => ForNumber(value, mode, operands, pluralRules, SerializeExact(value), onBadVariantKey);

    /// <summary>As <see cref="ForNumber(decimal, Mf2NumberSelectMode, Mf2PluralOperands, IMf2PluralRules, Action{string})"/>
    /// with an explicit exact-match serialization (for values whose options make
    /// the serialization implementation-defined, per spec).</summary>
    public static Mf2Selector ForNumber(
        decimal value,
        Mf2NumberSelectMode mode,
        Mf2PluralOperands operands,
        IMf2PluralRules? pluralRules,
        string exactRepresentation,
        Action<string>? onBadVariantKey = null)
    {
        ArgumentNullException.ThrowIfNull(exactRepresentation);
        _ = value;

        string? keyword = null;
        if (mode != Mf2NumberSelectMode.Exact && pluralRules is not null)
        {
            keyword = mode == Mf2NumberSelectMode.Ordinal
                ? pluralRules.SelectOrdinal(operands)
                : pluralRules.SelectCardinal(operands);
        }

        var badKeyReported = false;
        return new Mf2Selector(
            Match: key =>
            {
                if (Mf2NumberLiteral.IsValid(key.AsSpan()))
                    return string.Equals(key, exactRepresentation, StringComparison.Ordinal);

                if (Keywords.Contains(key))
                    return keyword is not null && string.Equals(key, keyword, StringComparison.Ordinal);

                if (onBadVariantKey is not null && !badKeyReported)
                {
                    badKeyReported = true;
                    onBadVariantKey(key);
                }
                return false;
            },
            BetterThan: static (k1, k2) =>
                Mf2NumberLiteral.IsValid(k1.AsSpan()) && !Mf2NumberLiteral.IsValid(k2.AsSpan()));
    }

    /// <summary>
    /// The exact-match serialization of a numeric value: plain decimal digits
    /// with no leading zeros (the spec's <c>integer</c> serialization for
    /// integral values; fixed-point invariant form otherwise).
    /// </summary>
    public static string SerializeExact(decimal value)
    {
        if (value == decimal.Truncate(value))
            return value.ToString("0", CultureInfo.InvariantCulture);
        return value.ToString(CultureInfo.InvariantCulture);
    }
}
