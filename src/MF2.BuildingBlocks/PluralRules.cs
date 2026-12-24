using System.Globalization;

namespace MF2.BuildingBlocks;

/// <summary>
/// The CLDR plural-rule selector operands (n, i, v, w, f, t) for a numeric
/// value, computed from the value together with the number of fraction digits
/// that will be visible in its formatted representation. This is spec
/// machinery (the operands the MF2 number functions select on); the CLDR
/// rule *definitions* themselves are deliberately not shipped in this repo —
/// see <see cref="IMf2PluralRules"/>.
/// </summary>
public readonly record struct Mf2PluralOperands(decimal N, decimal I, int V, int W, decimal F, decimal T)
{
    /// <summary>Operands for a value using its natural decimal scale as the visible fraction digits.</summary>
    public static Mf2PluralOperands FromDecimal(decimal value)
    {
        var scale = (decimal.GetBits(value)[3] >> 16) & 31;
        return FromDecimal(value, scale);
    }

    /// <summary>Operands for a value with <paramref name="fractionDigitsShown"/> visible fraction digits.</summary>
    public static Mf2PluralOperands FromDecimal(decimal value, int fractionDigitsShown)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(fractionDigitsShown);

        var n = Math.Abs(value);
        var i = decimal.Truncate(n);

        var scale = 1m;
        for (var k = 0; k < fractionDigitsShown; k++) scale *= 10m;

        var f = decimal.Truncate((n - i) * scale);
        var t = f;
        var trailingZeros = 0;
        while (trailingZeros < fractionDigitsShown && t != 0m && t % 10m == 0m)
        {
            t /= 10m;
            trailingZeros++;
        }
        var w = f == 0m ? 0 : fractionDigitsShown - trailingZeros;

        return new Mf2PluralOperands(n, i, fractionDigitsShown, w, f, t);
    }

    /// <summary>
    /// The canonical CLDR operand string for these operands (<c>"123.45"</c>,
    /// <c>"1.0"</c>, <c>"0.05"</c>, <c>"42"</c>): providers whose API is
    /// string- or span-based select from this form, which preserves the
    /// visible fraction digits (<see cref="V"/>) exactly.
    /// </summary>
    public string ToOperandString()
    {
        var integer = I.ToString("0", CultureInfo.InvariantCulture);
        if (V == 0)
            return integer;
        var fraction = F.ToString("0", CultureInfo.InvariantCulture).PadLeft(V, '0');
        return integer + "." + fraction;
    }
}

/// <summary>
/// Locale plural/ordinal category selection (the spec's <i>rule selection</i>).
/// Implementations are bound to one culture. MF2 does not ship CLDR rule
/// definitions: the ready-made implementations live in the globalization
/// packages, backed by NuGet plural-rule libraries —
/// <c>AlrevPluralRules</c> (MF2.Globalization, all TFMs) and
/// <c>MeziantouPluralRules</c> (MF2.Globalization.Meziantou, net10.0+).
/// </summary>
public interface IMf2PluralRules
{
    /// <summary>The culture these rules apply to.</summary>
    CultureInfo Culture { get; }

    /// <summary>Selects the cardinal category (<c>zero|one|two|few|many|other</c>) for the operands.</summary>
    string SelectCardinal(Mf2PluralOperands operands);

    /// <summary>Selects the ordinal category (<c>zero|one|two|few|many|other</c>) for the operands.</summary>
    string SelectOrdinal(Mf2PluralOperands operands);
}
