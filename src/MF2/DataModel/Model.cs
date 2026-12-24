using System.Collections.Immutable;

namespace MF2.DataModel;

/*
 * MessageFormat 2.0 interchange data model (spec/data-model/message.json),
 * expressed with C# 15 union types. Every "union" in the model is a `union`
 * declaration over the case records; case values convert implicitly to the
 * union type, and consumers pattern-match with exhaustive switch expressions
 * (the compiler verifies every case is handled):
 *
 *   Operand     = Literal | VariableRef
 *   Expression  = LiteralExpression | VariableExpression | FunctionExpression
 *   Key         = CatchallKey | LiteralKey
 *   PatternPart = Text | ExpressionPart | MarkupPart
 *   Declaration = InputDeclaration | LocalDeclaration
 *   Message     = PatternMessage | SelectMessage
 *
 * The union-support types (UnionAttribute, IUnion) come from the Polyfill
 * package on downlevel targets, so this code reads exactly as it would
 * targeting net11.0 while also building for netstandard2.0.
 *
 * All collections are immutable and preserve source order.
 */

#region Operands

/// <summary>A literal value. <see cref="Value"/> is the cooked (escape-processed) text.</summary>
public sealed record Literal(string Value)
{
    /// <summary>Returns the cooked string value.</summary>
    public override string ToString() => Value;
}

/// <summary>A reference to a variable. <see cref="Name"/> excludes the leading <c>$</c> sigil.</summary>
public sealed record VariableRef(string Name)
{
    /// <summary>Returns the variable reference as written (<c>$name</c>).</summary>
    public override string ToString() => "$" + Name;
}

/// <summary>An operand of an expression: a literal value or a variable reference.</summary>
public union Operand(Literal, VariableRef);

#endregion

#region Annotations

/// <summary>A single option on a function or markup annotation: <c>name=value</c>.</summary>
public sealed record Option(string Name, Operand Value);

/// <summary>
/// A single attribute on an expression or markup. When <see cref="Value"/> is
/// <see langword="null"/> the attribute was written without a value (i.e. it is "true").
/// </summary>
public sealed record Attribute(string Name, Literal? Value = null);

/// <summary>A function reference, e.g. <c>:number</c>. <see cref="Name"/> excludes the leading <c>:</c>.</summary>
public sealed record FunctionRef(string Name, ImmutableArray<Option> Options)
{
    public FunctionRef(string name) : this(name, ImmutableArray<Option>.Empty) { }
}

#endregion

#region Expressions

/// <summary>An expression whose operand is a literal, optionally annotated with a function.</summary>
public sealed record LiteralExpression(Literal Arg, FunctionRef? Function, ImmutableArray<Attribute> Attributes);

/// <summary>An expression whose operand is a variable, optionally annotated with a function.</summary>
public sealed record VariableExpression(VariableRef Arg, FunctionRef? Function, ImmutableArray<Attribute> Attributes);

/// <summary>An expression that is a function with no operand.</summary>
public sealed record FunctionExpression(FunctionRef Function, ImmutableArray<Attribute> Attributes);

/// <summary>
/// A placeholder expression: a literal and/or variable operand,
/// optionally annotated with a function.
/// </summary>
public union Expression(LiteralExpression, VariableExpression, FunctionExpression);

#endregion

#region Markup

/// <summary>The flavour of a markup annotation.</summary>
public enum MarkupKind
{
    /// <summary>An opening tag: <c>{#name ...}</c>.</summary>
    Open,
    /// <summary>A self-closing tag: <c>{#name ... /}</c>.</summary>
    Standalone,
    /// <summary>A closing tag: <c>{/name ...}</c>.</summary>
    Close,
}

/// <summary>A markup annotation such as <c>{#b}</c>, <c>{#b /}</c> or <c>{/b}</c>.</summary>
public sealed record Markup(
    MarkupKind Kind,
    string Name,
    ImmutableArray<Option> Options,
    ImmutableArray<Attribute> Attributes)
{
    public Markup(MarkupKind kind, string name)
        : this(kind, name, ImmutableArray<Option>.Empty, ImmutableArray<Attribute>.Empty) { }
}

#endregion

#region Keys & Variants

/// <summary>The catch-all variant key <c>*</c>.</summary>
public sealed record CatchallKey
{
    /// <summary>The singleton catch-all key.</summary>
    public static CatchallKey Instance { get; } = new();
}

/// <summary>A literal variant key (e.g. <c>one</c>, <c>|1|</c>).</summary>
public sealed record LiteralKey(Literal Literal)
{
    public LiteralKey(string value) : this(new Literal(value)) { }
}

/// <summary>A key on a variant: either the catch-all <c>*</c> or a literal.</summary>
public union Key(CatchallKey, LiteralKey);

/// <summary>A selectable alternative: a list of keys (one per selector) and its pattern.</summary>
public sealed record Variant(ImmutableArray<Key> Keys, ImmutableArray<PatternPart> Pattern);

#endregion

#region Pattern

/// <summary>A run of literal text. Never empty in a well-formed pattern.</summary>
public sealed record Text(string Value)
{
    public override string ToString() => Value;
}

/// <summary>An expression placeholder.</summary>
public sealed record ExpressionPart(Expression Expr);

/// <summary>A markup placeholder.</summary>
public sealed record MarkupPart(Markup M);

/// <summary>One element of a pattern: a text run, an expression, or a markup annotation.</summary>
public union PatternPart(Text, ExpressionPart, MarkupPart);

#endregion

#region Declarations & Messages

/// <summary>Binds an external (input) variable, optionally through a function.</summary>
public sealed record InputDeclaration(string Name, VariableExpression Value);

/// <summary>Binds a local variable to the resolved value of an expression.</summary>
public sealed record LocalDeclaration(string Name, Expression Value);

/// <summary>A top-level binding of a variable name to a value.</summary>
public union Declaration(InputDeclaration, LocalDeclaration);

public static class DeclarationExtensions
{
    extension(Declaration declaration)
    {
        /// <summary>The variable name, excluding the <c>$</c> sigil.</summary>
        public string Name => declaration switch
        {
            InputDeclaration input => input.Name,
            LocalDeclaration local => local.Name,
        };
    }
}

/// <summary>A message that resolves to a single pattern.</summary>
public sealed record PatternMessage(ImmutableArray<Declaration> Declarations, ImmutableArray<PatternPart> Pattern);

/// <summary>A message that selects one of several variants based on selector values.</summary>
public sealed record SelectMessage(
    ImmutableArray<Declaration> Declarations,
    ImmutableArray<VariableRef> Selectors,
    ImmutableArray<Variant> Variants);

/// <summary>A parsed message: either a single pattern or a selection over variants.</summary>
public union Message(PatternMessage, SelectMessage);

public static class MessageExtensions
{
    extension(Message message)
    {
        /// <summary>Declarations in source order (may be empty).</summary>
        public ImmutableArray<Declaration> Declarations => message switch
        {
            PatternMessage pattern => pattern.Declarations,
            SelectMessage select => select.Declarations,
        };
    }
}

public static class ExpressionExtensions
{
    extension(Expression expression)
    {
        /// <summary>Attributes attached to the expression, in source order.</summary>
        public ImmutableArray<Attribute> Attributes => expression switch
        {
            LiteralExpression literal => literal.Attributes,
            VariableExpression variable => variable.Attributes,
            FunctionExpression function => function.Attributes,
        };
    }
}

#endregion
