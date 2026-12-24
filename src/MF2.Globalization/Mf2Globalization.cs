using System.Globalization;
using MF2.BuildingBlocks;
using MF2.Formatting;

namespace MF2.Globalization;

/// <summary>Options for the .NET-backed MF2 default functions.</summary>
public sealed class Mf2GlobalizationOptions
{
    /// <summary>
    /// Plural/ordinal rule provider factory, called with the formatting
    /// culture. Null (the default) means <see cref="AlrevPluralRules.ForCulture"/>:
    /// CLDR rules backed by the <c>Alrev.Intl.PluralRules</c> NuGet package
    /// (this repo ships no plural-rule definitions of its own). Supply your
    /// own factory to use another provider — e.g.
    /// <c>MeziantouPluralRules.ForCulture</c> from the
    /// <c>MF2.Globalization.Meziantou</c> package — or a test double.
    /// </summary>
    public Func<CultureInfo, IMf2PluralRules>? PluralRules { get; init; }

    /// <summary>
    /// When true (the default, and the spec behaviour), string operands of numeric
    /// functions must match the MF2 <c>number-literal</c> production exactly.
    /// When false, invariant <see cref="decimal.TryParse(string, out decimal)"/>
    /// shapes (leading <c>+</c>, thousands separators are still rejected) are also
    /// accepted for variable-supplied strings.
    /// </summary>
    public bool StrictNumberLiterals { get; init; } = true;
}

/// <summary>
/// Ready-to-use .NET-backed MF2 default functions, built on
/// <see cref="System.Globalization"/> plus CLDR plural rules backed by the
/// Alrev.Intl.PluralRules NuGet package (swappable): <c>:number</c>, <c>:integer</c>, <c>:offset</c>,
/// <c>:percent</c>, <c>:currency</c>, <c>:datetime</c>, <c>:date</c>, <c>:time</c>
/// (and <c>:string</c> from the core defaults). This is the package to use when
/// you want spec-shaped number/date formatting without writing handlers:
/// consumers register these and only customize where they have strange needs.
/// </summary>
public static class Mf2Globalization
{
    /// <summary>
    /// Creates a registry containing <c>:string</c> plus all globalization-backed
    /// default functions, configured by <paramref name="options"/>.
    /// </summary>
    public static Mf2FunctionRegistry CreateRegistry(Mf2GlobalizationOptions? options = null)
    {
        var functions = new NumberFunctions(options ?? new Mf2GlobalizationOptions());
        var temporal = new DateTimeFunctions();
        return Mf2FunctionRegistry.CreateDefault()
            .Register("number", functions.Number)
            .Register("integer", functions.Integer)
            .Register("offset", functions.Offset)
            .Register("percent", functions.Percent)
            .Register("currency", functions.Currency)
            .Register("datetime", temporal.DateTime)
            .Register("date", temporal.Date)
            .Register("time", temporal.Time);
    }

    /// <summary>The <c>:number</c> handler with default options, for pick-and-choose registration.</summary>
    public static Mf2FunctionHandler Number { get; } = new NumberFunctions(new Mf2GlobalizationOptions()).Number;

    /// <summary>The <c>:integer</c> handler with default options.</summary>
    public static Mf2FunctionHandler Integer { get; } = new NumberFunctions(new Mf2GlobalizationOptions()).Integer;

    /// <summary>The <c>:offset</c> handler with default options.</summary>
    public static Mf2FunctionHandler Offset { get; } = new NumberFunctions(new Mf2GlobalizationOptions()).Offset;

    /// <summary>The <c>:percent</c> handler with default options.</summary>
    public static Mf2FunctionHandler Percent { get; } = new NumberFunctions(new Mf2GlobalizationOptions()).Percent;

    /// <summary>The <c>:currency</c> handler with default options.</summary>
    public static Mf2FunctionHandler Currency { get; } = new NumberFunctions(new Mf2GlobalizationOptions()).Currency;

    /// <summary>The <c>:datetime</c> handler.</summary>
    public static Mf2FunctionHandler DateTime { get; } = new DateTimeFunctions().DateTime;

    /// <summary>The <c>:date</c> handler.</summary>
    public static Mf2FunctionHandler Date { get; } = new DateTimeFunctions().Date;

    /// <summary>The <c>:time</c> handler.</summary>
    public static Mf2FunctionHandler Time { get; } = new DateTimeFunctions().Time;
}
