using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace MF2.Formatting;

/// <summary>
/// Context passed to a function handler (the spec's _function context_):
/// the information a handler needs, kept intentionally minimal and read-only.
/// </summary>
public sealed class Mf2FunctionContext
{
    private readonly Action<Mf2ErrorType, string>? _errorSink;

    internal Mf2FunctionContext(CultureInfo locale, Action<Mf2ErrorType, string>? errorSink = null)
    {
        Locale = locale;
        _errorSink = errorSink;
    }

    /// <summary>The culture (locale) of the formatting operation.</summary>
    public CultureInfo Locale { get; }

    /// <summary>
    /// Emits a non-fatal error (typically <c>bad-option</c> for an option that is
    /// ignored and formatting continues, per the spec's digit-size/select rules)
    /// into the operation's error list. Fatal handler failures should instead
    /// throw <see cref="Mf2FunctionException"/>.
    /// </summary>
    public void ReportError(Mf2ErrorType type, string message)
        => _errorSink?.Invoke(type, message);
}

/// <summary>
/// A function handler: resolves an expression carrying a function annotation.
/// Receives the function context, the resolved operand (null for operand-less
/// function expressions), and the resolved options (fallback options omitted;
/// the common <c>u:dir</c>/<c>u:id</c> options consumed by the formatter are removed).
/// Throw <see cref="Mf2FunctionException"/> to signal a typed error
/// (<c>bad-operand</c>, <c>bad-option</c>, <c>message-function-error</c>, …);
/// any other exception is reported as a message function error.
/// Returning a fallback value propagates the expression's fallback representation.
/// </summary>
public delegate ResolvedValue Mf2FunctionHandler(
    Mf2FunctionContext context,
    ResolvedValue? operand,
    IReadOnlyDictionary<string, ResolvedValue> options);

/// <summary>Thrown by a function handler to signal a typed formatting error.</summary>
public sealed class Mf2FunctionException : Exception
{
    public Mf2FunctionException(Mf2ErrorType errorType, string message) : base(message)
        => ErrorType = errorType;

    /// <summary>The kind of error (typically bad-operand, bad-option, or message-function-error).</summary>
    public Mf2ErrorType ErrorType { get; }
}

/// <summary>
/// A registry of function handlers keyed by function identifier (with or without the
/// leading <c>:</c> sigil; identifiers compare canonically, i.e. NFC-insensitively).
/// Register handlers for the default functions (<c>:number</c>, <c>:datetime</c>, …)
/// backed by your localization library of choice — this library deliberately does not
/// implement locale-sensitive plural rules or number/date formatting itself.
/// </summary>
public sealed class Mf2FunctionRegistry
{
    private readonly Dictionary<string, Mf2FunctionHandler> _handlers =
        new Dictionary<string, Mf2FunctionHandler>(StringComparer.Ordinal);

    /// <summary>An empty registry: every function annotation is an unknown-function error.</summary>
    public static Mf2FunctionRegistry Empty => new Mf2FunctionRegistry();

    /// <summary>A registry containing this library's built-in default functions
    /// (currently <c>:string</c>, which needs no locale data).</summary>
    public static Mf2FunctionRegistry CreateDefault()
        => new Mf2FunctionRegistry().Register("string", DefaultFunctions.StringHandler);

    /// <summary>Registers (or replaces) the handler for a function name such as
    /// <c>number</c>, <c>ns:func</c>, or <c>:number</c>. Returns this registry for chaining.</summary>
    public Mf2FunctionRegistry Register(string name, Mf2FunctionHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        var key = NormalizeName(name);
        _handlers[key] = handler;
        return this;
    }

    /// <summary>Looks up a handler by function identifier (without the <c>:</c> sigil).</summary>
    public bool TryGet(string identifier, out Mf2FunctionHandler? handler)
    {
        ArgumentNullException.ThrowIfNull(identifier);
        return _handlers.TryGetValue(Nfc(identifier), out handler);
    }

    internal static string NormalizeName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var trimmed = name.Length > 0 && name[0] == ':' ? name.Substring(1) : name;
        ArgumentException.ThrowIfNullOrEmpty(trimmed, nameof(name));
        return Nfc(trimmed);
    }

    internal static string Nfc(string s)
    {
        try { return s.Normalize(NormalizationForm.FormC); }
        catch (ArgumentException) { return s; }
    }
}

/// <summary>Handlers for the default functions that require no locale-specific rules.</summary>
internal static class DefaultFunctions
{
    /// <summary>
    /// <c>:string</c> — converts its operand to a string in the formatting culture and
    /// supports selection by exact (NFC-insensitive) string match.
    /// </summary>
    public static ResolvedValue StringHandler(
        Mf2FunctionContext context, ResolvedValue? operand, IReadOnlyDictionary<string, ResolvedValue> options)
    {
        if (operand is null)
            throw new Mf2FunctionException(Mf2ErrorType.BadOperand, "The :string function requires an operand.");
        if (operand.IsFallback)
            return operand; // :string passes fallback values through silently (no selection support)

        var text = operand.FormatToString(context.Locale);
        var normalized = Mf2FunctionRegistry.Nfc(text);
        return ResolvedValue.FromText(
            text,
            unwrapped: operand.Unwrapped ?? text,
            matchKey: key => string.Equals(normalized, Mf2FunctionRegistry.Nfc(key), StringComparison.Ordinal),
            betterThanKey: (k1, k2) => false);
    }
}
