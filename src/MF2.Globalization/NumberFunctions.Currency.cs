using System.Globalization;
using MF2.BuildingBlocks;
using MF2.Formatting;

namespace MF2.Globalization;

internal sealed partial class NumberFunctions
{
    private static readonly Dictionary<string, int> CurrencyFractionDigitsTable = new(StringComparer.Ordinal)
    {
        ["BIF"] = 0, ["CLP"] = 0, ["DJF"] = 0, ["GNF"] = 0, ["ISK"] = 0, ["JPY"] = 0,
        ["KMF"] = 0, ["KRW"] = 0, ["PYG"] = 0, ["RWF"] = 0, ["UGX"] = 0, ["VND"] = 0,
        ["VUV"] = 0, ["XAF"] = 0, ["XOF"] = 0, ["XPF"] = 0,
        ["BHD"] = 3, ["IQD"] = 3, ["JOD"] = 3, ["KWD"] = 3, ["LYD"] = 3, ["OMR"] = 3,
        ["TND"] = 3,
    };

    private static int CurrencyFractionDigits(string currencyCode)
    {
        var upper = currencyCode.ToUpperInvariant();
        return CurrencyFractionDigitsTable.TryGetValue(upper, out var digits) ? digits : 2;
    }

    /// <summary>The <c>:currency</c> function handler.</summary>
    public ResolvedValue Currency(Mf2FunctionContext context, ResolvedValue? operand, IReadOnlyDictionary<string, ResolvedValue> options)
        => FormatCurrencyHandler(context, operand, options);

    private ResolvedValue FormatCurrencyHandler(
        Mf2FunctionContext context, ResolvedValue? operand,
        IReadOnlyDictionary<string, ResolvedValue> options)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(options);
        if (operand is null)
            throw new Mf2FunctionException(Mf2ErrorType.BadOperand, "The :currency function requires an operand.");

        var merged = MergeWithOperandFiltered(operand, options, NumberKind.Currency);

        string? code = null;
        decimal value;
        if (Mf2Operands.TryGetCurrencyAmount(operand, out var operandCurrency))
        {
            code = operandCurrency.Currency;
            value = operandCurrency.Value;
        }
        else if (merged.TryGet("currency", out var currencyOption))
        {
            value = ExtractDecimal(operand, "currency");
            if (currencyOption is null || currencyOption.IsFallback)
            {
                context.ReportError(Mf2ErrorType.BadOption,
                    "The 'currency' option could not be read from an unresolved variable; currency formatting unavailable.");
                return DegradedDecimal(context, value, merged);
            }
            if (!IsWellFormedCurrencyCode(currencyOption.Unwrapped is string s ? s : currencyOption.Text))
            {
                context.ReportError(Mf2ErrorType.BadOption,
                    "The 'currency' option must be a well-formed three-letter currency code (e.g. 'USD').");
                return DegradedDecimal(context, value, merged);
            }
            code = (currencyOption.Unwrapped is string codeText ? codeText : currencyOption.Text)!;
        }
        else
        {
            // A numeric operand with no currency code: Bad Operand (spec:
            // "A numeric operand without a currency option results in a Bad
            // Operand error"). Throwing yields the core fallback value.
            throw new Mf2FunctionException(Mf2ErrorType.BadOperand,
                "The :currency function requires a 'currency' option (or a currency-typed operand).");
        }

        return FormatNumericCore(context, value, merged, NumberKind.Currency, "currency",
            currencyCode: code, unwrappedOverride: value);
    }


    private static ResolvedValue DegradedDecimal(
        Mf2FunctionContext context, decimal value,
        IReadOnlyDictionary<string, ResolvedValue> merged)
        => ResolvedValue.FromText(
            value.ToString("G", context.Locale),
            unwrapped: value,
            options: CreateCurrencyOptions(merged, null));

    private static bool IsWellFormedCurrencyCode(string? code)
    {
        if (code is null || code.Length != 3) return false;
        foreach (var c in code)
        {
            if (!((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z'))) return false;
        }
        return true;
    }

    private static Dictionary<string, ResolvedValue> CreateCurrencyOptions(
        IReadOnlyDictionary<string, ResolvedValue> merged, string? code)
    {
        var carried = new Dictionary<string, ResolvedValue>(StringComparer.Ordinal);
        foreach (var kv in merged)
        {
            if (kv.Key == "currency")
            {
                if (code is not null) carried["currency"] = ResolvedValue.FromText(code);
                continue;
            }
            if (!kv.Value.IsFallback)
                carried[kv.Key] = ResolvedValue.FromText(kv.Value.Text ?? code ?? string.Empty);
        }
        return carried;
    }

    private ResolvedValue FormatCurrencyText(
        Mf2FunctionContext context,
        decimal operandValue,
        decimal selectionValue,
        IReadOnlyDictionary<string, ResolvedValue> merged,
        decimal roundedUnused,
        string currencyCode,
        int minIntegerDigits,
        GroupingKind grouping,
        TrailingZeroKind trailingZero,
        RoundingModeKind roundingMode,
        decimal increment,
        bool hasMinSig,
        bool hasMaxSig,
        int minSigValue,
        int maxSigValue,
        bool useSignificant,
        object? unwrappedOverride)
    {
        var culture = context.Locale;
        var fmt = (NumberFormatInfo)culture.NumberFormat.Clone();
        fmt.CurrencySymbol = CurrencySymbolFor(currencyCode, culture);
        fmt.CurrencyDecimalDigits = 0; // we control fraction digits ourselves

        var fractionDigits = CurrencyFractionDigits(currencyCode);
        // `fractionDigits=auto` is the default value and is NOT a digit-size
        // option; check for it before the digit-size reader (which would
        // otherwise emit bad-option for the valid value "auto").
        if (!string.Equals(merged.GetStringOrNull("fractionDigits"), "auto", StringComparison.Ordinal))
        {
            var hasFracOption = merged.TryGetDigitSize(context, "fractionDigits", out var fracOptionValue);
            if (hasFracOption) fractionDigits = fracOptionValue;
        }

        var minSig = hasMinSig ? minSigValue : 1;
        var maxSig = hasMaxSig ? maxSigValue : 21;
        var effectiveSignificant = useSignificant
            && roundingPriorityAllowsSignificant(merged);

        decimal rounded;
        int minFrac, maxFrac;
        if (effectiveSignificant)
        {
            rounded = NumericFormatting.RoundSignificant(selectionValue, maxSig, roundingMode);
            exponentOf(rounded, out var exp);
            maxFrac = Math.Max(0, maxSig - 1 - exp);
            minFrac = Math.Max(0, minSig - 1 - exp);
        }
        else
        {
            minFrac = maxFrac = fractionDigits;
            rounded = NumericFormatting.RoundToFractionDigits(selectionValue, fractionDigits, roundingMode, increment);
        }

        if (trailingZero == TrailingZeroKind.StripIfInteger && rounded == decimal.Truncate(rounded))
        {
            minFrac = 0;
            maxFrac = 0;
        }

        var digits = effectiveSignificant
            ? NumericFormatting.FormatSignificantPlain(rounded, minSig, maxSig, fmt, minIntegerDigits, grouping)
            : NumericFormatting.FormatPlain(rounded, fmt, minFrac, maxFrac, minIntegerDigits, grouping);

        var text = FormatCurrencySymbolPosition(rounded, digits, fmt, SignDisplayKind.Auto);

        // carried options: the valid ones, with the currency normalized upper-case
        var carried = new Dictionary<string, ResolvedValue>(StringComparer.Ordinal);
        carried["currency"] = ResolvedValue.FromText(currencyCode.ToUpperInvariant());
        foreach (var kv in merged)
        {
            if (kv.Key == "currency") continue;
            if (!kv.Value.IsFallback && kv.Value.Text is not null)
                carried[kv.Key] = ResolvedValue.FromText(kv.Value.Text);
        }

        return ResolvedValue.FromText(
            text,
            directionality: Mf2Directionality.Ltr,
            unwrapped: unwrappedOverride ?? operandValue,
            options: carried,
            matchKey: null,
            betterThanKey: null);
    }

    private static bool roundingPriorityAllowsSignificant(IReadOnlyDictionary<string, ResolvedValue> merged)
    {
        var text = merged.GetStringOrNull("roundingPriority");
        return text is not ("lessPrecision");
    }

    private static void exponentOf(decimal value, out int exponent)
    {
        exponent = Math.Abs(value) == 0m ? 0 : NumericFormatting.FloorLog10(Math.Abs(value));
    }

    private static string CurrencySymbolFor(string currencyCode, CultureInfo culture)
    {
        try
        {
            var region = culture.Name.Length >= 3 ? culture.Name.Substring(culture.Name.Length - 2) : null;
            region = region?.ToUpperInvariant();
            if (region is not null && region.Length == 2 && char.IsLetter(region[0]) && char.IsLetter(region[1]))
            {
                var regionInfo = new RegionInfo(region);
                if (string.Equals(regionInfo.ISOCurrencySymbol, currencyCode, StringComparison.OrdinalIgnoreCase))
                    return regionInfo.CurrencySymbol;
            }
        }
        catch (ArgumentException)
        {
            // fall through to the code itself
        }
        return currencyCode.ToUpperInvariant();
    }

    /// <summary>
    /// Places the currency symbol according to the culture's currency pattern:
    /// sample the BCL pattern with a sentinel; handle sign prefix per
    /// signDisplay (currency signDisplay is not standardized; we honour Auto
    /// pattern negatives only, passing signDisplay through FormatNumericCore's
    /// parsing is skipped for currency in favor of the pattern).
    /// </summary>
    private static string FormatCurrencySymbolPosition(
        decimal rounded, string digits, NumberFormatInfo fmt, SignDisplayKind signDisplay)
    {
        // Sample pattern using the culture's own currency formatting of a
        // distinctive sentinel (987654321.5-style value), then substitute.
        var sampleValue = rounded < 0m ? -987654321m : 987654321m;
        var sample = sampleValue.ToString("C0", fmt);
        var digitsSample = Math.Abs(sampleValue).ToString("N0", fmt);
        var pos = sample.IndexOf(digitsSample, StringComparison.Ordinal);
        if (pos < 0)
            return sampleValue.ToString("C0", fmt);

        var prefix = sample.Substring(0, pos);
        var suffix = sample.Substring(pos + digitsSample.Length);
        _ = signDisplay;

        if (rounded < 0m)
        {
            // prefix from the negative sample already carries the negative sign
            // placement (or the suffix does); if the pattern is like "-$n" the
            // prefix holds "-"+symbol; if "n €-" the suffix holds it.
            return prefix + digits + suffix;
        }
        return prefix + digits + suffix;
    }
}
