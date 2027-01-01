# PocketCore D64 Host Architecture

This document is the normative host architecture of the PocketCore D64 Processor. It is the first design of the core machine framework epic [#1143](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1143) and the design deliverable of [#1157](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1157).

The PocketCore D64 Processor is the hypervisor host. It has 64-bit registers and runs its hypervisor as its own native firmware from day one. D32 is one of its execution modes. The first guest is the existing 65C02 emulation that runs the Pocket2e machine.

This spec fixes the contracts that later stories build on. It leaves detailed design to the stories that own it:

- [#1162](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1162) owns the D64 instruction encoding, operand forms and assembly syntax.
- [#1163](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1163) owns the D32 instruction set and register model (`CpuD32`).
- [#1165](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1165) owns the detailed firmware design: boot sequence, partition table layout, firmware scheduling and exit handlers.
- [#1166](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1166) owns the runtime layers above the host and the debugger console contract.
- [#1167](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1167) owns the detailed threading and crash-isolation design.
- [#1168](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1168) owns shared host devices and save states.

Where a later story owns the detail, this spec states the contract that story must satisfy and names the story. For D64 mode, "fully specified" (decision 10) means the mode's behavior and contract. The instruction encodings belong to #1162.

Future deliverables named here, and not yet in the repository, are:

- `src/BadMango.Emulator.Devices/Resources/d64-hypervisor.fw` — the committed hypervisor firmware image.
- `firmware/d64-hypervisor/` — the firmware source assembled into that image.
- `specs/framework/Core Component Contract.md` — #1144.
- `specs/framework/Processor Framework.md` — #1145.
- `specs/framework/System and Memory Bus Framework.md` — #1146.
- `specs/framework/Expansion Framework.md` — #1147.
- `specs/framework/Pipeline Framework.md` — #1148.
- The `CpuD32` specification produced by #1163.
- The D64 instruction-set specification produced by #1162.
- The hypervisor firmware design produced by #1165.

## Sources

This spec was written against these repository sources and issues:

- [`specs/architecture/cpu.md`](../architecture/cpu.md)
- [`specs/architecture/bus-mmu.md`](../architecture/bus-mmu.md)
- [`specs/architecture/scheduler.md`](../architecture/scheduler.md)
- [`specs/architecture/rom-traps.md`](../architecture/rom-traps.md)
- [`specs/architecture/host-api.md`](../architecture/host-api.md)
- [`specs/architecture/cpu-65832.md`](../architecture/cpu-65832.md) (superseded by the `CpuD32` spec once #1163 merges; used here only for how D32 fits the host)
- [`specs/architecture/cpu-65816.md`](../architecture/cpu-65816.md)
- [`specs/architecture/protected-65816.md`](../architecture/protected-65816.md)
- [`src/BadMango.Emulator.Core/PrivilegeLevel.cs`](../../src/BadMango.Emulator.Core/PrivilegeLevel.cs)
- [`src/BadMango.Emulator.Core/Machine.cs`](../../src/BadMango.Emulator.Core/Machine.cs)
- [`src/BadMango.Emulator.Core/MachineState.cs`](../../src/BadMango.Emulator.Core/MachineState.cs)
- [`src/BadMango.Emulator.Core/Cpu/Cpu65C02.cs`](../../src/BadMango.Emulator.Core/Cpu/Cpu65C02.cs)
- [`src/BadMango.Emulator.Core/Cpu/Cpu65C02OpcodeTableBuilder.cs`](../../src/BadMango.Emulator.Core/Cpu/Cpu65C02OpcodeTableBuilder.cs)
- [`src/BadMango.Emulator.Core/Cpu/Registers.cs`](../../src/BadMango.Emulator.Core/Cpu/Registers.cs)
- [`src/BadMango.Emulator.Core/MainBus.cs`](../../src/BadMango.Emulator.Core/MainBus.cs)
- [`src/BadMango.Emulator.Core/PageEntry.cs`](../../src/BadMango.Emulator.Core/PageEntry.cs)
- [`src/BadMango.Emulator.Core/TrapRegistry.cs`](../../src/BadMango.Emulator.Core/TrapRegistry.cs)
- [`src/BadMango.Emulator.Core/CyclePacer.cs`](../../src/BadMango.Emulator.Core/CyclePacer.cs)
- [`src/BadMango.Emulator.Devices/Resources/boot.rom`](../../src/BadMango.Emulator.Devices/Resources/boot.rom)
- [`src/BadMango.Emulator.Devices/Resources/pocket2-charset.rom`](../../src/BadMango.Emulator.Devices/Resources/pocket2-charset.rom)
- [`src/BadMango.Emulator.Host/InProcessHostSession.cs`](../../src/BadMango.Emulator.Host/InProcessHostSession.cs)
- [#1144](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1144), [#1145](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1145) (section 10, opcode dispatch), [#1146](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1146) (section 9, partition maps), [#1158](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1158) and [#742](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/742)

## Decided (Josh, Dec 30, 2026)

The following eighteen decisions are restated unchanged. This spec applies them. It does not revise them.

1. The PocketCore D64 Processor is the foundation of the core framework (#1143). The design starts directly with D64 and 64-bit registers. D32 remains the name of its 32-bit execution mode.
2. The first guest is the existing 65C02 emulation.
3. The 65816 and WDC 65832 modes are designed in from the start and fast-follow the 65C02.
4. 65xx guests run as hardware execution modes of the D64, like x86 virtual-8086 mode. The C# core executes the guest directly, and only privileged events exit to the D64 hypervisor. There is no interpreter running inside an interpreter.
5. The 65C02 hot path is no slower than today.
6. Foreign CPUs such as the Z80 or 68000 are host-provided virtual coprocessors driven through the host-call gateway (#869), as paravirtualization.
7. Multi-instance (#973) and the host/client split (#733) become partitions under one D64.
8. **D32 supersedes the advanced 832 (Josh, Dec 30, 2026, 8:44 PM).** D32 gets a fully net-new CPU design spec (`CpuD32`), filed as its own Design issue. It salvages whatever is useful from `specs/architecture/cpu-65832.md`, which is marked superseded once the D32 spec merges. The Bernie-compatible WDC 65832 (#1158) is a separate, distinct mode.
9. The hypervisor is native firmware from day one. There is no C# hypervisor first.
10. **D64-native firmware from day one (Josh, Dec 30, 2026, 9:54 PM).** The D64 mode is fully specified in this design, and the hypervisor firmware is D64-native from day one: Milestone 1 boots it in D64 mode. D32 is not on the Milestone 1 path. It stays a D64 execution mode for later guest partitions, defined by #1163.
11. Each partition's bus map is sized as defined in section 5.
12. **One hypervisor per runtime.** The D64 hypervisor is the only hypervisor that ever runs. There is no nested virtualization: a partition, including a D64 or D32 partition, cannot run its own hypervisor, so address translation has exactly two stages (guest to host), every exit goes to the D64 firmware, and one root timebase drives every partition clock. There is one D64 host per runtime, held as a DI-registered singleton, not static state, so tests can still create isolated hosts. Splitting partitions into separate OS processes later makes them partition runners under the same hypervisor, not separate hypervisors.
13. **D32 privilege inside a partition (Josh, Dec 30, 2026, 8:39 PM).** A D32 partition runs at User and Kernel privilege only. There is no Hypervisor privilege inside a partition: any hypervisor-level operation a D32 guest attempts traps to the D64 firmware, consistent with decision 12.
14. **First firmware build (Josh, Dec 30, 2026, 8:39 PM).** The first firmware is built with a minimal assembler for the firmware's instruction subset. That assembler is grown into the full assembler and linker (#439) later.
15. **Milestone 1 firmware memory (Josh, Dec 30, 2026, 8:39 PM).** The Milestone 1 firmware uses a small dedicated memory region, so the sparse radix map for 32-bit and 64-bit spaces can follow Milestone 1.
16. **ROM traps and host calls (Josh, Dec 30, 2026, 8:45 PM).** The firmware owns trap policy and C# carries traps out. The firmware decides which ROM traps and host calls each partition gets; the C# runtime executes them on the guest's fast path as today (the `TrapRegistry` handlers, #869 `VMCALL`, #1159 services). Only privileged events take a full exit to the firmware (decision 4). This keeps Pocket2e and its traps, such as the ProDOS block-read trap, unchanged for Milestone 1.
17. **Partition threading (Josh, Dec 30, 2026, 8:45 PM).** One host thread per running partition, as today. When a partition exits to the firmware, the firmware code runs on that same thread, as a real hypervisor runs on the core that trapped; shared hypervisor state is guarded by a lock. One additional host thread runs the firmware's own timers on the root timebase, and partitions synchronize to it in small time quanta.
18. **Page tables in hypervisor memory (Josh, Dec 30, 2026, 8:45 PM).** The architectural D64 page tables live in a reserved, firmware-owned region inside the hypervisor's own memory allotment (for example, an 8 GB hypervisor keeps its whole 64-bit translation tree inside that 8 GB), invisible to partitions, so translation can never exceed its budget. The emulator's fast lookup structure (`PageEntry`, which holds references to C# device objects) cannot live in guest memory; it is a bounded cache derived from the architectural tables, like a TLB, invalidated when the firmware changes a mapping. Large memory allotments are reserved lazily on the host so only touched pages consume real RAM.

## 1. Privilege levels

The PocketCore D64 Processor uses the existing [`PrivilegeLevel`](../../src/BadMango.Emulator.Core/PrivilegeLevel.cs) enum. Ordering stays `User < Kernel < Hypervisor`, and a check uses `current >= required`. `Reserved` is not a running level.

| Level | Who runs here |
| --- | --- |
| `Hypervisor` | Only the D64 hypervisor firmware, on the host D64. The firmware holds this level in D64 mode from Milestone 1. |
| `Kernel` | A D32 partition's kernel, and a D64 partition's kernel. Firmware never drops a partition into `Hypervisor`. |
| `User` | A D32 or D64 partition's user code. |

A 65C02, 65816 or Bernie-compatible WDC 65832 guest has no privilege rings. Those modes keep today's bus metadata: every guest access is recorded as `PrivilegeLevel.User`, and the live 65C02 path does not enforce a page minimum. The guest still cannot execute a hypervisor-level operation. An attempt is a privileged event and exits to the firmware.

Decision 13 applies to every partition, not only a D32 partition. A partition, including a D64 or D32 partition, cannot run its own hypervisor (decision 12). Inside a partition the running level is `User` or `Kernel` only.

Hypervisor-level operations inside a partition are:

- switching the processor into D64 native mode or into `Hypervisor` privilege;
- reading or writing the host page-table root, the host vector base, or any other host-only system register;
- creating, entering, stopping or destroying a partition;
- editing another partition's map, trap policy or interrupt lines;
- issuing a firmware host-service call that is reserved to the hypervisor.

When a partition attempts one of those operations, the C# core takes a full exit with reason `PrivilegeViolation`. The exit saves:

- the partition identity;
- the execution mode and the `User` or `Kernel` level that was running;
- the guest register file for that mode;
- the faulting program counter, the attempted operation, and the guest cycle stamp;
- the current interrupt-mask state.

The firmware records the violation on the partition, reports it to the host as a partition notice that names the partition, the reason and the saved program counter, and then either resumes the guest at the instruction after the faulting operation with a guest-visible fault, or leaves the partition `Stopped` when the partition's policy says a privilege violation is fatal. The firmware does not crash the host. A repeated fatal violation that the firmware cannot report is a partition fault and follows section 16.

`VMCALL` from a D32 `User` context is a privilege violation under the #869 ring rule. `VMCALL` from a D32 `Kernel` context, and `VMCALL` from a 65C02 or 65816 guest when the profile enables the gateway, stay on the C# fast path (decision 16) unless the firmware's trap policy marks that selector as a full exit.

### Decisions

- The D64 privilege levels are the existing `User`, `Kernel` and `Hypervisor` values of `PrivilegeLevel`.
- Only the D64 hypervisor firmware runs at `Hypervisor`.
- Every partition, including a D32 or D64 partition, runs at `User` and `Kernel` only.
- A hypervisor-level operation inside a partition exits with reason `PrivilegeViolation`, saves the state listed above, and is reported by the firmware without crashing the host.

## 2. Partitions and lifecycle

A partition is one guest machine. Its identity is the existing host-API `MachineId`: an opaque string returned when the partition is created. The same `MachineId` is the debugger target and the Partition Manager row (#742).

The firmware owns the partition table. The C# runtime holds the matching `Machine`, bus, devices and thread. Creation, start, pause, reset, stop and destruction are host requests. The firmware applies them. The C# runtime carries them out on the partition thread.

Power and run state are separate axes. `Stopped` is not `Off`.

| Power state | Meaning |
| --- | --- |
| `Off` | Power is off. Slot changes and fixed-storage attach or detach are allowed only in this state. |
| `On` | Power is on. The run state names whether the guest is executing. |
| `ShuttingDown` | Shut Down has been accepted and power is not off yet. |

| Run state | Meaning |
| --- | --- |
| `Created` | The partition exists, its machine is built, power is `Off`, and it is not executing. |
| `Running` | Power is `On` and the partition thread is executing the guest. |
| `Paused` | Power is `On`. Execution is stopped at an instruction boundary. Guest state is kept. |
| `Stopped` | Power is `On` and the guest CPU is not executing, including after guest `STP`. |
| `Faulted` | A fault in this partition was contained. Power stays `On`. The partition is not executing. |
| `Destroyed` | The partition is gone. Its `MachineId` is released. |

Creation builds the guest machine from its profile, sizes the bus map by section 5, installs the firmware's trap policy, and leaves the partition power `Off` and run state `Created`. Power On is allowed only from `Off`. It moves power to `On` and starts the guest, or leaves it `Paused` when the partition was created with start-paused. Pause moves `Running` to `Paused` at the next instruction boundary. Resume moves `Paused` or `Stopped` to `Running`. From `Stopped`, Resume warm-resets first. Reset is allowed only while power is `On`. It pulses the guest RESET line, advances that partition's epoch (section 7), and leaves the run state unchanged except from `Stopped` or `Faulted`, where reset clears the halt or the fault and the partition becomes `Stopped` until start or resume. Stop moves `Running` or `Paused` to `Stopped` and leaves power `On`. Shut Down is the soft-power path: power passes through `ShuttingDown`, then `Off`. Power Off cuts power with no shutting-down step. Both power-off paths advance that partition's epoch. Destruction is allowed from `Off` or after a stop; it stops the thread if it is running, releases devices and memory, and removes the table entry.

Several partitions run side by side under one D64 host (decision 7, decision 12). Each has its own `Machine`, bus map, cycle clock, trap registry and thread. They share the one firmware, the one root timebase and the hypervisor lock.

### Faulted

A partition enters `Faulted` when its run loop, a device callback on its thread, or a firmware exit handler running for that partition throws an exception that is not a guest-visible CPU halt. Guest `STP` is `Stopped`, not `Faulted`.

A `Faulted` partition keeps its memory, register file, device state, mounted media and last fault record. The fault record holds the exception type, message, stack, partition identity, guest cycle stamp and the exit reason if the fault happened in firmware handling for that partition.

The host records the fault in place of today's `RunFault` and raises a host state notice. Clients see `Faulted` and the cause. Other partitions and the firmware keep running (section 16).

Reset from `Faulted` rebuilds the guest CPU and device reset state, clears the fault record, and leaves the partition `Stopped`. Destruction from `Faulted` is allowed and releases the partition. A `Faulted` partition is not resumed in place.

### Decisions

- A partition is one guest machine, identified by `MachineId`.
- Power states are `Off`, `On` and `ShuttingDown`. Run states are `Created`, `Running`, `Paused`, `Stopped`, `Faulted` and `Destroyed`. `Stopped` means power is on and the CPU is not executing.
- Power On is allowed only from `Off`. Slot and fixed-storage changes are allowed only while `Off`. Shut Down and Power Off both end in `Off` and advance the partition epoch.
- `Faulted` keeps guest state and media, is reported with its cause, is cleared by reset to `Stopped`, and is released by destruction.
- A fault in one partition does not crash the host or other partitions.

## 3. Execution modes

`CpuD64` is the one processor. Its execution modes are D64 native, D32, 65C02, 65816 and Bernie-compatible WDC 65832. Dispatch uses per-state opcode tables (section 10).

### D64 native mode

D64 native mode is the 64-bit mode of the processor. Its architectural state is:

| Field | Width | Role |
| --- | --- | --- |
| `R0`–`R15` | 64-bit | General registers. |
| `PC` | 64-bit | Program counter. |
| `SP` | 64-bit | Alias of `R15`. |
| `P` | 16-bit | Status flags. |
| `SR` | 16-bit | Privilege in bits 1:0; other bits reserved and read as zero. |
| `PTBR` | 64-bit | Root of the architectural translation tree. |
| `ASID` | 16-bit | Address-space id of the current translation. |
| `VBAR` | 64-bit | Base of the vector table. 4 KB aligned. |
| `FAR` | 64-bit | Faulting address. |
| `FSC` | 64-bit | Fault status. |
| `MODE` | 8-bit | Execution mode: D64, D32, 65C02, 65816 or WDC 65832. |

`P` bits are `C` (0), `Z` (1), `I` (2), `D` (3), `B` (4), `V` (6) and `N` (7). Bit 5 and bits 8–15 are reserved and read as zero. `N` and `Z` follow the width of the result the instruction writes. `I` masks IRQ. Reset sets `I` and clears the other defined flags.

The host vector table at the firmware's `VBAR` holds 64-bit entries, in this order: Reset, IRQ, NMI, Exit, Fault, Privilege, Timer, HostService. Reset loads `PC` from the Reset entry after the C# runtime has loaded the firmware image (section 11). That host `VBAR` is used only while the firmware is running.

A D64 `User` or `Kernel` partition has its own partition-local vector table, named by a partition `VBAR` that is separate from the host `VBAR`. That table holds 64-bit IRQ and NMI entries, 4 KB aligned, in the partition's own memory. A virtual IRQ or NMI delivered to a D64 partition (section 6) loads `PC` from the partition-local table. The partition cannot read or write the host `VBAR`. A D32 partition uses the vector contract in #1163, which is likewise partition-local and separate from the host `VBAR`.

D64 native mode addresses 48 virtual address bits (section 5). Instruction encodings, operand forms and assembly syntax belong to #1162. This section is the mode's behavior and contract.

### D32 mode

D32 is the 32-bit execution mode of the same processor (decision 1, decision 8). A D32 partition presents a 32-bit guest address. The D32 register model, including the 32-bit view of the 64-bit registers, belongs to #1163.

The firmware always runs in D64 mode. There is no D32-to-D64 firmware switch. A partition cannot switch the host processor into D32. Entering a D32 guest partition, after Milestone 1, saves the firmware register file, loads the guest state, sets `MODE` to D32, and runs the guest on the C# core. An exit reverses that sequence and returns the firmware to D64 mode.

A D32 partition starts when the firmware creates it, loads its initial `Kernel` state, installs its map and trap policy, and enters it. D32 guest partitions come after Milestone 1 (decision 10). D32 privilege stays User and Kernel only (decision 13).

D32 reuses the D64's own 65C02 and 65816 states. It does not define separate 65C02 or 65816 states. One definition per opcode (#1145 section 10) serves every mode that uses that opcode.

D32 architectural paging is the guest stage of the two-stage translation (decision 12). The page size, table format and fault behavior of that paging belong to #1163. The host contract is that a D32 guest address translates through the guest stage to a partition physical address, then through the host stage to a host physical address.

### 65C02 guest mode

The 65C02 guest uses today's register state: 8-bit `A`, `X`, `Y`, `SP` in page 1, 16-bit `PC`, and `P`. Vectors are the 65C02 vectors at `$FFFA`/`$FFFC`/`$FFFE`. The C# core executes this mode directly from the table `Cpu65C02OpcodeTableBuilder` builds today. Milestone 1 runs Pocket2e in this mode, unchanged (decision 2, decision 16).

### 65816 guest mode

The 65816 guest uses `A`, `X`, `Y`, `D`, `SP`, `PC`, `P`, `E`, `DBR` and `PBR`. Emulation mode (`E=1`) is 65C02-compatible in registers and stack only: 8-bit accumulator and index, stack in page 1, and a 16-bit program counter. It uses its own opcode table. `$02` is `COP` and `$C2` is `REP` in that table, per #1145 section 10. The 65C02 table is never reused for 65816 emulation mode. Native mode uses `M` and `X` for accumulator and index width, and uses one table per `M`/`X` combination. Vectors are the 65816 emulation or native vectors. This mode is designed in from the start and fast-follows the 65C02 (decision 3). The 65816 core design is [#464](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/464).

### Bernie-compatible WDC 65832 guest mode

"65832" names the Bernie-compatible WDC core. The normative reference is Bernie Unleashed's 65832 Guide 5.0 as captured in #1158. The WDC datasheet is background only.

`E16` and `E8` select 65C02 emulation, the 65816, and 65832 mode. `XCE` and the two-byte `XFE` (`$42 $FB`) switch them, as #1158 records. Extra guest state is required for Bernie's interrupt model: 65832-mode interrupts go through the 65816 native vectors, and the handler's `RTI` restores 65832 mode from up to 16 saved interrupted frames. That restore repoints the active opcode table on `RTI`. The 16-frame save area is partition state, invisible to the guest except through that `RTI` behavior.

The `E8`/`E16` scheme is the model for D64 guest-mode selection: two explicit mode bits, switched by named instructions, with interrupt entry saving enough state to restore the interrupted mode. D64 guest-mode selection uses `MODE` plus the guest's own mode bits. Encodings of the D64 switch instructions belong to #1162.

### Guest entry and exit

On guest entry the firmware writes the guest register file for that mode, sets `MODE`, installs the guest bus and trap policy, and transfers execution to the C# guest state. On exit the C# core writes the guest register file, the exit reason, the faulting address and the cycle stamp into the partition's exit frame, restores the firmware register file and `MODE`, and runs the firmware on the same thread (decision 17). Resume writes the possibly updated guest state back and re-enters the guest. A mode or width change inside a guest, including 65816 `XCE` and WDC 65832 `XFE`, only repoints the active opcode table.

### Decisions

- D64 native mode has the 64-bit register state, flags and vectors defined above. Encodings belong to #1162.
- A D64 `User` or `Kernel` partition takes IRQ and NMI from its own partition-local vector table, separate from the host `VBAR`.
- A D32 partition presents a 32-bit guest address. The firmware always runs in D64 mode. Hypervisor/guest switches are firmware-controlled. D32 guest partitions come after Milestone 1.
- D32 reuses the D64's 65C02 and 65816 states.
- 65C02, 65816 and Bernie-compatible WDC 65832 are guest modes of `CpuD64`. 65816 emulation mode uses its own opcode table. The WDC 65832 follows #1158, including the 16-frame interrupt restore.
- Guest entry and exit save and restore the guest register file through the partition exit frame.

## 4. Exit reasons and trap-and-emulate

Only privileged events take a full exit to the firmware (decision 4, decision 16). The exit reasons are:

| Reason | When it is taken |
| --- | --- |
| `PrivilegeViolation` | A partition attempts a hypervisor-level operation (section 1). |
| `MmuFault` | Guest-stage or host-stage translation fails, including a non-canonical address. |
| `FirmwareIntercept` | The firmware's trap policy marks this ROM trap, host call or device access as a full exit. |
| `VirtualInterrupt` | The firmware must inject or complete a virtual IRQ, NMI or RESET that the C# guest path cannot finish alone. |
| `GuestHalt` | The guest executed `STP`, or `WAI` with no wake source the firmware still owes. |
| `PartitionFault` | The partition run loop or a device on that thread failed (section 16). |
| `DebugBreak` | A debugger stop that the firmware must observe. |
| `HostRequest` | Create, start, pause, reset, stop or destroy, delivered at an instruction boundary. |

I/O, soft switches, ordinary ROM traps, `VMCALL` and #1159 services do not exit when the firmware policy leaves them on the C# fast path. Milestone 1 Pocket2e uses that default, so its I/O page, soft switches, disk controller, serial and ProDOS block-read trap stay on the current C# path.

A time quantum is not an exit reason. The C# runtime synchronizes quanta on the partition's own thread, at the existing slice and attention boundary, against the root timebase (section 7). Firmware timers reach a partition as virtual interrupts or signals, not as forced exits.

An exit transfers control by writing the exit frame, restoring firmware state, and running the firmware exit handler on the partition thread. The firmware reads the reason and does one of: emulate the access and resume; inject a guest interrupt and resume; stop or fault the partition; or apply a host request. Resume restores guest state and continues at the saved program counter, or at the next instruction when the firmware completed the faulting operation.

#1165 owns the detailed exit handlers. This section is the contract those handlers satisfy.

### Decisions

- The exit reasons are the eight names in the table above. A time quantum is not an exit reason.
- I/O, soft switches and policy-approved traps stay on the C# fast path and do not exit.
- Every exit writes the partition exit frame, runs firmware on the partition thread, and resumes or stops that partition only.

## 5. Two-stage address translation and bus map sizing

Address translation has exactly two stages (decision 12): guest address to partition physical address, then partition physical address to host physical address. Each partition has its own memory map.

For a 65C02 Pocket2e partition the guest stage is the existing [`MainBus`](../../src/BadMango.Emulator.Core/MainBus.cs) page table. `address >> 12` selects a [`PageEntry`](../../src/BadMango.Emulator.Core/PageEntry.cs), and `address & 0xFFF` selects the offset in the 4 KB page. Each guest page maps to a target and a `PhysicalBase`. Bank remaps, including the language card at `$D000`, replace those `PageEntry` values. The Milestone 1 host stage is identity: the partition physical address is the host physical address of that partition's own RAM and devices.

A D32 or D64 partition with paging enabled uses its architectural guest stage, then the host stage. A 65816 partition uses a 24-bit guest address. Bernie's 32-bit addresses, when that guest is built, use the 32-bit map.

### Per-partition sizing

Each partition's bus map is sized to its guest mode's address width (decision 11). A 16-bit space is a flat array of 16 entries. A 24-bit space is a flat array of 4,096 entries. Both match today's 4 KB dispatch.

### Widest-mode rule

A partition that can switch modes is built for the widest mode it is allowed to enter. Its map does not change structure when it switches among its allowed modes. A Pocket2e partition is allowed only 65C02, so it keeps the 16-entry map. A PocketGS partition that may enter 65816 is built with the 4,096-entry map and uses that map in 65C02 emulation as well.

### 32-bit and 64-bit spaces

32-bit and 64-bit spaces use a sparse multi-level radix tree. Large-block entries at the upper levels cover big plain-RAM or unmapped ranges. 4 KB detail exists only where it is needed. Milestone 1 does not require this tree (decision 15). #1173 implements it after the bus framework design (#1146).

### Translation cache

Two named layers sit in front of a 32-bit or 64-bit map.

The translation TLB is 64 entries, 4-way set-associative. It holds recent translations. A hit is a flat lookup.

The derived lookup cache holds at most 4,096 `PageEntry` values per partition. Those values are derived from the architectural tables. They cannot live in guest memory (decision 18). A TLB miss consults this cache. A cache miss walks the architectural tables and fills both layers.

Each TLB entry and each derived-cache entry is tagged with the partition identity, the guest page-table root, the address-space id, the guest page number and the access kind. A 16-bit or 24-bit partition does not consult either layer: its flat `MainBus` table is already the hot-path lookup.

Both layers are invalidated on remap, on partition reset, on state load, and on a guest page-table root or address-space id change. A D32 or D64 partition never reuses a translation tagged with a previous root.

### Page tables in hypervisor memory

Decision 18 applies. The hypervisor memory allotment after Milestone 1 is 8 GB, host-physical addresses `0x00000000`–`0x1FFFFFFFF`, reserved lazily so only touched pages consume real RAM. The Milestone 1 firmware region occupies `0x00000000`–`0x000FFFFF` (section 11). The architectural page tables occupy the reserved firmware-owned region immediately after that firmware region: `0x00100000`–`0x080FFFFF`. That reserved region is 128 MB, which is 1/64 of the 8 GB allotment. The remaining allotment, `0x08100000`–`0x1FFFFFFFF`, holds hypervisor data and lazily reserved pages. Partitions cannot see the reserved table region. Translation cannot exceed it: a table build that would exceed `0x080FFFFF` fails, and the firmware reports the failure without starting the partition.

The firmware builds and edits the tables. The C# runtime walks them only to fill the derived lookup cache. `PageEntry` values live in that cache, not in guest memory and not in the architectural tables. When the firmware changes a mapping, or a guest changes its page-table root, the C# runtime invalidates the affected TLB and derived-cache entries before the next guest access.

Milestone 1 firmware uses the small dedicated region in section 11. The 8 GB allotment and the reserved table region follow Milestone 1, with the sparse map. Milestone 1 map records stay in the firmware region at `0x000C0000`–`0x000FFFFF` and do not occupy the later table region.

### Architectural translation

The guest-visible MMU page size of D64 and D32 architectural translation is 4 KB. That size is independent of any later change to emulator dispatch granularity. The emulator's dispatch granularity stays 4 KB.

D64 implements 48 virtual address bits. With 4 KB pages that is four radix levels of 9 bits plus a 12-bit offset. A 32-bit D32 guest uses the low 32 bits of that scheme, which is three levels.

A D64 address is canonical when bits 63:48 are the sign extension of bit 47. A non-canonical address raises `MmuFault` and does not walk the tables.

The path for extending the implemented width is to add one radix level and raise the canonical check, first to 57 bits. Page size, two-stage translation, the reserved-region rule and the derived-cache rule stay fixed. #1162 and #1163 must not encode a different page size.

The host-stage page-table entry is 8 bytes, little-endian. Its bit layout is:

| Bits | Field |
| --- | --- |
| 0 | Present |
| 1 | Read |
| 2 | Write |
| 3 | Execute |
| 4 | User |
| 5 | Large-block |
| 6 | Accessed |
| 7 | Dirty |
| 11:8 | Reserved, read as zero |
| 47:12 | Next-level table address or mapped page address, 4 KB aligned |
| 63:48 | Reserved, read as zero |

The four host-stage levels are L4 (bits 47:39), L3 (bits 38:30), L2 (bits 29:21) and L1 (bits 20:12). L3 may hold a 1 GB large-block entry, aligned to 1 GB. L2 may hold a 2 MB large-block entry, aligned to 2 MB. L4 and L1 do not hold large-block entries. Every table is 4 KB aligned.

The detailed bit layout of the D32 guest stage belongs to #1163. The host-stage layout above is the contract #1163 and #1173 use for the second translation stage.

#1146 section 9 owns the bus-framework statement of these maps. #1173 implements them.

### Decisions

- Translation has exactly two stages. The 65C02 guest stage is the `MainBus` page table, including bank remaps. The Milestone 1 host stage is identity.
- A 16-bit map has 16 entries. A 24-bit map has 4,096 entries. The widest-mode rule applies.
- 32-bit and 64-bit maps are a sparse radix tree. The translation TLB is 64 entries, 4-way. The derived lookup cache holds at most 4,096 `PageEntry` values per partition. Both layers are tagged with the guest page-table root and address-space id, and both are invalidated when that root changes.
- Architectural tables live in `0x00100000`–`0x080FFFFF`, immediately after the Milestone 1 firmware region.
- Host-stage entries are 8-byte little-endian values with the bit layout above. L3 may hold 1 GB large blocks. L2 may hold 2 MB large blocks.
- Architectural pages are 4 KB. D64 implements 48 virtual address bits. Non-canonical addresses fault. Extension adds a radix level.

## 6. Virtual interrupts

IRQ, NMI and RESET are delivered to a guest partition on that partition's signal bus, the same lines the machine uses today. The firmware raises a virtual line by asking the C# runtime to assert the matching `SignalLine` on the partition thread. The C# guest core samples those lines at the instruction boundary, as `Cpu65C02` does today.

A guest's interrupt masking is honored. A 65C02 or 65816 IRQ is taken only when `I` is clear. NMI is not maskable. RESET is not maskable. The firmware does not inject an IRQ that the guest has masked; it leaves the virtual line asserted until the guest clears `I` or the firmware withdraws the line.

When the guest path can take the interrupt itself, delivery stays on the C# fast path and does not exit. The firmware exits with `VirtualInterrupt` only when it must change a line, complete a delivery the guest path cannot see, or observe a reset the host requested.

Firmware timers run on the firmware timer thread (section 7). When a timer fires for a partition, the firmware asks the C# runtime to assert a virtual interrupt or signal on that partition. That delivery uses this section's rules. It is not a forced quantum exit.

A D64 `User` or `Kernel` partition takes IRQ and NMI from its partition-local vector table (section 3). A 65C02, 65816 or WDC 65832 guest takes IRQ, NMI and RESET from that guest mode's own vectors.

WDC 65832 interrupt entry uses the 65816 native vectors and the 16-frame restore in section 3. That restore is guest-mode behavior, not a hypervisor exit, unless the restore itself faults.

### Decisions

- Virtual IRQ, NMI and RESET are the partition's existing signal lines, asserted on the partition thread.
- Guest interrupt masking is honored. Masked IRQ stays pending.
- Ordinary guest interrupt delivery stays on the C# fast path.
- Firmware timers reach a partition as virtual interrupts or signals. A D64 partition uses its partition-local vector table.

## 7. Nested timebases, scheduling and threading

Each partition keeps its own cycle clock: the `Scheduler.Now` of that partition's `Machine`. Guest cycles advance that clock as they do today.

The root timebase is a 64-bit count of root ticks owned by the D64 host. One root tick is one nanosecond of root time. The throttle (`Machine.ClockSpeedHz`) does not change root time.

Each partition holds one anchor: a pair of root time and guest cycle. Conversion uses only the change since that anchor:

`root_time = anchor_root + (guest_cycle - anchor_guest) * 1_000_000_000 / ProfileCpuClockHz`

The runtime rewrites the anchor, using the current root time and the current guest cycle, on creation, pause, resume, reset, power-off, state load, media change, and any other discontinuity that advances the partition epoch or jumps guest time. After a rewrite, later conversions start from the new pair. A pause freezes guest cycles; resume writes a new anchor so paused wall time is not charged to the guest.

No epoch type exists in `src` yet. #1144 defines the machine epoch and the discontinuity marker. This spec requires #1144 to meet these per-partition rules:

- Each partition owns its own epoch, independent of `Scheduler.Now`.
- The epoch advances on that partition's reset, power-off, state load and media change.
- A discontinuity marker is carried on that partition's stamped data when its epoch changes or its time jumps.
- The root timebase does not rewind when a partition epoch advances.
- `Scheduler.Reset` is not required to run on an ordinary partition reset; a hard reset may rewind that partition's scheduler.
- Each epoch advance or time jump rewrites that partition's timebase anchor.

### Threading

Decision 17 applies. Each running partition owns one host thread. That thread owns the partition's CPU, scheduler, signal bus, bus mappings and devices. Other threads reach that state by posting work to the partition, the same `Post` path `Machine` uses today. Posted work runs at an instruction boundary.

`[ThreadStatic] Machine.executingMachine` stays thread-static. While a partition thread runs guest code or firmware exit code, `executingMachine` is that partition's `Machine`. The firmware timer thread does not set `executingMachine` to a partition. A host or UI thread sees `executingMachine` as null unless it is itself executing posted machine work.

When a partition exits, the firmware runs on that same partition thread. Shared hypervisor state is guarded by one hypervisor lock. The lock is taken only for the exit or the host request, never on the 65C02 hot path.

One additional host thread runs the firmware's own timers on the root timebase (decision 17). Those timers reach a partition as virtual interrupts or signals (section 6). They do not force a full exit.

The C# runtime synchronizes each partition to the root timebase in time quanta of 10,000 guest cycles, matching `CyclePacer.UnthrottledSliceCycles`. That synchronization runs on the partition's own thread, at the existing slice and attention boundary. It does not take a full exit to the firmware. Pacing and throttle stay per partition. The root timebase is the shared reference, not a shared guest clock.

#1167 owns the detailed threading design. This section is the contract that design satisfies.

### Decisions

- Each partition keeps its own cycle clock and a timebase anchor of root time and guest cycle. Conversion uses the change since that anchor. The anchor is rewritten on creation, pause, resume, reset, power-off, state load, media change and other discontinuities.
- #1144 must provide a per-partition epoch and discontinuity marker that do not rewind the root timebase.
- One host thread owns each running partition. `executingMachine` remains thread-static and names that partition while its thread runs.
- The quantum is 10,000 guest cycles, synchronized in the C# runtime on the partition thread at the slice and attention boundary. One timer thread runs firmware timers on the root timebase. Those timers reach partitions as virtual interrupts or signals.

## 8. Device virtualization and passthrough

A device is attached to one partition or to the D64 host. Attachment is recorded in the partition table.

Passthrough maps the device into the partition's bus at the guest addresses the machine profile names. The C# device model runs on the partition thread. Pocket2e devices are passthrough in Milestone 1: I/O page, soft switches, Disk II, language card, keyboard and speaker stay the current device objects.

Virtualization presents a firmware-defined device window to the guest. Guest accesses that the policy marks as exits go to the firmware, which emulates the device or forwards the access to a host device. A virtualized device is used when two partitions must share one host resource, or when the guest must not see the host device directly.

The hook is the partition's trap and map policy: the firmware names each mapped window as passthrough or virtualized when it creates the partition. #1147 owns the expansion-framework statement of these hooks. #1168 owns shared host devices.

### Decisions

- Milestone 1 Pocket2e devices are passthrough.
- A device window is either passthrough or virtualized, chosen by firmware policy at partition creation.
- Shared host devices are virtualized. #1168 owns their detailed design.

## 9. Foreign CPUs

Z80, 68000 and other foreign CPUs are host-provided virtual coprocessors (decision 6). They are not guest execution modes of `CpuD64`. A guest drives them through the host-call gateway (#869): `VMCALL` with a selector the firmware policy grants to that partition.

The C# runtime executes an allowed foreign-CPU call on the guest fast path when the policy says so, the same way it carries other host calls (decision 16). A call the policy marks as a full exit takes `FirmwareIntercept`. The foreign CPU keeps its own register state inside the partition. It does not become a second hypervisor.

#1145 owns the processor-framework statement that coprocessors are CPUs. This section is the host contract: foreign CPUs are paravirtualized through #869, under firmware policy.

### Decisions

- Foreign CPUs are virtual coprocessors, not `CpuD64` guest modes.
- A guest reaches them only through `VMCALL` selectors the firmware grants.
- Allowed calls stay on the C# fast path unless policy requires a full exit.

## 10. Host-side C# runtime

The C# runtime maps onto this architecture as follows. One DI-registered D64 host singleton owns the firmware, the partition table, the root timebase and the hypervisor lock. Tests create an isolated host by constructing that singleton in their own container (decision 12). There is no static mutable host state.

`CpuD64` executes every mode from per-state opcode tables compiled from one definition per opcode (#1145 section 10). Dispatch is `tables[state][opcode]`. For Milestone 1, `CpuD64` has D64 and 65C02 states. D32, 65816 and WDC 65832 states come later. The 65C02 state reuses today's `Cpu65C02OpcodeTableBuilder` table unchanged.

The 65C02 guest hot path keeps the shape of `Cpu65C02.Step`: the attention check, the call-trap check, and direct dispatch through the active table. It gains no interpreter layer, no new virtual calls and no allocations, and is no slower than today (decision 4, decision 5). Quantum synchronization uses that existing attention boundary and adds no full exit.

The #1169 gate rule is defined in `benchmarks/README.md`. That rule applies to every hot-path statement in this spec.

Each partition wraps today's `Machine`: its `MainBus`, scheduler, signal bus, `TrapRegistry`, slot manager and devices. #1172 builds that wrap for Pocket2e.

#1145 owns the processor framework. #1166 owns the runtime layers above the host.

### Logging

`emuhost` writes these Information lines, rendered without quotes using invariant culture. Field names and order are fixed. One successful run appears in this order:

1. `emuhost started version=1.0.0+<commit> pid=1234 daemon=false log=/app/logs/emuhost-20270101.log`
2. `hypervisor firmware loaded format=1 sizeBytes=622 crc=0x1A2B3C4D source=embedded`
3. `hypervisor machine: cpu=D64 cores=1 ram=1MiB storage=none`
4. `hypervisor services: services=[10:PartitionMemory,11:PartitionControl,12:HostControl] devices=[12:Timer=D64StopwatchRootTimebase]`
5. `hypervisor ready`
6. `emuhost stopping`
7. `hypervisor shutdown complete partitionsStopped=0`
8. `emuhost stopped exitCode=0 uptimeMs=8123`

`version` is the emuhost assembly informational version. `pid` is the process id. `daemon` is `true` for `--daemon` and `false` for attached mode. `log` is the absolute path of that day's rolling file; Serilog inserts the local date as `yyyyMMdd` before `.log`. #1224 appends the client endpoint to the startup line.

The firmware line reads format version and payload CRC-32 from the validated 64-byte header. `sizeBytes` is the complete image length. CRC is eight uppercase hex digits. `source` is `embedded` or `path:<absolute path>`. #1247 inserts `version=<release>` before `format`. A missing or invalid image logs only the existing boot failure.

The machine line is built from ordered `key=value` fields. Storage is always last. #1238 replaces `storage=none` with `storage=<assigned> storageUsed=<used>` and inserts new fields before storage. Byte sizes use whole MiB as `NMiB`, otherwise whole KiB as `NKiB`, otherwise `NB`; zero is `0B`.

The services line lists firmware-only services 10, 11 and 12, then any services 1–8 that have a registered backend, in ascending service-id order. `devices` lists the service 12 timer implementation, then each registered services 1–8 backend as `<service>:<operation>=<backend type>`, ordered by service and operation.

Shutdown keeps `emuhost stopping`. After the firmware thread stops and the CPU and hypervisor are released, the host logs `hypervisor shutdown complete partitionsStopped=N`, where `N` is the number of partitions attached before release. A host disposed without booting logs nothing. A firmware-thread join timeout logs Warning `hypervisor shutdown incomplete reason=firmware-thread-timeout` instead of the completion line. After the host is disposed, emuhost logs exactly one `emuhost stopped` line with the exit code and monotonic uptime from logger creation. Help, version and invalid arguments return before logging starts.

### Decisions

- One DI-registered D64 host singleton owns firmware, partitions, the root timebase and the hypervisor lock.
- `CpuD64` dispatches from per-state tables compiled from one definition per opcode. The 65C02 table is reused unchanged.
- The 65C02 hot path gains no interpreter layer, no new virtual calls and no allocations.
- The #1169 gate rule is defined in `benchmarks/README.md`.

## 11. Hypervisor implementation

The hypervisor is the PocketCore D64 Processor's own native firmware from day one (decision 9). There is no C# hypervisor.

### Boot and reset path

The C# runtime loads the firmware image into the dedicated memory region, sets the host processor to D64 mode at `Hypervisor` privilege, sets `PC` to the firmware entry, and starts the firmware. The firmware initializes the partition table, the timer state and the host-service interface, then reports ready. Milestone 1 boots this D64-native firmware (decision 10). #1165 owns the detailed boot sequence.

### Firmware memory

Decision 15 applies. The Milestone 1 firmware region is 1 MB, host-physical addresses `0x00000000`–`0x000FFFFF` in the hypervisor's own address space. Partitions cannot see it.

| Range | Contents |
| --- | --- |
| `0x00000000`–`0x00000FFF` | Firmware header copy, boot scratch and the ready flag. |
| `0x00001000`–`0x0007FFFF` | Firmware code and read-only data, loaded from the image. |
| `0x00080000`–`0x000BFFFF` | Firmware stack, exit frames and timer state. |
| `0x000C0000`–`0x000FFFFF` | Partition table, trap-policy records and Milestone 1 map records. |

The firmware reaches partition memory through host-service calls that the C# runtime carries out: read, write, map and unmap of a named partition. The firmware does not receive a raw pointer into a partition.

After Milestone 1, architectural page tables occupy `0x00100000`–`0x080FFFFF`, immediately after this firmware region (section 5). They do not overlap the firmware load address `0x00001000`.

### Firmware image

The image lives at `src/BadMango.Emulator.Devices/Resources/d64-hypervisor.fw`, next to `boot.rom`, and is embedded from that folder. The project's own hypervisor firmware may ship. User-supplied firmware stays in `~/.backpocket/roms`. Third-party ROMs and disk images never ship.

The image format is a 64-byte header followed by the raw firmware bytes. The header holds the magic `PCD64FW1`, a format version, the initial mode (`D64`), the load address `0x00001000`, the payload length, and a CRC-32 of the payload. The load address is the start of the code range above.

The source lives under `firmware/d64-hypervisor/`. The minimal firmware assembler (#1164, decision 14) assembles that source to the image. The same source produces byte-identical output. CI rebuilds the image and fails when the committed bytes differ.

When the image is missing, the header is wrong, the CRC fails, or the firmware does not report ready, the host reports the failure, does not start partitions, and leaves the process usable. A boot failure is not an app crash.

### Firmware failures

A fault in the firmware itself stops new partition starts, marks the host failed, reports the cause to the host and clients, and leaves already-built partition state readable for diagnosis. The process does not crash. #1165 and #1167 own the detailed containment. Section 16 states the isolation contract.

### Firmware-to-runtime interface

The firmware requests hardware services and host calls through the `HVCALL` instruction. The C# runtime executes those services. Guest ROM traps and guest `VMCALL` stay on the C# fast path unless policy requires an exit (section 15).

HVCALL is the only way out of the hypervisor firmware. Guest VMCALLs reach the C# host only through grants the firmware delegated to the fast path, never on their own authority; an ungranted VMCALL is refused, and policy can require a full exit to the firmware instead.

The firmware creates a partition by writing a table entry and asking the runtime to build the machine. It enters a partition by writing guest state and returning to the C# guest state. It handles an exit by reading the exit frame. It stops a partition by asking the runtime to stop that partition's thread.

### Decisions

- The hypervisor is native firmware. Milestone 1 starts it in D64 mode at `Hypervisor` privilege.
- Milestone 1 firmware memory is 1 MB at `0x00000000`–`0x000FFFFF`, with the layout above.
- The image is `src/BadMango.Emulator.Devices/Resources/d64-hypervisor.fw`, header plus payload, built reproducibly, checked in CI.
- A missing, corrupt or non-booting image is reported, starts no partitions, and leaves the host usable.
- A firmware fault fails the host without crashing the process.

## 12. D64 ISA scope

#1162 must meet these requirements:

- D64 instructions can encode 64-bit immediates and 64-bit addresses.
- The Milestone 1 firmware subset is encoded in D64.
- D32 mode encoding is a mode of the same processor, with narrower immediates and addresses, for later guest partitions.
- The two encodings are modes of one instruction set. A D32 encoding is the D64 encoding with the narrower immediate and address forms selected by `MODE`.
- Each mode dispatches through the per-state tables in section 10. A mode change only repoints the active table.

The encodings themselves belong to #1162.

The minimum instruction set the hypervisor firmware needs, named by function, is:

- load and store of 8-, 16-, 32- and 64-bit values, including 64-bit addresses in D64 mode;
- move between registers, and load of 32-bit and 64-bit immediates;
- add, subtract, bitwise and, or, xor, and compare;
- conditional and unconditional branch, call and return;
- stack push and pop;
- read and write of `SR`, `PTBR`, `VBAR`, `FAR`, `FSC` and `MODE`;
- enter a guest and return from a guest exit;
- invalidate the derived translation cache;
- enable and disable firmware interrupts, and return from a firmware interrupt;
- issue a host-service call to the C# runtime;
- halt the firmware until a timer or host request.

#1162 assigns encodings and cycle rules to that set. #1164 assembles that set.

### Decisions

- D64 encodes 64-bit immediates and addresses. The Milestone 1 firmware subset is encoded in D64. D32 is the same processor with narrower forms, for later guest partitions.
- The minimum firmware instruction set is the function list above.
- Every mode dispatches through the per-state tables. Encodings belong to #1162.

## 13. Growth beyond the initial design

These stay fixed:

- one hypervisor per runtime;
- two-stage translation;
- 4 KB architectural pages;
- `User`, `Kernel` and `Hypervisor` with no `Hypervisor` inside a partition;
- one host thread per running partition;
- firmware-owned trap policy and C# fast-path trap execution;
- per-state opcode tables compiled from one definition per opcode;
- the 65C02 hot-path efficiency rule.

A future extension may:

- raise implemented virtual address bits by adding one radix level, first from 48 to 57;
- add an execution mode by adding per-state tables compiled from the same opcode definitions;
- grow the firmware assembler into #439.

A future extension does not add a second hypervisor, a third translation stage, or a nested interpreter on the 65C02 hot path.

### Decisions

- The fixed points are the list above.
- Address-width growth adds a radix level. A new mode adds per-state tables.
- No extension reopens a decision of this spec.

## 14. First vertical slice

Milestone 1 is: the D64 host boots its hypervisor firmware in D64 mode, and that firmware runs the existing Pocket2e machine unchanged as a 65C02 guest partition.

The slice is filed as #1170, #1171 and #1172. #1162 and #1164 are on the Milestone 1 path. #1163 is not. #1169 records the baseline. The full test suite passes. The #1169 gate rule in `benchmarks/README.md` applies. That gate is the Milestone 1 measure of decision 5 against the current `Cpu65C02` and its `MainBus` accesses.

D32 guest partitions come after Milestone 1. The 65816 and Bernie-compatible WDC 65832 guest modes are fast-followers (decision 3).

### Decisions

- Milestone 1 is the D64-mode firmware running Pocket2e unchanged as a 65C02 partition.
- The slice is #1170, #1171 and #1172. The #1169 gate rule is defined in `benchmarks/README.md`.
- D32 guest partitions come after Milestone 1. 65816 and WDC 65832 fast-follow.

## 15. Firmware execution and trap handling

The firmware reaches the C# device models that implement I/O pages, soft switches, disk controllers and serial through the host-service interface in section 11. Those models stay C# objects on the partition. The firmware does not reimplement them.

Decision 16 applies. The firmware sets each partition's trap and host-call policy when it creates the partition and may change that policy at an exit. The policy names, for each trap address, `VMCALL` selector and #1159 service, whether the C# runtime executes it on the fast path or takes a full exit.

The C# runtime enforces that policy on the fast path:

- `Cpu65C02` (and the 65C02 state of `CpuD64`) checks `MayHaveTrapAt` before opcode fetch and runs `TrapRegistry` call traps, as today;
- `MainBus` dispatches `TrapOperation.Read` and `TrapOperation.Write` on data reads and writes, as today;
- `VMCALL` (#869) runs in the `$42` path when the profile enables the gateway;
- #1159 services, when those services exist, run as C# interceptions under the same policy.

A full exit is taken only for a privileged event: the reasons in section 4. Milestone 1 Pocket2e keeps its current traps, including the ProDOS block-read trap, on the C# fast path. The hot path stays the current `Cpu65C02` path (decision 5). Only privileged events exit to the hypervisor (decision 4).

#1165 owns the detailed policy records. #1170 and #1172 implement the Milestone 1 path.

### Decisions

- The firmware owns trap policy. C# carries approved traps and host calls out on the fast path.
- Milestone 1 Pocket2e traps, including the ProDOS block-read trap, stay unchanged.
- Only privileged events take a full exit.

## 16. Crash isolation per partition

Today `Machine` has no `Faulted` state: an exception stops the machine and is rethrown, and the host records it as `RunFault`. A crash of the app, especially one that leaves it in a bad state, is P0.

A fault in one partition, such as an unhandled exception in its run loop or a device, is caught on that partition's thread. The partition enters `Faulted` (section 2). Its thread stops executing the guest. Other partitions and the firmware keep running. The host and clients see `Faulted` and the cause.

A firmware fault stops new partition starts, marks the host failed, and reports the cause. It does not tear down the process. Partitions that are already running are paused and left readable. The host stays in a defined failed state rather than a half-updated one.

#1167 owns the detailed isolation design. #1175 reports `Faulted` through the host session.

### Decisions

- A partition fault enters `Faulted`, keeps other partitions and the firmware running, and reports the cause.
- A firmware fault fails the host in a defined state and does not crash the process.
- The process does not rethrow a partition fault to the app.

## Implementation stories

The stories that follow, each sized M or smaller, in dependency order:

1. [#1160](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1160) Turn DeviceFactoryRegistry into an injectable registry
2. [#1161](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1161) Move MachineFactory out of Debug.Infrastructure into Systems
3. [#1162](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1162) Design: PocketCore D64 instruction set and encoding
4. [#1169](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1169) Record the baseline CPU and bus benchmarks and the Milestone 1 gate threshold
5. [#1164](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1164) Minimal firmware assembler, targeting D64 encodings
6. [#1165](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1165) Design: D64 hypervisor firmware
7. [#1166](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1166) Design: runtime layers above the D64 host and the multi-target debugger console contract
8. [#1170](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1170) Milestone 1A: CpuD64 with its D64 state and a 65C02 state
9. [#1167](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1167) Design: partition threading and crash isolation per partition
10. [#1168](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1168) Design: host devices shared across partitions and save states per partition and for the host
11. [#1171](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1171) Milestone 1B: the D64 host loads and boots its firmware in D64 mode
12. [#1172](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1172) Milestone 1C: the firmware runs Pocket2e unchanged as a 65C02 partition
13. [#1173](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1173) Partition maps sized to the widest allowed mode, with a sparse radix tree and translation cache
14. [#1163](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1163) Design: net-new CpuD32 spec, for D32 guest partitions after Milestone 1
15. [#1174](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1174) D64 native mode work folded into #1170 and #1171
16. [#1175](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1175) Back InProcessHostSession with the D64 host, including presentation and per-partition audio
17. [#1177](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1177) Debugger plane on the D64 host session, including the host target
18. [#1176](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1176) Input plane on the D64 host session, with keyboard focus routed to one partition
19. [#1178](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1178) Host-side multi-target debugger command router
20. [#1179](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1179) bpui --headless console mode that runs debugger commands
21. [#1180](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1180) Fold the MCP server into bpui
22. [#1181](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1181) Retire emudbg
23. [#1182](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1182) Update the bpui design doc for D64 partitions
24. [#1183](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1183) Debugger console window with tabs or a target switcher

#1144, #1145, #1146, #1147 and #1148 are the framework designs that follow this spec. They are not resized here.

## Story mapping

| Required section | Filed stories that implement it |
| --- | --- |
| 1. Privilege levels | #1162, #1163, #1165, #1170 |
| 2. Partitions and lifecycle | #1165, #1167, #1172, #1175 |
| 3. Execution modes | #1162, #1170; #1163 after Milestone 1 |
| 4. Exit reasons and trap-and-emulate | #1165, #1172 |
| 5. Two-stage address translation and bus map sizing | #1173 |
| 6. Virtual interrupts | #1165, #1172 |
| 7. Nested timebases, scheduling and threading | #1165, #1167, #1172 |
| 8. Device virtualization and passthrough | #1168, #1172 |
| 9. Foreign CPUs | none in #1162–#1183 |
| 10. Host-side C# runtime | #1170, #1171, #1172 |
| 11. Hypervisor implementation | #1164, #1165, #1171 |
| 12. D64 ISA scope | #1162, #1164 |
| 13. Growth beyond the initial design | #1170, #1171 |
| 14. First vertical slice | #1162, #1164, #1169, #1170, #1171, #1172 |
| 15. Firmware execution and trap handling | #1165, #1170, #1172 |
| 16. Crash isolation per partition | #1167, #1175 |

Milestone 1 is #1170, #1171 and #1172. #1170 implements `CpuD64` with its D64 state and a 65C02 state. #1171 boots the firmware in D64 mode. #1174's work folds into #1170 and #1171. #1162 and #1164 are on the Milestone 1 path. #1163 is not: D32 guest partitions come after Milestone 1.

#1175–#1183 carry the host session, input, debugger, headless console, MCP fold, `emudbg` retirement, bpui design-doc update and debugger console window. They implement the client surfaces of sections 2, 7, 8 and 16. They do not replace the Milestone 1 slice.

### Gaps

These gaps are named. This spec does not file or move issues.

- Section 9 has no filed story in #1162–#1183. Foreign-CPU coprocessors are covered by #869 and #1145.
- The 65816 guest-mode implementation stories are not filed. #464 produces them.
- The Bernie-compatible WDC 65832 implementation stories are not filed. #1158 stays an idea until it is split.
- No filed story implements virtual-interrupt delivery as its own item. #1165 designs it and #1172 carries Pocket2e's existing interrupt path.
- No filed story implements a D32 or D64 guest partition. Milestone 1 runs only the 65C02 Pocket2e partition. D32 guest partitions come after Milestone 1 and are defined by #1163.

## Issues that build on this spec

These existing issues build on this spec. This document does not move them.

- [#1144](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1144) Core component contract
- [#1145](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1145) Processor framework
- [#1146](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1146) System and memory bus framework
- [#1147](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1147) Expansion framework
- [#1148](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1148) Pipeline framework
- [#1158](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1158) Bernie-compatible WDC 65832 guest mode
- [#464](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/464) 65816 guest mode, under the PocketGS design
- [#973](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/973) Multiple machine instances, as partitions under one D64
- [#733](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/733) Host/client split, with each machine a partition
- [#869](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/869) Host-call gateway

## Rules

- Never ship third-party ROMs or disk images. The project's own ROMs and firmware, such as `pocket2-charset.rom` and `boot.rom` embedded from `Devices/Resources` and the D64 hypervisor firmware, may ship. User-supplied firmware stays in `~/.backpocket/roms`.
- Use project-native identifiers (PocketCore, D64, D32, Pocket2e, PocketGS). Apple and other trademark names appear only in description text and documentation, to indicate compatibility. "65832" names the Bernie-compatible WDC core. D32 supersedes Josh's advanced 832.
- Tests that depend on optional host or external preconditions (user-supplied ROMs or images, a GPU context) are NUnit `[Explicit]` and report an unmet precondition with `Assume.That` or `Assert.Inconclusive`, never `Assert.Ignore`.
- No static mutable state. Use a DI-injected singleton or a lazy static self-managed singleton object.
- A method parameter must not shadow a field.
