using System.Globalization;
using MF2.Formatting;

namespace MF2.BuildingBlocks;

/// <summary>
/// Typed readers for a resolved-options mapping, as extension methods so
/// handlers can write <c>options.TryGetDigitSize(context, "minimumFractionDigits", out var n)</c>.
/// Invalid values follow the spec: emit a <c>bad-option</c> error through the
/// context and report "not present" so the option is ignored (never fatal).
/// </summary>
public static class Mf2OptionExtensions
{
    extension(IReadOnlyDictionary<string, ResolvedValue> options)
    {
        /// <summary>Looks up an option by name (names compare canonically, i.e. NFC-insensitively).</summary>
        public bool TryGet(string name, out ResolvedValue? value)
        {
            ArgumentNullException.ThrowIfNull(name);
            value = null;
            if (options is null) return false;
            return options.TryGetValue(Mf2Normalization.Nfc(name), out value);
        }

        /// <summary>The string form of an option value, or null when the option is absent.</summary>
        public string? GetStringOrNull(string name)
            => options.TryGet(name, out var value) && value is not null ? StringValue(value) : null;

        /// <summary>
        /// Reads a digit-size option (0–99). Absent → false with no error.
        /// Present but invalid → <c>bad-option</c> reported, false (ignore the option).
        /// </summary>
        public bool TryGetDigitSize(Mf2FunctionContext context, string name, out int size)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(name);
            size = 0;
            if (!options.TryGet(name, out var value)) return false;
            if (Mf2DigitSize.TryParseValue(value, out size)) return true;
            context.ReportError(Mf2ErrorType.BadOption,
                $"Option '{name}' must be a digit-size option (0-99).");
            return false;
        }

        /// <summary>
        /// Reads an option that MUST be set by a literal (e.g. <c>select</c> on
        /// the number functions, date/time field options). A variable-supplied
        /// value emits <c>bad-option</c> and is ignored, per spec.
        /// </summary>
        public bool TryGetLiteralString(Mf2FunctionContext context, string name, out string? value)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(name);
            value = null;
            if (!options.TryGet(name, out var resolved) || resolved is null) return false;
            if (!resolved.IsLiteralOptionValue)
            {
                context.ReportError(Mf2ErrorType.BadOption,
                    $"Option '{name}' must be set with a literal value.");
                return false;
            }
            value = StringValue(resolved);
            return true;
        }

        /// <summary>Reads a boolean option (<c>true</c>/<c>false</c> literals or boolean values).</summary>
        public bool TryGetBool(string name, out bool value)
        {
            value = false;
            if (!options.TryGet(name, out var resolved) || resolved is null) return false;
            if (resolved.Unwrapped is bool b)
            {
                value = b;
                return true;
            }
            var text = StringValue(resolved);
            if (string.Equals(text, "true", StringComparison.OrdinalIgnoreCase)) { value = true; return true; }
            if (string.Equals(text, "false", StringComparison.OrdinalIgnoreCase)) { value = false; return true; }
            return false;
        }
    }

    private static string StringValue(ResolvedValue value)
    {
        if (value.Unwrapped is string s) return s;
        return value.Text ?? Convert.ToString(value.Unwrapped, CultureInfo.InvariantCulture) ?? string.Empty;
    }
}

/// <summary>Option-mapping helpers shared by handlers.</summary>
public static class Mf2Options
{
    /// <summary>
    /// Merges an operand's carried resolved options under the expression's own
    /// options (expression options win), per the spec's resolved-value rules.
    /// Returns <paramref name="options"/> unchanged when the operand carries none.
    /// </summary>
    public static IReadOnlyDictionary<string, ResolvedValue> MergeWithOperand(
        ResolvedValue? operand, IReadOnlyDictionary<string, ResolvedValue> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (operand is null || operand.Options.Count == 0)
            return options;

        var merged = new Dictionary<string, ResolvedValue>(StringComparer.Ordinal);
        foreach (var kv in operand.Options)
            merged[kv.Key] = kv.Value;
        foreach (var kv in options)
            merged[kv.Key] = kv.Value;
        return merged;
    }
}

