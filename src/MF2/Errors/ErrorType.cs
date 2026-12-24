namespace MF2;

/// <summary>
/// The set of error conditions defined by the Unicode MessageFormat 2.0 specification.
/// Names follow the <c>errors.md</c> spec; the <see cref="ConformanceName"/> is the
/// kebab-case identifier used by the official conformance test suite.
/// </summary>
public enum Mf2ErrorType
{
    /// <summary>The syntax representation is not well-formed (grammar violation).</summary>
    SyntaxError,

    /// <summary>A variable is declared (or implicitly declared) more than once.</summary>
    DuplicateDeclaration,

    /// <summary>The same option name appears more than once on one annotation.</summary>
    DuplicateOptionName,

    /// <summary>Two variants use an identical key list.</summary>
    DuplicateVariant,

    /// <summary>The number of keys on a variant does not equal the number of selectors.</summary>
    VariantKeyMismatch,

    /// <summary>No variant consists entirely of catch-all (<c>*</c>) keys.</summary>
    MissingFallbackVariant,

    /// <summary>A selector does not reference a declaration carrying a function.</summary>
    MissingSelectorAnnotation,

    /// <summary>An operand is of the wrong kind for its context (e.g. a literal where a variable is required).</summary>
    BadOperand,

    /// <summary>An option value is invalid for the function that defines it.</summary>
    BadOption,

    /// <summary>A selector could not be resolved to a value usable for selection.</summary>
    BadSelector,

    /// <summary>A variant key is invalid.</summary>
    BadVariantKey,

    /// <summary>A referenced function is not present in the registry.</summary>
    UnknownFunction,

    /// <summary>A variable referenced by the message was not supplied at runtime.</summary>
    UnresolvedVariable,

    /// <summary>An umbrella category for implementation-specific function failures.</summary>
    MessageFunctionError,
}

public static class Mf2ErrorTypeExtensions
{
    /// <summary>Returns the kebab-case identifier used by the conformance suite schema.</summary>
    public static string ConformanceName(this Mf2ErrorType type) => type switch
    {
        Mf2ErrorType.SyntaxError => "syntax-error",
        Mf2ErrorType.DuplicateDeclaration => "duplicate-declaration",
        Mf2ErrorType.DuplicateOptionName => "duplicate-option-name",
        Mf2ErrorType.DuplicateVariant => "duplicate-variant",
        Mf2ErrorType.VariantKeyMismatch => "variant-key-mismatch",
        Mf2ErrorType.MissingFallbackVariant => "missing-fallback-variant",
        Mf2ErrorType.MissingSelectorAnnotation => "missing-selector-annotation",
        Mf2ErrorType.BadOperand => "bad-operand",
        Mf2ErrorType.BadOption => "bad-option",
        Mf2ErrorType.BadSelector => "bad-selector",
        Mf2ErrorType.BadVariantKey => "bad-variant-key",
        Mf2ErrorType.UnknownFunction => "unknown-function",
        Mf2ErrorType.UnresolvedVariable => "unresolved-variable",
        Mf2ErrorType.MessageFunctionError => "message-function-error",
        _ => "syntax-error",
    };
}
