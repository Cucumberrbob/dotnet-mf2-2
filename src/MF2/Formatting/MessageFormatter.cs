using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using MF2.DataModel;
using MF2.Syntax;

namespace MF2.Formatting;

/// <summary>
/// Formats a parsed MessageFormat 2.0 message to a string, implementing the spec's
/// expression resolution, fallback values, pattern selection (matcher ranking), and
/// bidi isolation. Resolution errors (unresolved variable, unknown function, bad
/// selector, function errors, …) never throw: they are collected in
/// <see cref="FormatResult.Errors"/> and the affected placeholder formats as its
/// fallback value, wrapped in braces.
/// </summary>
public static class MessageFormatter
{
    /// <summary>
    /// Formats an already-parsed message. The message is (re)validated first; an
    /// invalid message formats to its fallback value with the validation error.
    /// </summary>
    /// <param name="message">The parsed message.</param>
    /// <param name="variables">External input values by variable name (without <c>$</c>).
    /// Values may be strings, numbers, dates, booleans, <see cref="ResolvedValue"/>s, or
    /// any other objects (unwrapped for subsequent functions; rendered with the locale
    /// culture when used directly as a placeholder).</param>
    /// <param name="options">Formatting context (locale, functions, bidi isolation).</param>
    public static FormatResult Format(
        Message message,
        IReadOnlyDictionary<string, object?>? variables = null,
        FormatterOptions? options = null)
    {
        options ??= new FormatterOptions();

        try
        {
            Validator.Validate(message, string.Empty);
        }
        catch (Mf2Exception ex)
        {
            return FallbackResult(options, new Mf2FormatError(ex.ErrorType, ex.Message));
        }

        var engine = new Engine(variables, options);
        var value = engine.FormatMessage(message);
        return new FormatResult(value, engine.Errors.ToArray());
    }

    /// <summary>
    /// Parses, validates, and formats a message source string. Parse/validation
    /// failures format to the fallback value (<c>{�}</c> by default) with the
    /// corresponding error, per the spec's pattern-selection rules for ill-formed input.
    /// </summary>
    public static FormatResult Format(
        string source,
        IReadOnlyDictionary<string, object?>? variables = null,
        FormatterOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        options ??= new FormatterOptions();

        Message message;
        try
        {
            message = MessageFormatParser.Parse(source);
        }
        catch (Mf2Exception ex)
        {
            return FallbackResult(options, new Mf2FormatError(ex.ErrorType, ex.Message));
        }

        return Format(message, variables, options);
    }

    private static FormatResult FallbackResult(FormatterOptions options, Mf2FormatError error)
    {
        var fallback = string.IsNullOrEmpty(options.FallbackString) ? "\uFFFD" : options.FallbackString;
        return new FormatResult("{" + fallback + "}", new[] { error });
    }

    // ------------------------------------------------------------------ engine

    private sealed class Engine
    {
        private readonly FormatterOptions _options;
        private readonly CultureInfo _culture;
        private readonly Mf2FunctionContext _context;
        private readonly Dictionary<string, object?> _variables;
        private readonly Dictionary<string, Declaration> _declarations =
            new Dictionary<string, Declaration>(StringComparer.Ordinal);
        private readonly Dictionary<string, ResolvedValue> _resolvedDeclarations =
            new Dictionary<string, ResolvedValue>(StringComparer.Ordinal);
        private readonly HashSet<string> _resolving = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<int> _matchErroredSelectors = new HashSet<int>();

        internal readonly List<Mf2FormatError> Errors = new List<Mf2FormatError>();

        internal Engine(IReadOnlyDictionary<string, object?>? variables, FormatterOptions options)
        {
            _options = options;
            _culture = options.Locale;
            _context = new Mf2FunctionContext(_culture, Emit);
            _variables = new Dictionary<string, object?>(StringComparer.Ordinal);
            if (variables is not null)
            {
                foreach (var kv in variables)
                {
                    if (kv.Key is not null)
                        _variables[Nfc(kv.Key)] = kv.Value;
                }
            }
        }

        internal string FormatMessage(Message message)
        {
            foreach (var d in message.Declarations)
            {
                var key = Nfc(d.Name);
                if (!_declarations.ContainsKey(key))
                    _declarations[key] = d;
            }

            ImmutableArray<PatternPart>? pattern = message switch
            {
                PatternMessage pm => pm.Pattern,
                SelectMessage sm => SelectPattern(sm),
                _ => ImmutableArray<PatternPart>.Empty,
            };
            if (pattern is null)
                return "{" + FallbackText() + "}";

            var sb = new StringBuilder();
            FormatPattern(pattern.Value, sb);
            return sb.ToString();
        }

        private string FallbackText()
            => string.IsNullOrEmpty(_options.FallbackString) ? "\uFFFD" : _options.FallbackString!;

        private void Emit(Mf2ErrorType type, string message)
            => Errors.Add(new Mf2FormatError(type, message));

        // ---------------------------------------------------------- resolution

        private ResolvedValue ResolveExternal(string name)
        {
            if (_variables.TryGetValue(Nfc(name), out var value) && value is not null)
                return value is ResolvedValue rv ? rv : ResolvedValue.FromObject(value, _culture);

            Emit(Mf2ErrorType.UnresolvedVariable, $"Variable '${name}' is not defined.");
            return ResolvedValue.Fallback("$" + name);
        }

        private ResolvedValue ResolveVariable(string name)
        {
            var key = Nfc(name);
            if (_declarations.TryGetValue(key, out var decl))
            {
                if (_resolvedDeclarations.TryGetValue(key, out var cached))
                    return cached.IsFallback ? ResolvedValue.Fallback("$" + name) : cached;
                if (_resolving.Contains(key))
                    return ResolvedValue.Fallback("$" + name); // defensive: cycles are invalid messages

                _resolving.Add(key);
                ResolvedValue resolved;
                try
                {
                    resolved = ResolveDeclaration(decl);
                }
                finally
                {
                    _resolving.Remove(key);
                }
                _resolvedDeclarations[key] = resolved;
                // A variable bound to a fallback value resolves (at each use) to a
                // fallback value representing the *variable* ("$name").
                return resolved.IsFallback ? ResolvedValue.Fallback("$" + name) : resolved;
            }

            return ResolveExternal(name);
        }

        private ResolvedValue ResolveDeclaration(Declaration decl) => decl switch
        {
            // An input declaration's operand names the *external* value, never itself.
            InputDeclaration id => ResolveInput(id),
            LocalDeclaration ld => ResolveExpression(ld.Value),
            _ => ResolvedValue.Fallback("\uFFFD"),
        };

        private ResolvedValue ResolveInput(InputDeclaration id)
        {
            var operand = ResolveExternal(id.Value.Arg.Name);
            return id.Value.Function is null
                ? operand
                : ResolveFunction(id.Value.Function, operand, "$" + id.Value.Arg.Name);
        }

        private ResolvedValue ResolveExpression(Expression expr)
            => ResolveExpression(expr, out _);

        private ResolvedValue ResolveExpression(Expression expr, out string fallbackRep)
        {
            switch (expr)
            {
                case LiteralExpression le:
                    fallbackRep = LiteralFallback(le.Arg.Value);
                    return le.Function is null
                        ? ResolvedValue.Literal(le.Arg.Value)
                        : ResolveFunction(le.Function, ResolvedValue.Literal(le.Arg.Value), fallbackRep);
                case VariableExpression ve:
                    fallbackRep = "$" + ve.Arg.Name;
                    var operand = ResolveVariable(ve.Arg.Name);
                    return ve.Function is null
                        ? operand
                        : ResolveFunction(ve.Function, operand, fallbackRep);
                case FunctionExpression fe:
                    fallbackRep = ":" + fe.Function.Name;
                    return ResolveFunction(fe.Function, null, fallbackRep);
                default:
                    fallbackRep = "\uFFFD";
                    return ResolvedValue.Fallback(fallbackRep);
            }
        }

        private ResolvedValue ResolveFunction(FunctionRef function, ResolvedValue? operand, string fallbackRep)
        {
            if (!_options.Functions.TryGet(function.Name, out var handler) || handler is null)
            {
                Emit(Mf2ErrorType.UnknownFunction, $"Unknown function ':{function.Name}'.");
                return ResolvedValue.Fallback(fallbackRep);
            }

            // The handler is called even when the operand is a fallback value:
            // conformance behaviour (and the reference implementations) expect
            // e.g. :number on an unresolved variable to also emit bad-operand,
            // while :string passes the fallback through silently. The lookup
            // above deliberately precedes this so "{$x :f}" reports both the
            // operand error and unknown-function.

            var resolvedOptions = ResolveOptions(function.Options);

            // Common u: options consumed by the formatter itself.
            Mf2Directionality? dirOverride = null;
            var isolateOverride = false;
            if (resolvedOptions.TryGetValue("u:dir", out var dirValue))
            {
                resolvedOptions.Remove("u:dir");
                switch (dirValue.FormatToString(_culture))
                {
                    case "ltr": dirOverride = Mf2Directionality.Ltr; isolateOverride = true; break;
                    case "rtl": dirOverride = Mf2Directionality.Rtl; isolateOverride = true; break;
                    case "auto": dirOverride = Mf2Directionality.Unknown; isolateOverride = true; break;
                    case "inherit": break;
                    default:
                        Emit(Mf2ErrorType.BadOption, $"Invalid u:dir value '{dirValue.FormatToString(_culture)}'.");
                        break;
                }
            }
            resolvedOptions.Remove("u:id");

            ResolvedValue? result;
            try
            {
                result = handler(_context, operand, resolvedOptions);
            }
            catch (Mf2FunctionException ex)
            {
                Emit(ex.ErrorType, ex.Message);
                return ResolvedValue.Fallback(fallbackRep);
            }
            catch (Exception ex)
            {
                Emit(Mf2ErrorType.MessageFunctionError, ex.Message);
                return ResolvedValue.Fallback(fallbackRep);
            }

            if (result is null)
            {
                Emit(Mf2ErrorType.MessageFunctionError, "The function returned no value.");
                return ResolvedValue.Fallback(fallbackRep);
            }
            if (result.IsFallback)
                return ResolvedValue.Fallback(fallbackRep);

            result.IsLiteralOptionValue = false; // function results are never literal option values
            if (dirOverride is not null)
                result = result.WithDirection(dirOverride.Value, isolateOverride);
            return result;
        }

        private Dictionary<string, ResolvedValue> ResolveOptions(ImmutableArray<Option> options)
        {
            var map = new Dictionary<string, ResolvedValue>(StringComparer.Ordinal);
            foreach (var option in options)
            {
                ResolvedValue rv = option.Value switch
                {
                    Literal lit => ResolvedValue.Literal(lit.Value),
                    // An option value supplied through a variable reference is never a
                    // literal option value, even when the variable holds a literal.
                    VariableRef vr => ResolveVariable(vr.Name).WithLiteralOptionValue(false),
                    _ => ResolvedValue.Fallback("\uFFFD"),
                };

                if (rv.IsFallback)
                {
                    // The option is omitted from the resolved mapping; formatting continues.
                    Emit(Mf2ErrorType.BadOption, $"Option '{option.Name}' could not be resolved.");
                    continue;
                }

                map[Nfc(option.Name)] = rv;
            }
            return map;
        }

        private void ResolveMarkup(Markup markup)
        {
            // Markup resolution always succeeds; errors are non-fatal. For string
            // formatting the markup itself renders as the empty string.
            var map = ResolveOptions(markup.Options);
            if (map.ContainsKey("u:dir"))
                Emit(Mf2ErrorType.BadOption, "The u:dir option is not supported on markup.");
        }

        // ---------------------------------------------------------- selection

        private ImmutableArray<PatternPart>? SelectPattern(SelectMessage message)
        {
            // Resolve selectors one at a time (lazily resolving their declarations),
            // emitting bad-selector per unsupported selector, in source order.
            var selectors = new List<ResolvedValue?>(message.Selectors.Length);
            foreach (var selector in message.Selectors)
            {
                var errorsBefore = Errors.Count;
                var rv = ResolveVariable(selector.Name);
                if (rv.SupportsSelection)
                {
                    selectors.Add(rv);
                }
                else
                {
                    // Conformance-suite semantics: when the ONLY errors from
                    // resolving this selector are unresolved-variable (e.g. an
                    // unannotated $x, or :string passing a fallback through),
                    // no Bad Selector is emitted; any other resolution error
                    // (bad-operand, unknown-function, ...) also gets one.
                    var onlyUnresolved = Errors.Count > errorsBefore;
                    for (var i = errorsBefore; i < Errors.Count; i++)
                    {
                        if (Errors[i].Type != Mf2ErrorType.UnresolvedVariable) { onlyUnresolved = false; break; }
                    }
                    if (!onlyUnresolved)
                        Emit(Mf2ErrorType.BadSelector, $"Selector '${selector.Name}' does not support selection.");
                    selectors.Add(null);
                }
            }

            Variant? best = null;
            foreach (var variant in message.Variants)
            {
                if (!SelectorsMatch(selectors, variant.Keys))
                    continue;
                if (best is null || SelectorsCompare(selectors, variant.Keys, best.Keys))
                    best = variant;
            }

            foreach (var index in _matchErroredSelectors.OrderBy(i => i))
                Emit(Mf2ErrorType.BadSelector, $"Selector #{index + 1} errored during matching and matches only the catch-all key.");

            if (best is null)
            {
                Emit(Mf2ErrorType.MessageFunctionError, "No variant matches the selectors.");
                return null;
            }
            return best.Pattern;
        }

        private bool SelectorsMatch(List<ResolvedValue?> selectors, ImmutableArray<Key> keys)
        {
            for (var i = 0; i < keys.Length; i++)
            {
                if (keys[i] is CatchallKey)
                    continue;
                if (keys[i] is not LiteralKey literal)
                    continue;
                if (i >= selectors.Count)
                    return false;
                var selector = selectors[i];
                if (selector is null)
                    return false; // a bad selector matches no literal key
                if (!SafeMatch(selector, Nfc(literal.Literal.Value), i))
                    return false;
            }
            return true;
        }

        private bool SelectorsCompare(List<ResolvedValue?> selectors, ImmutableArray<Key> keys1, ImmutableArray<Key> keys2)
        {
            for (var i = 0; i < keys1.Length; i++)
            {
                if (i >= keys2.Length || i >= selectors.Count)
                    return false;
                var k1 = keys1[i];
                var k2 = keys2[i];
                var catch1 = k1 is CatchallKey;
                var catch2 = k2 is CatchallKey;
                if (catch1 && !catch2) return false;
                if (!catch1 && catch2) return true;
                if (catch1 && catch2) continue;

                var n1 = k1 is LiteralKey literal1 ? Nfc(literal1.Literal.Value) : string.Empty;
                var n2 = k2 is LiteralKey literal2 ? Nfc(literal2.Literal.Value) : string.Empty;
                if (string.Equals(n1, n2, StringComparison.Ordinal))
                    continue;

                var selector = selectors[i];
                return selector is not null && SafeBetterThan(selector, n1, n2);
            }
            return false;
        }

        private bool SafeMatch(ResolvedValue selector, string key, int selectorIndex)
        {
            try { return selector.MatchKey!(key); }
            catch
            {
                // Per spec (errors.md): an error while calling Match means the
                // selector matches only the catch-all key, and a Bad Selector
                // error is emitted (once per offending selector, after the
                // variant comparison loop in SelectPattern).
                _matchErroredSelectors.Add(selectorIndex);
                return false;
            }
        }

        private static bool SafeBetterThan(ResolvedValue selector, string k1, string k2)
        {
            if (selector.BetterThanKey is null) return false;
            try { return selector.BetterThanKey(k1, k2); }
            catch { return false; }
        }

        // ---------------------------------------------------------- formatting

        private void FormatPattern(ImmutableArray<PatternPart> pattern, StringBuilder sb)
        {
            foreach (var part in pattern)
            {
                switch (part)
                {
                    case Text text:
                        sb.Append(text.Value);
                        break;
                    case ExpressionPart ep:
                        AppendExpression(sb, ep.Expr);
                        break;
                    case MarkupPart mp:
                        ResolveMarkup(mp.M); // renders as "" in a string
                        break;
                }
            }
        }

        private void AppendExpression(StringBuilder sb, Expression expr)
        {
            ResolvedValue rv;
            try
            {
                rv = ResolveExpression(expr, out _);
            }
            catch (Exception ex)
            {
                Emit(Mf2ErrorType.MessageFunctionError, ex.Message);
                sb.Append("{");
                sb.Append(ExpressionFallback(expr));
                sb.Append('}');
                return;
            }

            string formatted;
            if (rv.IsFallback)
            {
                formatted = "{" + rv.FallbackRepresentation + "}";
            }
            else
            {
                try
                {
                    formatted = rv.FormatToString(_culture);
                }
                catch (Exception ex)
                {
                    Emit(Mf2ErrorType.MessageFunctionError, ex.Message);
                    sb.Append("{");
                    sb.Append(ExpressionFallback(expr));
                    sb.Append('}');
                    return;
                }
            }

            if (_options.BidiIsolation == Mf2BidiIsolation.None)
            {
                sb.Append(formatted);
                return;
            }

            // The Default Bidi Strategy.
            var msgDir = _culture.TextInfo.IsRightToLeft ? Mf2Directionality.Rtl : Mf2Directionality.Ltr;
            var dir = rv.Directionality;
            if (dir == Mf2Directionality.Ltr && msgDir == Mf2Directionality.Ltr && !rv.Isolate)
            {
                sb.Append(formatted);
            }
            else if (dir == Mf2Directionality.Ltr)
            {
                sb.Append('\u2066'); sb.Append(formatted); sb.Append('\u2069');
            }
            else if (dir == Mf2Directionality.Rtl)
            {
                sb.Append('\u2067'); sb.Append(formatted); sb.Append('\u2069');
            }
            else
            {
                sb.Append('\u2068'); sb.Append(formatted); sb.Append('\u2069');
            }
        }

        // ---------------------------------------------------------- helpers

        private static string ExpressionFallback(Expression expr) => expr switch
        {
            LiteralExpression le => LiteralFallback(le.Arg.Value),
            VariableExpression ve => "$" + ve.Arg.Name,
            FunctionExpression fe => ":" + fe.Function.Name,
            _ => "\uFFFD",
        };

        // '|' value '|' with '\' and '|' escaped in the value.
        private static string LiteralFallback(string value)
            => "|" + value.Replace("\\", "\\\\").Replace("|", "\\|") + "|";

        internal static string Nfc(string s)
        {
            try { return s.Normalize(NormalizationForm.FormC); }
            catch (ArgumentException) { return s; }
        }
    }
}
