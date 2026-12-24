using System;
using System.Collections.Immutable;
using System.Text;
using MF2.DataModel;
using Attribute = MF2.DataModel.Attribute;

namespace MF2.Syntax;

/// <summary>
/// A single-pass, allocation-conscious recursive-descent parser for the MF2 syntax.
/// Produces the canonical data model (<see cref="Message"/>). Syntax errors are raised
/// via <see cref="Mf2SyntaxException"/>; structural (data-model) errors are raised by
/// <see cref="Validator"/> which runs after parsing.
/// </summary>
internal sealed class Parser
{
    private readonly string _source;
    // A span field cannot live in a class (CS8345); AsSpan() over a string is a
    // cheap ref+length wrapper, computed on demand.
    private ReadOnlySpan<char> _span => _source.AsSpan();
    private int _pos;
    private readonly StringBuilder _sb = new();        // reused for escaped text runs
    private int _textStart;                            // start of the current (unescaped) text run
    private bool _textEscaped;                         // current text run contains an escape

    public Parser(string source)
    {
        _source = source ?? string.Empty;
        _pos = 0;
    }

    // ----- public entry ----------------------------------------------------

    public Message Parse()
    {
        // Probe past the leading optional whitespace ('o') to decide simple vs. complex.
        // The whitespace itself is insignificant for a complex message, but significant
        // (part of the text) for a simple message, so a simple message is re-parsed
        // from the very start below.
        SkipOptionalWhitespace();
        var afterWs = _pos;
        if (AtEnd)
        {
            // Empty or whitespace-only message: a simple message whose pattern is the
            // (significant) whitespace itself, or empty for an empty source.
            _pos = 0;
            var empty = ParsePattern(isQuoted: false);
            return new PatternMessage(ImmutableArray<Declaration>.Empty, empty);
        }

        if (PeekKeyword(".input") || PeekKeyword(".local") || PeekKeyword(".match") || Peek("{{"))
        {
            _pos = afterWs;
            return ParseComplexMessage();
        }

        // 'simple-start-char' deliberately excludes '.' (U+002E): a message whose first
        // non-whitespace character is '.' can only be a complex message, and the keywords
        // above are the only ones that exist. Anything else starting with '.' is ill-formed.
        // ('{' placeholders and '\' escapes have their own simple-start alternatives and
        // are validated by the pattern parser itself.)
        if (Current == '.')
            throw SyntaxError(_pos,
                "A message starting with '.' must be a complex message ('.input', '.local', '.match', or a quoted pattern).");

        // Simple message: the entire source (including leading/trailing whitespace) is the pattern.
        _pos = 0;
        var pattern = ParsePattern(isQuoted: false);
        return new PatternMessage(ImmutableArray<Declaration>.Empty, pattern);
    }

    // ----- complex message -------------------------------------------------

    private Message ParseComplexMessage()
    {
        var decls = ImmutableArray.CreateBuilder<Declaration>();
        while (true)
        {
            SkipOptionalWhitespace();
            if (PeekKeyword(".input")) { decls.Add(ParseInputDeclaration()); continue; }
            if (PeekKeyword(".local")) { decls.Add(ParseLocalDeclaration()); continue; }
            break;
        }

        SkipOptionalWhitespace();
        if (Peek("{{"))
        {
            var pattern = ParseQuotedPattern();
            // complex-message = o *(declaration o) complex-body o  -- only 'o' may follow.
            SkipOptionalWhitespace();
            if (!AtEnd)
                throw SyntaxError(_pos, "Unexpected content after the quoted pattern.");
            return new PatternMessage(decls.ToImmutable(), pattern);
        }

        if (PeekKeyword(".match"))
        {
            var (selectors, variants) = ParseMatcher();
            return new SelectMessage(decls.ToImmutable(), selectors, variants);
        }

        throw SyntaxError(_pos, "Expected a quoted pattern '{{ ... }}' or a '.match' body after the declarations.");
    }

    private Declaration ParseInputDeclaration()
    {
        ConsumeKeyword(".input");
        SkipOptionalWhitespace();
        Expect('{');
        SkipOptionalWhitespace();
        var expr = ParseExpressionBody();
        SkipOptionalWhitespace();
        Expect('}');

        if (expr is not VariableExpression ve)
            throw DataModelError(Mf2ErrorType.BadOperand, _pos,
                "An '.input' declaration must bind a variable, e.g. '.input {$name}'.");

        return new InputDeclaration(ve.Arg.Name, ve);
    }

    private Declaration ParseLocalDeclaration()
    {
        ConsumeKeyword(".local");
        if (!SkipRequiredWhitespace())
            throw SyntaxError(_pos, "Expected whitespace after '.local'.");
        var vr = ParseVariable();
        SkipOptionalWhitespace();
        Expect('=');
        SkipOptionalWhitespace();
        // local-declaration = local s variable o "=" o expression
        // and an expression is '{' ... '}', so both braces belong to the declaration.
        Expect('{');
        SkipOptionalWhitespace();
        var expr = ParseExpressionBody();
        SkipOptionalWhitespace();
        Expect('}');
        return new LocalDeclaration(vr.Name, expr);
    }

    // ----- matcher ---------------------------------------------------------

    private (ImmutableArray<VariableRef> Selectors, ImmutableArray<Variant> Variants) ParseMatcher()
    {
        ConsumeKeyword(".match");
        var selectors = ImmutableArray.CreateBuilder<VariableRef>();

        if (!SkipRequiredWhitespace())
            throw SyntaxError(_pos, "Expected at least one selector after '.match'.");
        selectors.Add(ParseSelector());

        while (true)
        {
            var save = _pos;
            if (!SkipRequiredWhitespace()) break;          // no separating whitespace -> no more selectors
            if (Current == '$') { selectors.Add(ParseSelector()); continue; }
            _pos = save;                                   // whitespace belongs to the first variant's required 's'
            break;
        }

        // First variant requires whitespace ('s') after the selectors.
        if (!SkipRequiredWhitespace())
            throw SyntaxError(_pos, "Expected whitespace before the first variant.");
        if (!IsKeyStart())
            throw SyntaxError(_pos, "Expected a variant key after '.match' selectors.");
        var variants = ImmutableArray.CreateBuilder<Variant>();
        variants.Add(ParseVariant());

        while (true)
        {
            SkipOptionalWhitespace();
            if (AtEnd || !IsKeyStart()) break;
            variants.Add(ParseVariant());
        }

        SkipOptionalWhitespace();
        if (!AtEnd)
            throw SyntaxError(_pos, "Unexpected content after the matcher.");

        return (selectors.ToImmutable(), variants.ToImmutable());
    }

    private VariableRef ParseSelector()
    {
        if (Current != '$')
            throw SyntaxError(_pos, "A selector must be a variable reference, e.g. '$name'.");
        return ParseVariable();
    }

    private Variant ParseVariant()
    {
        var keys = ImmutableArray.CreateBuilder<Key>();
        keys.Add(ParseKey());
        while (true)
        {
            // variant = key *(s key) o quoted-pattern
            // Whitespace may separate keys, but the whitespace before "{{" is the
            // trailing 'o', not a key separator. Only consume it as a separator
            // when another key actually follows.
            var save = _pos;
            if (!SkipRequiredWhitespace()) break;
            if (Peek("{{") || !IsKeyStart()) { _pos = save; break; }
            keys.Add(ParseKey());
        }
        SkipOptionalWhitespace();
        var pattern = ParseQuotedPattern();
        return new Variant(keys.ToImmutable(), pattern);
    }

    private ImmutableArray<PatternPart> ParseQuotedPattern()
    {
        // quoted-pattern = "{{" pattern "}}"; ParsePattern(isQuoted: true)
        // consumes the closing "}}" itself.
        Expect("{{");
        return ParsePattern(isQuoted: true);
    }

    private Key ParseKey()
    {
        if (Current == '*') { Advance(); return CatchallKey.Instance; }
        return new LiteralKey(ParseLiteral());
    }

    // ----- patterns & placeholders ----------------------------------------

    private ImmutableArray<PatternPart> ParsePattern(bool isQuoted)
    {
        var parts = ImmutableArray.CreateBuilder<PatternPart>();
        _textStart = _pos;
        _textEscaped = false;
        var closed = false;
        while (true)
        {
            if (AtEnd)
            {
                if (isQuoted)
                    throw SyntaxError(_pos, "Unterminated quoted pattern; expected '}}'.");
                break;
            }

            var c = Current;
            if (c == '}')
            {
                if (isQuoted)
                {
                    if (Peek(1) == '}')
                    {
                        FlushText(parts);
                        Advance(2);
                        closed = true;
                        break;
                    }
                    throw SyntaxError(_pos, "Unmatched '}' inside quoted pattern; use '}}' to close it.");
                }
                throw SyntaxError(_pos, "Unescaped '}' in text; write '\\}' for a literal '}'.");
            }
            if (c == '{')
            {
                FlushText(parts);
                parts.Add(ParsePlaceholder());
                _textStart = _pos;
                _textEscaped = false;
            }
            else if (c == '\\')
            {
                if (!_textEscaped)
                {
                    // Seed the builder with the plain prefix of this text run.
                    _sb.Clear();
                    _sb.Append(_source.Substring(_textStart, _pos - _textStart));
                    _textEscaped = true;
                }
                Advance();
                if (AtEnd) throw SyntaxError(_pos, "Dangling escape sequence at end of input.");
                var e = Current;
                if (e is '\\' or '{' or '|' or '}')
                {
                    _sb.Append(e);
                    Advance();
                }
                else
                {
                    throw SyntaxError(_pos,
                        $"Invalid escape '\\{e}'; only \\\\, \\{{, \\| and \\}} are allowed.");
                }
            }
            else if (c == '\0')
            {
                throw SyntaxError(_pos, "U+0000 (NUL) is not allowed in text.");
            }
            else
            {
                if (_textEscaped) _sb.Append(c);
                Advance();
            }
        }
        if (!closed)
            FlushText(parts);
        return parts.ToImmutable();
    }

    private void FlushText(ImmutableArray<PatternPart>.Builder parts)
    {
        if (_textEscaped)
        {
            if (_sb.Length > 0)
            {
                parts.Add(new Text(_sb.ToString()));
                _sb.Clear();
            }
        }
        else if (_pos > _textStart)
        {
            // Fast path (the overwhelmingly common case): the text run is a
            // direct slice of the source, one allocation for the string.
            parts.Add(new Text(_source.Substring(_textStart, _pos - _textStart)));
        }
        _textStart = _pos;
        _textEscaped = false;
    }

    private PatternPart ParsePlaceholder()
    {
        // Current is '{'.
        Advance();
        SkipOptionalWhitespace();
        if (Current == '#') return ParseMarkupOpenOrStandalone();
        if (Current == '/') return ParseMarkupClose();

        var expr = ParseExpressionBody();
        SkipOptionalWhitespace();
        Expect('}');
        return new ExpressionPart(expr);
    }

    private PatternPart ParseMarkupOpenOrStandalone()
    {
        Advance(); // '#'
        // No 'o' is permitted between '#' and the identifier.
        var name = ParseIdentifier();
        var options = ParseOptions();
        var attributes = ParseAttributes();
        SkipOptionalWhitespace();
        var kind = MarkupKind.Open;
        if (Current == '/') { Advance(); kind = MarkupKind.Standalone; }
        SkipOptionalWhitespace();
        Expect('}');
        return new MarkupPart(new Markup(kind, name, options, attributes));
    }

    private PatternPart ParseMarkupClose()
    {
        Advance(); // '/'
        // No 'o' is permitted between '/' and the identifier.
        var name = ParseIdentifier();
        var options = ParseOptions();
        var attributes = ParseAttributes();
        SkipOptionalWhitespace();
        Expect('}');
        return new MarkupPart(new Markup(MarkupKind.Close, name, options, attributes));
    }

    // ----- expressions -----------------------------------------------------

    private Expression ParseExpressionBody()
    {
        if (Current == ':')
        {
            var fn = ParseFunctionRef();
            var fnAttrs = ParseAttributes();
            return new FunctionExpression(fn, fnAttrs);
        }

        Operand operand = Current switch
        {
            '|' => ParseQuotedLiteral(),
            '$' => ParseVariable(),
            _ when IsNameChar() => ParseUnquotedLiteral(),  // unquoted-literal = 1*name-char (may start with a digit, '-', '.', ...)
            _ => throw SyntaxError(_pos, "Expected a literal, variable, or function in an expression."),
        };

        // Optional "[s function]": requires whitespace before the ':' annotation.
        var save = _pos;
        FunctionRef? function = null;
        if (SkipRequiredWhitespace() && Current == ':')
            function = ParseFunctionRef();
        else
            _pos = save;

        var attrs = ParseAttributes();
        return operand switch
        {
            Literal lit => new LiteralExpression(lit, function, attrs),
            VariableRef vr => new VariableExpression(vr, function, attrs),
        };
    }

    private FunctionRef ParseFunctionRef()
    {
        Expect(':');
        var name = ParseIdentifier();
        var options = ParseOptions();
        return new FunctionRef(name, options);
    }

    private ImmutableArray<Option> ParseOptions()
    {
        var b = ImmutableArray.CreateBuilder<Option>();
        while (true)
        {
            var save = _pos;
            if (!SkipRequiredWhitespace()) break;
            if (TryParseOption(out var opt))
            {
                for (var i = 0; i < b.Count; i++)
                {
                    if (NameEquals(b[i].Name, opt!.Name))
                        throw DataModelError(Mf2ErrorType.DuplicateOptionName, _pos,
                            $"Duplicate option name '{opt.Name}'.");
                }
                b.Add(opt!);
            }
            else
            {
                _pos = save;
                break;
            }
        }
        return b.ToImmutable();
    }

    private bool TryParseOption(out Option? option)
    {
        var save = _pos;
        if (!TryParseIdentifier(out var name)) { option = default; return false; }
        SkipOptionalWhitespace();
        if (Current != '=') { _pos = save; option = default; return false; }
        Advance(); // '='
        SkipOptionalWhitespace();
        if (!TryParseOptionValue(out var value)) { _pos = save; option = default; return false; }
        option = new Option(name, value!.Value);
        return true;
    }

    private bool TryParseOptionValue(out Operand? value)
    {
        if (Current == '|') { value = ParseQuotedLiteral(); return true; }
        if (Current == '$') { value = ParseVariable(); return true; }
        var start = _pos;
        while (!AtEnd)
        {
            var cp = CurrentCodePoint();
            if (cp < 0 || !Unicode.IsNameChar(cp)) break;
            AdvanceCp(cp);
        }
        if (_pos == start) { value = default; return false; }
        value = new Literal(_source.Substring(start, _pos - start));
        return true;
    }

    private ImmutableArray<Attribute> ParseAttributes()
    {
        var b = ImmutableArray.CreateBuilder<Attribute>();
        while (true)
        {
            var save = _pos;
            if (!SkipRequiredWhitespace()) break;
            if (Current == '@') { b.Add(ParseAttribute()); continue; }
            _pos = save;
            break;
        }
        return b.ToImmutable();
    }

    private Attribute ParseAttribute()
    {
        Advance(); // '@'
        var name = ParseIdentifier();
        var afterName = _pos;
        SkipOptionalWhitespace();
        if (Current == '=')
        {
            Advance();
            SkipOptionalWhitespace();
            return new Attribute(name, ParseLiteral());
        }
        _pos = afterName; // leave the separating whitespace for the next attribute/'s' production
        return new Attribute(name, null);
    }

    // ----- literals, variables, identifiers --------------------------------

    private Literal ParseQuotedLiteral()
    {
        Advance(); // '|'
        var contentStart = _pos;
        StringBuilder? sb = null; // allocated only if an escape is present
        while (true)
        {
            if (AtEnd) throw SyntaxError(_pos, "Unterminated quoted literal; expected '|'.");
            var c = Current;
            if (c == '|')
            {
                var value = sb is null
                    ? _source.Substring(contentStart, _pos - contentStart)
                    : sb.ToString();
                Advance();
                return new Literal(value);
            }
            if (c == '\\')
            {
                if (sb is null)
                {
                    sb = new StringBuilder();
                    sb.Append(_source.Substring(contentStart, _pos - contentStart));
                }
                Advance();
                if (AtEnd) throw SyntaxError(_pos, "Dangling escape in literal.");
                var e = Current;
                if (e is '\\' or '{' or '|' or '}')
                {
                    sb.Append(e);
                    Advance();
                }
                else
                {
                    throw SyntaxError(_pos, $"Invalid escape '\\{e}' in literal; only \\\\, \\{{, \\| and \\}} are allowed.");
                }
            }
            else if (c == '\0')
            {
                throw SyntaxError(_pos, "U+0000 (NUL) is not allowed in a literal.");
            }
            else
            {
                sb?.Append(c);
                Advance();
            }
        }
    }

    private Literal ParseLiteral()
    {
        // literal = quoted-literal / unquoted-literal
        if (Current == '|')
            return ParseQuotedLiteral();
        return ParseUnquotedLiteral();
    }

    private Literal ParseUnquotedLiteral()
    {
        var start = _pos;
        while (!AtEnd)
        {
            var cp = CurrentCodePoint();
            if (cp < 0 || !Unicode.IsNameChar(cp)) break;
            AdvanceCp(cp);
        }
        if (_pos == start)
            throw SyntaxError(_pos, "Expected an unquoted literal (one or more name characters).");
        return new Literal(_source.Substring(start, _pos - start));
    }

    private VariableRef ParseVariable()
    {
        if (Current != '$')
            throw SyntaxError(_pos, "Expected a variable reference, e.g. '$name'.");
        Advance(); // '$'
        if (!TryParseName(out var name))
            throw SyntaxError(_pos, "Expected a variable name after '$'.");
        return new VariableRef(name);
    }

    private string ParseIdentifier()
    {
        if (!TryParseIdentifier(out var id))
            throw SyntaxError(_pos, "Expected an identifier.");
        return id;
    }

    private bool TryParseIdentifier(out string id)
    {
        if (!TryParseName(out var first)) { id = string.Empty; return false; }
        if (Current == ':')
        {
            Advance();
            if (!TryParseName(out var second)) { id = string.Empty; return false; }
            id = first + ":" + second;
            return true;
        }
        id = first;
        return true;
    }

    private bool TryParseName(out string name)
    {
        // name = [bidi] name-start *name-char [bidi]
        // The bidi marks aid presentation and are not part of the name's value.
        var cp = CurrentCodePoint();
        if (cp >= 0 && Unicode.IsGrammarBidi(cp))
        {
            Advance();
            cp = CurrentCodePoint();
        }
        if (cp < 0 || !Unicode.IsNameStart(cp)) { name = string.Empty; return false; }
        var start = _pos;
        AdvanceCp(cp);
        while (!AtEnd)
        {
            cp = CurrentCodePoint();
            if (cp < 0 || !Unicode.IsNameChar(cp)) break;
            AdvanceCp(cp);
        }
        var end = _pos;
        cp = CurrentCodePoint();
        if (cp >= 0 && Unicode.IsGrammarBidi(cp))
            Advance();
        name = _source.Substring(start, end - start);
        return true;
    }

    // ----- low-level cursor ------------------------------------------------

    private bool AtEnd => _pos >= _span.Length;
    private char Current => AtEnd ? '\0' : _span[_pos];
    private char Peek(int n) => (_pos + n < _span.Length) ? _span[_pos + n] : '\0';

    private int CurrentCodePoint()
    {
        if (AtEnd) return -1;
        var c = _span[_pos];
        if (char.IsHighSurrogate(c) && _pos + 1 < _span.Length && char.IsLowSurrogate(_span[_pos + 1]))
            return char.ConvertToUtf32(c, _span[_pos + 1]);
        return c;
    }

    private void Advance() { if (!AtEnd) _pos++; }
    private void Advance(int n) { _pos += n; }
    private void AdvanceCp(int cp) => _pos += cp > 0xFFFF ? 2 : 1;

    private bool IsNameStart() => Unicode.IsNameStart(CurrentCodePoint());
    private bool IsNameChar() => Unicode.IsNameChar(CurrentCodePoint());
    private bool IsKeyStart()
    {
        var cp = CurrentCodePoint();
        // key = literal / "*"; an unquoted literal is 1*name-char, so digit/'-'/'.'
        // starts are keys too (e.g. the numeric key "1").
        return cp is (int)'*' or (int)'|' || Unicode.IsNameChar(cp);
    }

    /// <summary>Name equality is canonical-equivalence (NFC) equality.</summary>
    private static bool NameEquals(string a, string b)
        => a == b || string.Equals(Nfc(a), Nfc(b), StringComparison.Ordinal);

    internal static string Nfc(string s)
    {
        try { return s.Normalize(NormalizationForm.FormC); }
        catch (ArgumentException) { return s; } // unpaired surrogates etc.: compare verbatim
    }

    private void SkipOptionalWhitespace()
    {
        // o = *(ws / bidi) with the grammar's narrow ws and bidi productions.
        while (!AtEnd && (Unicode.IsGrammarWhitespace(CurrentCodePoint()) || Unicode.IsGrammarBidi(CurrentCodePoint())))
            Advance();
    }

    /// <summary>Consumes optional bidi, exactly one required whitespace, then optional whitespace/bidi.
    /// Returns false if no required whitespace was present.</summary>
    private bool SkipRequiredWhitespace()
    {
        // s = *bidi ws o
        while (!AtEnd && Unicode.IsGrammarBidi(CurrentCodePoint())) Advance();
        if (AtEnd || !Unicode.IsGrammarWhitespace(CurrentCodePoint())) return false;
        Advance();
        while (!AtEnd && (Unicode.IsGrammarWhitespace(CurrentCodePoint()) || Unicode.IsGrammarBidi(CurrentCodePoint()))) Advance();
        return true;
    }

    private bool Peek(ReadOnlySpan<char> prefix)
        => _pos + prefix.Length <= _span.Length && _span.Slice(_pos, prefix.Length).SequenceEqual(prefix);

    private bool Peek(string prefix) => Peek(prefix.AsSpan());

    private bool PeekKeyword(ReadOnlySpan<char> keyword)
        => _pos + keyword.Length <= _span.Length && _span.Slice(_pos, keyword.Length).SequenceEqual(keyword);

    private bool PeekKeyword(string keyword) => PeekKeyword(keyword.AsSpan());

    private void ConsumeKeyword(string keyword)
    {
        var kw = keyword.AsSpan();
        if (!Peek(kw))
            throw SyntaxError(_pos, $"Expected '{keyword}'.");
        _pos += kw.Length;
    }

    private void Expect(char c)
    {
        if (Current != c)
            throw SyntaxError(_pos, $"Expected '{c}'.");
        Advance();
    }

    private void Expect(string s)
    {
        var span = s.AsSpan();
        if (!Peek(span))
            throw SyntaxError(_pos, $"Expected \"{s}\".");
        _pos += s.Length;
    }

    // ----- diagnostics -----------------------------------------------------

    private Mf2SyntaxException SyntaxError(int offset, string message)
        => new(_source, offset, message);

    private Mf2DataModelException DataModelError(Mf2ErrorType type, int offset, string message)
        => new(type, _source, offset, message);
}
