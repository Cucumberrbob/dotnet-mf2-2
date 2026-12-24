# Benchmarks: MF2 (.NET) vs mf2-rs (Rust)

MF2 is benchmarked against the Rust [`mf2-rs`](https://crates.io/crates/mf2-rs)
crate (v1.0.1, features `dimension` + `datetime`, i.e. `:percent`/`:currency`/`:unit`
and `:datetime`/`:date`/`:time` via ICU4X). mf2-rs is treated as the performance
target: it is a native, zero-cost-at-the-boundaries implementation backed by ICU4X.

Plural-rule definitions are not shipped in the MF2 repo; the .NET side selects
categories through NuGet packages (see the scope note in the README). The .NET
harness defaults to the Alrev-backed provider and can switch to Meziantou with
`dotnet MF2.Benchmarks.dll 1 meziantou`.

## How to run

.NET (hand-rolled harness, median of 5 samples after a global pre-warm):

```bash
dotnet run --project benchmarks/MF2.Benchmarks -c Release            # Alrev plural provider (default)
dotnet benchmarks/MF2.Benchmarks/bin/Release/net11.0/MF2.Benchmarks.dll 1 meziantou   # Meziantou provider
```

Rust (same scenario names, inputs, and iteration counts; median of 5 samples):

```bash
cd benchmarks/rust
cargo build --release
./target/release/mf2-bench
```

Both harnesses print sanity-check outputs first (they must agree), then
`scenario,ns_per_op` lines. An optional integer argument multiplies iteration
counts (default 1) for longer runs.

## Results

Median nanoseconds per operation (two runs per side, this sandbox):

| Scenario              | MF2 (.NET 11)   | mf2-rs (Rust)    | Faster       |
|-----------------------|----------------:|-----------------:|--------------|
| parse_simple          |             489 |        269–300   | Rust (~1.7×) |
| parse_select          |          1,930–2,122 | 1,370–1,444 | Rust (~1.5×) |
| format_simple         |             368–425 | 485–516     | MF2 (~1.3×)  |
| format_select_number  |          3,247–3,250 | 1,599–1,967 | Rust (~1.8×) |
| format_percent        |          2,337–2,680 | 1,473–1,551 | Rust (~1.7×) |
| format_currency       |          2,439–2,496 | 1,971–2,082 | Rust (~1.2×) |
| format_datetime       |             944–1,036 | 2,400–2,517 | MF2 (~2.5×)  |
| format_date           |             898–915   | 1,772–1,835 | MF2 (~2.0×)  |
| format_time           |             813–922   | 1,659–1,730 | MF2 (~2.0×)  |
| e2e_select_number     |          5,679–5,697 | 3,279–3,282 | Rust (~1.7×) |

(MF2 column: default Alrev plural provider. With the Meziantou provider —
`MF2.Benchmarks.dll 1 meziantou` — selection-heavy scenarios improve:
format_select_number 2,653 ns, format_percent 1,675 ns, e2e_select_number
4,680 ns; other scenarios unchanged within noise.)

Inputs: `Hello {$name}, welcome back!`; a plural select over
`.input {$count :number}` with `count = 1200`; `{$p :percent}` with `p = 0.25`;
`{$amt :currency currency=USD}` with `amt = 12.5`; `{$dt :datetime}` / `:date` /
`:time` with `dt = 2006-01-02T15:04:06Z`; locale `en-US` / `en`.
Both sides use each library's default registry and default bidi isolation.

## Reading the results

- **Parsing** is where mf2-rs is strongest (about 2×). Its parser works on
  `&str` slices with no intermediate tree building in the common paths. MF2's
  parser already slices text runs/names when it can; the remaining gap is
  mostly allocation of the data-model records (`ImmutableArray` pattern parts).
- **Formatting** is close on numbers (mf2-rs constructs an NFC normalizer
  per `format_in` call, which costs it on `format_simple`; MF2's number path
  clones `NumberFormatInfo` per call to control grouping/fraction digits).
  On **date/time formatting MF2 leads by ~2–2.5×**, because `System.Globalization`
  pattern formatting is cheaper than ICU4X `DateTimeFormatter` construction —
  with the caveat that the default length styles differ (mf2-rs/ICU4X medium:
  "Jan 2, 2006, 3:04 PM"; MF2's medium maps to the culture's short patterns:
  "1/2/2006 3:04 PM"). The draft spec leaves the style mapping
  implementation-defined, so this is not like-for-like pattern work.
- **Plural provider cost matters**: the default Alrev provider parses an
  operand string per selection; Meziantou's operand-native API is ~18%
  cheaper on selection-heavy scenarios. Both are NuGet-backed and swappable.
- **End-to-end** (parse + format a plural select message) Rust leads by
  roughly 1.7×, driven by parse speed plus provider cost.

Caveats: hand-rolled harnesses rather than BenchmarkDotNet/Criterion (both
sides use the same methodology: warmup, 5 samples, median); a shared,
contended CI-class sandbox rather than a quiet workstation (absolute numbers
vary run to run — ratios are the signal); mf2-rs's `:percent`/`:currency`/
`:datetime` go through ICU4X, MF2's through `System.Globalization` plus
NuGet-backed CLDR plural rules.
