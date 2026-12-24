using System.Collections.Concurrent;
using System.Globalization;
using Alrev.Intl.Abstractions.PluralRules;
using Alrev.Intl.PluralRules;
using Alrev.Intl.PluralRules.Globalization.Cardinals;
using Alrev.Intl.PluralRules.Globalization.Ordinals;
using MF2.BuildingBlocks;

namespace MF2.Globalization;

/// <summary>
/// CLDR plural/ordinal category selection backed by the
/// <c>Alrev.Intl.PluralRules</c> NuGet package. This is the default provider
/// for <see cref="Mf2Globalization.CreateRegistry()"/>; swap it (via
/// <see cref="Mf2GlobalizationOptions.PluralRules"/>) for
/// <c>MeziantouPluralRules</c> from MF2.Globalization.Meziantou or any other
/// <see cref="IMf2PluralRules"/> implementation. Instances are cached per
/// culture name and are safe for concurrent formatting.
/// </summary>
public sealed class AlrevPluralRules : IMf2PluralRules
{
    private static readonly PluralRulesEvaluator Evaluator = new(
        new PluralRulesCardinalResourceLocalizer(),
        new PluralRulesOrdinalResourceLocalizer());

    private static readonly ConcurrentDictionary<string, AlrevPluralRules> Cache =
        new(StringComparer.Ordinal);

    private AlrevPluralRules(CultureInfo culture) => Culture = culture;

    /// <inheritdoc/>
    public CultureInfo Culture { get; }

    /// <summary>Returns the (cached) provider for <paramref name="culture"/>.</summary>
    public static AlrevPluralRules ForCulture(CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(culture);
        return Cache.GetOrAdd(
            culture.Name,
            static name => new AlrevPluralRules(CultureInfo.GetCultureInfo(name)));
    }

    /// <inheritdoc/>
    public string SelectCardinal(Mf2PluralOperands operands)
        => Map(Evaluator.Evaluate(
            operands.ToOperandString(), PluralRulesTypeValues.Cardinal, Culture));

    /// <inheritdoc/>
    public string SelectOrdinal(Mf2PluralOperands operands)
        => Map(Evaluator.Evaluate(
            operands.ToOperandString(), PluralRulesTypeValues.Ordinal, Culture));

    private static string Map(PluralRulesValues value) => value switch
    {
        PluralRulesValues.Zero => "zero",
        PluralRulesValues.One => "one",
        PluralRulesValues.Two => "two",
        PluralRulesValues.Few => "few",
        PluralRulesValues.Many => "many",
        _ => "other",
    };
}
