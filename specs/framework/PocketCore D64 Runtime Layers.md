# PocketCore D64 Runtime Layers

This document is the design of the runtime layers above the D64 host and of the debugger console contract shared by the `bpui` debugger console window, `bpui --headless` and the MCP server. It is the design deliverable of [#1166](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1166) and part of [#1143](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1143).

Machines are partitions of one D64 host (host architecture decision 7). Each console tab targets one partition, a selected set, `@all` or `@host` ([#742](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/742)). Firmware byte layouts stay with [#1165](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1165). Detailed lock ordering stays with [#1167](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1167). Shared devices and save states stay with [#1168](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1168).

New public types in this spec are proposed. Existing types match current `main`.

## Sources

- [`PocketCore D64 Host Architecture.md`](PocketCore%20D64%20Host%20Architecture.md) (#1157), cited as **host architecture**. Decisions 1–18 apply together with the instruction set spec.
- [`PocketCore D64 Instruction Set.md`](PocketCore%20D64%20Instruction%20Set.md) (#1162) and [`Host Services Boundary.md`](Host%20Services%20Boundary.md) (#1189).
- [`specs/architecture/host-api.md`](../architecture/host-api.md), [`specs/architecture/host-ui.md`](../architecture/host-ui.md), [`specs/ui/bpui Three-Hub Design.md`](../ui/bpui%20Three-Hub%20Design.md) and [#742](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/742).
- [`src/BadMango.Emulator.Host/InProcessHostSession.cs`](../../src/BadMango.Emulator.Host/InProcessHostSession.cs), [`src/BadMango.Emulator.Host.Contracts/Control/IHostControl.cs`](../../src/BadMango.Emulator.Host.Contracts/Control/IHostControl.cs), [`src/BadMango.Emulator.Systems/MachineFactory.cs`](../../src/BadMango.Emulator.Systems/MachineFactory.cs).
- Firmware boundary facts already on `main`: host architecture §2 and §11, instruction set §3.1. This spec does not use unmerged #1165 work.

## Applied contracts

- One D64 host per runtime, registered as a DI singleton. Tests create isolated hosts in their own containers (decision 12). `bpui`, `bpui --headless` and the future `emuhost` (#736) compose the same runtime. `bpui` and `bpui --headless` run it in their own process.
- Firmware boots in D64 mode (decision 10). Partitions are built through `MachineFactory`.
- Hypervisor firmware is never trapped. It reaches the C# host only through `HVCALL`, with the service in `R0` and the operation in `R1` (instruction set §3.1). Services 1–9 are the catalog. Services 10–12 are firmware-only. The firmware owns each partition's trap policy. Trap checks can be removed per partition (#1197).
- The CPU and bus hot paths gain no new virtual calls and no allocations. This spec does not design simulated guest caches.
- `HostApi.Version` stays 1. Adding optional fields and default members stays inside version 1.

## 1. Runtime layers

Each layer belongs to exactly one tier and one owning assembly. Dependency arrows point from the consumer to the assembly it references. Existing project references stay. Stories add only the references named here.

| Tier | Layer | Owning assembly |
| --- | --- | --- |
| Guest System | Guest software, 65C02 hot loop, `TrapRegistry` fast path | `BadMango.Emulator.Core` |
| Machine Host | D64 host singleton, firmware image load, the `CpuD64` processor named by host architecture §10 and built by #1170, partition `Machine`, bus, devices | `BadMango.Emulator.Host` (host singleton); `BadMango.Emulator.Core` (`CpuD64` after #1170); `BadMango.Emulator.Devices` (devices and embedded firmware image); `BadMango.Emulator.Systems` (`MachineFactory`) |
| Host Services | Host-service catalog; control, presentation, input and debugger planes; `IHostDebugConsole` | Contracts: `BadMango.Emulator.Host.Contracts`. Implementations: `BadMango.Emulator.Host` |
| Platform Services | Profiles, media library, configuration, cross-partition connections | Profiles and configuration: `BadMango.Emulator.Core` and `BadMango.Emulator.UI`. Media library: `BadMango.Emulator.Storage`. Cross-partition connections: `BadMango.Emulator.Host` (extension points in section 7) |
| Client Services | UI windows, rendering, audio playback, input capture, headless console, MCP server | `BadMango.Emulator.UI`, `BadMango.Emulator.Debug.UI`, `BadMango.Emulator.Rendering`, `BadMango.Emulator.Rendering.Avalonia`, `BadMango.Emulator.Debug.Mcp` |

The D64 host singleton built by [#1171](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1171) lives in `BadMango.Emulator.Host`. That assembly already references `BadMango.Emulator.Systems`, which references `BadMango.Emulator.Devices`. #1171 adds a direct `Devices` reference so the host can load the firmware image that host architecture §11 places at `src/BadMango.Emulator.Devices/Resources/d64-hypervisor.fw`. That image is a future deliverable named by host architecture; it is not on current `main`. The image stays embedded from `Devices/Resources`. User-supplied firmware stays in `~/.backpocket/roms`.

Runtime contracts go in `BadMango.Emulator.Host.Contracts`, which keeps zero project references. Their implementations go in `BadMango.Emulator.Host`. The host stays free of Avalonia and of audio playback. Clients play audio. Client views, view models and tools use only the host contracts. Only the process composition root constructs the host implementation.

Allowed dependency direction, after the stories in section 8:

| Assembly | Project references |
| --- | --- |
| `BadMango.Emulator.Host.Contracts` | none |
| `BadMango.Emulator.Storage` | none |
| `BadMango.Emulator.Core` | Storage |
| `BadMango.Emulator.Assembler` | Core |
| `BadMango.Emulator.Devices` | Core, Storage |
| `BadMango.Emulator.Rendering` | Core, Devices, Host.Contracts |
| `BadMango.Emulator.Rendering.Avalonia` | Rendering |
| `BadMango.Emulator.Systems` | Core, Devices, Rendering |
| `BadMango.Emulator.Debug.Infrastructure` | Core, Devices, Rendering, Storage, Systems |
| `BadMango.Emulator.Host` | Host.Contracts, Core, Systems, Debug.Infrastructure, Devices (added by #1171) |
| `BadMango.Emulator.TextEditor` | none (Avalonia packages only) |
| `BadMango.Emulator.Debug.UI` | Core, Debug.Infrastructure, Devices, Rendering, Rendering.Avalonia, TextEditor; Host.Contracts added by #1183 |
| `BadMango.Emulator.Debug.Mcp` | Debug.Infrastructure; Host.Contracts and Host added by #1180 |
| `BadMango.Emulator.Debug` | Core, Debug.Infrastructure, Debug.UI (retired by #1181) |
| `BadMango.Emulator.UI` | Core today. Stories add Host.Contracts, Host, Debug.Infrastructure, Debug.UI, Rendering, Rendering.Avalonia and Debug.Mcp |

No row references an assembly that references it. The table has no cycle.

`bpui` composition root (`src/BadMango.Emulator.UI/Program.cs`) constructs `InProcessHostTransport` and the D64 host singleton. View models take `IHostSession`. They do not take `IMachine`, bus or device types.

### Decisions

- Each layer maps to the one tier and owning assembly in the table above.
- The D64 host singleton lives in `BadMango.Emulator.Host`, which loads the firmware image embedded from `BadMango.Emulator.Devices`.
- Runtime contracts stay in `BadMango.Emulator.Host.Contracts` with zero project references. Implementations stay in `BadMango.Emulator.Host`.
- The host references no Avalonia assembly and does not play audio.
- Client views, view models and tools reference only host contracts. Only the composition root constructs the host implementation.
- `BadMango.Emulator.UI` adds the project references named in the dependency table. The retained current references plus those additions form no cycle.

## 2. Host session

Today every `InProcessHostTransport.Connect` creates a separate `InProcessHostSession` that owns its machines, and disposing that session disposes them. After this design, one runtime holds one D64 host. Every session opened on that runtime connects to that host and sees the same partitions. Disposing a session leaves the host and its partitions running.

The owning DI container registers the D64 host as a singleton, starts it once, and boots the firmware before any session opens. Tests that need isolation build their own container.

A partition's public identity is its opaque `MachineId`. The runtime alone maps it to the firmware partition index returned by service 11 `Create`, which starts at 1. Display names need not be unique. `MachineId` values are never reused within a runtime. A request that names a destroyed partition returns an error and never reaches another partition.

### Snapshots

Power and run state are separate axes. `Stopped` is not `Off`. The partition snapshot is immutable and carries the epoch so clients discard data from before a reset or state load (#1144).

```csharp
// Proposed. Namespace BadMango.Emulator.Host.Contracts.

public enum HostPartitionPowerState { Off, On, ShuttingDown }

public enum HostPartitionRunState { Created, Running, Paused, Stopped, Faulted, Destroyed }

public enum HostTrapCheckingState { Enabled, Removed }

public enum HostProcessorMode : byte { D64 = 0, D32 = 1, Cpu65C02 = 2, Cpu65816 = 3, Wdc65832 = 4 }

public enum HostPrivilege : byte { User = 0, Kernel = 1, Hypervisor = 2 }

public enum HostD64State { Stopped, Booting, Ready, Failed }

public sealed record HostFaultRecord(
    string ExceptionType,
    string Message,
    string Stack,
    MachineId? MachineId,
    ulong GuestCycle,
    string? ExitReason);

public sealed record HostFirmwareIdentity(
    string Magic,
    ushort FormatVersion,
    uint PayloadCrc32,
    string ImagePath);

public sealed record HostPartitionSnapshot(
    MachineId Id,
    string Name,
    string ProfileId,
    HostProcessorMode Mode,
    HostPrivilege Privilege,
    HostPartitionPowerState PowerState,
    HostPartitionRunState RunState,
    ulong GuestCycleCount,
    ulong Epoch,
    HostThrottle Throttle,
    double? MeasuredSpeed,
    bool DebuggerAttached,
    HostTrapCheckingState TrapChecking,
    HostFaultRecord? LastFault,
    bool Sleeping);

public sealed record HostSnapshot(
    HostD64State State,
    string? FailureCause,
    HostFirmwareIdentity? Firmware,
    ulong RootTimebase,
    int PartitionCount);
```

`HostProcessorMode` uses the instruction-set `MODE` numbers: 0 D64, 1 D32, 2 65C02, 3 65816, 4 WDC 65832. `HostPrivilege` uses the existing `PrivilegeLevel` numbers. Host.Contracts does not reference Core, so these enums live in the contracts assembly.

`HostMachineInfo.State` stays `HostRunState` for existing clients. The D64 session fills it from the partition snapshot with the mapping below. `Created` and `Faulted` have no `HostRunState` value. Clients that need those states read `HostPartitionSnapshot`.

| Partition power | Partition run | `HostRunState` | Notes |
| --- | --- | --- | --- |
| `Off` | `Created` | `Off` | After create, before Power On |
| `On` | `Running` | `Running` | |
| `On` | `Paused` | `Paused` | `Sleeping` is false |
| `On` | `Paused` | `Sleeping` | Sleep was accepted; `Sleeping` is true |
| `On` | `Stopped` | `Stopped` | Guest `STP` or debugger Stop |
| `On` | `Faulted` | `Stopped` | Snapshot `RunState` is `Faulted`; `LastFault` is set |
| `ShuttingDown` | `Stopped` | `ShuttingDown` | Soft-power path |
| any | `Destroyed` | not listed | `ListInstances` omits it |

### Lifecycle contract

`IHostControl` already has create, list, power, pause, resume, sleep, reset, hard reset, shut down, power off, disks, slots, attach and detach. Those members stay. `IHostControl` has no Stop member. Stop is added as a default member so version 1 stays. The D64 session implements it.

```csharp
// Proposed default member on the existing IHostControl.
// Existing implementations keep compiling. The default reports Stop as unsupported.
// The D64 session overrides it.

Task StopAsync(MachineId machineId, CancellationToken cancellationToken = default) =>
    Task.FromException(new NotSupportedException("Stop is unavailable on this host."));
```

The public contract that returns the host snapshot, lists partitions and performs every host architecture §2 lifecycle operation is `IHostRuntime`, exposed by the session. Create, start, pause, resume, reset, stop and destroy reuse `IHostControl` where a member exists. `Start` is `PowerOnAsync`. `Destroy` is `RemoveInstance`.

```csharp
// Proposed.

public interface IHostRuntime
{
    HostSnapshot GetHostSnapshot();

    IReadOnlyList<HostPartitionSnapshot> ListPartitions();

    HostPartitionSnapshot GetPartition(MachineId machineId);

    Task ResetHostAsync(CancellationToken cancellationToken = default);
}
```

```csharp
// Proposed default members on the existing IHostSession.
// A session that does not implement the D64 runtime reports the contract as unavailable.

IHostRuntime? Runtime => null;

IHostDebugConsole? DebugConsole => null;

IHostDebugAccess? DebugAccess => null;
```

The D64 `InProcessHostSession` returns the live implementations. A call that needs a missing contract throws `NotSupportedException` naming the contract.

### Control operation mapping

D64 partitions follow host architecture §2 where the docs differ. Resetting a `Stopped` or `Faulted` partition leaves it `Stopped` until resumed. Today `host-api.md` starts the loop after a reset from `Stopped`.

| Current `IHostControl` operation | D64 lifecycle |
| --- | --- |
| `CreateInstance` | Create. Builds the machine through `MachineFactory`, power `Off`, run `Created`. Firmware `Create` assigns the partition index. |
| `RemoveInstance` | Destroy. Allowed from `Off`, `Created`, `Stopped` or `Faulted`. Stops the thread if needed, releases devices and memory, removes the table entry. The `MachineId` is retired. |
| `ListInstances` / `GetMachineInfo` | List partitions / get one partition. `HostMachineInfo` is filled from `HostPartitionSnapshot`. |
| `PowerOnAsync` | Start. Allowed only from `Off`. Power `On`. Runs, or stays `Paused` when created with start-paused. |
| `PauseAsync` | Pause. `Running` to `Paused` at the next instruction boundary. |
| `ResumeAsync` | Resume. `Paused` or `Stopped` to `Running`. From `Stopped` after `STP`, Resume warm-resets first. `Faulted` is not resumed in place. |
| `SleepAsync` | Sleep. From `Running` only, and only when `PowerCapabilities.Sleep` is set. Run state becomes `Paused` and `Sleeping` is true. Resume clears `Sleeping`. |
| `ResetAsync` | Reset. Allowed only while power is `On`. Pulses guest RESET, advances that partition's epoch. Run state stays unchanged, except from `Stopped` or `Faulted`, where reset clears the halt or the fault and the partition becomes `Stopped`. |
| `HardResetAsync` | Hard Reset. Allowed while power is `On` and `HardReset` is set. Power Off then Power On of that partition, applying Off-only configuration. Epoch advances on the power-off. After Power On the partition is `Running`, or `Paused` when start-paused. |
| `StopAsync` | Stop. `Running` or `Paused` to `Stopped`. Power stays `On`. |
| `ShutDownAsync` | Shut Down. Soft-power path. Power passes through `ShuttingDown`, then `Off`. Epoch advances. |
| `PowerOffAsync` | Power Off. Cuts power with no shutting-down step. Epoch advances. Run state becomes `Created`. |
| `SetThrottleAsync` | Unchanged. Per-partition throttle. Does not change the root timebase. |
| Disk, slot, overlay, profile members | Unchanged rules. Slot and fixed-storage changes only while `Off`. |
| `AttachDebuggerAsync` / `DetachDebuggerAsync` | Attach and detach for that session. Section 5. |

### Presentation and input

Presentation stays on `IHostPresentation`. Input stays on `IHostInput`. Both are addressed by `MachineId`. Each partition publishes its own video stream and its own audio stream. The host does not mix audio across partitions. Clients play audio with mute per window (#1141). Closing a window does not stop its partition. Keyboard focus routing is an extension point for #1168; until that design lands, each `IHostInput` call names the partition that receives the event.

### Events

`IHostNotificationSink` stays. Existing methods keep their meaning. Partition lifecycle that `HostRunState` cannot name, host state, faults, firmware notices, trap-checking changes and epoch changes need new members. Those members are default methods so version 1 stays. Every new notice carries the partition epoch when it describes a partition.

```csharp
// Proposed notices.

public sealed record HostD64StateNotice(HostD64State State, string? FailureCause, ulong RootTimebase);

public sealed record HostPartitionLifecycleNotice(
    MachineId MachineId,
    HostPartitionPowerState PowerState,
    HostPartitionRunState RunState,
    ulong Epoch);

public sealed record HostPartitionFaultNotice(MachineId MachineId, HostFaultRecord Fault, ulong Epoch);

public sealed record HostFirmwareNotice(MachineId? MachineId, string Text, ulong? Epoch);

public sealed record HostTrapCheckingNotice(MachineId MachineId, HostTrapCheckingState TrapChecking, ulong Epoch);

public sealed record HostEpochNotice(MachineId MachineId, ulong Epoch);

public sealed record HostBreakpointHitNotice(MachineId MachineId, ulong Address, ulong Epoch);

public sealed record HostWatchHitNotice(MachineId MachineId, ulong Address, HostWatchAccess Access, ulong Epoch);

public sealed record HostTraceNotice(MachineId MachineId, string Text, ulong Epoch);

public sealed record HostEventsDroppedNotice(int DroppedCount);
```

```csharp
// Proposed default members on the existing IHostNotificationSink.

void OnHostStateChanged(HostD64StateNotice notice) { }

void OnPartitionLifecycleChanged(HostPartitionLifecycleNotice notice) { }

void OnPartitionFaulted(HostPartitionFaultNotice notice) { }

void OnFirmwareNotice(HostFirmwareNotice notice) { }

void OnTrapCheckingChanged(HostTrapCheckingNotice notice) { }

void OnEpochChanged(HostEpochNotice notice) { }

void OnBreakpointHit64(HostBreakpointHitNotice notice) { }

void OnWatchHit(HostWatchHitNotice notice) { }

void OnTraceOutput(HostTraceNotice notice) { }

void OnEventsDropped(HostEventsDroppedNotice notice) { }
```

Creation still raises `OnInstanceAdded`. Destruction still raises `OnInstanceRemoved`. A run-state change that `HostRunState` can name still raises `OnStateChanged`. Reset still raises `OnReset`. Attach and detach still raise `OnDebuggerAttachmentChanged`. A breakpoint hit still raises the legacy `OnBreakpointHit` with `HostBreakpointNotice`, whose address is `uint` and which carries no epoch. The D64 session also raises `OnBreakpointHit64` with `HostBreakpointHitNotice`, which carries a 64-bit address and the partition epoch of that hit. Clients discard a queued hit whose epoch is older than the partition snapshot.

Firmware `ReportNotice` becomes `OnFirmwareNotice`. A privilege violation names the partition.

### Decisions

- Every session opened on one runtime connects to that runtime's one D64 host and sees the same partitions. Disposing a session does not dispose partitions.
- The public snapshot and lifecycle surface is `IHostRuntime` plus the existing `IHostControl` members, with `StopAsync` added.
- A partition's public identity is `MachineId`. The runtime maps it to the firmware index from `Create`. Display names need not be unique. `MachineId` values are never reused.
- The partition snapshot is `HostPartitionSnapshot`. Power and run state are separate. `Faulted` is reported distinctly on that snapshot.
- The host snapshot is `HostSnapshot`.
- Each current control operation maps as the table above. Reset from `Stopped` or `Faulted` leaves the partition `Stopped`. Sleep maps to `Paused` with `Sleeping` true. Hard Reset power-cycles that partition.
- Presentation and input stay on `IHostPresentation` and `IHostInput`, addressed by `MachineId`. Each partition has its own video and audio stream. Closing a window does not stop the partition.
- The event stream reuses `IHostNotificationSink` and adds the default members above for host state, partition lifecycle, faults, firmware notices, trap checking, epoch, 64-bit epoch-stamped breakpoint hits, watch hits, trace output and dropped events. The legacy `OnBreakpointHit` stays.

## 3. Debugger console contract

`IHostDebugConsole` is added to `BadMango.Emulator.Host.Contracts` and exposed by the D64 session. Execute and completion are asynchronous. Host.Contracts does not reference Debug.Infrastructure. The host implementation reuses `CommandDispatcher`, `ICommandHandler`, `ICommandHelp`, `CommandResult` and `DebugEnvelope` concepts: one handler per command name, case-insensitive names and aliases, `CommandResult` success and message, and a versioned envelope around structured payloads.

```csharp
// Proposed.

public enum HostConsoleTargetKind { Partition, SelectedSet, All, Host }

public enum HostConsoleStatus { Success, Failure, Cancelled }

public sealed record HostConsoleTarget(
    HostConsoleTargetKind Kind,
    IReadOnlyList<MachineId> Partitions);

public sealed record HostConsoleRequest(
    HostConsoleTarget Target,
    string Line,
    string? CorrelationId = null);

public sealed record HostConsoleTargetResult(
    string Source,
    HostConsoleStatus Status,
    string Output,
    string? Error,
    ulong? Epoch,
    string? StructuredJson);

public sealed record HostConsoleResult(
    bool AllSucceeded,
    IReadOnlyList<HostConsoleTargetResult> Results,
    string? CorrelationId);

public sealed record HostConsoleCompletionRequest(
    HostConsoleTarget Target,
    string Line,
    int Cursor);

public sealed record HostConsoleCompletion(
    int ReplaceStart,
    int ReplaceLength,
    IReadOnlyList<string> Candidates);

public interface IHostDebugConsole
{
    Task<HostConsoleResult> ExecuteAsync(
        HostConsoleRequest request,
        CancellationToken cancellationToken = default);

    Task<HostConsoleCompletion> CompleteAsync(
        HostConsoleCompletionRequest request,
        CancellationToken cancellationToken = default);
}
```

`StructuredJson` holds the `emudbg/v1` payload when the command already produces a `DebugEnvelope`. Text clients use `Output`.

### Target syntax and current target

A console request always carries a target. Text syntax:

| Kind | Text |
| --- | --- |
| One partition | the `MachineId` value |
| Selected set | `MachineId` values separated by commas, no spaces required |
| Every partition | `@all` |
| The D64 host | `@host` |

A selected set is deduplicated, keeping the order first given. An empty set is malformed.

Each console tab, headless console and MCP console session holds one current target. `target` with no argument prints it. `target` followed by a target in the syntax above sets it. A command line with no target prefix uses the current target. A command line may start with a target token, then the command. That prefix applies to that request only and does not change the current target.

Defaults:

- A tab opened from a machine window or a Partition Manager row targets that partition.
- A tab opened from the App menu targets `@host`.
- A new headless console targets `@host`.
- If a targeted partition is destroyed, the next request from that tab returns an error naming it. The tab does not switch targets.

### Resolution

Targets resolve once, when the request is accepted. `@all` is every partition then on the host, in creation order, whatever its state, and excludes `@host`. An empty, unknown or malformed target returns an error and executes nothing. For a selected set, one unknown partition rejects the whole request before anything runs.

### Broadcast classification

If any resolved target does not support the command, the whole request is rejected before execution. Inspection, breakpoint and watch, and pause, resume, reset and step commands are broadcast. They run independently on each targeted partition at its own instruction boundary. That is not a synchronized multi-partition step. Commands that write a host file run on a single partition only.

Every command registered with `CommandDispatcher` today, including device commands under `src/BadMango.Emulator.Debug.Infrastructure/Commands`:

| Command | Class | Reason |
| --- | --- | --- |
| `help` | Local | Console help |
| `exit` | Local | Leaves the console |
| `version` | Local | Console version |
| `clear` | Local | Clears console output |
| `about` | Local | Console about text or window |
| `target` | Local | Proposed. Selects the current target |
| `regs` | Broadcast | Inspection |
| `mem` | Broadcast | Inspection |
| `peek` | Broadcast | Inspection |
| `dasm` | Broadcast | Inspection |
| `regions` | Broadcast | Inspection |
| `pages` | Broadcast | Inspection |
| `fault` | Broadcast | Inspection |
| `devicemap` | Broadcast | Inspection |
| `devicetypes` | Broadcast | Inspection of the registry; same result on each target |
| `switches` | Broadcast | Inspection |
| `os` | Broadcast | Inspection |
| `disk-drives` | Broadcast | Inspection |
| `diskmon` | Broadcast | Inspection |
| `lcstatus` | Broadcast | Inspection |
| `pwtime` | Broadcast | Inspection |
| `disk-dump-track` | Broadcast | Inspection |
| `disk-read-sector` | Broadcast | Inspection |
| `disk-info` | Broadcast | Inspection of an image or drive |
| `disk-check` | Broadcast | Inspection |
| `disk-fsinfo` | Broadcast | Inspection |
| `disk-cat` | Broadcast | Inspection |
| `bp` | Broadcast | Breakpoint, except `save` |
| `bp save` | Single-partition only | Writes a host file |
| `watch` | Broadcast | Watch, except `save` |
| `watch save` | Single-partition only | Writes a host file |
| `pause` | Broadcast | Pause |
| `resume` | Broadcast | Resume |
| `reset` | Broadcast | Reset |
| `step` | Broadcast | Step |
| `pc` | Single-partition only | Get is inspection; set writes a register |
| `read` | Single-partition only | Read with device side effects |
| `write` | Single-partition only | Write with device side effects |
| `poke` | Single-partition only | Debug write |
| `load` | Single-partition only | Writes partition memory from a host file |
| `save` | Single-partition only | Writes a host file |
| `call` | Single-partition only | Runs a subroutine on one partition |
| `run` | Single-partition only | Budgeted run of one partition |
| `run-until` | Single-partition only | Budgeted run of one partition |
| `stop` | Broadcast | Pause-equivalent halt of execution; maps to debugger stop of that partition |
| `halt` | Broadcast | Stop of execution |
| `boot` | Single-partition only | Reset and start of one partition |
| `bootscan` | Single-partition only | Changes boot policy of one partition |
| `trace` | Single-partition only | Enables trace output of one partition |
| `abort` | Single-partition only | Sets abort reaction of one partition |
| `maptrace` | Single-partition only | Sets mapping trace of one partition |
| `buslog` | Single-partition only | Can clear the bus log |
| `slot` | Single-partition only | Can change slots of one partition |
| `profile` | Single-partition only | Can write a host file and rebuild one machine |
| `log` | Local | Opens a console window |
| `statmon` | Local | Opens a console window |
| `schedmon` | Local | Opens a console window |
| `trapmon` | Local | Opens a console window |
| `video` | Single-partition only | Window, inspect, and host-file screenshot or signal dump |
| `textedit` | Local | Opens an editor window |
| `plot` | Single-partition only | Writes guest graphics memory |
| `hplot` | Single-partition only | Writes guest graphics memory |
| `print` | Single-partition only | Writes guest text memory |
| `disk` | Single-partition only | Parent of mixed disk verbs, including host-file writes |
| `disk-create` | Single-partition only | Writes a host file |
| `disk-repair` | Single-partition only | Writes a host file |
| `disk-boot` | Single-partition only | Writes a destination image |
| `disk-insert` | Single-partition only | Mounts media on one partition |
| `disk-eject` | Single-partition only | Ejects media on one partition |
| `disk-force-eject` | Single-partition only | Ejects media on one partition |
| `disk-flush` | Single-partition only | Flushes media on one partition |
| `disk-mode` | Single-partition only | Sets drive mode on one partition |
| `disk-read` | Single-partition only | `--to` writes a host file |
| `keyboard` | Single-partition only | Injects keys into one partition |
| `serial` | Single-partition only | Drives serial on one partition |
| `charactermap` | Single-partition only | Loads character ROM on one partition |

`devicetypes` is broadcast so a selected-set request still returns one labelled result per partition. The registry listing is the same on each.

A command whose class is single-partition only is rejected when the resolved target is a selected set, `@all` or `@host`. A local command ignores partition state and runs once. A `@host` request accepts only host-only commands and local commands.

### `@host` commands

These commands inspect the host. None of them change host state.

| Command | Result |
| --- | --- |
| `host` | Host snapshot: state, failure cause, firmware identity, root timebase, partition count |
| `partitions` | Partition list: `MachineId`, name, profile, `MODE`, power, run, debugger attachment |
| `firmware` | Firmware identity, ready or failed state, and the failure cause when failed |
| `ptable` | Partition table mapping: `MachineId` to firmware index, `MODE`, power, run |
| `firmware-regs` | Host debug view of the firmware register file |
| `firmware-mem` | Read-only firmware memory |

`help`, `exit`, `version`, `clear`, `about` and `target` also run on `@host`. Partition commands on `@host` are rejected.

### Result, labels and completion

The result holds one entry per resolved target, in target order. Each entry names the source (`MachineId` or `host`), status (success, failure, cancelled), output and error, plus the partition epoch for partition results. A failure on one target does not prevent or undo execution on the others. `AllSucceeded` is true only when every target succeeded.

Every structured result and asynchronous event names its source. Text output for a selected set or `@all` starts with `[MachineId] ` on every line. Host events use `[@host] `. A single-partition command's text output is unprefixed.

Completion takes the target, the line and the cursor position, and returns the replacement range and candidates. It completes command names, aliases, options, target names and partition ids from `ICommandHandler`, `ICommandHelp` and the target snapshot. Completion never changes partition or host state.

### Asynchronous events

Breakpoint hits, watch hits and trace output from different partitions carry their source through the event stream. A breakpoint in one partition pauses only that partition.

### Worked examples

Partition ids in these examples are `p-aaa` and `p-bbb`. `p-aaa` is `Paused`. `p-bbb` is `Running`.

One partition:

```text
request:  { target: Partition[p-aaa], line: "regs" }
result:   AllSucceeded=true
          [{ Source: "p-aaa", Status: Success, Epoch: 3, Output: "A=00 ..." }]
```

Selected set, one partition fails. `resume` is broadcast. `p-aaa` is `Paused`, so Resume succeeds. `p-bbb` is `Running`, so Resume fails. The success is not undone.

```text
request:  { target: SelectedSet[p-aaa, p-bbb], line: "resume" }
result:   AllSucceeded=false
          [{ Source: "p-aaa", Status: Success, Epoch: 3, Output: "[p-aaa] resumed" },
           { Source: "p-bbb", Status: Failure, Epoch: 7, Error: "Cannot resume while Running." }]
```

`@all` with the same two partitions, inspection:

```text
request:  { target: All, line: "regs" }
result:   AllSucceeded=true
          [{ Source: "p-aaa", Status: Success, Epoch: 3, Output: "[p-aaa] A=00 ..." },
           { Source: "p-bbb", Status: Success, Epoch: 7, Output: "[p-bbb] A=12 ..." }]
```

`@host`:

```text
request:  { target: Host, line: "partitions" }
result:   AllSucceeded=true
          [{ Source: "host", Status: Success, Epoch: null, Output: "p-aaa Paused; p-bbb Running" }]
```

### Decisions

- `IHostDebugConsole` is the execute and completion contract. Request, result and completion types are the records above.
- The target is required and is exactly one of: one `MachineId`, a non-empty selected set, `@all`, or `@host`. A selected set is deduplicated, keeping first-given order.
- Text syntax is the table above. Each console holds one current target, changed by the local `target` command. A leading target token applies to that request only.
- Tab and headless defaults are the four rules above. A destroyed target errors on the next request and does not switch the tab.
- Targets resolve once at accept. `@all` is every partition then on the host, in creation order, excluding `@host`. An empty, unknown or malformed target executes nothing. One unknown id in a selected set rejects the whole request.
- Every existing `CommandDispatcher` command has the class in the table. `bp save` and `watch save` are single-partition only. Other `bp` and `watch` operations stay broadcast. Broadcast commands run independently per partition. Host-file writes are single-partition only. An unsupported command on any resolved target rejects the whole request.
- `@host` commands are `host`, `partitions`, `firmware`, `ptable`, `firmware-regs` and `firmware-mem`. None of them change host state.
- The result is one entry per resolved target, in target order, with source, status, output, error and partition epoch. One failure does not prevent or undo the others. `AllSucceeded` records whether every target succeeded.
- Labels follow the prefix rules above.
- Completion uses `HostConsoleCompletionRequest` and `HostConsoleCompletion` and never changes state.
- Breakpoint, watch and trace events carry their source. A breakpoint pauses only that partition.
- `HostApi.Version` stays 1. New contracts arrive as default members on `IHostSession`. Existing `IHostDebugger` members stay unchanged. Wider debug data uses `IHostDebugAccess` in section 5.

## 4. Clients of the contract

The single `bpui` debugger console window has tabs. Each tab has its own history, output and target (#742). The window, `bpui --headless` and the MCP server use one router and the same console contract. No client implements its own command parser or copies command handlers. The router lives in `BadMango.Emulator.Host` and calls `CommandDispatcher`.

### Headless console

`emudbg` folds into `bpui --headless` (#1179, #1181). Headless input and scripts select targets with the same syntax as section 3. `--target` sets the starting current target. The default is `@host`. `--exec` and `--file` keep today's meaning. A script line may start with a target token.

Headless exit codes follow `DebugRepl.ExecuteBatch`: the process returns the last command's result, and an empty batch succeeds. Exit 0 is success, exit 1 is a failed last request or a missing script file, and exit 2 is a usage error. When the last request is multi-target, that request fails unless `AllSucceeded` is true. An earlier failed request does not change the exit code when the last request succeeds.

`bpui --headless` starts on Linux with `DISPLAY` unset and does not load Avalonia. `Program.Main` reads `--headless` before any Avalonia type is touched. The headless path never calls `BuildAvaloniaApp`. Avalonia assemblies load only when a type from those assemblies is used, matching today's `emudbg` headless branch, which never calls `InteractiveUiRegistration.Register`. The UI project may keep its Avalonia package references. The headless path does not construct Debug.UI windows.

### MCP server

The MCP server (`BadMango.Emulator.Debug.Mcp`) folds into `bpui` and is served by `bpui` and `bpui --headless` (#1180). MCP shares the runtime of the process serving it. Existing MCP tools keep their names, arguments, receipts and budgets, and are routed to the same host session.

Existing tools today drive one machine. After the fold, each existing tool targets the first partition in creation order. When the host has no partition, the tool returns the same class of error it returns today when no machine is loaded. `load_profile` creates a partition from that profile when none exists, and rebuilds the first partition when one exists.

One new MCP tool, `console_execute`, sends a console request. Arguments: `target` (the text syntax in section 3) and `line`. The receipt is `HostConsoleResult`.

When MCP runs over stdio, stdout carries only MCP protocol messages. Logs stay on stderr.

### Decisions

- The console window, `bpui --headless` and the MCP server share one router and `IHostDebugConsole`. No client copies a parser or a handler.
- Headless targets use the section 3 syntax. `--target` sets the start target. The default is `@host`. Exit codes follow `DebugRepl.ExecuteBatch`: the last command's result, and an empty batch succeeds. A multi-target last request fails unless `AllSucceeded` is true.
- `bpui --headless` skips every Avalonia type, so Avalonia stays unloaded when `DISPLAY` is unset.
- MCP shares the serving process runtime. Existing tools keep names, arguments, receipts and budgets and target the first partition in creation order. `console_execute` is the console tool. Stdio stdout is protocol only.

## 5. Debug access

Debug commands run on the host side and can read internals that normal client code cannot see, following `AccessIntent.DebugRead`, `AccessIntent.DebugWrite`, `ICpu.Peek8` and `ICpu.Poke8`. Debug reads have no device side effects. Clients receive data only and never receive `IMachine`, bus or device objects.

Today `IHostDebugger` takes `uint` addresses, and `HostRegisters` holds only 8-bit A, X, Y, stack pointer, a 16-bit PC and status. Those members stay. Wider data uses `IHostDebugAccess`.

```csharp
// Proposed.

public enum HostAddressSpace { Guest, Host, Kernel }

public sealed record HostAddress(HostAddressSpace Space, ulong Value);

public sealed record HostNamedRegister(string Name, ulong Value, int WidthBits);

public sealed record HostDebugView(
    MachineId? MachineId,
    ulong? Epoch,
    HostProcessorMode Mode,
    byte ProtectionLevel,
    HostPrivilege Privilege,
    ulong ProgramCounter,
    ushort Status,
    IReadOnlyList<HostNamedRegister> Registers,
    ulong Ptbr,
    ushort Asid,
    ulong Vbar,
    ulong Far,
    ulong Fsc);

public sealed record HostMemoryRead(HostAddress Address, ReadOnlyMemory<byte> Data, ulong? Epoch);

public sealed record HostDisassemblyResult(
    HostAddress Address,
    int Length,
    string Bytes,
    string Mnemonic,
    string? Operand);

public interface IHostDebugAccess
{
    HostDebugView GetDebugView(MachineId machineId);

    HostDebugView GetHostDebugView();

    HostMemoryRead ReadMemory(MachineId machineId, HostAddress address, int length);

    void WriteMemory(MachineId machineId, HostAddress address, ReadOnlyMemory<byte> data);

    IReadOnlyList<HostDisassemblyResult> Disassemble(MachineId machineId, HostAddress address, int count);

    HostMemoryRead ReadHostMemory(HostAddress address, int length);

    IReadOnlyList<HostDisassemblyResult> DisassembleHost(HostAddress address, int count);
}
```

One debug view serves every D family mode. Addresses are 64-bit. Guest and host addresses are distinguished by `HostAddressSpace`. `Registers` always includes `R0`–`R15`, with `SP` = `R15`. Mode-specific views also list the aliases `A` = `R0`, `X` = `R1`, `Y` = `R2`, `D` = `R3`, plus `PC`, `P`, and the 65816 fields `E`, `DBR` and `PBR` when that mode is current. System registers of host architecture §3 are `P`, `SR`, `PTBR`, `ASID`, `VBAR`, `FAR`, `FSC` and `MODE`. `MODE` values are 0 D64, 1 D32, 2 65C02, 3 65816 and 4 WDC 65832. `@host` is at `Hypervisor` and always disassembles as D64.

`ProtectionLevel` is 0 when the current mode has no protection profile. D16 and D8 fill it when those modes exist. Adding D16, D8 or wider registers adds named registers to the list and does not change the console contract.

`@host` exposes firmware state, the partition table mapping, translation tables, trap policy and grants, and fault records. Those reads use `GetHostDebugView`, `ReadHostMemory`, `firmware`, `ptable` and `host`.

Debugger reads and writes do not install traps on hypervisor firmware. `@host` firmware memory is read-only to the debugger. Debug writes to partition registers or memory are allowed only while that partition is `Paused`, `Stopped` or `Faulted`.

Attach and detach are per session. The partition reports a debugger attached while at least one session holds an attachment. `AttachDebuggerAsync` adds this session. `DetachDebuggerAsync` removes this session. `IsAttached` is true while the attachment count is greater than zero.

Kernel-layer memory of a partition (#1207) is inspected as part of that partition, with `HostAddressSpace.Kernel`. The partition remains the only debugger target below `@host`.

### Decisions

- Debug access uses `AccessIntent.DebugRead`, `AccessIntent.DebugWrite`, `Peek8` and `Poke8`. Clients receive data only.
- `IHostDebugger` stays, including `HostDisassemblyLine`. Wider access is `IHostDebugAccess` and `HostDebugView`. Both new disassembly methods return `HostDisassemblyResult`, whose address is `HostAddress`.
- The debug view carries `MODE`, protection level, privilege, 64-bit addresses with address space, `R0`–`R15`, aliases, and the host architecture §3 system registers.
- `@host` is `Hypervisor` and disassembles as D64. `@host` exposes firmware state, partition table mapping, translation tables, trap policy and grants, and fault records.
- Debugger access installs no firmware traps. `@host` firmware memory is read-only. Partition debug writes require `Paused`, `Stopped` or `Faulted`.
- A partition reports debugger attached while at least one session holds an attachment.

## 6. Threading and lifecycle

Each partition's thread owns that partition's state (decision 17). Other threads use `IMachineDispatcher.Post`. Posted work runs at an instruction boundary. `[ThreadStatic] Machine.executingMachine` remains as host architecture §7 defines it.

When a partition is `Running`, debugger and lifecycle work posts to that partition and waits for the posted action to finish. The waiter holds no runtime lock. When a partition is `Created`, `Paused`, `Stopped`, `Off` or `Faulted`, there is no run loop. `IMachineDispatcher.Post` already runs the action inline in that quiescent case. The runtime uses that path, so a call never waits for a loop that will not run. Tests use the same two paths. Exclusive access is the partition thread while `Running`, and the inline quiescent path otherwise.

The D64 host singleton owns firmware, the partition table mapping and the root timebase. Shared hypervisor state uses the existing single `System.Threading.Lock` of the hypervisor. The runtime holds no lock while waiting for a partition or invoking a client callback.

Client threads call the host API and never block the UI thread. Lifecycle methods return `Task`. Console execute returns `Task`. The UI thread awaits those tasks.

Console commands that change the same partition run in arrival order. The host assigns each accepted request a monotonic sequence number. Each partition has one FIFO of commands that touch that partition, including inspection. A request that touches several partitions enqueues on each of those FIFOs. Different clients share that FIFO, so arrival order is the accept order on the host. While `Running`, the command posts and runs on the partition thread. While the partition is quiescent, inspection and mutation both use `IMachineDispatcher.Post`, which claims the exclusive quiescent ownership in `Machine.Post` (`src/BadMango.Emulator.Core/Machine.cs` lines 289–318). Inspection does not run beside a mutating command.

A lifecycle task completes when the firmware has applied the request and the C# runtime has carried it out, and the partition snapshot shows the resulting state. Cancelling before that apply leaves state unchanged and completes the task as cancelled. Cancelling after the apply does not roll the change back. The task completes with the applied state.

Events are delivered after releasing locks, off the partition thread, in order per subscriber. Each subscriber has a queue bound of 256 events. A slow subscriber drops the oldest event and later receives `OnEventsDropped` with the drop count. The subscriber stays connected. UI clients marshal to the UI thread themselves.

### Start, stop, reset, dispose and failure

- The owning DI container starts the host once and boots the firmware before opening sessions. It stops the host during process shutdown and disposes it.
- Stopping the host rejects new requests, cancels pending commands, powers off and destroys every partition, releases devices and threads, and closes sessions. Disposal is idempotent and continues cleaning up if one partition fails, then reports the failures to the owner.
- `ResetHostAsync` destroys all partitions and reboots the firmware, and reports the host state change to every session.
- Disposing a client session detaches that client's debuggers, cancels its pending commands and removes its subscriptions, and leaves the host and partitions running. Calls on a disposed session throw `ObjectDisposedException`.
- A missing, corrupt or non-booting firmware image, and a firmware fault, leave the process running and the host status readable. A partition fault affects only that partition and leaves it readable. Client or subscriber failures do not stop the host.

### Decisions

- The partition thread owns partition state. Other threads post through `IMachineDispatcher`. Quiescent states and tests use the inline `Post` path and do not wait for a stopped loop.
- `executingMachine` stays thread-static as host architecture §7 defines it.
- The D64 host owns firmware, the partition table mapping and the root timebase. Shared hypervisor state uses the one hypervisor `Lock`. No runtime lock is held while waiting for a partition or invoking a client callback.
- Client threads call the host API asynchronously and do not block the UI thread.
- Console commands on one partition, including inspection, run in host accept order, including commands from different clients. Quiescent inspection takes the exclusive ownership `Machine.Post` already claims.
- A lifecycle task completes when the snapshot shows the applied state. Cancel before apply changes nothing. Cancel after apply does not roll back.
- Events leave after locks are released, off the partition thread, in order per subscriber. The queue bound is 256. A slow subscriber drops the oldest event and receives `OnEventsDropped`.
- Start, stop, host reset, session dispose and failure follow the rules above. A disposed session throws `ObjectDisposedException`.

## 7. Interfaces for other designs

This section names the members other designs use. It does not design their internals.

### #1165 firmware design

The runtime asks the D64 host to create, start, pause, resume, reset, stop and destroy partitions. Those requests become firmware `HostRequest` exits and service 11 operations `Create`, `Start`, `Pause`, `Reset`, `Stop` and `Destroy`. Resume is `Start` of a paused partition after the firmware writes guest state. The firmware reaches C# through `HVCALL`. Callbacks into the runtime are ready (`ReportReady`), notice (`ReportNotice`) and fault (partition `Faulted` or host failed). This spec does not depend on firmware byte layouts that #1165 defines.

Members used: `IHostControl.CreateInstance`, `PowerOnAsync`, `PauseAsync`, `ResumeAsync`, `ResetAsync`, `StopAsync`, `RemoveInstance`; `IHostRuntime.GetHostSnapshot`; `OnFirmwareNotice`; `OnPartitionFaulted`; `OnHostStateChanged`.

### #1167 threading and crash isolation

The runtime posts partition work through `IMachineDispatcher.Post` and publishes partition faults with `OnPartitionFaulted` and host faults with `OnHostStateChanged`. #1167 defines lock ordering and detailed containment.

### #1168 shared devices and save states

Extension points, without designing the internals:

- Route input to the focused partition: `IHostInput` remains addressed by `MachineId`. #1168 defines which partition holds keyboard focus.
- Report shared-device conflicts: `OnFirmwareNotice` with the conflict text, and a failed control call that names the conflict.
- Expose cross-partition links: `IHostRuntime.ListPartitions` plus a later #1168 listing member. This spec does not add that member.
- Save and load a partition and the host: later #1168 members on `IHostRuntime`. Every snapshot and event that describes partition state already carries the partition epoch, so clients discard data from before a reset or state load (#1144).

### #1170 `CpuD64`, #1204 and #1203

Partition snapshots and debug views use the one `CpuD64` state for every mode. Host architecture §10 names that processor. #1170 builds it. D16, the protected 65816, and D8, the protected 65C02, are subsets of D64. `HostDebugView` has separate fields for `MODE`, protection level and privilege, and a list of named registers, so adding D16, D8 or wider registers does not change the console contract. #1203 `KCALL` stays inside the partition and does not add a console target.

### #1197 hot reload

`HostPartitionSnapshot.TrapChecking` reports whether trap checking is enabled. `OnTrapCheckingChanged` reports a change.

### #1207 per-partition kernel layer

A partition remains the only debugger target below `@host`. `HostDebugView.Privilege` distinguishes `User` and `Kernel`. `HostAddressSpace.Kernel` inspects the partition's kernel-layer memory as part of that partition. This spec does not design the kernel layer.

### Consumer map

| Consumer | Contract members |
| --- | --- |
| #1165 | `CreateInstance`, `PowerOnAsync`, `PauseAsync`, `ResumeAsync`, `ResetAsync`, `StopAsync`, `RemoveInstance`, `GetHostSnapshot`, `OnFirmwareNotice`, `OnPartitionFaulted`, `OnHostStateChanged` |
| #1167 | `IMachineDispatcher.Post`, `OnPartitionFaulted`, `OnHostStateChanged` |
| #1168 | `IHostInput`, `IHostPresentation`, `ListPartitions`, epoch fields on snapshots and notices, `OnFirmwareNotice` |
| #1170 | `HostPartitionSnapshot.Mode`, `HostDebugView` |
| #1175 | `IHostSession`, `IHostControl`, `IHostRuntime`, `IHostPresentation`, `HostPartitionSnapshot`, `HostSnapshot`, `StopAsync`, `OnPartitionFaulted` |
| #1176 | `IHostInput` |
| #1177 | `IHostDebugger`, `IHostDebugAccess`, `HostDisassemblyResult`, `OnBreakpointHit64`, `IHostControl.AttachDebuggerAsync`, `DetachDebuggerAsync`, `@host` inspection |
| #1178 | `IHostDebugConsole.ExecuteAsync`, `CompleteAsync`, `HostConsoleRequest`, `HostConsoleResult` |
| #1179 | `IHostDebugConsole`, headless target syntax, exit codes |
| #1180 | `IHostSession`, existing MCP tools, `console_execute` |
| #1181 | `bpui --headless` parity with `emudbg` commands |
| #1182 | Partition Manager rows read `ListPartitions` and `HostPartitionSnapshot`; console targets in section 3 |
| #1183 | `IHostDebugConsole`, tab target defaults, labelled output |
| #1197 | `HostPartitionSnapshot.TrapChecking`, `OnTrapCheckingChanged` |
| #1203 | `HostDebugView.Registers` (named list; `KCALL` stays inside the partition) |
| #1204 | `HostDebugView.Mode`, `ProtectionLevel`, `Privilege`, `Registers` |
| #1207 | `HostDebugView.Privilege`, `HostAddressSpace.Kernel`, partition as the debugger target |

### Decisions

- The firmware boundary is the lifecycle calls and ready, notice and fault callbacks above, using host architecture §2 and §11 and instruction set §3.1, without #1165 byte layouts.
- #1167 receives posted partition work and published faults. Lock ordering stays with #1167.
- #1168 receives the extension points above. Partition snapshots and events carry the epoch.
- Debug views use one `CpuD64` state named by host architecture §10, with `MODE`, protection level, privilege and a named-register list.
- Trap-checking state is on the partition snapshot and on `OnTrapCheckingChanged`.
- Below `@host`, the debugger target is the partition. The debug view distinguishes `User` and `Kernel` and can read kernel-layer memory of that partition.

## 8. Implementation stories

Stories are listed in dependency order. Each is size M (3) or smaller. #1175 is split because backing the session, presentation and audio together is larger than M.

1. **S (2).** Add the proposed contracts in this spec to `BadMango.Emulator.Host.Contracts`, including default members on `IHostSession`, `IHostControl` and `IHostNotificationSink`. Keep `HostApi.Version` at 1.
2. **M (3).** #1171: D64 host singleton in `BadMango.Emulator.Host`, firmware load from the Devices embedded image, boot in D64 mode. Add the Host → Devices project reference.
3. **M (3).** #1175a: back `InProcessHostSession` with the one D64 host so every session sees the same partitions. Implement `IHostRuntime`, partition snapshots, `StopAsync`, `Faulted`, and the lifecycle mapping in section 2. Change `Connect` so a new session does not own a private machine table.
4. **M (3).** #1175b: presentation plane for video frames and a separate audio stream per partition. Reuse existing frame and audio publication code. Clients play audio.
5. **M (3).** #1176: input plane on the D64 host session, addressed by `MachineId`. Keyboard focus routing waits for #1168; until then each call names its partition.
6. **M (3).** #1177: debugger plane, `IHostDebugAccess`, host target inspection, attach counts. Reuse existing debugger services. Scope change: include `IHostDebugAccess` and `@host` firmware reads.
7. **M (3).** #1178: host-side multi-target router, labelled output, shared completion. Reuse `CommandDispatcher` and existing handlers. Scope change: enforce the classification table in section 3.
8. **M (3).** #1179: `bpui --headless` console mode. Scope change: `--target`, section 3 syntax, exit codes, Avalonia skip in `Program.Main`. UI adds Host.Contracts, Host and Debug.Infrastructure.
9. **M (3).** #1180: fold MCP into `bpui` and `bpui --headless`. Existing tools target the first partition. Add `console_execute`. UI and Debug.Mcp add Host.Contracts. Debug.Mcp adds Host.
10. **S (2).** #1181: retire `emudbg` after headless parity.
11. **S (2).** #1182: update the bpui design doc for partitions, Partition Manager and the console window.
12. **M (3).** #1183: debugger console window with tabs. Debug.UI and UI add Host.Contracts. UI adds Debug.UI, Rendering and Rendering.Avalonia.

Refactor named for reuse: disk mount today exists on `InProcessHostSession.Disks` and on `IMachineIoSession`. The shared place is the host session disk methods, which call `IMachineIoSession` as `InProcessHostSession.Disks` already does. Command handlers stay in Debug.Infrastructure. The router does not copy them.

### Decisions

- Implementation follows the twelve stories above, in that order, each M or smaller.
- #1175 splits into session-and-lifecycle and presentation-and-audio.
- #1176 keeps `MachineId` addressing; focus routing stays with #1168.
- #1177 adds `IHostDebugAccess` and `@host` inspection.
- #1178 enforces the section 3 classification table.
- #1179 adds `--target` and the Avalonia skip.
- #1180 keeps existing MCP tools on the first partition and adds `console_execute`.
- Disk mount stays on the host session methods that already reuse `IMachineIoSession`.

## Replacements

This spec replaces these statements in existing documents. Those documents are not edited here.

- [`specs/architecture/host-api.md`](../architecture/host-api.md) Addressing: "Two connects are two hosts." After this design, two connects on one runtime are two sessions on one D64 host.
- [`specs/architecture/host-api.md`](../architecture/host-api.md) Control: Reset and Hard Reset from `Stopped` start the run loop. D64 Reset from `Stopped` or `Faulted` leaves the partition `Stopped` until Resume.
- [`specs/architecture/host-api.md`](../architecture/host-api.md) `HostRunState.Stopped` includes a faulted run loop. D64 reports `Faulted` on `HostPartitionSnapshot`.
- [`src/BadMango.Emulator.Host/InProcessHostSession.cs`](../../src/BadMango.Emulator.Host/InProcessHostSession.cs): each session owns its machines. After this design, sessions share the runtime host.
- [`specs/ui/bpui Three-Hub Design.md`](../ui/bpui%20Three-Hub%20Design.md) still describes an instance manager. #742 already records the Partition Manager and the debugger console. #1182 updates that doc.

## Rules

- Never ship third-party ROMs or disk images. The project's own ROMs and firmware, such as `pocket2-charset.rom` and `boot.rom` embedded from `Devices/Resources` and the D64 hypervisor firmware, may ship. User-supplied firmware stays in `~/.backpocket/roms`.
- Use project-native identifiers (Pocket2e, PocketGS, PocketCore, D64, D32, D16, D8). Apple names belong only in prose that indicates compatibility.
- Tests that depend on optional host or external preconditions are NUnit `[Explicit]` and report an unmet precondition with `Assume.That` or `Assert.Inconclusive`.
- No static mutable state. Use a DI-injected singleton or a lazy static self-managed singleton object.
- State each rule once. Markdown files end with a newline.
