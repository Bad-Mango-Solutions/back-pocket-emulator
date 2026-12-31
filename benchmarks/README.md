# Benchmarks

This directory holds the BenchmarkDotNet project and the Milestone 1 performance gate.

`specs/Benchmarking Specification.md` still describes the longer-term layout. The Milestone 1 gate is defined here.

## Build

From the repository root:

```bash
dotnet build benchmarks/BadMango.Emulator.Benchmarks/BadMango.Emulator.Benchmarks.csproj -c Release -warnaserror
```

Existing BenchmarkDotNet commands still work through `BenchmarkSwitcher`. For example:

```bash
dotnet benchmarks/BadMango.Emulator.Benchmarks/bin/Release/net11.0/BadMango.Emulator.Benchmarks.dll --filter '*Dispatch*'
```

## Record

`gate record` always runs the complete gate set. It does not accept filters or job overrides.

```bash
dotnet benchmarks/BadMango.Emulator.Benchmarks/bin/Release/net11.0/BadMango.Emulator.Benchmarks.dll gate record benchmarks/baselines/d64-milestone1.json
```

Recording is rejected before any benchmark starts when:

- the build is not Release
- the working directory is not the repository root
- `git status --porcelain` reports any tracked or untracked change
- the output file already exists
- any of these environment variables is set: `DOTNET_TieredCompilation`, `DOTNET_TieredPGO`, `DOTNET_ReadyToRun`, `DOTNET_gcServer`, `DOTNET_GCServer`, and the same names with the `COMPlus_` prefix

The job is fixed: default out-of-process BenchmarkDotNet toolchain, throughput strategy, 1 launch, 6 warmup iterations, 6 measured iterations, 100 ms iteration time, BenchmarkDotNet's normal JIT stage, and default tiered compilation and PGO.

The recorder runs every benchmark class in `BadMango.Emulator.Benchmarks.Cpu` and `BadMango.Emulator.Benchmarks.Bus`, plus every class marked with `[GateVariant]`. The `Coding/` classes are excluded.

Raw BenchmarkDotNet artifacts go under `BenchmarkDotNet.Artifacts/`, which is git-ignored.

## Compare

```bash
dotnet benchmarks/BadMango.Emulator.Benchmarks/bin/Release/net11.0/BadMango.Emulator.Benchmarks.dll gate compare <reference.json> <candidate.json> <baseline|cpu|partition>
```

A case fails on time when `candidate.medianNs > reference.medianNs * 1.05`. Exactly 5% slower passes, and any faster result passes. Each case is judged on its own.

A case fails on allocation when `candidate.allocatedBytesPerOperation > 0`. Allocation failures are never retried.

If the only failures are timing failures, rerun both the reference and the candidate once, as full runs in the same order. The second comparison is final.

### Exit codes

| Code | Meaning |
| --- | --- |
| 0 | Pass |
| 1 | Timing regression only |
| 2 | Invalid input, invalid command, or failed benchmark run |
| 3 | Any allocation regression |

Errors go to standard error. Compare returns 2 when a file is missing or malformed; a value is missing, non-finite, or negative; a time is zero; IDs are duplicated; a required case is missing; a case is unknown; the schema, profile, or settings differ; or the required environment fields differ.

SDK version is recorded and is not required to match.

## Same-machine comparison

Absolute times differ between machines. Every later gate records fresh reference and candidate results on one machine, sequentially, reference first, with nothing else running:

1. Create a detached worktree at the `commit` stored in `benchmarks/baselines/d64-milestone1.json`: run `git fetch origin <commit>`, then `git worktree add --detach <reference-dir> <commit>`.
2. Build and run `gate record` in that worktree, writing to an absolute path outside both checkouts.
3. Build and run `gate record` in the candidate checkout.
4. Run `gate compare` from the candidate checkout with the reference and candidate result files.
5. Remove the reference worktree with `git worktree remove` after reading the report.

For stages `cpu` and `partition`, compare requires the reference file's `commit` to equal the checked-in baseline's `commit`. The `baseline` stage does not require matching commits.

## Later stories

#1170, #1171, and #1172 apply this gate. They add benchmark cases and run the stages below. They must not overwrite `benchmarks/baselines/d64-milestone1.json` or change its thresholds.

A `[GateVariant(prefix, original)]` class uses the same method names and parameters as `original`. Allowed prefixes are `CpuD64/` and `Partition/`. The comparer maps each prefixed candidate case to the reference case without the prefix.

Each stage requires exactly its listed candidate cases. The reference file for every stage must contain exactly the 63 original cases.

- **#1170 (stage `cpu`):** pass all 63 original cases, plus a `CpuD64/` variant of every CPU case (54), every trap case (3), and the device-page case (1), with `CpuD64` executing in its 65C02 state. Reuse the existing workloads and fixtures.
- **#1171 (stage `cpu`):** pass the same `cpu` stage.
- **#1172 (stage `partition`):** pass everything in `cpu`, plus a `Partition/` variant of the four `WorkloadMhzDispatchBenchmark` cases, the three trap cases, and the device-page case. Each partition variant runs the same guest program on `CpuD64` inside a partition under the D64 host created and entered by the firmware; host and firmware startup stay outside the timed region.

All stages compare against the original pre-D64 commit, not the previous milestone. Each PR includes the comparison report and both commits. A failing gate blocks that PR unless Josh explicitly accepts the regression.

The 32- and 64-bit map measurements required by #1146 remain outside this gate.

## CI

CI builds the benchmark project and runs the correctness tests. CI does not execute timed benchmarks. Developers run the gate with the commands above.

## Baseline file

`benchmarks/baselines/d64-milestone1.json` is indented camel-case JSON:

- `schemaVersion`: `1`
- `profile`: `gate-v1`
- `recordedAtUtc`, `commit`
- `environment`: `processorName`, `physicalCoreCount`, `logicalCoreCount`, `os`, `architecture`, `runtimeVersion`, `sdkVersion`, `benchmarkDotNetVersion`, `buildConfiguration`, `serverGc`, `concurrentGc`
- `settings`: `launchCount`, `warmupCount`, `measuredIterationCount`, `iterationTimeMs`
- `results`: `id`, `medianNs`, `meanNs`, `stddevNs`, `allocatedBytesPerOperation`, `samplesNs`

Case IDs are `FullTypeName.Method`, plus `|Name=Value` parameters in declaration order.

The recorded baseline table is added after the harness commit is recorded.
