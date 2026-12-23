# Parser measurements

The harness measures repeated parsing, command splitting, registration, and dispatch. It has no additional package dependencies. Run from the repository root:

```powershell
dotnet build Benchmarks/Benchmarks.csproj -c Release
$env:DOTNET_TieredCompilation = '0'
dotnet Benchmarks/bin/Release/net11.0/Benchmarks.dll
Remove-Item Env:DOTNET_TieredCompilation
```

Use the same runtime settings for both revisions. Omitting the environment variable measures normal tiered JIT behavior, which can change during a short run.

## Current review comparison

Measured on 2026-12-24 with Windows x64, .NET SDK 11.0.101 and runtime 11.0.1. The baseline is commit `75a4d24`, rebuilt for .NET 11 with the same dependencies and measured using the same harness. Each scenario warms up for 20,000 operations and measures 100,000 operations. Times are medians of seven separate processes per revision, run alternately with tiered compilation disabled; allocations are rounded to the nearest byte.

| Scenario | Before (ns/op) | After (ns/op) | Before (B/op) | After (B/op) |
| --- | ---: | ---: | ---: | ---: |
| Pre-split arguments | 157.2 | 151.6 | 56 | 56 |
| Raw text with a quoted integer and string | 362.6 | 241.0 | 432 | 96 |
| Six remaining arguments | 270.5 | 188.4 | 408 | 296 |
| First command followed by 200 ignored tokens | 163.1 | 107.3 | 208 | 56 |
| Split 100 arguments | 1,447.5 | 1,119.1 | 3,944 | 3,944 |
| Split 100 nested braces | 383.6 | 162.2 | 464 | 464 |
| Split 20 commands | 2,008.6 | 1,363.5 | 1,944 | 1,944 |
| Standalone options followed by 200 ignored tokens | 1,086.2 | 104.7 | 2,760 | 56 |
| Build from unchanged registrations | 1,565.5 | 296.8 | 3,808 | 1,528 |
| Repeat an existing typed registration | 11.2 | 11.3 | 0 | 0 |
| Execute a reflection-registered command without options | 8.3 | 8.0 | 0 | 0 |
| Suppressed help | 1.7 | 1.7 | 0 | 0 |

Raw parsing no longer creates a string for each token: names and scalar values are read from ranges of the command line, so the three raw parsing scenarios allocate 27% to 78% less. Brace matching counts the depth instead of keeping a stack. Standalone parsing reuses its option set and allocates only the options instance here. Builds share metadata cached by type, which leaves the parser's own collections and state. Small timing differences vary between runs; these short measurements are not statistical throughput guarantees.

Parsing scenarios reuse a parser. The build scenario includes parser construction with three options and warmed metadata; registration measures an already registered command. Standalone parsing creates an options instance on each call, and repeats the same options type. Reflection registration and command construction occur before the dispatch measurement. Environment command lookup and console output are disabled.

### Application startup

A console application that references the NuGet package and parses one command was started 40 times per package with the default runtime settings. The median time of the whole process is 73.3 ms with the released 0.49.0 package and 49.4 ms with this revision; an empty console application takes 38.3 ms on the same machine. Most of the difference comes from removing the generated Tinyhand registrations, which this library did not use, from its module initializer.

## Historical review comparisons

These are historical measurements, not results for the current checkout.

### 2026-10-06

Measured on 2026-10-06 with Windows x64, .NET SDK 10.0.401 and runtime 10.0.12. The baseline is commit `6ff9079`, rebuilt with the same dependencies and measured using the current harness. Each scenario warms up for 20,000 operations and measures 100,000 operations. Times are medians of three separate processes with tiered compilation disabled; allocations are rounded to the nearest byte.

| Scenario | Before (ns/op) | After (ns/op) | Before (B/op) | After (B/op) |
| --- | ---: | ---: | ---: | ---: |
| Pre-split arguments | 169.4 | 171.2 | 56 | 56 |
| Raw text with a quoted integer and string | 823.3 | 425.0 | 432 | 432 |
| Six remaining arguments | 389.3 | 305.6 | 408 | 408 |
| First command followed by 200 ignored tokens | 348.2 | 191.6 | 208 | 208 |
| Split 100 arguments | 1,954.9 | 1,828.7 | 3,944 | 3,944 |
| Split 100 nested braces | 529.5 | 552.1 | 464 | 464 |
| Split 20 commands | 3,967.7 | 2,644.7 | 6,600 | 1,944 |
| Standalone options followed by 200 ignored tokens | 8,886.1 | 1,284.9 | 12,512 | 2,816 |
| Build from unchanged registrations | 2,092.5 | 1,820.7 | 4,128 | 3,888 |
| Repeat an existing typed registration | 35.6 | 12.9 | 48 | 0 |
| Execute a reflection-registered command without options | 20.8 | 9.5 | 24 | 0 |
| Suppressed help | 1.8 | 2.0 | 0 | 0 |

Command splitting allocates about 71% less by constructing final strings directly from token ranges. Standalone options stop tokenization at the first command separator, reducing allocations by about 77% for this input. Registry reuse avoids repeated snapshots, and direct interface dispatch removes cancellation-token boxing for commands without options. Small timing differences, including the nested-brace slowdown, vary between runs; these short measurements are not statistical throughput guarantees.

At this revision, standalone parsing constructed option metadata and an options instance on each call.

### 2026-09-07

Measured on 2026-09-07 with Windows x64, .NET SDK 10.0.400 and runtime 10.0.11. The baseline is commit `b186d77`; the comparison used the same harness against the implementation reviewed on that date. Each process warms each scenario for 20,000 operations and measures 100,000 operations. Times below are medians of three separate processes with tiered compilation disabled. Allocation totals were identical across these runs.

| Scenario | Before (ns/op) | After (ns/op) | Before (B/op) | After (B/op) |
| --- | ---: | ---: | ---: | ---: |
| Pre-split arguments | 196.1 | 182.8 | 168 | 168 |
| Raw text with a quoted integer and string | 1,004.5 | 898.3 | 464 | 432 |
| Six remaining arguments | 502.1 | 341.4 | 584 | 408 |
| First command followed by 200 ignored tokens | 6,719.0 | 356.5 | 13,752 | 208 |
| Split 100 arguments | 1,740.9 | 1,477.4 | 5,808 | 3,944 |
| Split 100 nested braces | 770.3 | 534.6 | 984 | 464 |
| Suppressed help | 812.5 | 2.2 | 1,832 | 0 |

The largest parsing improvement comes from stopping tokenization at the command separator: about 18.8 times faster and 98.5% fewer allocated bytes for that input. Ordinary raw parsing has a much smaller improvement; earlier runs were approximately equal in speed. These short measurements are directional, not a statistical throughput guarantee. The suppressed-help result measures an early return.

## Scope

Fresh options instances, result arrays, string values, and reflection-based scalar assignment still allocate. Array diagnostics allocate only when `OriginalCommandLine` is accessed, which this harness does not measure. Reused scratch buffers and shared pools can retain capacity, so fewer allocated bytes do not imply lower retained memory. Concurrent use, environment lookup, actual console output, and application command work are outside these measurements.
