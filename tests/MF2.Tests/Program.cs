using System.Globalization;
using MF2;
using MF2.DataModel;
using MF2.BuildingBlocks;
using MF2.Formatting;
using MF2.Globalization;

// Focused API tests for behaviours not exercised by the official conformance suites:
// custom function registration, typed handler errors, matcher ranking (BetterThan),
// fallback-value escaping/propagation, and culture/bidi options.

var passed = 0;
var failed = 0;

void Check(bool condition, string name)
{
    if (condition) { passed++; Console.WriteLine($"PASS {name}"); }
    else { failed++; Console.WriteLine($"FAIL {name}"); }
}

void Eq<T>(T expected, T actual, string name)
{
    var ok = EqualityComparer<T>.Default.Equals(expected, actual);
    if (!ok) Console.WriteLine($"  expected: {expected}\n  actual:   {actual}");
    Check(ok, name);
}

void ErrorsEq(FormatResult result, string name, params Mf2ErrorType[] expected)
{
    var actual = result.Errors.Select(e => e.Type).ToArray();
    var ok = expected.SequenceEqual(actual);
    if (!ok)
        Console.WriteLine($"  expected errors: [{string.Join(", ", expected)}]\n  actual errors:   [{string.Join(", ", actual)}]");
    Check(ok, name);
}

FormatterOptions Opts(Mf2FunctionRegistry? functions = null, string locale = "en-US", Mf2BidiIsolation bidi = Mf2BidiIsolation.None)
    => new()
    {
        Locale = CultureInfo.GetCultureInfo(locale),
        BidiIsolation = bidi,
        Functions = functions ?? Mf2FunctionRegistry.CreateDefault(),
    };

Dictionary<string, object?> Vars(params (string, object?)[] pairs)
{
    var d = new Dictionary<string, object?>();
    foreach (var (k, v) in pairs) d[k] = v;
    return d;
}

// --- parsing / data model -------------------------------------------------

var simple = MessageFormatParser.Parse("Hello {$name}!");
Check(simple is PatternMessage, "parse: simple message is a pattern message");
if (simple is PatternMessage pm)
{
    Eq(3, pm.Pattern.Length, "parse: simple pattern part count");
    Check(pm.Pattern[1] is ExpressionPart, "parse: middle part is an expression");
    Eq(0, pm.Declarations.Length, "parse: simple message has no declarations");
}

var select = MessageFormatParser.Parse(".input {$n :choice} .match $n one {{one}} * {{other}}");
Check(select is SelectMessage, "parse: matcher message is a select message");
if (select is SelectMessage sm)
{
    Eq(1, sm.Selectors.Length, "parse: selector count");
    Eq("n", sm.Selectors[0].Name, "parse: selector name excludes $");
    Eq(2, sm.Variants.Length, "parse: variant count");
    Check(sm.Variants[1].Keys[0] is CatchallKey, "parse: '*' key is the catch-all");
}

var okParse = MessageFormatParser.TryParse(".local $x = {$x} {{}}", out _, out var dupErr);
Check(!okParse && dupErr is Mf2DataModelException && dupErr.ErrorType == Mf2ErrorType.DuplicateDeclaration,
    "parse: self-referencing local is a duplicate-declaration");

try
{
    MessageFormatParser.Parse("hello {");
    Check(false, "parse: unterminated placeholder throws");
}
catch (Mf2SyntaxException ex)
{
    Check(ex.ErrorType == Mf2ErrorType.SyntaxError && ex.Offset > 0 && ex.Line >= 0,
        "parse: syntax error carries type and location");
}

// --- basic formatting -----------------------------------------------------

var hello = MessageFormatter.Format("Hello {$name}!", Vars(("name", "World")), Opts());
Eq("Hello World!", hello.Value, "format: variable substitution");
Check(hello.IsSuccess, "format: clean result has no errors");

var missing = MessageFormatter.Format("Hello {$name}!", Vars(), Opts());
Eq("Hello {$name}!", missing.Value, "format: unresolved variable falls back to {$name}");
ErrorsEq(missing, "format: unresolved variable error", Mf2ErrorType.UnresolvedVariable);

Eq("\n hello\t", MessageFormatter.Format("\n hello\t", Vars(), Opts()).Value,
    "format: simple-message whitespace is significant");
Eq("hi", MessageFormatter.Format("  {{hi}}  ", Vars(), Opts()).Value,
    "format: complex-message whitespace is insignificant");
Eq("1,3", MessageFormatter.Format("{$n}", Vars(("n", 1.3)), Opts(locale: "fr-FR")).Value,
    "format: numeric variables render in the formatting culture");

// --- custom functions -----------------------------------------------------

var upper = Mf2FunctionRegistry.Empty.Register("uppercase", (ctx, operand, options) =>
{
    if (operand is null)
        throw new Mf2FunctionException(Mf2ErrorType.BadOperand, ":uppercase requires an operand.");
    var text = operand.FormatToString(ctx.Locale).ToUpperInvariant();
    return ResolvedValue.FromText(text, unwrapped: text);
});
Eq("shout: HI", MessageFormatter.Format(".input {$s :uppercase} {{shout: {$s}}}", Vars(("s", "hi")), Opts(upper)).Value,
    "functions: custom function in an input declaration");
var noOperand = MessageFormatter.Format("{:uppercase}", Vars(), Opts(upper));
Eq("{:uppercase}", noOperand.Value, "functions: typed handler error falls back");
ErrorsEq(noOperand, "functions: bad-operand error type", Mf2ErrorType.BadOperand);

var repeat = Mf2FunctionRegistry.Empty.Register("repeat", (ctx, operand, options) =>
{
    if (operand is null || !options.TryGetValue("times", out var times) ||
        !int.TryParse(times.FormatToString(ctx.Locale), out var count))
        throw new Mf2FunctionException(Mf2ErrorType.BadOption, ":repeat requires a numeric 'times' option.");
    var text = string.Concat(Enumerable.Repeat(operand.FormatToString(ctx.Locale), count));
    return ResolvedValue.FromText(text, unwrapped: text);
});
Eq("ababab", MessageFormatter.Format("{ab :repeat times=$n}", Vars(("n", 3)), Opts(repeat)).Value,
    "functions: variable option value");
var badOption = MessageFormatter.Format("{ab :repeat times=$missing}", Vars(), Opts(repeat));
Eq("{|ab|}", badOption.Value, "functions: unresolvable option falls back to the operand");
ErrorsEq(badOption, "functions: option failure error sequence",
    Mf2ErrorType.UnresolvedVariable, Mf2ErrorType.BadOption, Mf2ErrorType.BadOption);

// A localization handler delegated to System.Globalization (the intended extension
// point for :number/:datetime etc. — this library implements no locale rules itself).
var number = Mf2FunctionRegistry.Empty.Register("number", (ctx, operand, options) =>
{
    var text = operand?.FormatToString(CultureInfo.InvariantCulture) ?? "";
    if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
        throw new Mf2FunctionException(Mf2ErrorType.BadOperand, $"'{text}' is not a number.");
    return ResolvedValue.FromText(value.ToString(ctx.Locale), unwrapped: value);
});
Eq("4,2", MessageFormatter.Format("{4.2 :number}", Vars(), Opts(number, locale: "fr-FR")).Value,
    "functions: delegated :number handler uses the culture");
var badNumber = MessageFormatter.Format("{horse :number}", Vars(), Opts(number));
Eq("{|horse|}", badNumber.Value, "functions: bad operand falls back to |literal|");
ErrorsEq(badNumber, "functions: bad-operand from handler", Mf2ErrorType.BadOperand);

// --- matcher ranking (Match / BetterThan) ---------------------------------

var pick = Mf2FunctionRegistry.Empty.Register("pick", (ctx, operand, options) =>
{
    var text = operand!.FormatToString(ctx.Locale);
    return ResolvedValue.FromText(text,
        unwrapped: text,
        matchKey: key => key == text || key == "any",
        betterThanKey: (k1, k2) => k1 == text && k2 != text);
});
Eq("exact", MessageFormatter.Format(
        ".input {$v :pick} .match $v * {{catchall}} any {{any}} exact {{exact}}",
        Vars(("v", "exact")), Opts(pick)).Value,
    "select: exact key beats 'any' beats catch-all");
Eq("exact", MessageFormatter.Format(
        ".input {$v :pick} .match $v exact {{exact}} any {{any}} * {{catchall}}",
        Vars(("v", "exact")), Opts(pick)).Value,
    "select: ranking is independent of variant order");
Eq("any", MessageFormatter.Format(
        ".input {$v :pick} .match $v exact {{exact}} any {{any}} * {{catchall}}",
        Vars(("v", "something")), Opts(pick)).Value,
    "select: 'any' key matches when the exact key does not");

// --- fallback values --------------------------------------------------------

Eq("{|a\\|b|}", MessageFormatter.Format("{|a\\|b| :nope}", Vars(), Opts()).Value,
    "fallback: literal fallback escapes \\ and |");
Eq("{$v}", MessageFormatter.Format(".local $v = {|x| :nope} {{{$v}}}", Vars(), Opts()).Value,
    "fallback: declaration failure propagates as {$v}");
var invalid = MessageFormatter.Format(".local $x = {$x} {{}}", Vars(), Opts());
Eq("{\uFFFD}", invalid.Value, "fallback: ill-formed message formats to {�}");
ErrorsEq(invalid, "fallback: ill-formed message error", Mf2ErrorType.DuplicateDeclaration);

// --- markup & bidi ----------------------------------------------------------

var markup = MessageFormatter.Format("{#b foo=$missing}text", Vars(), Opts());
Eq("text", markup.Value, "markup: renders as empty string");
ErrorsEq(markup, "markup: unresolvable option is non-fatal",
    Mf2ErrorType.UnresolvedVariable, Mf2ErrorType.BadOption);

Eq("hello \u2066world\u2069", MessageFormatter.Format(
        "hello {world :string u:dir=ltr}", Vars(), Opts(bidi: Mf2BidiIsolation.Default)).Value,
    "bidi: u:dir=ltr isolates with LRI...PDI under the default strategy");
Eq("hello world", MessageFormatter.Format(
        "hello {world :string u:dir=ltr}", Vars(), Opts(bidi: Mf2BidiIsolation.None)).Value,
    "bidi: none strategy concatenates verbatim");


// --- BuildingBlocks: number literals & digit sizes ------------------------

Check(Mf2NumberLiteral.IsValid("0"), "literal: '0' valid");
Check(Mf2NumberLiteral.IsValid("-0"), "literal: '-0' valid");
Check(Mf2NumberLiteral.IsValid("0.5"), "literal: '0.5' valid");
Check(Mf2NumberLiteral.IsValid("1E+3"), "literal: '1E+3' valid");
Check(!Mf2NumberLiteral.IsValid("00"), "literal: '00' invalid");
Check(!Mf2NumberLiteral.IsValid(".5"), "literal: '.5' invalid");
Check(!Mf2NumberLiteral.IsValid("+1"), "literal: '+1' invalid");
Check(!Mf2NumberLiteral.IsValid("1."), "literal: '1.' invalid");
Check(!Mf2NumberLiteral.IsValid("1e"), "literal: '1e' invalid");
Check(!Mf2NumberLiteral.IsValid("0x1"), "literal: '0x1' invalid");
Check(Mf2DigitSize.TryParseValue(ResolvedValue.FromText("42"), out var ds42) && ds42 == 42,
    "digitsize: '42' parses to 42");
Check(!Mf2DigitSize.TryParseValue(ResolvedValue.FromText("100"), out _),
    "digitsize: '100' rejected");
Check(!Mf2DigitSize.TryParseValue(ResolvedValue.FromText("07"), out _),
    "digitsize: '07' rejected (leading zero)");
Check(!Mf2DigitSize.TryParseValue(ResolvedValue.FromText("-1"), out _),
    "digitsize: '-1' rejected");

// --- Plural-rule providers (NuGet-backed; no CLDR data in this repo) ------
// Both shipped providers must agree on the CLDR categories for the cases
// that matter to MF2 selection, including trailing-zero operands (1.0).

IMf2PluralRules[] providers =
{
    AlrevPluralRules.ForCulture(CultureInfo.GetCultureInfo("en-US")),
    MeziantouPluralRules.ForCulture(CultureInfo.GetCultureInfo("en-US")),
};
var providerNames = new[] { "alrev", "meziantou" };
for (var pi = 0; pi < providers.Length; pi++)
{
    var rules = providers[pi];
    var pn = providerNames[pi];
    Eq("one", rules.SelectCardinal(Mf2PluralOperands.FromDecimal(1m)), $"plural {pn} en: 1 -> one");
    Eq("other", rules.SelectCardinal(Mf2PluralOperands.FromDecimal(1m, 1)), $"plural {pn} en: 1.0 (v=1) -> other");
    Eq("other", rules.SelectCardinal(Mf2PluralOperands.FromDecimal(2m)), $"plural {pn} en: 2 -> other");
    Eq("one", rules.SelectOrdinal(Mf2PluralOperands.FromDecimal(21m)), $"plural {pn} en ordinal: 21 -> one");
    Eq("two", rules.SelectOrdinal(Mf2PluralOperands.FromDecimal(22m)), $"plural {pn} en ordinal: 22 -> two");
    Eq("few", rules.SelectOrdinal(Mf2PluralOperands.FromDecimal(23m)), $"plural {pn} en ordinal: 23 -> few");
    Eq("other", rules.SelectOrdinal(Mf2PluralOperands.FromDecimal(11m)), $"plural {pn} en ordinal: 11 -> other");

    IMf2PluralRules ar = pi == 0
        ? AlrevPluralRules.ForCulture(CultureInfo.GetCultureInfo("ar-EG"))
        : MeziantouPluralRules.ForCulture(CultureInfo.GetCultureInfo("ar-EG"));
    Eq("zero", ar.SelectCardinal(Mf2PluralOperands.FromDecimal(0m)), $"plural {pn} ar: 0 -> zero");
    Eq("one", ar.SelectCardinal(Mf2PluralOperands.FromDecimal(1m)), $"plural {pn} ar: 1 -> one");
    Eq("two", ar.SelectCardinal(Mf2PluralOperands.FromDecimal(2m)), $"plural {pn} ar: 2 -> two");
    Eq("few", ar.SelectCardinal(Mf2PluralOperands.FromDecimal(3m)), $"plural {pn} ar: 3 -> few");
    Eq("many", ar.SelectCardinal(Mf2PluralOperands.FromDecimal(11m)), $"plural {pn} ar: 11 -> many");
    Eq("other", ar.SelectCardinal(Mf2PluralOperands.FromDecimal(100m)), $"plural {pn} ar: 100 -> other");

    IMf2PluralRules ru = pi == 0
        ? AlrevPluralRules.ForCulture(CultureInfo.GetCultureInfo("ru-RU"))
        : MeziantouPluralRules.ForCulture(CultureInfo.GetCultureInfo("ru-RU"));
    Eq("one", ru.SelectCardinal(Mf2PluralOperands.FromDecimal(21m)), $"plural {pn} ru: 21 -> one");
    Eq("few", ru.SelectCardinal(Mf2PluralOperands.FromDecimal(22m)), $"plural {pn} ru: 22 -> few");
    Eq("many", ru.SelectCardinal(Mf2PluralOperands.FromDecimal(25m)), $"plural {pn} ru: 25 -> many");
}

// The Meziantou provider plugged into the globalization registry end-to-end.
var meziantouRegistry = Mf2Globalization.CreateRegistry(
    new Mf2GlobalizationOptions { PluralRules = MeziantouPluralRules.ForCulture });
Eq("two", MessageFormatter.Format(
        ".input {$n :number} .match $n zero {{zero}} one {{one}} two {{two}} few {{few}} many {{many}} * {{other}}",
        Vars(("n", 2)), Opts(meziantouRegistry, locale: "ar-EG")).Value,
    "glob select (meziantou provider): ar 2 -> two");

// --- Globalization: :number formatting ---------------------------------------

var glob = Mf2Globalization.CreateRegistry();
Eq("1,234.5", MessageFormatter.Format("{1234.5 :number}", Vars(), Opts(glob)).Value,
    "glob number: grouping + decimal (en-US)");
Eq("1\u202f234,5", MessageFormatter.Format("{1234.5 :number}", Vars(), Opts(glob, locale: "fr-FR")).Value,
    "glob number: fr-FR separators");
Eq("+5", MessageFormatter.Format("{5 :number signDisplay=always}", Vars(), Opts(glob)).Value,
    "glob number: signDisplay=always");
Eq("+5", MessageFormatter.Format("{5 :number signDisplay=exceptZero}", Vars(), Opts(glob)).Value,
    "glob number: signDisplay=exceptZero (positive signed)");
Eq("0", MessageFormatter.Format("{0 :number signDisplay=exceptZero}", Vars(), Opts(glob)).Value,
    "glob number: signDisplay=exceptZero (zero unsigned)");
Eq("5", MessageFormatter.Format("{-5 :number signDisplay=never}", Vars(), Opts(glob)).Value,
    "glob number: signDisplay=never strips minus");
Eq("1234567", MessageFormatter.Format("{1234567 :number useGrouping=never}", Vars(), Opts(glob)).Value,
    "glob number: useGrouping=never");
Eq("005", MessageFormatter.Format("{5 :number minimumIntegerDigits=3}", Vars(), Opts(glob)).Value,
    "glob number: minimumIntegerDigits pads");
Eq("1.50", MessageFormatter.Format("{1.5 :number minimumFractionDigits=2}", Vars(), Opts(glob)).Value,
    "glob number: minimumFractionDigits");
Eq("1.57", MessageFormatter.Format("{1.567 :number maximumFractionDigits=2}", Vars(), Opts(glob)).Value,
    "glob number: maximumFractionDigits rounds");
Eq("2", MessageFormatter.Format("{2 :number minimumFractionDigits=2 trailingZeroDisplay=stripIfInteger}", Vars(), Opts(glob)).Value,
    "glob number: stripIfInteger");
Eq("2", MessageFormatter.Format("{2.5 :number maximumFractionDigits=0 roundingMode=halfEven}", Vars(), Opts(glob)).Value,
    "glob number: halfEven 2.5 -> 2");
Eq("3", MessageFormatter.Format("{2.5 :number maximumFractionDigits=0 roundingMode=halfExpand}", Vars(), Opts(glob)).Value,
    "glob number: halfExpand 2.5 -> 3");
Eq("2", MessageFormatter.Format("{2.9 :number maximumFractionDigits=0 roundingMode=trunc}", Vars(), Opts(glob)).Value,
    "glob number: trunc 2.9 -> 2");
Eq("125", MessageFormatter.Format("{123 :number roundingIncrement=5}", Vars(), Opts(glob)).Value,
    "glob number: roundingIncrement=5 (123 -> 125)");
Eq("120", MessageFormatter.Format("{122 :number roundingIncrement=5}", Vars(), Opts(glob)).Value,
    "glob number: roundingIncrement=5 (122 -> 120)");
Eq("0.00123", MessageFormatter.Format("{0.0012345 :number maximumSignificantDigits=3}", Vars(), Opts(glob)).Value,
    "glob number: maximumSignificantDigits");
Eq("123,000", MessageFormatter.Format("{123456 :number maximumSignificantDigits=3}", Vars(), Opts(glob)).Value,
    "glob number: maximumSignificantDigits large");
Eq("1.50", MessageFormatter.Format("{1.5 :number minimumSignificantDigits=3}", Vars(), Opts(glob)).Value,
    "glob number: minimumSignificantDigits pads");
var badSelectValue = MessageFormatter.Format("{1 :number select=bogus}", Vars(), Opts(glob));
Eq("1", badSelectValue.Value, "glob number: invalid select value still formats");
ErrorsEq(badSelectValue, "glob number: invalid select value is bad-option", Mf2ErrorType.BadOption);
var strictBad = MessageFormatter.Format("{$n :number}", Vars(("n", "042")), Opts(glob));
Eq("{$n}", strictBad.Value, "glob number: strict literal '042' rejected");
ErrorsEq(strictBad, "glob number: strict literal error is bad-operand", Mf2ErrorType.BadOperand);

// --- Globalization: :integer / :percent / :offset ----------------------------

Eq("4", MessageFormatter.Format("{4.2 :integer}", Vars(), Opts(glob)).Value,
    "glob integer: 4.2 -> 4");
Eq("25%", MessageFormatter.Format("{0.25 :percent}", Vars(), Opts(glob)).Value,
    "glob percent: 0.25 -> 25%");
Eq("12%", MessageFormatter.Format("{0.1234 :percent}", Vars(), Opts(glob)).Value,
    "glob percent: default fraction digits 0");
Eq("12.34%", MessageFormatter.Format("{0.1234 :percent maximumFractionDigits=2}", Vars(), Opts(glob)).Value,
    "glob percent: maximumFractionDigits=2");
Eq("4", MessageFormatter.Format(".input {$n :number} .local $m = {$n :offset subtract=1} {{{$m}}}",
        Vars(("n", 5)), Opts(glob)).Value,
    "glob offset: 5 subtract 1 -> 4");
var offsetBad = MessageFormatter.Format("{5 :offset add=1 subtract=1}", Vars(), Opts(glob));
ErrorsEq(offsetBad, "glob offset: add+subtract is bad-option", Mf2ErrorType.BadOption);
Check(offsetBad.Value.StartsWith("{", StringComparison.Ordinal),
    "glob offset: add+subtract falls back");

// --- Globalization: :currency ------------------------------------------------

Eq("$12.50", MessageFormatter.Format("{12.5 :currency currency=USD}", Vars(), Opts(glob)).Value,
    "glob currency: USD en-US prefix");
Eq("JPY12", MessageFormatter.Format("{12.4 :currency currency=JPY}", Vars(), Opts(glob)).Value,
    "glob currency: JPY zero fraction digits");
Eq("12,50 \u20ac", MessageFormatter.Format("{12.5 :currency currency=EUR}", Vars(), Opts(glob, locale: "de-DE")).Value,
    "glob currency: EUR de-DE suffix");
Eq("$9.99", MessageFormatter.Format("{$price :currency}", Vars(("price", Mf2CurrencyAmount.Create(9.99m, "USD"))), Opts(glob)).Value,
    "glob currency: currency-typed operand supplies code");
var noCurrency = MessageFormatter.Format("{12.5 :currency}", Vars(), Opts(glob));
// LDML48.2 number.md: "A numeric operand without a currency option results
// in a Bad Operand error" — the expression falls back.
Eq("{|12.5|}", noCurrency.Value, "glob currency: missing code falls back");
ErrorsEq(noCurrency, "glob currency: missing code is bad-operand", Mf2ErrorType.BadOperand);
var badCurrency = MessageFormatter.Format("{12.5 :currency currency=US}", Vars(), Opts(glob));
ErrorsEq(badCurrency, "glob currency: malformed code is bad-option", Mf2ErrorType.BadOption);

// --- Globalization: selection ------------------------------------------------

const string pluralMsg = ".input {$n :number} .match $n one {{one}} * {{other}}";
Eq("one", MessageFormatter.Format(pluralMsg, Vars(("n", 1)), Opts(glob)).Value,
    "glob select: en 1 -> one");
Eq("other", MessageFormatter.Format(pluralMsg, Vars(("n", 2)), Opts(glob)).Value,
    "glob select: en 2 -> other");
Eq("other", MessageFormatter.Format(".input {$n :number minimumFractionDigits=1} .match $n one {{one}} * {{other}}",
        Vars(("n", 1)), Opts(glob)).Value,
    "glob select: en 1.0 shown with fraction -> other");
Eq("two", MessageFormatter.Format(
        ".input {$n :number} .match $n zero {{zero}} one {{one}} two {{two}} few {{few}} many {{many}} * {{other}}",
        Vars(("n", 2)), Opts(glob, locale: "ar-EG")).Value,
    "glob select: ar 2 -> two");
Eq("few", MessageFormatter.Format(
        ".input {$n :number} .match $n zero {{zero}} one {{one}} two {{two}} few {{few}} many {{many}} * {{other}}",
        Vars(("n", 3)), Opts(glob, locale: "ar-EG")).Value,
    "glob select: ar 3 -> few");
Eq("exact", MessageFormatter.Format(".input {$n :number} .match $n 1 {{exact}} * {{other}}",
        Vars(("n", 1)), Opts(glob)).Value,
    "glob select: exact key beats keyword");
Eq("two", MessageFormatter.Format(".input {$n :number select=ordinal} .match $n one {{one}} two {{two}} * {{other}}",
        Vars(("n", 22)), Opts(glob)).Value,
    "glob select: ordinal 22 -> two");
Eq("fifty", MessageFormatter.Format(".input {$p :percent} .match $p 50 {{fifty}} * {{other}}",
        Vars(("p", 0.5)), Opts(glob)).Value,
    "glob select: percent selects on x100 value");

// --- Globalization: :datetime / :date / :time --------------------------------

var dtValue = new DateTimeOffset(2006, 1, 2, 15, 4, 6, TimeSpan.Zero);
Eq("1/2/2006", MessageFormatter.Format("{$dt :date}", Vars(("dt", dtValue)), Opts(glob)).Value,
    "glob date: en-US short date");
Eq("3:04\u202fPM", MessageFormatter.Format("{$dt :time}", Vars(("dt", dtValue)), Opts(glob)).Value,
    "glob time: en-US minute precision");
Eq("3:04:06\u202fPM", MessageFormatter.Format("{$dt :time precision=second}", Vars(("dt", dtValue)), Opts(glob)).Value,
    "glob time: second precision");
Eq("1/2/2006", MessageFormatter.Format("{|2006-01-02| :date}", Vars(), Opts(glob)).Value,
    "glob date: ISO literal operand");
var dtBad = MessageFormatter.Format("{$x :date}", Vars(("x", "horse")), Opts(glob));
Eq("{$x}", dtBad.Value, "glob date: bad operand falls back");
ErrorsEq(dtBad, "glob date: bad operand error", Mf2ErrorType.BadOperand);
var dtVar = MessageFormatter.Format("{$dt :datetime}", Vars(("dt", dtValue)), Opts(glob));
Check(dtVar.Value.Contains("1/2/2006") && dtVar.Value.Contains("3:04"),
    "glob datetime: date and time parts present");
var dtBadOption = MessageFormatter.Format("{$dt :date length=bogus}", Vars(("dt", dtValue)), Opts(glob));
ErrorsEq(dtBadOption, "glob date: invalid length is bad-option (non-fatal)", Mf2ErrorType.BadOption);
Check(dtBadOption.Value.Length > 0, "glob date: invalid length still formats");

Console.WriteLine();
Console.WriteLine($"TOTAL: {passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;
