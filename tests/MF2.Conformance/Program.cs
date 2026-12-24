using System.Globalization;
using System.Text.Json;
using MF2;
using MF2.Formatting;
using MF2.BuildingBlocks;
using MF2.Globalization;

// Conformance harness: runs the official unicode-org/message-format-wg test suites
// at the published LDML48.2 tag (all 16 suites, 461 tests) against the MF2
// library and reports pass/fail per test.
//
// Usage: MF2.Conformance [tests-dir] [meziantou]
//   tests-dir defaults to the bundled TestData directory,
//   falling back to /home/user/spec_48_2/test/tests.

// Pass "meziantou" to run the globalization suites against the Meziantou
// plural-rules provider instead of the Alrev default.
var useMeziantou = args.Contains("meziantou");
var testsDir = args.FirstOrDefault(a => a != "meziantou") ?? FindTestsDir();
Console.WriteLine($"Tests dir: {testsDir}");

var totalPassed = 0;
var totalFailed = 0;
var failures = new List<string>();

void RunFormatSuite(string fileName, bool useGlobalization = false)
{
    var path = Path.Combine(testsDir, fileName);
    if (!File.Exists(path)) { Console.WriteLine($"SKIP (missing): {fileName}"); return; }
    using var doc = JsonDocument.Parse(File.ReadAllText(path));
    var root = doc.RootElement;
    var defaults = root.TryGetProperty("defaultTestProperties", out var d) ? d : default;
    var passed = 0; var failed = 0;
    var tests = root.GetProperty("tests");
    var index = 0;
    foreach (var test in tests.EnumerateArray())
    {
        index++;
        var src = test.GetProperty("src").GetString() ?? "";
        var locale = GetString(test, "locale") ?? GetString(defaults, "locale") ?? "en-US";
        var bidi = GetString(test, "bidiIsolation") ?? GetString(defaults, "bidiIsolation") ?? "none";
        var variables = new Dictionary<string, object?>();
        if (test.TryGetProperty("params", out var ps))
        {
            foreach (var p in ps.EnumerateArray())
                variables[p.GetProperty("name").GetString()!] = ConvertJson(p.GetProperty("value"));
        }

        var options = new FormatterOptions
        {
            Locale = CultureInfo.GetCultureInfo(locale),
            BidiIsolation = bidi == "none" ? Mf2BidiIsolation.None : Mf2BidiIsolation.Default,
            Functions = MakeRegistry(useGlobalization),
        };
        var result = MessageFormatter.Format(src, variables, options);

        var problems = new List<string>();
        if (test.TryGetProperty("exp", out var expEl))
        {
            var exp = expEl.GetString() ?? "";
            if (!string.Equals(exp, result.Value, StringComparison.Ordinal))
                problems.Add($"exp: expected {Esc(exp)} but got {Esc(result.Value)}");
        }

        var expectedErrors = new List<string>();
        if (test.TryGetProperty("expErrors", out var ee))
        {
            foreach (var e in ee.EnumerateArray())
                expectedErrors.Add(e.GetProperty("type").GetString() ?? "?");
        }
        var actualErrors = result.Errors.Select(e => e.Type.ConformanceName()).ToList();
        if (!expectedErrors.SequenceEqual(actualErrors))
            problems.Add($"errors: expected [{string.Join(", ", expectedErrors)}] but got [{string.Join(", ", actualErrors)}]");

        if (problems.Count == 0) { passed++; }
        else
        {
            failed++;
            var desc = GetString(test, "description") ?? "";
            failures.Add($"{fileName}#{index} {desc}\n  src: {Esc(src)}\n  " + string.Join("\n  ", problems));
        }
    }
    Console.WriteLine($"{fileName}: {passed} passed, {failed} failed ({index} tests)");
    totalPassed += passed; totalFailed += failed;
}

void RunParseErrorSuite(string fileName, bool expectSyntaxOnly)
{
    var path = Path.Combine(testsDir, fileName);
    if (!File.Exists(path)) { Console.WriteLine($"SKIP (missing): {fileName}"); return; }
    using var doc = JsonDocument.Parse(File.ReadAllText(path));
    var root = doc.RootElement;
    var passed = 0; var failed = 0;
    var tests = root.GetProperty("tests");
    var index = 0;
    foreach (var test in tests.EnumerateArray())
    {
        index++;
        var src = test.GetProperty("src").GetString() ?? "";
        var expectedType = expectSyntaxOnly
            ? "syntax-error"
            : (test.TryGetProperty("expErrors", out var ee) && ee.GetArrayLength() > 0
                ? ee[0].GetProperty("type").GetString()
                : null);

        if (expectedType is null)
        {
            // A valid message with an expected formatted output (data-model-errors tail).
            try
            {
                var msg = MessageFormatParser.Parse(src);
                var result = MessageFormatter.Format(msg);
                var exp = test.GetProperty("exp").GetString() ?? "";
                if (string.Equals(exp, result.Value, StringComparison.Ordinal) && result.Errors.Count == 0)
                    passed++;
                else
                {
                    failed++;
                    failures.Add($"{fileName}#{index}\n  src: {Esc(src)}\n  exp: expected {Esc(exp)} errors [], got {Esc(result.Value)} errors [{string.Join(", ", result.Errors.Select(e => e.Type.ConformanceName()))}]");
                }
            }
            catch (Mf2Exception ex)
            {
                failed++;
                failures.Add($"{fileName}#{index}\n  src: {Esc(src)}\n  expected a valid message but got {ex.ErrorType.ConformanceName()}: {ex.Message}");
            }
            continue;
        }

        try
        {
            MessageFormatParser.Parse(src);
            failed++;
            failures.Add($"{fileName}#{index}\n  src: {Esc(src)}\n  expected error '{expectedType}' but parsing succeeded");
        }
        catch (Mf2Exception ex)
        {
            if (ex.ErrorType.ConformanceName() == expectedType) passed++;
            else
            {
                failed++;
                failures.Add($"{fileName}#{index}\n  src: {Esc(src)}\n  expected error '{expectedType}' but got '{ex.ErrorType.ConformanceName()}': {ex.Message}");
            }
        }
    }
    Console.WriteLine($"{fileName}: {passed} passed, {failed} failed ({index} tests)");
    totalPassed += passed; totalFailed += failed;
}

RunFormatSuite("syntax.json");
RunFormatSuite("u-options.json");
RunFormatSuite("string.json"); // functions/string.json (downloaded flat into tests dir)
RunFormatSuite("number.json", useGlobalization: true);
RunFormatSuite("integer.json", useGlobalization: true);
RunFormatSuite("datetime.json", useGlobalization: true);
RunFormatSuite("bidi.json", useGlobalization: true);
RunFormatSuite("fallback.json", useGlobalization: true);
RunFormatSuite("pattern-selection.json");
RunFormatSuite("currency.json", useGlobalization: true);
RunFormatSuite("percent.json", useGlobalization: true);
RunFormatSuite("offset.json", useGlobalization: true);
RunFormatSuite("date.json", useGlobalization: true);
RunFormatSuite("time.json", useGlobalization: true);
RunParseErrorSuite("syntax-errors.json", expectSyntaxOnly: true);
RunParseErrorSuite("data-model-errors.json", expectSyntaxOnly: false);

Console.WriteLine();
Console.WriteLine($"TOTAL: {totalPassed} passed, {totalFailed} failed");
if (failures.Count > 0)
{
    Console.WriteLine();
    Console.WriteLine("FAILURES:");
    foreach (var f in failures) Console.WriteLine(f);
}
return totalFailed == 0 ? 0 : 1;


// ------------------------------------------------- :test: harness functions
// The LDML48.2 test README defines :test:function / :test:select /
// :test:format for the fallback and pattern-selection suites. They share one
// resolution algorithm (state inherited through re-annotation) and differ in
// whether they can format/select. One emulation limit: a :test:function or
// :test:format with fails=format fails at resolution here (the core engine
// formats eagerly), which is indistinguishable for every suite test.

Mf2FunctionRegistry MakeRegistry(bool globalization)
    => (globalization
            ? Mf2Globalization.CreateRegistry(useMeziantou
                ? new Mf2GlobalizationOptions { PluralRules = MeziantouPluralRules.ForCulture }
                : null)
            : Mf2FunctionRegistry.CreateDefault())
        .Register("test:function", (c, o, opts) => TestFunction(c, o, opts, "function"))
        .Register("test:select", (c, o, opts) => TestFunction(c, o, opts, "select"))
        .Register("test:format", (c, o, opts) => TestFunction(c, o, opts, "format"));

ResolvedValue TestFunction(Mf2FunctionContext context, ResolvedValue? operand,
    IReadOnlyDictionary<string, ResolvedValue> options, string kind)
{
    if (operand is null)
        throw new Mf2FunctionException(Mf2ErrorType.BadOperand, $":{kind} requires an operand.");

    decimal input;
    var decimalPlaces = 0;
    var failsFormat = false;
    var failsSelect = false;

    if (operand.Unwrapped is TestState inherited)
    {
        input = inherited.Input;
        decimalPlaces = inherited.DecimalPlaces;
        failsFormat = inherited.FailsFormat;
        failsSelect = inherited.FailsSelect;
    }
    else if (!Mf2Operands.TryGetDecimal(operand, out input))
    {
        throw new Mf2FunctionException(Mf2ErrorType.BadOperand, $":{kind} requires a numeric operand.");
    }

    if (options.TryGet("decimalPlaces", out var dpValue) && TryGetTestNumber(dpValue, out var dpNumber))
    {
        if (dpNumber is 0m or 1m)
            decimalPlaces = (int)dpNumber;
        else
            throw new Mf2FunctionException(Mf2ErrorType.BadOption, "decimalPlaces must be 0 or 1.");
    }
    else if (options.ContainsKey("decimalPlaces"))
    {
        throw new Mf2FunctionException(Mf2ErrorType.BadOption, "decimalPlaces must be 0 or 1.");
    }

    if (options.TryGet("fails", out var failsValue) && failsValue is not null)
    {
        var failsText = failsValue.Unwrapped is TestState ts
            ? ts.Input.ToString(CultureInfo.InvariantCulture)
            : failsValue.Unwrapped as string ?? failsValue.Text;
        switch (failsText)
        {
            case "always": failsFormat = true; failsSelect = true; break;
            case "format": failsFormat = true; break;
            case "select": failsSelect = true; break;
            case "never": break;
            default:
                context.ReportError(Mf2ErrorType.BadOption, $"Invalid fails value '{failsText}'.");
                break;
        }
    }

    if (kind != "select" && failsFormat)
        throw new Mf2FunctionException(Mf2ErrorType.BadOption, $":{kind} fails=format.");

    var abs = Math.Abs(input);
    var intPart = decimal.Truncate(abs).ToString("0", CultureInfo.InvariantCulture);
    var text = (input < 0 ? "-" : string.Empty) + intPart;
    if (decimalPlaces == 1)
    {
        var fracDigit = (int)decimal.Truncate((abs - decimal.Truncate(abs)) * 10m);
        text += "." + fracDigit.ToString(CultureInfo.InvariantCulture);
    }

    Func<string, bool>? match = null;
    Func<string, string, bool>? better = null;
    if (kind != "format")
    {
        // Per the test README, calling Match with FailsSelect emits a Bad
        // Option error and returns no value — modelled by throwing, which
        // the formatter turns into a Bad Selector error.
        match = key => failsSelect
            ? throw new Mf2FunctionException(Mf2ErrorType.BadOption, $":{kind} fails=select.")
            : input == 1m && (decimalPlaces == 1 ? key is "1.0" or "1" : key == "1");
        better = (key1, _) => key1 == "1.0";
    }

    return ResolvedValue.FromText(
        text,
        directionality: Mf2Directionality.Ltr,
        unwrapped: new TestState(input, decimalPlaces, failsFormat, failsSelect),
        matchKey: match,
        betterThanKey: better);
}

static bool TryGetTestNumber(ResolvedValue? value, out decimal number)
{
    number = 0m;
    if (value is null) return false;
    if (value.Unwrapped is TestState ts) { number = ts.Input; return true; }
    return Mf2Operands.TryGetDecimal(value, out number);
}

// --------------------------------------------------------------- helpers

static string? GetString(JsonElement el, string name)
    => el.ValueKind == JsonValueKind.Object && el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
        ? v.GetString() : null;

static object? ConvertJson(JsonElement el) => el.ValueKind switch
{
    JsonValueKind.String => el.GetString(),
    JsonValueKind.True => true,
    JsonValueKind.False => false,
    JsonValueKind.Number => el.TryGetInt64(out var l) ? (object)l : el.GetDouble(),
    JsonValueKind.Null => null,
    _ => el.GetRawText(),
};

static string Esc(string s)
    => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "\\r").Replace("\t", "\\t") + "\"";

string FindTestsDir()
{
    var embedded = Path.Combine(AppContext.BaseDirectory, "TestData");
    if (File.Exists(Path.Combine(embedded, "syntax.json"))) return embedded;

    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    for (var i = 0; i < 8 && dir is not null; i++)
    {
        foreach (var candidate in new[]
        {
            Path.Combine(dir.FullName, "spec_48_2/test/tests"),
            Path.Combine(dir.FullName, "MF2/spec_48_2/test/tests"),
        })
        {
            if (File.Exists(Path.Combine(candidate, "syntax.json"))) return candidate;
        }
        dir = dir.Parent;
    }
    return embedded;
}

/// <summary>Resolution state carried by :test:* resolved values (see test README).</summary>
internal sealed record TestState(decimal Input, int DecimalPlaces, bool FailsFormat, bool FailsSelect);
