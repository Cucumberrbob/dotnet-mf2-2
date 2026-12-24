using System;
using System.Collections.Generic;
using System.Globalization;

namespace MF2.Formatting;

/// <summary>How formatted placeholder values are isolated from surrounding text
/// when formatting to a single string.</summary>
public enum Mf2BidiIsolation
{
    /// <summary>No isolation controls are inserted (values are concatenated verbatim).</summary>
    None,

    /// <summary>
    /// The spec's Default Bidi Strategy: each formatted placeholder is wrapped in
    /// directional isolate controls according to its directionality and the message
    /// directionality (derived from <see cref="FormatterOptions.Locale"/>).
    /// </summary>
    Default,
}

/// <summary>Options for a formatting operation (the spec's _formatting context_). </summary>
public sealed class FormatterOptions
{
    /// <summary>The locale for the operation. Defaults to the current culture
    /// (evaluated at access time). Assigning null restores the default.</summary>
    public CultureInfo Locale
    {
        get => field ?? CultureInfo.CurrentCulture;
        init => field = value;
    }

    /// <summary>Bidi isolation strategy for string output. Defaults to the spec's
    /// Default Bidi Strategy; use <see cref="Mf2BidiIsolation.None"/> for verbatim concatenation.</summary>
    public Mf2BidiIsolation BidiIsolation { get; init; } = Mf2BidiIsolation.Default;

    /// <summary>Function handlers available during function resolution.
    /// Defaults to a registry containing the built-in <c>:string</c> handler.
    /// Assigning null restores that default.</summary>
    public Mf2FunctionRegistry Functions
    {
        get => field ??= Mf2FunctionRegistry.CreateDefault();
        init => field = value;
    }

    /// <summary>
    /// Fallback string used as the whole formatted result when the message is not
    /// well-formed/valid (wrapped in braces as a fallback value). Null or empty means
    /// the U+FFFD replacement character.
    /// </summary>
    public string? FallbackString { get; init; }
}

/// <summary>A single error discovered during formatting or parsing.</summary>
public sealed record Mf2FormatError(Mf2ErrorType Type, string Message);

/// <summary>The result of a formatting operation: the formatted string plus every
/// error discovered along the way (empty when formatting succeeded cleanly).</summary>
public sealed class FormatResult
{
    internal FormatResult(string value, IReadOnlyList<Mf2FormatError> errors)
    {
        Value = value;
        Errors = errors;
    }

    /// <summary>The formatted output. Fallback values appear as <c>{representation}</c>.</summary>
    public string Value { get; }

    /// <summary>All errors emitted during the operation, in emission order.</summary>
    public IReadOnlyList<Mf2FormatError> Errors { get; }

    /// <summary>True when no errors were emitted.</summary>
    public bool IsSuccess => Errors.Count == 0;

    public override string ToString() => Value;
}
