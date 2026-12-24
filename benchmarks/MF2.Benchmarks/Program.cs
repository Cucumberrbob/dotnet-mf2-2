using System.Diagnostics;
using System.Globalization;
using MF2;
using MF2.Formatting;
using MF2.Globalization;

// Hand-rolled benchmark harness (median of samples) for the MF2 .NET libraries.
// The Rust counterpart lives in ../rust and uses the same scenario names,
// inputs, and iteration counts so results can be compared side by side.
// BenchmarkDotNet was avoided deliberately: its runtime detection lags new
// .NET versions, and a symmetric harness keeps the comparison honest.
//
// Usage: MF2.Benchmarks [iterations-scale] [provider]
//   provider: "alrev" (default, MF2.Globalization's built-in) or "meziantou"
//   iterations-scale multiplies the per-scenario iteration counts (default 1).

var scale = args.Length > 0 && int.TryParse(args[0], out var parsed) && parsed > 0 ? parsed : 1;

const string SimpleMessage = "Hello {$name}, welcome back!";
const string SelectMessage = ".input {$count :number} .match $count one {{You have one new message.}} * {{You have {$count} new messages.}}";
const string PercentMessage = "{$p :percent}";
const string CurrencyMessage = "{$amt :currency currency=USD}";
const string DateTimeMessage = "{$dt :datetime}";
const string DateMessage = "{$dt :date}";
const string TimeMessage = "{$dt :time}";

var useMeziantou = args.Length > 1 && string.Equals(args[1], "meziantou", StringComparison.OrdinalIgnoreCase);
var registry = useMeziantou
    ? Mf2Globalization.CreateRegistry(new Mf2GlobalizationOptions { PluralRules = MeziantouPluralRules.ForCulture })
    : Mf2Globalization.CreateRegistry();
Console.WriteLine("plural provider: " + (useMeziantou ? "meziantou" : "alrev"));
var options = new FormatterOptions
{
    Locale = CultureInfo.GetCultureInfo("en-US"),
    Functions = registry,
};

var nameVars = new Dictionary<string, object?> { ["name"] = "World" };
var countVars = new Dictionary<string, object?> { ["count"] = 1200 };
var percentVars = new Dictionary<string, object?> { ["p"] = 0.25 };
var currencyVars = new Dictionary<string, object?> { ["amt"] = 12.5 };
var dtVars = new Dictionary<string, object?> { ["dt"] = new DateTimeOffset(2006, 1, 2, 15, 4, 6, TimeSpan.Zero) };

var simpleParsed = MessageFormatParser.Parse(SimpleMessage);
var selectParsed = MessageFormatParser.Parse(SelectMessage);
var percentParsed = MessageFormatParser.Parse(PercentMessage);
var currencyParsed = MessageFormatParser.Parse(CurrencyMessage);
var dateTimeParsed = MessageFormatParser.Parse(DateTimeMessage);
var dateParsed = MessageFormatParser.Parse(DateMessage);
var timeParsed = MessageFormatParser.Parse(TimeMessage);

// Sanity-check outputs before timing (printed for cross-implementation comparison).
Console.WriteLine("simple   -> " + MessageFormatter.Format(simpleParsed, nameVars, options).Value);
Console.WriteLine("select   -> " + MessageFormatter.Format(selectParsed, countVars, options).Value);
Console.WriteLine("percent  -> " + MessageFormatter.Format(percentParsed, percentVars, options).Value);
Console.WriteLine("currency -> " + MessageFormatter.Format(currencyParsed, currencyVars, options).Value);
Console.WriteLine("datetime -> " + MessageFormatter.Format(dateTimeParsed, dtVars, options).Value);
Console.WriteLine("date     -> " + MessageFormatter.Format(dateParsed, dtVars, options).Value);
Console.WriteLine("time     -> " + MessageFormatter.Format(timeParsed, dtVars, options).Value);
Console.WriteLine();

string sink = string.Empty;

// Global pre-warm: drive every code path well past tiered-JIT promotion before
// sampling, so the first benchmark does not absorb compilation artifacts.
for (var i = 0; i < 50_000; i++)
{
    sink = MessageFormatParser.Parse(SimpleMessage).GetType().Name;
    sink = MessageFormatParser.Parse(SelectMessage).GetType().Name;
    sink = MessageFormatter.Format(simpleParsed, nameVars, options).Value;
    sink = MessageFormatter.Format(selectParsed, countVars, options).Value;
    sink = MessageFormatter.Format(percentParsed, percentVars, options).Value;
    sink = MessageFormatter.Format(currencyParsed, currencyVars, options).Value;
    sink = MessageFormatter.Format(dateTimeParsed, dtVars, options).Value;
    sink = MessageFormatter.Format(dateParsed, dtVars, options).Value;
    sink = MessageFormatter.Format(timeParsed, dtVars, options).Value;
}

void Bench(string name, int iterations, Action<int> body)
{
    // Warmup.
    var warmup = Math.Min(iterations, 50_000);
    for (var i = 0; i < warmup; i++) body(i);

    var samples = new double[5];
    for (var s = 0; s < samples.Length; s++)
    {
        var sw = Stopwatch.StartNew();
        for (var i = 0; i < iterations; i++) body(i);
        sw.Stop();
        samples[s] = sw.Elapsed.TotalNanoseconds / iterations;
    }
    Array.Sort(samples);
    var median = samples[samples.Length / 2];
    Console.WriteLine($"{name},{median:F1}");
}

Bench("parse_simple", 100_000 * scale, i => sink = MessageFormatParser.Parse(SimpleMessage).GetType().Name);
Bench("parse_select", 100_000 * scale, i => sink = MessageFormatParser.Parse(SelectMessage).GetType().Name);
Bench("format_simple", 200_000 * scale, i => sink = MessageFormatter.Format(simpleParsed, nameVars, options).Value);
Bench("format_select_number", 200_000 * scale, i => sink = MessageFormatter.Format(selectParsed, countVars, options).Value);
Bench("format_percent", 200_000 * scale, i => sink = MessageFormatter.Format(percentParsed, percentVars, options).Value);
Bench("format_currency", 200_000 * scale, i => sink = MessageFormatter.Format(currencyParsed, currencyVars, options).Value);
Bench("format_datetime", 200_000 * scale, i => sink = MessageFormatter.Format(dateTimeParsed, dtVars, options).Value);
Bench("format_date", 200_000 * scale, i => sink = MessageFormatter.Format(dateParsed, dtVars, options).Value);
Bench("format_time", 200_000 * scale, i => sink = MessageFormatter.Format(timeParsed, dtVars, options).Value);
Bench("e2e_select_number", 100_000 * scale, i =>
{
    var message = MessageFormatParser.Parse(SelectMessage);
    sink = MessageFormatter.Format(message, countVars, options).Value;
});

Console.WriteLine();
Console.WriteLine("(sink prevents dead-code elimination: " + sink + ")");
