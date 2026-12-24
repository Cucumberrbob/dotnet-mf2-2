//! Hand-rolled benchmark harness (median of samples) for the mf2-rs crate.
//! Mirrors ../MF2.Benchmarks/Program.cs: same scenario names, inputs, and
//! iteration counts so results can be compared side by side.
//!
//! Usage: mf2-bench [iterations-scale]

use mf2_rs::{parse, Mf2Resolver, Mf2Value};
use std::collections::HashMap;
use std::hint::black_box;
use std::time::Instant;

const SIMPLE: &str = "Hello {$name}, welcome back!";
const SELECT: &str =
    ".input {$count :number} .match $count one {{You have one new message.}} * {{You have {$count} new messages.}}";
const PERCENT: &str = "{$p :percent}";
const CURRENCY: &str = "{$amt :currency currency=USD}";
const DATETIME: &str = "{$dt :datetime}";
const DATE: &str = "{$dt :date}";
const TIME: &str = "{$dt :time}";

fn bench<F>(name: &str, iterations: u32, mut body: F)
where
    F: FnMut(),
{
    let warmup = iterations.min(20_000);
    for _ in 0..warmup {
        body();
    }
    let mut samples = Vec::with_capacity(5);
    for _ in 0..5 {
        let start = Instant::now();
        for _ in 0..iterations {
            body();
        }
        let elapsed = start.elapsed().as_nanos() as f64 / iterations as f64;
        samples.push(elapsed);
    }
    samples.sort_by(|a, b| a.partial_cmp(b).unwrap());
    let median = samples[samples.len() / 2];
    println!("{name},{median:.1}");
}

fn vars(pairs: Vec<(&str, Mf2Value)>) -> HashMap<String, Mf2Value> {
    pairs.into_iter().map(|(k, v)| (k.to_owned(), v)).collect()
}

fn main() {
    let scale: u32 = std::env::args()
        .nth(1)
        .and_then(|a| a.parse().ok())
        .unwrap_or(1)
        .max(1);

    let resolver = Mf2Resolver::new();
    let name_vars = vars(vec![("name", Mf2Value::from("World"))]);
    let count_vars = vars(vec![("count", Mf2Value::from(1200))]);
    let percent_vars = vars(vec![("p", Mf2Value::from(0.25f64))]);
    let currency_vars = vars(vec![("amt", Mf2Value::from(12.5f64))]);
    let dt_vars = vars(vec![("dt", Mf2Value::from("2006-01-02T15:04:06Z"))]);

    let simple_parsed = parse(SIMPLE).expect("simple parses");
    let select_parsed = parse(SELECT).expect("select parses");
    let percent_parsed = parse(PERCENT).expect("percent parses");
    let currency_parsed = parse(CURRENCY).expect("currency parses");
    let datetime_parsed = parse(DATETIME).expect("datetime parses");
    let date_parsed = parse(DATE).expect("date parses");
    let time_parsed = parse(TIME).expect("time parses");

    // Sanity-check outputs before timing (printed for cross-implementation comparison).
    println!("simple   -> {}", resolver.format_in(&simple_parsed, &name_vars, "en"));
    println!("select   -> {}", resolver.format_in(&select_parsed, &count_vars, "en"));
    println!("percent  -> {}", resolver.format_in(&percent_parsed, &percent_vars, "en"));
    println!("currency -> {}", resolver.format_in(&currency_parsed, &currency_vars, "en"));
    println!("datetime -> {}", resolver.format_in(&datetime_parsed, &dt_vars, "en"));
    println!("date     -> {}", resolver.format_in(&date_parsed, &dt_vars, "en"));
    println!("time     -> {}", resolver.format_in(&time_parsed, &dt_vars, "en"));
    println!();

    bench("parse_simple", 100_000 * scale, || {
        black_box(parse(SIMPLE).expect("parse ok"));
    });
    bench("parse_select", 100_000 * scale, || {
        black_box(parse(SELECT).expect("parse ok"));
    });
    bench("format_simple", 200_000 * scale, || {
        black_box(resolver.format_in(&simple_parsed, &name_vars, "en").to_string());
    });
    bench("format_select_number", 200_000 * scale, || {
        black_box(resolver.format_in(&select_parsed, &count_vars, "en").to_string());
    });
    bench("format_percent", 200_000 * scale, || {
        black_box(resolver.format_in(&percent_parsed, &percent_vars, "en").to_string());
    });
    bench("format_currency", 200_000 * scale, || {
        black_box(resolver.format_in(&currency_parsed, &currency_vars, "en").to_string());
    });
    bench("format_datetime", 200_000 * scale, || {
        black_box(resolver.format_in(&datetime_parsed, &dt_vars, "en").to_string());
    });
    bench("format_date", 200_000 * scale, || {
        black_box(resolver.format_in(&date_parsed, &dt_vars, "en").to_string());
    });
    bench("format_time", 200_000 * scale, || {
        black_box(resolver.format_in(&time_parsed, &dt_vars, "en").to_string());
    });
    bench("e2e_select_number", 100_000 * scale, || {
        let message = parse(SELECT).expect("parse ok");
        black_box(resolver.format_in(&message, &count_vars, "en").to_string());
    });
}
