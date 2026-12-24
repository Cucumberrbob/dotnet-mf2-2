using System;
using System.Collections.Generic;
using System.Globalization;

namespace MF2.Formatting;

/// <summary>The directionality of a resolved value's formatted representation.</summary>
public enum Mf2Directionality
{
    /// <summary>Directionality is unknown (the common case for literals and external values).</summary>
    Unknown,
    /// <summary>The formatted representation is left-to-rightstrongly directional.</summary>
    Ltr,
    /// <summary>The formatted representation is right-to-left strongly directional.</summary>
    Rtl,
}

/// <summary>
/// The result of resolving a text run, literal, variable, expression, or option value
/// during formatting (the spec's _resolved value_). It carries everything the formatter
/// needs: a formatted string representation, the unwrapped operand value to offer to a
/// subsequent function, optional selection operations (for use as a matcher selector),
/// directionality metadata for bidi isolation, and the fallback representation used
/// when resolution failed.
/// </summary>
public sealed class ResolvedValue
{
    private static readonly IReadOnlyDictionary<string, ResolvedValue> EmptyOptions =
        new Dictionary<string, ResolvedValue>(0);

    private ResolvedValue(
        string? text,
        object? unwrapped,
        bool isFallback,
        string? fallbackRepresentation,
        bool isLiteralOptionValue,
        Mf2Directionality directionality,
        bool isolate,
        IReadOnlyDictionary<string, ResolvedValue>? options,
        Func<string, bool>? matchKey,
        Func<string, string, bool>? betterThanKey)
    {
        Text = text;
        Unwrapped = unwrapped;
        IsFallback = isFallback;
        FallbackRepresentation = fallbackRepresentation;
        IsLiteralOptionValue = isLiteralOptionValue;
        Directionality = directionality;
        Isolate = isolate;
        Options = options ?? EmptyOptions;
        MatchKey = matchKey;
        BetterThanKey = betterThanKey;
    }

    /// <summary>The formatted string representation, if this value has one.</summary>
    public string? Text { get; }

    /// <summary>The unwrapped value offered as the operand of a subsequent function.</summary>
    public object? Unwrapped { get; }

    /// <summary>True when resolution failed and this is a fallback value.</summary>
    public bool IsFallback { get; }

    /// <summary>
    /// For a fallback value: its string representation without surrounding braces
    /// (e.g. <c>$var</c>, <c>|42|</c>, <c>:ns:func</c>). Null for non-fallback values.
    /// </summary>
    public string? FallbackRepresentation { get; }

    /// <summary>
    /// True when this value was supplied directly as a literal option value.
    /// Function results are never marked literal.
    /// </summary>
    public bool IsLiteralOptionValue { get; internal set; }

    /// <summary>Directionality of the formatted representation (for bidi isolation).</summary>
    public Mf2Directionality Directionality { get; internal set; }

    /// <summary>
    /// Whether the formatted representation requires isolation from surrounding text,
    /// as requested via a <c>u:dir</c> option other than <c>inherit</c>.
    /// </summary>
    public bool Isolate { get; internal set; }

    /// <summary>Resolved options carried by this value (usually empty unless a function sets them).</summary>
    public IReadOnlyDictionary<string, ResolvedValue> Options { get; }

    /// <summary>Selection operation: does this value match the given (NFC-normalized) key?</summary>
    public Func<string, bool>? MatchKey { get; }

    /// <summary>Selection operation: is the first key a better match than the second?</summary>
    public Func<string, string, bool>? BetterThanKey { get; }

    /// <summary>True when this value can be used as a matcher selector.</summary>
    public bool SupportsSelection => !IsFallback && MatchKey is not null;

    /// <summary>Creates a resolved value from already-formatted text. This is the
    /// primary factory for function handlers.</summary>
    public static ResolvedValue FromText(
        string text,
        Mf2Directionality directionality = Mf2Directionality.Unknown,
        bool isolate = false,
        object? unwrapped = null,
        IReadOnlyDictionary<string, ResolvedValue>? options = null,
        Func<string, bool>? matchKey = null,
        Func<string, string, bool>? betterThanKey = null)
        => new(ThrowIfNull(text), unwrapped ?? text, isFallback: false, fallbackRepresentation: null,
            isLiteralOptionValue: false, directionality, isolate, options, matchKey, betterThanKey);

    /// <summary>Creates a fallback value with the given string representation (no braces).</summary>
    public static ResolvedValue Fallback(string representation)
        => new(null, null, isFallback: true, ThrowIfNull(representation),
            isLiteralOptionValue: false, Mf2Directionality.Unknown, isolate: false,
            options: null, matchKey: null, betterThanKey: null);

    /// <summary>
    /// Wraps an external (caller-supplied) value: strings pass through, booleans render
    /// as <c>true</c>/<c>false</c>, and formattable values (numbers, dates, …) render in
    /// the formatting culture. The original object remains available via <see cref="Unwrapped"/>.
    /// </summary>
    public static ResolvedValue FromObject(object? value, CultureInfo culture)
    {
        if (value is ResolvedValue rv) return rv;
        return new ResolvedValue(ConvertToString(value, culture), value, isFallback: false,
            fallbackRepresentation: null, isLiteralOptionValue: false,
            Mf2Directionality.Unknown, isolate: false, options: null, matchKey: null, betterThanKey: null);
    }

    private static string ThrowIfNull(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return value;
    }

    internal static ResolvedValue Literal(string value)
    {
        var rv = FromText(value);
        rv.IsLiteralOptionValue = true;
        return rv;
    }

    internal ResolvedValue WithLiteralOptionValue(bool value)
        => value == IsLiteralOptionValue
            ? this
            : new(Text, Unwrapped, IsFallback, FallbackRepresentation, value,
                Directionality, Isolate, Options, MatchKey, BetterThanKey);

    internal ResolvedValue WithDirection(Mf2Directionality directionality, bool isolate)
        => new(Text, Unwrapped, IsFallback, FallbackRepresentation, IsLiteralOptionValue,
            directionality, isolate, Options, MatchKey, BetterThanKey);

    /// <summary>
    /// The formatted string representation of this value in the given culture.
    /// Fallback values render as <c>{representation}</c>.
    /// </summary>
    public string FormatToString(CultureInfo culture)
    {
        if (IsFallback) return "{" + FallbackRepresentation + "}";
        if (Text is not null) return Text;
        return ConvertToString(Unwrapped, culture);
    }

    internal static string ConvertToString(object? value, CultureInfo culture)
    {
        if (value is null) return string.Empty;
        if (value is string s) return s;
        if (value is bool b) return b ? "true" : "false";
        if (value is ResolvedValue rv) return rv.FormatToString(culture);
        if (value is IFormattable f) return f.ToString(null, culture);
        return Convert.ToString(value, culture) ?? string.Empty;
    }

    public override string ToString()
        => IsFallback ? "{" + FallbackRepresentation + "}" : Text ?? Unwrapped?.ToString() ?? string.Empty;
}
