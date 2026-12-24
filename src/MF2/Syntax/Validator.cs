using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using MF2.DataModel;

namespace MF2.Syntax;

/// <summary>
/// Enforces the MF2 data-model (validity) constraints that go beyond pure grammar
/// well-formedness: duplicate declarations (including the implicit-declaration rules),
/// variant/selector consistency, and the requirement that every selector reference
/// an annotated declaration. All name/key comparisons are canonical-equivalence
/// (NFC-insensitive) comparisons, per the spec's name-equality rules.
/// </summary>
internal static class Validator
{
    public static void Validate(Message message, string source)
    {
        ValidateDeclarations(message.Declarations, source);
        if (message is SelectMessage sm)
            ValidateSelect(sm, source);
    }

    private static void ValidateDeclarations(ImmutableArray<Declaration> decls, string source)
    {
        var byName = new Dictionary<string, Declaration>(StringComparer.Ordinal);
        // Referenced-variable sets computed once per declaration (this is the
        // validator's hot loop on declaration-heavy messages).
        var referenced = new HashSet<string>[decls.Length];
        for (var i = 0; i < decls.Length; i++)
        {
            var d = decls[i];
            var key = Nfc(d.Name);
            var vars = VariablesIn(d);
            referenced[i] = vars;

            if (byName.ContainsKey(key))
                throw DataModel(Mf2ErrorType.DuplicateDeclaration, source,
                    "Variable '${0}' is declared more than once.", d.Name);

            // A declaration MUST NOT bind a variable that appears anywhere within a
            // previous declaration (referencing an external variable implicitly
            // declares it, so it can no longer be declared explicitly).
            for (var j = 0; j < i; j++)
            {
                if (referenced[j].Contains(key))
                    throw DataModel(Mf2ErrorType.DuplicateDeclaration, source,
                        "Variable '${0}' is referenced by a previous declaration and cannot be redeclared.", d.Name);
            }

            // Self-reference rules differ by declaration kind:
            //  - local:  must not bind a variable appearing anywhere in its expression;
            //  - input:  must not bind a variable appearing in the *function* of its
            //            variable-expression (the operand variable itself is the binding).
            if (d is InputDeclaration input)
            {
                if (FunctionVariablesIn(input.Value).Contains(key))
                    throw DataModel(Mf2ErrorType.DuplicateDeclaration, source,
                        "Declaration of '${0}' refers to itself in its function.", d.Name);
            }
            else if (vars.Contains(key))
            {
                throw DataModel(Mf2ErrorType.DuplicateDeclaration, source,
                    "Declaration of '${0}' refers to itself.", d.Name);
            }

            byName[key] = d;
        }
    }

    private static void ValidateSelect(SelectMessage sm, string source)
    {
        if (sm.Selectors.Length == 0)
            throw new Mf2SyntaxException(source, 0, "A '.match' message requires at least one selector.");
        if (sm.Variants.Length == 0)
            throw new Mf2SyntaxException(source, 0, "A '.match' message requires at least one variant.");

        var byName = new Dictionary<string, Declaration>(StringComparer.Ordinal);
        foreach (var d in sm.Declarations)
            byName[Nfc(d.Name)] = d;

        // Variant key mismatch + missing fallback variant.
        var hasFallback = false;
        foreach (var v in sm.Variants)
        {
            if (v.Keys.Length != sm.Selectors.Length)
                throw DataModel(Mf2ErrorType.VariantKeyMismatch, source,
                    "Variant has {0} key(s) but the matcher has {1} selector(s).",
                    v.Keys.Length, sm.Selectors.Length);

            var allCatchall = true;
            for (var k = 0; k < v.Keys.Length; k++)
            {
                if (v.Keys[k] is not CatchallKey) { allCatchall = false; break; }
            }
            if (allCatchall)
                hasFallback = true;
        }

        if (!hasFallback)
            throw DataModel(Mf2ErrorType.MissingFallbackVariant, source,
                "No variant consists entirely of catch-all '*' keys.");

        // Missing selector annotation: each selector must directly or indirectly
        // reference a declaration carrying a function.
        foreach (var sel in sm.Selectors)
        {
            if (!ReferencesAnnotatedFunction(sel.Name, byName, new HashSet<string>(StringComparer.Ordinal)))
                throw DataModel(Mf2ErrorType.MissingSelectorAnnotation, source,
                    "Selector '${0}' does not reference a declaration with a function.", sel.Name);
        }

        // Duplicate variant: identical key lists (literal keys compared after NFC).
        // Normalize each variant's keys once (null marks the catch-all).
        var normalizedKeys = new string?[sm.Variants.Length][];
        for (var i = 0; i < sm.Variants.Length; i++)
        {
            var keys = sm.Variants[i].Keys;
            var arr = new string?[keys.Length];
            for (var k = 0; k < keys.Length; k++)
                arr[k] = keys[k] is LiteralKey lk ? Nfc(lk.Literal.Value) : null;
            normalizedKeys[i] = arr;
        }
        for (var i = 0; i < sm.Variants.Length; i++)
        {
            for (var j = i + 1; j < sm.Variants.Length; j++)
            {
                var a = normalizedKeys[i];
                var b = normalizedKeys[j];
                if (a.Length != b.Length) continue;
                var equal = true;
                for (var k = 0; k < a.Length; k++)
                {
                    if (!string.Equals(a[k], b[k], StringComparison.Ordinal)) { equal = false; break; }
                }
                if (equal)
                    throw DataModel(Mf2ErrorType.DuplicateVariant, source, "Two variants use an identical set of keys.");
            }
        }
    }

    private static bool ReferencesAnnotatedFunction(string name, Dictionary<string, Declaration> byName, HashSet<string> visiting)
    {
        var key = Nfc(name);
        if (!byName.TryGetValue(key, out var decl)) return false;
        if (!visiting.Add(key)) return false; // cycle guard (invalid messages only)

        var expr = ExpressionOf(decl);
        if (HasFunction(expr)) return true;

        // Follow a variable operand to the declaration it references
        // (this is the "indirectly references" half of the rule).
        if (expr is VariableExpression ve && ReferencesAnnotatedFunction(ve.Arg.Name, byName, visiting))
            return true;

        return false;
    }

    private static bool HasFunction(Expression e) => e switch
    {
        LiteralExpression le => le.Function is not null,
        VariableExpression ve => ve.Function is not null,
        FunctionExpression => true,
        _ => false,
    };

    private static Expression ExpressionOf(Declaration d) => d switch
    {
        InputDeclaration id => id.Value,
        LocalDeclaration ld => ld.Value,
        _ => throw new InvalidOperationException("Unknown declaration kind."),
    };

    /// <summary>All variable names (NFC-normalized) referenced by a declaration's expression,
    /// including an input declaration's operand variable (its implicit declaration).</summary>
    private static HashSet<string> VariablesIn(Declaration d)
        => VariablesIn(ExpressionOf(d));

    private static HashSet<string> VariablesIn(Expression expr)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        Collect(expr, set);
        return set;
    }

    /// <summary>Variables referenced by the function (its options) of a variable-expression.
    /// Attributes carry literals only, so they cannot reference variables.</summary>
    private static HashSet<string> FunctionVariablesIn(VariableExpression ve)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        CollectOptions(ve.Function, set);
        return set;
    }

    private static void Collect(Expression expr, HashSet<string> set)
    {
        switch (expr)
        {
            case LiteralExpression le:
                CollectOptions(le.Function, set);
                break;
            case VariableExpression ve:
                set.Add(Nfc(ve.Arg.Name));
                CollectOptions(ve.Function, set);
                break;
            case FunctionExpression fe:
                CollectOptions(fe.Function, set);
                break;
        }
    }

    private static void CollectOptions(FunctionRef? fn, HashSet<string> set)
    {
        if (fn is null) return;
        foreach (var o in fn.Options)
        {
            if (o.Value is VariableRef vr)
                set.Add(Nfc(vr.Name));
        }
    }

    internal static string Nfc(string s)
    {
        try { return s.Normalize(NormalizationForm.FormC); }
        catch (ArgumentException) { return s; } // unpaired surrogates etc.: compare verbatim
    }

    private static Mf2DataModelException DataModel(Mf2ErrorType type, string source, string message, params object[] args)
        => new(type, source, 0, args.Length == 0 ? message : string.Format(CultureInfo.InvariantCulture, message, args));
}
