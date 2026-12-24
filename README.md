# MF2 — a MessageFormat 2.0 parser & formatter for .NET

A spec-compliant [Unicode MessageFormat 2.0](https://github.com/unicode-org/message-format-wg)
implementation for .NET — audited against the normative spec as published in
Unicode TR35 (**LDML48.2**; MF2 has been Stable since CLDR 47): parser, validator, and formatter with fallback values,
pattern selection, bidi isolation, markup, and user-registered function handlers —
plus ready-made packages so you don't have to reinvent number parsing, plural
selection, or locale formatting.

| Package | Contents |
| --- | --- |
| **MF2** | Core: data model, parser, validator, formatter engine, `:string` default function, handler registration |
| **MF2.BuildingBlocks** | Strict number-literal & digit-size parsing, plural *operands* + provider interface, operand coercion (numbers/currency/units/temporal), typed option readers, selector factories |
| **MF2.Globalization** | .NET-backed default functions (`:number`, `:integer`, `:offset`, `:percent`, `:currency`, `:datetime`, `:date`, `:time`) built on `System.Globalization` + CLDR plural rules from NuGet |
| **MF2.Globalization.Meziantou** | Alternative plural-rule provider for MF2.Globalization, backed by the `Meziantou.Framework.Globalization.PluralRules` NuGet package (net10.0+) |

> **Scope:** this repo is parsing/formatting only. Plural-rule definitions
> and other culture-specific data are deliberately **out of scope** — they
> come from NuGet packages behind the `IMf2PluralRules` interface. The
> default provider is backed by [`Alrev.Intl.PluralRules`](https://www.nuget.org/packages/Alrev.Intl.PluralRules);
> `MF2.Globalization.Meziantou` offers
> [`Meziantou.Framework.Globalization.PluralRules`](https://www.nuget.org/packages/Meziantou.Framework.Globalization.PluralRules)
> instead, and any consumer can supply their own factory via
> `Mf2GlobalizationOptions.PluralRules`.

Libraries multi-target `netstandard2.0;netstandard2.1;net10.0;net11.0` and are
written in modern C# (C# 15: records as discriminated unions, extension blocks,
the `field` keyword) with the [Polyfill](https://www.nuget.org/packages/Polyfill)
package bringing modern BCL QoL APIs (`ArgumentNullException.ThrowIfNull`, …)
to the netstandard targets. The solution (`MF2.slnx`) uses central package
management and shared `Directory.Build.props`/`Directory.Build.targets`.

## Quick start

```csharp
using MF2;
using MF2.Formatting;
using MF2.Globalization;   // the .NET-backed default functions

// Parse once...
var message = MessageFormatParser.Parse(
    ".input {$count :number} .match $count one {{You have one new message.}} * {{You have {$count} new messages.}}");

// ...format many times.
var result = MessageFormatter.Format(message, new Dictionary<string, object?>
{
    ["count"] = 1200,
}, new FormatterOptions { Functions = Mf2Globalization.CreateRegistry() });
Console.WriteLine(result.Value);   // You have 1,200 new messages.
```

Parsing throws `Mf2SyntaxException` (grammar violations) or
`Mf2DataModelException` (structural violations), both carrying the precise
source location. `MessageFormatter.Format(source, ...)` runs the whole
pipeline and never throws for message errors: ill-formed input formats to
`{�}` with the error in `result.Errors`, per the spec.

## The core is handler-agnostic — by design

MF2 ships only the locale-independent `:string` function. Everything
locale-sensitive (`:number`, `:datetime`, …) is a handler you register, so you
can back MF2 with `System.Globalization`, ICU4N, a server-side rules engine, or
test doubles:

```csharp
var functions = Mf2FunctionRegistry.CreateDefault()
    .Register("number", (context, operand, options) =>
    {
        var value = Convert.ToDouble(operand!.Unwrapped, CultureInfo.InvariantCulture);
        var text = value.ToString(context.Locale);
        return ResolvedValue.FromText(text, unwrapped: value,
            matchKey: key => /* exact/plural matching via your plural rules */ false,
            betterThanKey: (k1, k2) => false);
    });
```

Handlers signal typed errors (`bad-operand`, `bad-option`, …) by throwing
`Mf2FunctionException`; the placeholder then formats as its spec fallback
value (e.g. `{|horse|}`) and the error is collected in `FormatResult.Errors`.
Handlers can also report non-fatal errors through `context.ReportError(...)`
and keep formatting (bad options are *ignored*, not fatal, per spec).

### …but if you don't want to write handlers

Two standard libraries cover the spec's default function family:

- **MF2.BuildingBlocks** — the spec machinery every numeric/temporal handler
  needs: strict MF2 `number-literal` and digit-size parsing, operand coercion
  (including currency/unit amounts and ISO-8601 temporal values), the CLDR
  plural *operands* (n/i/v/w/f/t) and the `IMf2PluralRules` provider
  interface, typed option readers that encode the spec's
  "invalid option → bad-option + ignore" behaviour, and `Match`/`BetterThan`
  selector factories implementing the number-selection algorithm. (Plural
  rule *definitions* are not shipped here — see the scope note above.)
- **MF2.Globalization** — drop-in implementations of `:number`, `:integer`,
  `:offset`, `:percent`, `:currency`, `:datetime`, `:date`, and `:time` on top
  of `System.Globalization` and the building blocks: the full option surface
  (`signDisplay`, `useGrouping` incl. `min2`, digit-size and significant-digit
  options, all nine `roundingMode`s, `roundingIncrement`, `trailingZeroDisplay`,
  `select=plural|ordinal|exact`, currency fraction digits incl. zero- and
  three-decimal currencies, …), spec operand-option inheritance with the
  per-function discards, and CLDR-based selection. Register the lot with
  `Mf2Globalization.CreateRegistry()`, or pick individual handlers
  (`Mf2Globalization.Number`, …) to mix with your own.

## Design

- **Data model** (`MF2.DataModel`) — the spec's interchange data model
  expressed with **C# 15 union types**: `public union Operand(Literal, VariableRef);`
  and likewise for `Expression`, `Key`, `PatternPart`, `Declaration`, and
  `Message`. Case records convert implicitly to their union, and consumers
  switch over them exhaustively (compiler-checked). The union support types
  (`UnionAttribute`, `IUnion`) come from the Polyfill package on downlevel
  targets, so the code reads as it would targeting net11.0 while also
  building for netstandard2.0 — no `#if` anywhere in `src/`. Collections are
  `ImmutableArray<T>` in source order.
- **Parser** (`MF2.Syntax.Parser`) — single-pass recursive descent over the
  source with a span cursor, exact `o`/`s` whitespace and bidi handling
  (grammar `ws` = SP/HTAB/LF/CR/U+3000 only; bidi = U+061C, U+200E/U+200F,
  U+2066–U+2069), escapes (`\\`, `\{`, `\|`, `\}`), astral code points, and
  `[bidi]` name marks. Text runs, names, and quoted literals are sliced from
  the source when no unescaping is needed.
- **Validator** — duplicate declarations (including the implicit-declaration
  and self-reference rules), duplicate options/variants, variant-key
  mismatch, missing fallback variant, and missing selector annotation.
  All name/key comparisons are NFC-insensitive, per spec.
- **Formatter** (`MF2.Formatting`) — lazy declaration resolution, spec
  expression/option resolution order, fallback values (`$var`, `|literal|`,
  `:function`, wrapped as `{...}`), matcher ranking
  (`SelectorsMatch`/`SelectorsCompare` with handler-provided
  `Match`/`BetterThan`), markup resolution, `u:dir`/`u:id` common options,
  and bidi isolation strategies (`None` or the spec's Default strategy).
- **Errors** — one closed set (`Mf2ErrorType`) covering every spec error
  kind, thrown as `Mf2Exception` at parse time or collected as
  `Mf2FormatError` at format time.

> Note: the data-model type `MF2.DataModel.Attribute` shadows
> `System.Attribute`; add `using Attribute = MF2.DataModel.Attribute;`
> in files that use both.

## Spec compliance

Runs against the official unicode-org/message-format-wg conformance suites
**at the published LDML48.2 tag** (bundled under
`tests/MF2.Conformance/TestData/`; the normative spec text lives in TR35,
while the WG repo carries the editor's copy). The function, bidi, and
fallback suites run against the MF2.Globalization registry; the fallback
and pattern-selection suites' `:test:*` harness functions are implemented
in the runner per `test/README.md`. Re-run with `meziantou` to verify
against the alternative plural provider:

| Suite | Result |
| --- | --- |
| `syntax.json` | 114 / 114 |
| `u-options.json` | 10 / 10 |
| `functions/string.json` | 9 / 9 |
| `functions/number.json` | 41 / 41 |
| `functions/integer.json` | 13 / 13 |
| `functions/datetime.json` | 7 / 7 |
| `functions/currency.json` | 12 / 12 |
| `functions/percent.json` | 13 / 13 |
| `functions/offset.json` | 16 / 16 |
| `functions/date.json` | 7 / 7 |
| `functions/time.json` | 6 / 6 |
| `bidi.json` | 27 / 27 |
| `fallback.json` | 8 / 8 |
| `pattern-selection.json` | 22 / 22 |
| `syntax-errors.json` | 133 / 133 |
| `data-model-errors.json` | 23 / 23 |
| **Total** | **461 / 461** |

Differences from the pre-release WG snapshot this implementation was first
built against are covered: handler invocation on fallback operands (so e.g.
`:number` on an unresolved variable also emits `bad-operand`), `bad-selector`
on Match errors and on selector-resolution failures beyond unresolved-variable,
and `:currency` without a code being `bad-operand` per the published
`number.md`.

## Performance

Benchmarked against the Rust [`mf2-rs`](https://crates.io/crates/mf2-rs)
crate (treated as the performance target), MF2 is within ~1.2–2× on parse and
number formatting, ahead on trivial formatting and on date/time formatting
(~2–2.5×), and ~1.7× behind end-to-end — see
[`benchmarks/BENCHMARKS.md`](benchmarks/BENCHMARKS.md) for methodology and the
full table (including Alrev-vs-Meziantou provider costs). Both harnesses live
under `benchmarks/`.

## Building & testing

Requires the .NET 11 SDK (pinned by `global.json`).

```bash
dotnet build MF2.slnx
dotnet run --project tests/MF2.Tests/MF2.Tests.csproj -c Release           # API/unit tests (139 checks)
dotnet run --project tests/MF2.Conformance/MF2.Conformance.csproj -c Release  # official LDML48.2 suites (461 tests; add 'meziantou' for the alt provider)
dotnet run --project benchmarks/MF2.Benchmarks -c Release                  # .NET benchmarks
```

## Layout

```
src/MF2/
  DataModel/Model.cs        data model (discriminated-union records)
  Errors/                   Mf2ErrorType, Mf2Exception hierarchy
  Syntax/Parser.cs          single-pass recursive-descent parser
  Syntax/Unicode.cs         code-point classification per the ABNF
  Syntax/Validator.cs       data-model validity rules
  Formatting/               resolved values, function registry, formatter engine
  MessageFormatParser.cs    public parse entry point
src/MF2.BuildingBlocks/     literals, plural operands + interface, operands, option readers, selectors
src/MF2.Globalization/      .NET-backed default functions (+ Alrev plural provider)
src/MF2.Globalization.Meziantou/  Meziantou-backed plural provider (net10.0+)
tests/MF2.Conformance/      official conformance suites runner
tests/MF2.Tests/            API behaviour tests
benchmarks/                 .NET + Rust (mf2-rs) benchmark harnesses
```
