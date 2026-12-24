using System.Collections.Concurrent;
using System.Globalization;
using MF2.BuildingBlocks;
using PluralCategory = Meziantou.Framework.Globalization.PluralCategory;
using PluralOperands = Meziantou.Framework.Globalization.PluralOperands;
using PluralRuleType = Meziantou.Framework.Globalization.PluralRuleType;
using PluralRulesApi = Meziantou.Framework.Globalization.PluralRules;

namespace MF2.Globalization;

/// <summary>
/// CLDR plural/ordinal category selection backed by the
/// <c>Meziantou.Framework.Globalization.PluralRules</c> NuGet package — the
/// alternative to MF2.Globalization's default Alrev-backed provider, for
/// net10.0+ consumers. Wire it in as the plural factory:
///
/// <code>
/// var options = new Mf2GlobalizationOptions { PluralRules = MeziantouPluralRules.ForCulture };
/// var registry = Mf2Globalization.CreateRegistry(options);
/// </code>
///
/// Instances are cached per culture name and are safe for concurrent formatting.
/// </summary>
public sealed class MeziantouPluralRules : IMf2PluralRules
{
    private static readonly ConcurrentDictionary<string, MeziantouPluralRules> Cache =
        new(StringComparer.Ordinal);

    private readonly PluralRulesApi _cardinal;
    private readonly PluralRulesApi _ordinal;

    private MeziantouPluralRules(CultureInfo culture)
    {
        Culture = culture;
        _cardinal = PluralRulesApi.Get(culture, PluralRuleType.Cardinal);
        _ordinal = PluralRulesApi.Get(culture, PluralRuleType.Ordinal);
    }

    /// <inheritdoc/>
    public CultureInfo Culture { get; }

    /// <summary>Returns the (cached) provider for <paramref name="culture"/>.</summary>
    public static MeziantouPluralRules ForCulture(CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(culture);
        return Cache.GetOrAdd(
            culture.Name,
            static name => new MeziantouPluralRules(CultureInfo.GetCultureInfo(name)));
    }

    /// <inheritdoc/>
    public string SelectCardinal(Mf2PluralOperands operands)
        => Map(_cardinal.Select(PluralOperands.Parse(operands.ToOperandString().AsSpan())));

    /// <inheritdoc/>
    public string SelectOrdinal(Mf2PluralOperands operands)
        => Map(_ordinal.Select(PluralOperands.Parse(operands.ToOperandString().AsSpan())));

    private static string Map(PluralCategory category) => category switch
    {
        PluralCategory.Zero => "zero",
        PluralCategory.One => "one",
        PluralCategory.Two => "two",
        PluralCategory.Few => "few",
        PluralCategory.Many => "many",
        _ => "other",
    };
}
