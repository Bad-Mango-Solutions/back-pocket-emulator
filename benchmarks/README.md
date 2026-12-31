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
- the machine has fewer than 3 logical CPUs
- any of these environment variables is set: `DOTNET_TieredCompilation`, `DOTNET_TieredPGO`, `DOTNET_ReadyToRun`, `DOTNET_gcServer`, `DOTNET_GCServer`, and the same names with the `COMPlus_` prefix

The job is fixed: default out-of-process BenchmarkDotNet toolchain, throughput strategy, 5 launches, 6 warmup iterations, 6 measured iterations, 100 ms iteration time, BenchmarkDotNet's normal JIT stage, default tiered compilation and PGO, and CPU affinity that pins each benchmark child process to CPU 2.

The recorder runs every benchmark class in `BadMango.Emulator.Benchmarks.Cpu` and `BadMango.Emulator.Benchmarks.Bus`, plus every class marked with `[GateVariant]`. The `Coding/` classes are excluded.

Raw BenchmarkDotNet artifacts go under `BenchmarkDotNet.Artifacts/`, which is git-ignored.

## Compare

```bash
dotnet benchmarks/BadMango.Emulator.Benchmarks/bin/Release/net11.0/BadMango.Emulator.Benchmarks.dll gate compare <reference.json> <candidate.json> <baseline|cpu|partition>
dotnet benchmarks/BadMango.Emulator.Benchmarks/bin/Release/net11.0/BadMango.Emulator.Benchmarks.dll gate compare <reference.json> <candidate.json> <rerun-reference.json> <rerun-candidate.json> <baseline|cpu|partition>
```

`medianNs` is the median of the five launch medians. The first `gate compare` form is the first comparison. A case is over the per-case limit when `candidate.medianNs > reference.medianNs * 1.10`. Exactly 10% slower does not cross that limit. The stage geometric mean is the geometric mean of `candidate.medianNs / reference.medianNs` over every case in the stage.

The first comparison fails on time when any case is over the 10% limit, or when the geometric mean is greater than 1.03. Exit code 1 then means both recordings must be rerun. When the first comparison has no time failure, it is final and no rerun happens.

The five-argument form applies the both-runs rule and is final. A case fails on time only when it is more than 10% slower in the first comparison and in the rerun. The stage fails on time only when the geometric mean is greater than 1.03 in both runs. The report prints both changes per case and the geometric mean for each run.

A case fails on allocation when `candidate.allocatedBytesPerOperation > 0`. Allocation failures are never retried.

If the first comparison fails on time only, rerun both the reference and the candidate once, as full runs in the same order. The rerun reference must use the same commit as the first reference. The rerun pair must match the first pair's schema, profile, settings, and environment.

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
5. If that comparison exits 1, rerun both recordings once and run the five-argument `gate compare` form. That result is final.
6. Remove the reference worktree with `git worktree remove` after reading the report.

For stages `cpu` and `partition`, compare requires the reference file's `commit` to equal the checked-in baseline's `commit`. The `baseline` stage does not require matching commits.

## Later stories

#1170, #1171, and #1172 apply this gate. They add benchmark cases and run the stages below. They must not overwrite `benchmarks/baselines/d64-milestone1.json` or change its thresholds.

A `[GateVariant(prefix, original)]` class uses the same method names and parameters as `original`. Allowed prefixes are `CpuD64/` and `Partition/`. The comparer maps each prefixed candidate case to the reference case without the prefix.

Each stage requires exactly its listed candidate cases. The reference file for every stage must contain exactly the 63 original cases.

- **#1219 (stage `cpu`):** pass all 63 original cases, plus a `CpuD64/` variant of every CPU case (54), every trap case (3), and the device-page case (1), with `CpuD64` executing in its 65C02 state. Reuse the existing workloads and fixtures.
- **#1171 (stage `cpu`):** pass the same `cpu` stage.
- **#1172 (stage `partition`):** pass everything in `cpu`, plus a `Partition/` variant of the four `WorkloadMhzDispatchBenchmark` cases, the three trap cases, and the device-page case. Each partition variant runs the same guest program on `CpuD64` inside a partition under the D64 host created and entered by the firmware; host and firmware startup stay outside the timed region.

All stages compare against the original pre-D64 commit, not the previous milestone. Each PR includes the comparison report and both commits. A failing gate blocks that PR unless Josh explicitly accepts the regression.

The 32- and 64-bit map measurements required by #1146 remain outside this gate.

## CI

CI builds the benchmark project and runs the correctness tests. CI does not execute timed benchmarks. Developers run the gate with the commands above.

## Baseline file

`benchmarks/baselines/d64-milestone1.json` is indented camel-case JSON:

- `schemaVersion`: `2`
- `profile`: `gate-v2`
- `recordedAtUtc`, `commit`
- `environment`: `processorName`, `physicalCoreCount`, `logicalCoreCount`, `os`, `architecture`, `runtimeVersion`, `sdkVersion`, `benchmarkDotNetVersion`, `buildConfiguration`, `serverGc`, `concurrentGc`
- `settings`: `launchCount`, `warmupCount`, `measuredIterationCount`, `iterationTimeMs`
- `results`: `id`, `medianNs`, `meanNs`, `stddevNs`, `allocatedBytesPerOperation`, `launchMediansNs`, `samplesNs`

`medianNs` is the median of `launchMediansNs`. `meanNs` and `stddevNs` are taken over the pooled `samplesNs`.

Case IDs are `FullTypeName.Method`, plus `|Name=Value` parameters in declaration order.

The checked-in baseline was recorded at commit `ffaa83d1868a025bc9dbea3161486c39c15a0623` on a cloud VM (`Intel(R) Xeon(R) Processor`, 4 physical / 4 logical cores, Ubuntu 24.04.5 LTS, .NET 11.0.0, SDK 11.0.100) with 5 launches and CPU 2 affinity. Josh accepted it as the Milestone 1 baseline on 2026-12-31. Both same-machine verification compares on that VM failed on timing only: the first failed 2 cases and the final retry failed 4 (largest +9.67%), with a median per-case change of about +0.1% and no allocations. Single-launch recordings on a desktop i9-13900K swung by about ±20%, so a desktop recording would not have been steadier. Making same-machine compares pass reliably is tracked in #1199. Absolute times are machine-specific; later gates record a fresh reference on the same machine.

| Case | Median (ns) | Mean (ns) | StdDev (ns) | Allocated (B) |
| --- | ---: | ---: | ---: | ---: |
| `BadMango.Emulator.Benchmarks.Bus.DevicePageLoopBenchmark.Loop` | 125.2956 | 129.4361 | 11.4560 | 0 |
| `BadMango.Emulator.Benchmarks.Bus.MainBusAccessBenchmark.Read8|AddressSpaceBits=16` | 3.6693 | 3.7039 | 0.0839 | 0 |
| `BadMango.Emulator.Benchmarks.Bus.MainBusAccessBenchmark.Read8|AddressSpaceBits=24` | 3.6579 | 3.6708 | 0.0619 | 0 |
| `BadMango.Emulator.Benchmarks.Bus.MainBusAccessBenchmark.Write8|AddressSpaceBits=16` | 2.9439 | 3.0122 | 0.1466 | 0 |
| `BadMango.Emulator.Benchmarks.Bus.MainBusAccessBenchmark.Write8|AddressSpaceBits=24` | 2.9320 | 2.9329 | 0.0676 | 0 |
| `BadMango.Emulator.Benchmarks.Bus.PageRemapBenchmark.SelectSwapVariant` | 34.8745 | 35.1264 | 1.6307 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.FlagsTransferDispatchBenchmark.Execute|Opcode=CLC` | 12.5260 | 12.5420 | 0.5639 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.FlagsTransferDispatchBenchmark.Execute|Opcode=CLD` | 12.0376 | 12.1281 | 0.5359 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.FlagsTransferDispatchBenchmark.Execute|Opcode=CLI` | 11.9237 | 12.1859 | 0.7569 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.FlagsTransferDispatchBenchmark.Execute|Opcode=CLV` | 12.4223 | 13.4617 | 2.4501 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.FlagsTransferDispatchBenchmark.Execute|Opcode=SEC` | 11.9767 | 12.0904 | 0.5799 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.FlagsTransferDispatchBenchmark.Execute|Opcode=SED` | 11.8884 | 12.1428 | 0.6879 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.FlagsTransferDispatchBenchmark.Execute|Opcode=SEI` | 11.9502 | 12.2655 | 0.7933 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.FlagsTransferDispatchBenchmark.Execute|Opcode=TAX` | 13.4181 | 13.6122 | 0.6729 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.FlagsTransferDispatchBenchmark.Execute|Opcode=TAY` | 13.4285 | 13.8319 | 0.7187 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.FlagsTransferDispatchBenchmark.Execute|Opcode=TSX` | 12.6052 | 13.0237 | 0.7544 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.FlagsTransferDispatchBenchmark.Execute|Opcode=TXA` | 13.1803 | 13.3362 | 0.4096 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.FlagsTransferDispatchBenchmark.Execute|Opcode=TXS` | 12.5987 | 12.9975 | 0.6987 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.FlagsTransferDispatchBenchmark.Execute|Opcode=TYA` | 12.9918 | 13.5003 | 0.8783 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute|Opcode=LDA #` | 16.2737 | 17.5249 | 2.6204 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute|Opcode=LDA (zp)` | 21.0789 | 23.8113 | 2.9579 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute|Opcode=LDA (zp),Y` | 21.7233 | 22.7948 | 1.7321 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute|Opcode=LDA (zp,X)` | 20.7605 | 22.3619 | 2.6061 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute|Opcode=LDA abs` | 18.3490 | 18.6338 | 0.9081 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute|Opcode=LDA abs,X` | 18.6954 | 19.1135 | 0.9399 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute|Opcode=LDA abs,Y` | 18.7184 | 18.8742 | 0.6462 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute|Opcode=LDA zp` | 17.7955 | 19.0299 | 1.9382 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute|Opcode=LDA zp,X` | 17.6865 | 17.9258 | 0.5122 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute|Opcode=LDX #` | 16.0373 | 16.2755 | 0.5484 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute|Opcode=LDX abs` | 18.2111 | 18.4480 | 0.6792 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute|Opcode=LDX abs,Y` | 19.3425 | 20.1398 | 1.9839 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute|Opcode=LDX zp` | 17.6474 | 17.8347 | 0.4542 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute|Opcode=LDX zp,Y` | 17.8603 | 20.3231 | 3.1595 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute|Opcode=LDY #` | 16.4968 | 17.1489 | 1.2040 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute|Opcode=LDY abs` | 18.2312 | 18.8237 | 1.0730 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute|Opcode=LDY abs,X` | 19.6318 | 19.8199 | 0.8371 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute|Opcode=LDY zp` | 17.8143 | 19.3179 | 2.6495 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute|Opcode=LDY zp,X` | 17.7963 | 18.0671 | 0.7118 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute|Opcode=STA (zp)` | 19.5116 | 20.8574 | 2.1703 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute|Opcode=STA (zp),Y` | 19.8439 | 20.5381 | 1.0524 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute|Opcode=STA (zp,X)` | 19.9037 | 20.1675 | 0.7171 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute|Opcode=STA abs` | 16.3758 | 16.8609 | 0.9978 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute|Opcode=STA abs,X` | 16.1834 | 16.5483 | 0.5399 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute|Opcode=STA abs,Y` | 16.5754 | 26.0261 | 19.3274 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute|Opcode=STA zp` | 16.6475 | 17.7762 | 2.2849 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute|Opcode=STA zp,X` | 16.4865 | 16.7008 | 0.8090 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute|Opcode=STX abs` | 16.1553 | 16.3878 | 0.4926 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute|Opcode=STX zp` | 16.5311 | 17.5669 | 1.9606 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute|Opcode=STX zp,Y` | 16.6580 | 16.8165 | 0.6081 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute|Opcode=STY abs` | 16.1754 | 16.4078 | 0.4805 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute|Opcode=STY zp` | 16.5798 | 16.5943 | 0.9703 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute|Opcode=STY zp,X` | 16.4600 | 16.7524 | 0.7656 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute|Opcode=STZ abs` | 15.4969 | 15.7619 | 0.6614 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute|Opcode=STZ abs,X` | 16.3709 | 17.6631 | 2.7489 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute|Opcode=STZ zp` | 16.1237 | 16.2309 | 0.5498 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute|Opcode=STZ zp,X` | 15.5672 | 15.8495 | 0.7612 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.TrapCheckBenchmark.CallHit` | 25.2078 | 25.6757 | 1.4316 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.TrapCheckBenchmark.CallMiss` | 18.6067 | 18.9284 | 1.2121 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.TrapCheckBenchmark.DataMiss` | 17.9291 | 18.5652 | 1.3272 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.WorkloadMhzDispatchBenchmark.FlagsTransfer` | 13.3148 | 13.6908 | 1.3632 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.WorkloadMhzDispatchBenchmark.LoadStore` | 19.6047 | 20.4929 | 1.5406 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.WorkloadMhzDispatchBenchmark.Mix` | 18.2965 | 18.4134 | 1.2490 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.WorkloadMhzDispatchBenchmark.Ram` | 14.6458 | 14.9181 | 1.1997 | 0 |
