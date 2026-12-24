using System.Globalization;
using MF2.BuildingBlocks;
using MF2.Formatting;

namespace MF2.Globalization;

internal enum NumberKind
{
    Number,
    Integer,
    Percent,
    Currency,
}

/// <summary>
/// The .NET-backed numeric function family (<c>:number</c>, <c>:integer</c>,
/// <c>:percent</c>, <c>:offset</c>, <c>:currency</c>). Operand parsing and
/// digit-size/select semantics come from MF2.BuildingBlocks; rendering uses
/// <see cref="CultureInfo.NumberFormat"/>; selection uses CLDR plural rules.
/// </summary>
internal sealed partial class NumberFunctions
{
    private readonly Mf2GlobalizationOptions _options;

    internal NumberFunctions(Mf2GlobalizationOptions options) => _options = options;

    /// <summary>The <c>:number</c> function handler.</summary>
    public ResolvedValue Number(Mf2FunctionContext context, ResolvedValue? operand, IReadOnlyDictionary<string, ResolvedValue> options)
        => FormatNumericHandler(context, operand, options, NumberKind.Number, "number");

    /// <summary>The <c>:integer</c> function handler.</summary>
    public ResolvedValue Integer(Mf2FunctionContext context, ResolvedValue? operand, IReadOnlyDictionary<string, ResolvedValue> options)
        => FormatNumericHandler(context, operand, options, NumberKind.Integer, "integer");

    /// <summary>The <c>:percent</c> function handler.</summary>
    public ResolvedValue Percent(Mf2FunctionContext context, ResolvedValue? operand, IReadOnlyDictionary<string, ResolvedValue> options)
        => FormatNumericHandler(context, operand, options, NumberKind.Percent, "percent");

    /// <summary>The <c>:offset</c> function handler (exactly one of <c>add</c>/<c>subtract</c>).</summary>
    public ResolvedValue Offset(Mf2FunctionContext context, ResolvedValue? operand, IReadOnlyDictionary<string, ResolvedValue> options)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(options);
        if (operand is null)
            throw new Mf2FunctionException(Mf2ErrorType.BadOperand, "The :offset function requires an operand.");

        var value = ExtractDecimal(operand, "offset");
        var merged = MergeWithOperandFiltered(operand, options, NumberKind.Number);

        var hasAdd = merged.TryGet("add", out var addValue);
        var hasSubtract = merged.TryGet("subtract", out var subtractValue);
        if (hasAdd == hasSubtract)
            throw new Mf2FunctionException(Mf2ErrorType.BadOption,
                "The :offset function requires exactly one of the 'add' and 'subtract' options.");

        var amountValue = hasAdd ? addValue : subtractValue;
        if (!Mf2DigitSize.TryParseValue(amountValue, out var amount))
            throw new Mf2FunctionException(Mf2ErrorType.BadOption,
                "The :offset 'add'/'subtract' option must be a digit-size option (0-99).");

        var effective = hasAdd ? value + amount : value - amount;

        // Format/select the effective value like :number, without the offset option itself.
        var subOptions = new Dictionary<string, ResolvedValue>(StringComparer.Ordinal);
        foreach (var kv in merged)
        {
            if (!string.Equals(kv.Key, "add", StringComparison.Ordinal)
                && !string.Equals(kv.Key, "subtract", StringComparison.Ordinal))
                subOptions[kv.Key] = kv.Value;
        }

        return FormatNumericCore(context, effective, subOptions, NumberKind.Number, "offset",
            currencyCode: null, unwrappedOverride: effective);
    }

    private ResolvedValue FormatNumericHandler(
        Mf2FunctionContext context, ResolvedValue? operand,
        IReadOnlyDictionary<string, ResolvedValue> options, NumberKind kind, string functionName)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(options);
        if (operand is null)
            throw new Mf2FunctionException(Mf2ErrorType.BadOperand,
                $"The :{functionName} function requires an operand.");

        if (kind == NumberKind.Currency)
            return FormatCurrencyHandler(context, operand, options);

        var value = ExtractDecimal(operand, functionName);
        var merged = MergeWithOperandFiltered(operand, options, kind);
        var unwrapped = kind == NumberKind.Integer ? (object?)null : value;
        return FormatNumericCore(context, value, merged, kind, functionName,
            currencyCode: null, unwrappedOverride: unwrapped);
    }

    private decimal ExtractDecimal(ResolvedValue operand, string functionName)
    {
        if (Mf2Operands.TryGetDecimal(operand, out var value))
            return value;

        if (!_options.StrictNumberLiterals
            && operand.Unwrapped is string text
            && decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var lenient))
            return lenient;

        throw new Mf2FunctionException(Mf2ErrorType.BadOperand,
            $"The :{functionName} function requires a numeric operand.");
    }

    /// <summary>
    /// Merges operand-carried options under expression options, discarding the
    /// operand-carried names the spec says each function must ignore.
    /// </summary>
    private static IReadOnlyDictionary<string, ResolvedValue> MergeWithOperandFiltered(
        ResolvedValue? operand, IReadOnlyDictionary<string, ResolvedValue> options, NumberKind kind)
    {
        if (operand is null || operand.Options.Count == 0)
            return options;

        HashSet<string>? discard = kind switch
        {
            NumberKind.Integer => new HashSet<string>(StringComparer.Ordinal)
                { "minimumFractionDigits", "maximumFractionDigits", "minimumSignificantDigits" },
            NumberKind.Percent => new HashSet<string>(StringComparer.Ordinal)
                { "minimumIntegerDigits", "roundingIncrement", "select" },
            _ => null,
        };

        var merged = new Dictionary<string, ResolvedValue>(StringComparer.Ordinal);
        foreach (var kv in operand.Options)
        {
            if (discard is null || !discard.Contains(kv.Key))
                merged[kv.Key] = kv.Value;
        }
        foreach (var kv in options)
            merged[kv.Key] = kv.Value;
        return merged;
    }

    // ------------------------------------------------------------------ core

    private ResolvedValue FormatNumericCore(
        Mf2FunctionContext context,
        decimal operandValue,
        IReadOnlyDictionary<string, ResolvedValue> merged,
        NumberKind kind,
        string functionName,
        string? currencyCode,
        object? unwrappedOverride)
    {
        var culture = context.Locale;
        var fmt = culture.NumberFormat;

        var selectionValue = operandValue;
        if (kind == NumberKind.Percent)
        {
            try { selectionValue = operandValue * 100m; }
            catch (OverflowException)
            {
                throw new Mf2FunctionException(Mf2ErrorType.BadOperand,
                    "The :percent operand is out of range.");
            }
        }

        // ---- option readers (invalid values: bad-option reported, option ignored) ----
        var signDisplay = ParseSignDisplay(context, merged);
        var grouping = ParseGrouping(context, merged);
        var trailingZero = ParseTrailingZero(context, merged);
        var roundingMode = ParseRoundingMode(context, merged);
        var roundingPriority = ParseRoundingPriority(context, merged);
        var increment = ParseRoundingIncrement(context, merged);

        var hasMinInt = merged.TryGetDigitSize(context, "minimumIntegerDigits", out var minIntValue);
        var minIntegerDigits = hasMinInt ? minIntValue : 1;

        var hasMinFrac = merged.TryGetDigitSize(context, "minimumFractionDigits", out var minFracValue);
        var hasMaxFrac = merged.TryGetDigitSize(context, "maximumFractionDigits", out var maxFracValue);
        var hasMinSig = merged.TryGetDigitSize(context, "minimumSignificantDigits", out var minSigValue);
        var hasMaxSig = merged.TryGetDigitSize(context, "maximumSignificantDigits", out var maxSigValue);

        // ---- select mode ----
        var mode = Mf2NumberSelectMode.Plural;
        var supportsSelection = kind != NumberKind.Currency;
        var selectWasPresent = false;
        var selectLiteralValid = false;
        if (kind != NumberKind.Percent && merged.TryGet("select", out _))
        {
            selectWasPresent = true;
            if (merged.TryGetLiteralString(context, "select", out var selectText))
            {
                switch (selectText)
                {
                    case "plural": mode = Mf2NumberSelectMode.Plural; selectLiteralValid = true; break;
                    case "ordinal": mode = Mf2NumberSelectMode.Ordinal; selectLiteralValid = true; break;
                    case "exact": mode = Mf2NumberSelectMode.Exact; selectLiteralValid = true; break;
                    default:
                        context.ReportError(Mf2ErrorType.BadOption,
                            $"Invalid select value '{selectText}'; expected 'plural', 'ordinal', or 'exact'.");
                        selectLiteralValid = true; // ignored option: selection follows the default mode
                        break;
                }
            }
            else
            {
                supportsSelection = false; // variable/operand-carried select: BadOption already reported
            }
        }
        _ = selectWasPresent;

        // ---- rounding ----
        var useSignificant = (hasMinSig || hasMaxSig)
            && roundingPriority != RoundingPriorityKind.LessPrecision
            && kind != NumberKind.Integer;

        var minSig = hasMinSig ? minSigValue : 1;
        var maxSig = hasMaxSig ? maxSigValue : 21;
        if (useSignificant && maxSig < minSig)
        {
            context.ReportError(Mf2ErrorType.BadOption,
                "maximumSignificantDigits must be >= minimumSignificantDigits.");
            maxSig = minSig;
        }

        decimal rounded;
        int minFrac, maxFrac;
        if (kind == NumberKind.Integer)
        {
            minFrac = maxFrac = 0;
            rounded = NumericFormatting.RoundToFractionDigits(selectionValue, 0, RoundingModeKind.HalfExpand, 1m);
            if (hasMaxSig)
                rounded = NumericFormatting.RoundSignificant(rounded, maxSigValue, RoundingModeKind.HalfExpand);
        }
        else if (kind == NumberKind.Currency)
        {
            // fraction digits fixed by the currency (or the fractionDigits option, read by the currency path)
            minFrac = maxFrac = CurrencyFractionDigits(currencyCode!);
            rounded = selectionValue;
        }
        else
        {
            var defaultMax = kind == NumberKind.Percent ? 0 : 3;
            minFrac = hasMinFrac ? minFracValue : 0;
            maxFrac = hasMaxFrac ? maxFracValue : Math.Max(minFrac, defaultMax);
            if (maxFrac < minFrac)
            {
                context.ReportError(Mf2ErrorType.BadOption,
                    "maximumFractionDigits must be >= minimumFractionDigits.");
                maxFrac = minFrac;
            }
            rounded = selectionValue;
        }

        if (kind == NumberKind.Currency)
        {
            // Currency-specific rounding/fraction handling lives in the currency path:
            // it sets minFrac/maxFrac itself and calls back through FormatCurrencyText.
            return FormatCurrencyText(context, operandValue, selectionValue, merged, rounded,
                currencyCode!, minIntegerDigits, grouping, trailingZero, roundingMode, increment,
                hasMinSig, hasMaxSig, minSig, maxSig, useSignificant, unwrappedOverride);
        }

        if (kind != NumberKind.Integer)
        {
            rounded = useSignificant
                ? NumericFormatting.RoundSignificant(selectionValue, maxSig, roundingMode)
                : NumericFormatting.RoundToFractionDigits(selectionValue, maxFrac, roundingMode, increment);
        }

        if (trailingZero == TrailingZeroKind.StripIfInteger && rounded == decimal.Truncate(rounded))
        {
            minFrac = 0;
            maxFrac = 0;
        }

        var plainAbs = useSignificant
            ? NumericFormatting.FormatSignificantPlain(rounded, minSig, maxSig, fmt, minIntegerDigits, grouping)
            : NumericFormatting.FormatPlain(rounded, fmt, minFrac, maxFrac, minIntegerDigits, grouping);

        string text;
        if (kind == NumberKind.Percent)
        {
            text = FormatPercentText(rounded, selectionValue, plainAbs, fmt, signDisplay);
        }
        else
        {
            text = NumericFormatting.SignPrefix(rounded, signDisplay, fmt) + plainAbs;
        }

        // ---- carried resolved options (for re-annotation) ----
        var carried = new Dictionary<string, ResolvedValue>(StringComparer.Ordinal);
        if (supportsSelection && selectLiteralValid)
            carried["select"] = ResolvedValue.FromText(mode switch
            {
                Mf2NumberSelectMode.Ordinal => "ordinal",
                Mf2NumberSelectMode.Exact => "exact",
                _ => "plural",
            });
        CarryIfPresent(carried, merged, "signDisplay");
        CarryIfPresent(carried, merged, "useGrouping");
        CarryIfPresent(carried, merged, "trailingZeroDisplay");
        CarryIfPresent(carried, merged, "roundingMode");
        CarryIfPresent(carried, merged, "roundingPriority");
        if (hasMinInt) carried["minimumIntegerDigits"] = ResolvedValue.FromText(minIntegerDigits.ToString(CultureInfo.InvariantCulture));
        if (kind != NumberKind.Integer && hasMinFrac) carried["minimumFractionDigits"] = ResolvedValue.FromText(minFracValue.ToString(CultureInfo.InvariantCulture));
        if (kind != NumberKind.Integer && hasMaxFrac) carried["maximumFractionDigits"] = ResolvedValue.FromText(maxFracValue.ToString(CultureInfo.InvariantCulture));
        if (hasMinSig) carried["minimumSignificantDigits"] = ResolvedValue.FromText(minSigValue.ToString(CultureInfo.InvariantCulture));
        if (hasMaxSig) carried["maximumSignificantDigits"] = ResolvedValue.FromText(maxSigValue.ToString(CultureInfo.InvariantCulture));
        if (merged.TryGet("roundingIncrement", out _) && increment != 1m)
            carried["roundingIncrement"] = ResolvedValue.FromText(increment.ToString(CultureInfo.InvariantCulture));
        if (kind == NumberKind.Percent)
        {
            carried.Remove("minimumIntegerDigits");
            carried.Remove("roundingIncrement");
        }

        // ---- selection ----
        Func<string, bool>? match = null;
        Func<string, string, bool>? better = null;
        if (supportsSelection)
        {
            var rules = (_options.PluralRules ?? AlrevPluralRules.ForCulture)(culture);
            var fractionShown = NumericFormatting.CountFractionDigits(plainAbs, fmt.NumberDecimalSeparator);
            var operands = Mf2PluralOperands.FromDecimal(rounded, fractionShown);
            var hasFracSigOptions = hasMinFrac || hasMaxFrac || hasMinSig || hasMaxSig || hasMinInt;
            var exactRepresentation = rounded == decimal.Truncate(rounded) && !hasFracSigOptions
                ? Mf2Selectors.SerializeExact(rounded)
                : NumericFormatting.ToPlainInvariant(plainAbs, fmt);
            var selector = Mf2Selectors.ForNumber(rounded, mode, operands, rules, exactRepresentation,
                onBadVariantKey: key => context.ReportError(Mf2ErrorType.BadVariantKey,
                    $"Variant key '{key}' is not a number or a plural keyword."));
            match = selector.Match;
            better = selector.BetterThan;
        }

        var unwrapped = unwrappedOverride ?? (kind == NumberKind.Integer ? rounded : operandValue);
        return ResolvedValue.FromText(
            text,
            directionality: Mf2Directionality.Ltr,
            unwrapped: unwrapped,
            options: carried.Count == 0 ? null : carried,
            matchKey: match,
            betterThanKey: better);
    }

    private static void CarryIfPresent(
        Dictionary<string, ResolvedValue> carried,
        IReadOnlyDictionary<string, ResolvedValue> merged,
        string name)
    {
        if (merged.TryGet(name, out var value) && value is not null && !value.IsFallback)
            carried[name] = ResolvedValue.FromText(value.Text ?? value.FormatToString(CultureInfo.InvariantCulture));
    }

    private string FormatPercentText(
        decimal rounded, decimal selectionValue, string plainAbs,
        NumberFormatInfo fmt, SignDisplayKind signDisplay)
    {
        // plainAbs was produced with PercentPositivePattern irrelevant; the percent
        // symbol placement/spacing comes from formatting the rounded absolute
        // value with the culture's "P" pattern and trimming its fraction zeros
        // down to the plainAbs shape. Simpler and pattern-correct: rebuild from
        // plainAbs by inserting the symbol per the sample pattern.
        var separator = PercentSeparator(fmt);
        return NumericFormatting.SignPrefix(selectionValue, signDisplay, fmt) + plainAbs + separator + fmt.PercentSymbol;
    }

    private static string PercentSeparator(NumberFormatInfo fmt)
    {
        // PercentPositivePattern: 0 = "n %", 1 = "n%", 2 = "% n", 3 = "%n".
        // (Suffix patterns are the overwhelmingly common case; prefix patterns
        // fall back to a space-separated suffix, which no current CLDR locale uses.)
        return fmt.PercentPositivePattern == 0 ? " " : string.Empty;
    }

    // ------------------------------------------------------------- option enums

    private static SignDisplayKind ParseSignDisplay(Mf2FunctionContext context, IReadOnlyDictionary<string, ResolvedValue> merged)
    {
        var text = merged.GetStringOrNull("signDisplay");
        return text switch
        {
            null or "auto" => SignDisplayKind.Auto,
            "always" => SignDisplayKind.Always,
            "exceptZero" => SignDisplayKind.ExceptZero,
            "negative" => SignDisplayKind.Negative,
            "never" => SignDisplayKind.Never,
            _ => BadEnum<SignDisplayKind>(context, "signDisplay", text, SignDisplayKind.Auto),
        };
    }

    private static GroupingKind ParseGrouping(Mf2FunctionContext context, IReadOnlyDictionary<string, ResolvedValue> merged)
    {
        var text = merged.GetStringOrNull("useGrouping");
        return text switch
        {
            null or "auto" => GroupingKind.Auto,
            "always" => GroupingKind.Always,
            "never" => GroupingKind.Never,
            "min2" => GroupingKind.Min2,
            _ => BadEnum<GroupingKind>(context, "useGrouping", text, GroupingKind.Auto),
        };
    }

    private static TrailingZeroKind ParseTrailingZero(Mf2FunctionContext context, IReadOnlyDictionary<string, ResolvedValue> merged)
    {
        var text = merged.GetStringOrNull("trailingZeroDisplay");
        return text switch
        {
            null or "auto" => TrailingZeroKind.Auto,
            "stripIfInteger" => TrailingZeroKind.StripIfInteger,
            _ => BadEnum<TrailingZeroKind>(context, "trailingZeroDisplay", text, TrailingZeroKind.Auto),
        };
    }

    private static RoundingModeKind ParseRoundingMode(Mf2FunctionContext context, IReadOnlyDictionary<string, ResolvedValue> merged)
    {
        var text = merged.GetStringOrNull("roundingMode");
        return text switch
        {
            null or "halfExpand" => RoundingModeKind.HalfExpand,
            "ceil" => RoundingModeKind.Ceil,
            "floor" => RoundingModeKind.Floor,
            "expand" => RoundingModeKind.Expand,
            "trunc" => RoundingModeKind.Trunc,
            "halfCeil" => RoundingModeKind.HalfCeil,
            "halfFloor" => RoundingModeKind.HalfFloor,
            "halfTrunc" => RoundingModeKind.HalfTrunc,
            "halfEven" => RoundingModeKind.HalfEven,
            _ => BadEnum<RoundingModeKind>(context, "roundingMode", text, RoundingModeKind.HalfExpand),
        };
    }

    private static RoundingPriorityKind ParseRoundingPriority(Mf2FunctionContext context, IReadOnlyDictionary<string, ResolvedValue> merged)
    {
        var text = merged.GetStringOrNull("roundingPriority");
        return text switch
        {
            null or "auto" or "morePrecision" => RoundingPriorityKind.MorePrecision,
            "lessPrecision" => RoundingPriorityKind.LessPrecision,
            _ => BadEnum<RoundingPriorityKind>(context, "roundingPriority", text, RoundingPriorityKind.MorePrecision),
        };
    }

    private static decimal ParseRoundingIncrement(Mf2FunctionContext context, IReadOnlyDictionary<string, ResolvedValue> merged)
    {
        if (!merged.TryGet("roundingIncrement", out var value) || value is null)
            return 1m;
        if (Mf2Operands.TryGetDecimal(value, out var number)
            && number == decimal.Truncate(number)
            && number >= 1m && number <= 5000m)
        {
            var asLong = (long)number;
            if (asLong is 1 or 2 or 5 or 10 or 20 or 25 or 50 or 100 or 200 or 250 or 500 or 1000 or 2000 or 2500 or 5000)
                return number;
        }
        context.ReportError(Mf2ErrorType.BadOption,
            "Option 'roundingIncrement' must be one of 1, 2, 5, 10, 20, 25, 50, 100, 200, 250, 500, 1000, 2000, 2500, 5000.");
        return 1m;
    }

    private static T BadEnum<T>(Mf2FunctionContext context, string name, string text, T fallback)
    {
        context.ReportError(Mf2ErrorType.BadOption, $"Invalid {name} value '{text}'.");
        return fallback;
    }
}

internal enum SignDisplayKind { Auto, Always, ExceptZero, Negative, Never }
internal enum GroupingKind { Auto, Always, Never, Min2 }
internal enum TrailingZeroKind { Auto, StripIfInteger }
internal enum RoundingPriorityKind { MorePrecision, LessPrecision }
internal enum RoundingModeKind { Ceil, Floor, Expand, Trunc, HalfCeil, HalfFloor, HalfExpand, HalfTrunc, HalfEven }
