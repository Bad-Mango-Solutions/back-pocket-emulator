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

The checked-in baseline is provisional. It was recorded at commit `78cc10e1041c8842ab16a24ea20f168501489de1` on a cloud VM (`Intel(R) Xeon(R) Processor`, 4 physical / 4 logical cores, Ubuntu 24.04.5 LTS, .NET 11.0.0, SDK 11.0.100). The official baseline will be recorded on Josh's Windows PC after this fix, followed by a second `gate record` and `gate compare ... baseline` on that PC. Absolute times are machine-specific; later gates record a fresh reference on the same machine.

| Case | Median (ns) | Mean (ns) | StdDev (ns) | Allocated (B) |
| --- | ---: | ---: | ---: | ---: |
| `BadMango.Emulator.Benchmarks.Bus.DevicePageLoopBenchmark.Loop` | 123.6024 | 123.4301 | 0.4636 | 0 |
| `BadMango.Emulator.Benchmarks.Bus.MainBusAccessBenchmark.Read8\|AddressSpaceBits=16` | 3.5342 | 3.5343 | 0.0015 | 0 |
| `BadMango.Emulator.Benchmarks.Bus.MainBusAccessBenchmark.Read8\|AddressSpaceBits=24` | 3.6200 | 3.6206 | 0.0032 | 0 |
| `BadMango.Emulator.Benchmarks.Bus.MainBusAccessBenchmark.Write8\|AddressSpaceBits=16` | 2.9025 | 2.9029 | 0.0015 | 0 |
| `BadMango.Emulator.Benchmarks.Bus.MainBusAccessBenchmark.Write8\|AddressSpaceBits=24` | 2.8358 | 2.8355 | 0.0007 | 0 |
| `BadMango.Emulator.Benchmarks.Bus.PageRemapBenchmark.SelectSwapVariant` | 34.6242 | 34.6242 | 0.0896 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.FlagsTransferDispatchBenchmark.Execute\|Opcode=CLC` | 11.9785 | 11.9824 | 0.0245 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.FlagsTransferDispatchBenchmark.Execute\|Opcode=CLD` | 13.5526 | 13.5483 | 0.0985 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.FlagsTransferDispatchBenchmark.Execute\|Opcode=CLI` | 12.3469 | 12.3461 | 0.0089 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.FlagsTransferDispatchBenchmark.Execute\|Opcode=CLV` | 12.4112 | 12.4027 | 0.0545 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.FlagsTransferDispatchBenchmark.Execute\|Opcode=SEC` | 13.3029 | 13.2133 | 0.3209 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.FlagsTransferDispatchBenchmark.Execute\|Opcode=SED` | 13.3542 | 13.3324 | 0.0509 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.FlagsTransferDispatchBenchmark.Execute\|Opcode=SEI` | 12.2248 | 12.2157 | 0.0963 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.FlagsTransferDispatchBenchmark.Execute\|Opcode=TAX` | 13.3242 | 13.3084 | 0.2083 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.FlagsTransferDispatchBenchmark.Execute\|Opcode=TAY` | 12.9639 | 12.9636 | 0.0377 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.FlagsTransferDispatchBenchmark.Execute\|Opcode=TSX` | 13.2456 | 13.2398 | 0.1033 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.FlagsTransferDispatchBenchmark.Execute\|Opcode=TXA` | 13.3783 | 13.3814 | 0.0140 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.FlagsTransferDispatchBenchmark.Execute\|Opcode=TXS` | 11.5864 | 11.5873 | 0.0094 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.FlagsTransferDispatchBenchmark.Execute\|Opcode=TYA` | 12.9506 | 12.9521 | 0.0278 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute\|Opcode=LDA #` | 16.1592 | 16.1640 | 0.0563 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute\|Opcode=LDA (zp)` | 20.7833 | 20.7682 | 0.1105 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute\|Opcode=LDA (zp),Y` | 21.5277 | 21.5235 | 0.0246 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute\|Opcode=LDA (zp,X)` | 20.5764 | 20.5791 | 0.0377 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute\|Opcode=LDA abs` | 18.0714 | 18.0740 | 0.0216 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute\|Opcode=LDA abs,X` | 18.6450 | 18.6559 | 0.1162 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute\|Opcode=LDA abs,Y` | 18.6367 | 18.6488 | 0.0851 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute\|Opcode=LDA zp` | 17.5211 | 17.5388 | 0.0362 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute\|Opcode=LDA zp,X` | 17.6129 | 17.6087 | 0.0260 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute\|Opcode=LDX #` | 16.0155 | 16.0139 | 0.0150 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute\|Opcode=LDX abs` | 18.2419 | 18.2527 | 0.0443 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute\|Opcode=LDX abs,Y` | 19.3086 | 19.3292 | 0.0407 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute\|Opcode=LDX zp` | 17.4849 | 17.4904 | 0.0199 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute\|Opcode=LDX zp,Y` | 17.6457 | 17.6537 | 0.0606 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute\|Opcode=LDY #` | 15.8794 | 15.8908 | 0.0483 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute\|Opcode=LDY abs` | 18.1688 | 18.1856 | 0.0594 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute\|Opcode=LDY abs,X` | 18.5079 | 18.5170 | 0.0342 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute\|Opcode=LDY zp` | 17.5032 | 17.5146 | 0.0335 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute\|Opcode=LDY zp,X` | 22.1178 | 22.1174 | 0.0100 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute\|Opcode=STA (zp)` | 19.2329 | 19.2298 | 0.0635 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute\|Opcode=STA (zp),Y` | 24.9732 | 24.9663 | 0.1241 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute\|Opcode=STA (zp,X)` | 19.6532 | 19.6553 | 0.0393 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute\|Opcode=STA abs` | 16.1742 | 16.1870 | 0.0895 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute\|Opcode=STA abs,X` | 16.0193 | 16.0154 | 0.0252 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute\|Opcode=STA abs,Y` | 16.1547 | 16.1539 | 0.0181 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute\|Opcode=STA zp` | 15.7590 | 15.7662 | 0.0216 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute\|Opcode=STA zp,X` | 16.2626 | 16.2324 | 0.1067 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute\|Opcode=STX abs` | 16.0141 | 16.0322 | 0.0691 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute\|Opcode=STX zp` | 16.1803 | 16.1614 | 0.0650 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute\|Opcode=STX zp,Y` | 15.9270 | 15.9283 | 0.0134 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute\|Opcode=STY abs` | 20.6200 | 20.6198 | 0.0037 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute\|Opcode=STY zp` | 16.0129 | 16.0169 | 0.0317 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute\|Opcode=STY zp,X` | 16.3731 | 16.3570 | 0.1546 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute\|Opcode=STZ abs` | 15.2755 | 15.2801 | 0.0169 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute\|Opcode=STZ abs,X` | 15.4692 | 15.4600 | 0.0208 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute\|Opcode=STZ zp` | 15.5020 | 15.4999 | 0.0230 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.LoadStoreDispatchBenchmark.Execute\|Opcode=STZ zp,X` | 15.0898 | 15.0899 | 0.0022 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.TrapCheckBenchmark.CallHit` | 24.6829 | 24.6691 | 0.0342 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.TrapCheckBenchmark.CallMiss` | 17.7159 | 17.7024 | 0.0527 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.TrapCheckBenchmark.DataMiss` | 17.3845 | 17.3872 | 0.0905 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.WorkloadMhzDispatchBenchmark.FlagsTransfer` | 12.0905 | 12.0834 | 0.0194 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.WorkloadMhzDispatchBenchmark.LoadStore` | 22.1027 | 22.1007 | 0.0349 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.WorkloadMhzDispatchBenchmark.Mix` | 16.7973 | 16.7858 | 0.0448 | 0 |
| `BadMango.Emulator.Benchmarks.Cpu.WorkloadMhzDispatchBenchmark.Ram` | 13.8199 | 13.8294 | 0.0297 | 0 |
