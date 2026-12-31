# Host Services Boundary

This spec sets the boundary between the services the outermost C# host provides and the services the D64 hypervisor firmware provides on top of them. It also ranks the guest routines that should become fast paths through that boundary.

It applies three decisions from [#1157](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1157) and [`PocketCore D64 Host Architecture.md`](PocketCore%20D64%20Host%20Architecture.md) and does not reopen them:

- Decision 4: 65xx guests run as hardware execution modes of the D64. The C# core executes the guest directly, and only privileged events exit to the D64 hypervisor.
- Decision 16: the firmware owns trap and host-call policy. The C# runtime carries traps out on the guest's fast path (`TrapRegistry` handlers, [#869](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/869) `VMCALL`, [#1159](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1159) services). Only privileged events take a full exit to the firmware.
- Decision 17: one host thread per running partition. Firmware exits run on that thread, and a separate firmware timer thread runs on the root timebase.

[#870](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/870) owns the guest-facing `$42 $42` encoding and detection. This spec owns the host-side service catalog that `VMCALL` selectors, ROM traps, and firmware services resolve to. It does not redefine the guest encoding.

The current trap registry is described in [`specs/architecture/rom-traps.md`](../architecture/rom-traps.md). The emulator host/client contract is [`specs/architecture/host-api.md`](../architecture/host-api.md). Those pages stay the source for the mechanisms they already document.

## 1. Inventory

Each row is one place where the host does work for a guest today. Rows that name the same service are merged, and the merge is stated in the row.

| Name | Source | Today's mechanism | What the guest sees |
| --- | --- | --- | --- |
| Block ProDOS, SmartPort, boot, and failure traps | [`DrivePortCard.cs`](../../src/BadMango.Emulator.Devices/DrivePortCard.cs), [`SmartPortCard.cs`](../../src/BadMango.Emulator.Devices/SmartPortCard.cs), [`ScsiCard.cs`](../../src/BadMango.Emulator.Devices/ScsiCard.cs), [`BlockDeviceRuntime.cs`](../../src/BadMango.Emulator.Devices/BlockDeviceRuntime.cs) | Call trap | Merged: the three cards share `BlockDeviceRuntime`. A fetch of `$Cn10`, `$Cn80`, `$Cn83`, and `$Cn3E` (DrivePort also `$Cn5C`) runs the trap. The guest sees ProDOS and SmartPort status in A and carry, and block bytes in the named buffer. The generated slot page holds `STP` at `$Cn80` and `$Cn83` ([`BlockFirmwareImage.cs`](../../src/BadMango.Emulator.Devices/BlockFirmwareImage.cs)). |
| DrivePort DOS 3.3 RWTS traps | [`DrivePortCard.cs`](../../src/BadMango.Emulator.Devices/DrivePortCard.cs) | Call trap and write trap | Write traps at `$03D9`–`$03DB` and a probe call trap re-check the RWTS vector. A recognized entry handles READ, WRITE, and status from the IOB when a sector image is mounted. The guest sees the IOB result, carry, and the sector buffer. An empty bay falls through to the IWM. |
| DrivePort IWM and Disk II lines | [`DrivePortCard.cs`](../../src/BadMango.Emulator.Devices/DrivePortCard.cs), [`IwmRegisterBlock.cs`](../../src/BadMango.Emulator.Devices/IwmRegisterBlock.cs) | Device model | `$C0nX` soft switches and nibble timing. The guest sees latch and data-register behavior. |
| SmartPort and SCSI slot I/O window | [`SmartPortCard.cs`](../../src/BadMango.Emulator.Devices/SmartPortCard.cs), [`ScsiCard.cs`](../../src/BadMango.Emulator.Devices/ScsiCard.cs) | Device model | Merged: both cards return `$00` on `$C0n0`–`$C0nF` reads and ignore writes. |
| Slotless ProDOS `DATETIME` | [`ProDosClockDevice.cs`](../../src/BadMango.Emulator.Devices/ProDosClockDevice.cs) | Call trap | When `$BF06` holds `RTS`, the trap writes `DATE`/`TIME` at `$BF90`–`$BF93` and sets `MACHID` bit 0. A clock card's `JMP` is left alone. |
| ProDOS MLI observer | [`ProDosClockDevice.cs`](../../src/BadMango.Emulator.Devices/ProDosClockDevice.cs) | Call trap | Observe-only `$BF00` when the boot monitor is absent. The MLI call still runs. |
| PocketWatch READ and WRITE | [`PocketWatchCard.cs`](../../src/BadMango.Emulator.Devices/PocketWatchCard.cs) | Call trap | `JSR $Cn0B` latches the time. `JSR $Cn08` writes high-bit `mo,wd,dd,hh,mn,ss` at `$0200`. |
| PocketSerial Pascal 1.1 traps | [`PocketSerialFirmware.cs`](../../src/BadMango.Emulator.Devices/PocketSerialFirmware.cs) | Call trap | INIT, READ, WRITE, and STATUS at the slot Pascal entries. READ returns a byte in A. STATUS sets carry when a direction is ready. A not-ready call redirects to the same entry. |
| PocketSerial 6551 registers | [`PocketSerialCard.cs`](../../src/BadMango.Emulator.Devices/PocketSerialCard.cs), [`Acia6551.cs`](../../src/BadMango.Emulator.Devices/Acia6551.cs) | Device model | The 6551 registers at `$C0n8`–`$C0nB` keep guest timing. The guest reads status and data and writes command and control. |
| Host serial transport (PTY, host serial port, TCP) | [`IHostSerialConnection.cs`](../../src/BadMango.Emulator.Devices/Interfaces/IHostSerialConnection.cs), [`PtyHostSerialConnection.cs`](../../src/BadMango.Emulator.Devices/PtyHostSerialConnection.cs), [`SerialPortHostSerialConnection.cs`](../../src/BadMango.Emulator.Devices/SerialPortHostSerialConnection.cs), [`TcpSerialSession.cs`](../../src/BadMango.Emulator.Devices/TcpSerialSession.cs) | Host-session API | PTY, host serial, and TCP carry bytes between the 6551 and the host. |
| Guest OS session trap record | [`GuestOsSessionTrap.cs`](../../src/BadMango.Emulator.Devices/GuestOs/GuestOsSessionTrap.cs) | Call trap | The record names one session trap. [`BootSequenceMonitor`](../../src/BadMango.Emulator.Devices/GuestOs/BootSequenceMonitor.cs) registers it. The guest instruction still runs. |
| Boot sequence monitor | [`BootSequenceMonitor.cs`](../../src/BadMango.Emulator.Devices/GuestOs/BootSequenceMonitor.cs) | Call trap and read trap | Observe-only `$Cn00`, boot milestones, session calls, and a `$C000` keyboard-poll read trap. Handlers return not-handled. |
| ProDOS file-load tracker | [`ProDosFileLoadTracker.cs`](../../src/BadMango.Emulator.Devices/GuestOs/ProDosFileLoadTracker.cs) | Call trap | A one-shot observe-only trap on the instruction after an MLI file call. The guest instruction still runs. |
| Boot-load tracker and OS call log | [`BootLoadTracker.cs`](../../src/BadMango.Emulator.Devices/GuestOs/BootLoadTracker.cs), [`OsCallLog.cs`](../../src/BadMango.Emulator.Devices/GuestOs/OsCallLog.cs) | Debugger read | Merged: both subscribe to the boot monitor and peek guest memory. They register no trap of their own. |
| Boot scan policy | [`BootScanTrapController.cs`](../../src/BadMango.Emulator.Core/BootScanTrapController.cs) | Call trap | `$FABA` SLOOP picks the next boot target and redirects to `$Cn00`. `$Cn14` applies a pending block unit. |
| `$42` WDM dispatch | [`Instructions.cs`](../../src/BadMango.Emulator.Core/Cpu/Instructions.cs) | `DispatchWdm` | Opcode `$42` is a 2-byte, 2-cycle NOP. `VMCALL` is not installed. |
| Disk mount, eject, and write-protect | [`InProcessHostSession.Disks.cs`](../../src/BadMango.Emulator.Host/InProcessHostSession.Disks.cs), [`IMachineIoSession.cs`](../../src/BadMango.Emulator.Debug.Infrastructure/IMachineIoSession.cs) | Host-session API | Merged: both surfaces open, flush, and release the same drive images. The guest sees media present, write-protect, and disk-switched status on the next access. |
| Video device and soft switches | [`VideoDevice.cs`](../../src/BadMango.Emulator.Devices/VideoDevice.cs) | Device model | `$C050`–`$C057` and the scanner. The guest sees text and graphics memory and the current mode. |
| Video frames to the host | [`IHostPresentation.cs`](../../src/BadMango.Emulator.Host.Contracts/Presentation/IHostPresentation.cs), [`VideoPipelineBuilderExtensions.cs`](../../src/BadMango.Emulator.Rendering/VideoPipelineBuilderExtensions.cs) | Host-session API | The host publishes frames. The guest sees the scanner result in its own memory. |
| Speaker toggle | [`SpeakerController.cs`](../../src/BadMango.Emulator.Devices/Speaker/SpeakerController.cs) | Device model | Each `$C030` access toggles the speaker. |
| Speaker PCM to the host | [`SpeakerController.cs`](../../src/BadMango.Emulator.Devices/Speaker/SpeakerController.cs), [`IAudioOutput.cs`](../../src/BadMango.Emulator.Devices/Interfaces/IAudioOutput.cs) | Host-session API | The host plays synthesized PCM. |
| Keyboard, paddles, and buttons | [`AppleIIeKeyboard.cs`](../../src/BadMango.Emulator.Devices/AppleIIeKeyboard.cs), [`GameIOController.cs`](../../src/BadMango.Emulator.Devices/GameIOController.cs) | Device model | The keyboard latch and game-port timers keep guest timing. The guest reads `$C000`, `$C061`–`$C063`, and the paddle timers. |
| Host input delivery | [`IHostInput.cs`](../../src/BadMango.Emulator.Host.Contracts/Input/IHostInput.cs), [`IMachineIoSession.cs`](../../src/BadMango.Emulator.Debug.Infrastructure/IMachineIoSession.cs) | Host-session API | `IHostInput` and `IMachineIoSession.TypeKeys` deliver keys, paddles, buttons, joystick, and mouse events into the latch and game port. |
| Text screen snapshot | [`IMachineIoSession.cs`](../../src/BadMango.Emulator.Debug.Infrastructure/IMachineIoSession.cs), [`IHostPresentation.cs`](../../src/BadMango.Emulator.Host.Contracts/Presentation/IHostPresentation.cs) | Host-session API | Merged: both return the current text page. The guest memory is unchanged. |
| Debugger memory, registers, breakpoints, and watches | [`IHostDebugger.cs`](../../src/BadMango.Emulator.Host.Contracts/Debugging/IHostDebugger.cs), [`MachineDebugSession.cs`](../../src/BadMango.Emulator.Debug.Infrastructure/MachineDebugSession.cs), [`BreakpointManager.cs`](../../src/BadMango.Emulator.Debug.Infrastructure/BreakpointManager.cs) | Debugger read and call trap | Debug-intent reads leave device side effects alone. A breakpoint call trap stops before the instruction and leaves PC in place. |
| Trap monitor | [`TrapMonitorWindow.axaml.cs`](../../src/BadMango.Emulator.Debug.UI/Views/TrapMonitorWindow.axaml.cs), [`TrapMonCommand.cs`](../../src/BadMango.Emulator.Debug.Infrastructure/Commands/TrapMonCommand.cs) | Debugger read | The window lists registered traps and invocations. Guest execution is unchanged. |

**Decision.** The inventory is the table above. Each named `TrapRegistry` user and each section-1 item has a row. Shared block runtime, shared clock time, and shared disk-image open are merged as the table states.

## 2. Classification

Each inventory row has exactly one owner.

- **C# host service:** needs a host OS resource (files, audio out, display, input, clock, serial, network, clipboard) or does bulk host-side work (block I/O, bulk memory copy or fill).
- **Firmware service:** policy, routing, capability grants, cross-partition arbitration, or turning a guest protocol into host service calls.
- **Device emulation:** guest-visible register or soft-switch behavior that must keep its cycle timing inside the partition.
- **Debug plane:** debugger reads of internals, and observe-only guest-OS traps that return not-handled and record events for host diagnostics. These stay outside firmware policy. Debugger reads run through the host debugger API. Observe-only traps run on the partition thread and leave the guest instruction in place.

| Name | Owner |
| --- | --- |
| Block ProDOS, SmartPort, boot, and failure traps | Firmware service |
| DrivePort DOS 3.3 RWTS traps | Firmware service |
| DrivePort IWM and Disk II lines | Device emulation |
| SmartPort and SCSI slot I/O window | Device emulation |
| Slotless ProDOS `DATETIME` | Firmware service |
| ProDOS MLI observer | Debug plane |
| PocketWatch READ and WRITE | Firmware service |
| PocketSerial Pascal 1.1 traps | Firmware service |
| PocketSerial 6551 registers | Device emulation |
| Host serial transport (PTY, host serial port, TCP) | C# host service |
| Guest OS session trap record | Debug plane |
| Boot sequence monitor | Debug plane |
| ProDOS file-load tracker | Debug plane |
| Boot-load tracker and OS call log | Debug plane |
| Boot scan policy | Firmware service |
| `$42` WDM dispatch | Device emulation |
| Disk mount, eject, and write-protect | C# host service |
| Video device and soft switches | Device emulation |
| Video frames to the host | C# host service |
| Speaker toggle | Device emulation |
| Speaker PCM to the host | C# host service |
| Keyboard, paddles, and buttons | Device emulation |
| Host input delivery | C# host service |
| Text screen snapshot | C# host service |
| Debugger memory, registers, breakpoints, and watches | Debug plane |
| Trap monitor | Debug plane |

The block, clock, and serial traps turn a guest protocol into host service calls, so those trap rows are firmware services. The file, clock, and serial resources they call are C# host services in the catalog.

**Decision.** Every inventory row has the single owner in the table above.

## 3. Per-call path

Each firmware-owned or host-owned row has exactly one path.

- **Direct:** C# runs the call on the partition thread under policy the firmware set ahead of time, per decision 16.
- **Firmware-mediated:** a full exit, so firmware code runs per call. A row takes this path when it needs cross-partition arbitration or privileged state.

Device-emulation rows have no per-call path and stay inside the partition. Debugger reads run through the host debugger API. Observe-only traps run on the partition thread and leave the guest instruction in place.

| Name | Path |
| --- | --- |
| Block ProDOS, SmartPort, boot, and failure traps | Direct |
| DrivePort DOS 3.3 RWTS traps | Direct |
| Slotless ProDOS `DATETIME` | Direct |
| PocketWatch READ and WRITE | Direct |
| PocketSerial Pascal 1.1 traps | Direct |
| Host serial transport (PTY, host serial port, TCP) | Direct |
| Boot scan policy | Direct |
| Disk mount, eject, and write-protect | Direct |
| Video frames to the host | Direct |
| Speaker PCM to the host | Direct |
| Host input delivery | Direct |
| Text screen snapshot | Direct |

No current row needs cross-partition arbitration or privileged state. A Pocket2e partition keeps one set of drives, one clock, one serial card, and one display. Milestone 1 runs that machine unchanged, including its traps.

**Decision.** Every firmware-owned and host-owned inventory row is Direct. No current row is Firmware-mediated.

## 4. Host service catalog

Each C# host service lists its operations, the thread it runs on, how a blocking operation completes, its error model, the capability the firmware grants, and how `VMCALL` and ROM traps resolve to it.

`VMCALL IDENT` is `$42 $42 $EA` ([#870](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/870)). It resolves to `Capabilities.Query`. Every other catalog operation is reached by one `VMCALL` selector after `IDENT` reports the host. [#870](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/870) owns those selector bytes. This catalog names the operations those selectors resolve to. A denied call returns carry set and a documented error code, and it has no side effects.

`VMCALL` was formerly `H.CALL`.

All catalog operations run on the partition thread (decision 17). A blocking host operation completes synchronously on that thread. Completion is the return of the call. The firmware timer thread does not run catalog operations.

Guest-facing errors use the ProDOS form: carry set and a code in A on failure, carry clear on success. `VMCALL IDENT` is the exception to success clearing carry: a successful detection sets carry, and on real hardware and with the gateway off, carry stays clear ([#870](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/870)). Host-session errors stay the exceptions and receipts those APIs already return.

| Service | Operations, arguments, results | Capability | Resolution |
| --- | --- | --- | --- |
| Block storage | `ReadBlock(unit, block, buffer)`, `WriteBlock(unit, block, buffer)`, `Status(unit)`. Results are a status code and, for a read, 512 bytes in guest memory. Sector operations are `ReadSector(unit, track, sector, buffer)` and `WriteSector(unit, track, sector, buffer)`. `sector` is the DOS 3.3 logical sector, and the service maps it to the physical sector with DOS 3.3 skew. `buffer` is 256 bytes in guest memory. The result is the RWTS status: `$00` OK, `$10` write-protected, `$20` volume mismatch, `$40` I/O error and bad track/sector. | `block.read`, `block.write` | `$Cn80` ProDOS and `$Cn83` SmartPort traps resolve to the block operations. DrivePort RWTS READ and WRITE resolve to the sector operations, under the `block.read` and `block.write` grants, when a sector image is mounted. An `VMCALL` block selector resolves here. |
| Clock | `Now()` returns the configured host, frozen, or offset time. | `clock.read` | `$BF06` `DATETIME` and PocketWatch `$Cn08`/`$Cn0B` resolve here. An `VMCALL` clock selector resolves here. |
| Serial | `ReadByte()`, `WriteByte(value)`, `Status()`. Results are a byte, a ready flag, and a status code. | `serial.read`, `serial.write` | PocketSerial Pascal READ, WRITE, and STATUS resolve here. The 6551 register model stays device emulation and feeds the same carriage. An `VMCALL` serial selector resolves here. |
| Files and mount | `Mount(slot, unit, path, writeProtect)`, `Eject(slot, unit)`, `Flush(slot, unit)`, `SetWriteProtect(slot, unit, value)`. | `media.mount` | `InProcessHostSession.Disks` and `IMachineIoSession` resolve here. A guest does not mount media through a ROM trap. |
| Display | `PublishFrame()`, `GetScreenText()`. | `display.present` | The presentation plane and the text snapshot resolve here. Video soft switches stay device emulation. |
| Audio | `PlayPcm(block)`. | `audio.out` | `IAudioOutput` resolves here. `$C030` stays device emulation. |
| Input | `KeyDown` and `KeyUp(machineId, HostKey, HostKeyModifiers)`, where `HostKey.None` is rejected. `InjectText` returns `HostTextReceipt(Accepted, Skipped)`. `SetPaddle(machineId, 0–3, 0–255)`. `SetButton(machineId, 0–3, pressed)`. `SetJoystick(machineId, 0–1, x, y)`, with axes from -1 to 1. `IMachineIoSession.TypeKeys` returns `TypeKeysReceipt`. Mouse and capture members are on [`IHostInput.cs`](../../src/BadMango.Emulator.Host.Contracts/Input/IHostInput.cs). | `input.inject` | `IHostInput` and `IMachineIoSession.TypeKeys` resolve here. Keyboard and game-port registers stay device emulation. |
| Memory | `Copy(source, dest, length)`, `Fill(dest, length, value)`. | `memory.bulk` | No ROM trap resolves here today. A future fast-path trap and an `VMCALL` memory selector resolve here. |
| Capabilities | `Query()` returns the granted set and a version. | Granted when the gateway is on. Detection and this query need no further grant ([#870](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/870)). | `VMCALL IDENT` resolves here. |

Firmware services 10–12 are not catalog rows. They are defined in [`PocketCore D64 Instruction Set.md`](PocketCore%20D64%20Instruction%20Set.md) §3.1, stay firmware-only, and may run on the calling firmware thread, including the firmware timer thread. Catalog services 1–9 stay on the partition thread.

**Decision.** The catalog is the table above. Every C# host service runs on the partition thread, completes a blocking operation synchronously on that thread, and is allowed only by the named firmware grant. Firmware services 10–12 are outside this catalog and may run on the firmware timer thread.

## 5. Fast-path candidates

Each candidate is a guest routine that runs instruction by instruction today, or a block call that already traps and is listed because the issue names it. Guest cycles per call come from a throwaway probe of this tree, from a documented cycle count, or from both. The probe built a Pocket2e machine with `WithStubRom`, planted 65C02 routines, and counted `Machine.Step` cycles up to `STP`. ProDOS trap cycles are `JSR` plus the handled trap on a SmartPort card with a one-block image. The probe is not committed.

| Candidate | Guest cycles per call | Source |
| --- | --- | --- |
| ProDOS block read, already a trap | 76 instant; 4172 approximate | Throwaway probe. Instant matches `JSR` 6 plus `ReadCycles` 64 plus `RTS` 6. Approximate adds the default `cyclesPerBlock` 4096 ([`BlockTimingOptions.cs`](../../src/BadMango.Emulator.Devices/BlockTimingOptions.cs)). |
| ProDOS block write | 76 instant; 4172 approximate | Throwaway probe. Instant matches `JSR` 6 plus `WriteCycles` 64 plus `RTS` 6. |
| 16-sector disk read | 175616 data-field cycles, a lower bound | Documented: a bit cell is four MPU cycles and RWTS stores address bytes at 32-cycle intervals ([`Disk II Controller Device Specification.md`](../os/Disk%20II%20Controller%20Device%20Specification.md)). Sixteen sectors times 342 6-and-2 encoded bytes plus 1 checksum, times 32 cycles, is 175616. The project's relocated reader is [`DiskIIRelocatedReadWindow.cs`](../../src/BadMango.Emulator.Devices/DiskIIRelocatedReadWindow.cs). A throwaway 4096-byte copy of that payload costs 57603 cycles and is the memory move after the bytes arrive. |
| ProDOS MLI READ | 7203, lower bound: payload copy only | Throwaway probe of a 512-byte copy, the `REQUEST_COUNT` payload of one MLI READ ([`ProDOS 8 Reference.md`](../os/ProDOS%208%20Reference.md)). User-supplied ProDOS was not present, so the MLI dispatcher itself is outside this measurement. |
| ProDOS MLI WRITE | 7203, lower bound: payload copy only | Same 512-byte copy probe, the payload of one MLI WRITE. |
| Bulk memory move, 256 bytes | 3585 | Throwaway probe. |
| Bulk memory fill, 256 bytes | 2563 | Throwaway probe. |
| Text screen scroll | 17784 | Throwaway probe of a 40-column scroll of 23 lines plus a blank bottom line. Monitor entry `$FC70` is named in [`Apple II Monitor ROM Reference.md`](../os/Apple%20II%20Monitor%20ROM%20Reference.md). User-supplied monitor ROM was not present. |
| Text screen clear | 13057 | Throwaway probe of a 24-by-40 fill with `$A0`. Monitor entry `$FC58` HOME is named in the same reference. |
| Hi-res screen clear | 82245 | Throwaway probe of an 8192-byte fill of `$2000`–`$3FFF`. Monitor entry `$F3F2` HCLR is named in the same reference. |

Fast-path charge used for cycles saved: a RAM-only replacement costs 12 cycles, the documented PocketWatch and `DATETIME` split of 6 handler cycles plus 6 `RTS` cycles ([`PocketWatchCard.cs`](../../src/BadMango.Emulator.Devices/PocketWatchCard.cs), [`ProDosClockDevice.cs`](../../src/BadMango.Emulator.Devices/ProDosClockDevice.cs), [`rom-traps.md`](../architecture/rom-traps.md) §8.3.11). A block replacement costs the measured instant trap total of 76 cycles. An already-trapped ProDOS call saves 0 cycles against today's path.

Workload used for ranking: one synthetic Pocket2e session with 16 ProDOS block reads, 2 ProDOS block writes, 1 sixteen-sector track read, 2 MLI READs of 512 bytes, 2 MLI WRITEs of 512 bytes, 4 moves of 256 bytes, 4 fills of 256 bytes, 1 text clear, 23 text scrolls, and 1 hi-res clear. The frequencies are that workload.

| Rank | Candidate | Cycles saved per call | Frequency | Saved times frequency |
| --- | --- | --- | --- | --- |
| 1 | Text screen scroll | 17772 | 23 | 408756 |
| 2 | 16-sector disk read | 174400 | 1 | 174400 |
| 3 | Hi-res screen clear | 82233 | 1 | 82233 |
| 4 | Bulk memory move | 3573 | 4 | 14292 |
| 5 | ProDOS MLI READ | 7127 | 2 | 14254 |
| 6 | ProDOS MLI WRITE | 7127 | 2 | 14254 |
| 7 | Text screen clear | 13045 | 1 | 13045 |
| 8 | Bulk memory fill | 2551 | 4 | 10204 |
| 9 | ProDOS block read | 0 | 16 | 0 |
| 10 | ProDOS block write | 0 | 2 | 0 |

16-sector saved cycles are 175616 minus sixteen instant RWTS replacements. Each replacement costs `JSR` 6 plus `ReadCycles` 64 plus `RTS` 6, which is 76, so sixteen replacements cost 1216 ([`DrivePortCard.cs`](../../src/BadMango.Emulator.Devices/DrivePortCard.cs) `GetRwtsCycles`).

The order of ranks 4 through 6 is provisional until the MLI dispatcher is measured. MLI READ and WRITE are lower bounds from the payload copy only.

What stays cycle-accurate: copy-protected and nibble-timed Disk II reads, IWM soft-switch loops, video scanner timing, speaker toggle timing, and 6551 baud timing. Those paths stay on the device models.

**Service authorization.** An ungranted service is refused. An enabled `VMCALL` returns carry set with the capability-denied code and has no side effects. A mandatory trap handler such as `$Cn80` and `$Cn83` stays installed, because those bytes are `STP` in [`BlockFirmwareImage.cs`](../../src/BadMango.Emulator.Devices/BlockFirmwareImage.cs).

**Acceleration opt-out.** Withholding a grant applies only to fast paths that replace a guest routine that exists in guest code: RWTS, MLI READ and WRITE, the monitor scroll and clear, and memory move and fill. With the grant withheld, the trap is not installed and the guest routine runs instruction by instruction. Copy-protected media stays on the nibble path, because the RWTS trap falls through when no sector image is mounted.

**Decision.** The ranked fast-path list is the table above. Cycle-accurate nibble, IWM, video, speaker, and 6551 timing stay inside the partition. An ungranted service is refused. A mandatory `$Cn80` and `$Cn83` trap stays installed. Acceleration opt-out withholds a grant only for a fast path that replaces a guest routine that exists in guest code.

## 6. Follow-up stories

These stories are the implementation that follows. They are sized M and listed in dependency order. This task does not file them.

1. **M.** Add the host service catalog interfaces for block storage, including `ReadSector` and `WriteSector`, clock, serial, files, display, audio, input, memory, and capabilities.
2. **M.** Record each partition's trap and `VMCALL` grants as firmware policy, and enforce those grants on the C# fast path.
3. **M.** Route the existing block, `DATETIME`, PocketWatch, and PocketSerial traps through the catalog on the Direct path.
4. **M.** Route disk mount, presentation, audio, and input host-session calls through the same catalog.
5. **M.** Add the text-scroll fast path, with capability opt-out.
6. **M.** Add the 16-sector read fast path for sector images, and keep the nibble path for copy-protected media.
7. **M.** Add the hi-res clear fast path, with capability opt-out.
8. **M.** Add the MLI READ and WRITE fast paths, with capability opt-out.
9. **M.** Add the text-clear, memory-move, and memory-fill fast paths, with capability opt-out.
10. **M.** Bind `VMCALL` selectors to the catalog after [#870](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/870) assigns the selector bytes.

**Decision.** The follow-up stories are the ten M-sized items above, in that dependency order, and they stay unfiled in this task.
