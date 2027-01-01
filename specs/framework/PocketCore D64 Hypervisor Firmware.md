# PocketCore D64 Hypervisor Firmware

This document is the normative firmware design of the PocketCore D64 hypervisor. It is the design deliverable of [#1165](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1165) and applies [`PocketCore D64 Host Architecture.md`](PocketCore%20D64%20Host%20Architecture.md), [`PocketCore D64 Instruction Set.md`](PocketCore%20D64%20Instruction%20Set.md) and [`Host Services Boundary.md`](Host%20Services%20Boundary.md).

The firmware is D64-native. Milestone 1 boots it in D64 mode at `Hypervisor` privilege. The firmware is never a trap target and reaches the C# host only through `HVCALL`. The firmware never modifies its own code. `KCALL` and `COP` are guest system calls inside the partition and never reach the firmware or the host.

This spec fixes the contracts that later stories build on. It leaves detailed design to the stories that own it:

- [#1166](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1166) owns the runtime layers above the host and the debugger console contract.
- [#1167](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1167) owns the detailed threading and crash-isolation design.
- [#1168](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1168) owns shared host devices and save states.
- [#1197](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1197) owns firmware-native handlers, firmware reload and trap-check removal.
- [#1207](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1207) owns the per-partition `Kernel` layer.
- [#1203](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1203) owns `KCALL` encoding and the general-purpose instruction set.
- [#1204](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1204) owns D16 and D8 as members of the D family.
- [#1196](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1196) owns the decoded-instruction cache.

Where a later story owns the detail, this spec states the contract that story must satisfy and names the story.

Future deliverables named here, and not yet in the repository, are:

- `src/BadMango.Emulator.Devices/Resources/d64-hypervisor.fw` — the committed hypervisor firmware image.
- `firmware/d64-hypervisor/` — the firmware source assembled into that image.
- The minimal firmware assembler produced by [#1164](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1164).
- The firmware image pack step named in section 3.

## Sources

- [`specs/framework/PocketCore D64 Host Architecture.md`](PocketCore%20D64%20Host%20Architecture.md) §1, §2, §3, §4, §5, §6, §7, §8, §11, §15, §16
- [`specs/framework/PocketCore D64 Instruction Set.md`](PocketCore%20D64%20Instruction%20Set.md) decoding mode, §3, §3.1, §4, §5, §6, §7
- [`specs/framework/Host Services Boundary.md`](Host%20Services%20Boundary.md) §3, §4
- [`src/BadMango.Emulator.Host.Contracts/MachineId.cs`](../../src/BadMango.Emulator.Host.Contracts/MachineId.cs)
- [`src/BadMango.Emulator.Core/Signaling/SignalLine.cs`](../../src/BadMango.Emulator.Core/Signaling/SignalLine.cs)
- [#1157](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1157) decisions 9, 10 and 12–18
- [#1162](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1162), [#1189](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1189)
- Later work: [#1171](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1171), [#1172](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1172), [#1166](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1166), [#1167](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1167), [#1168](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1168), [#1196](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1196), [#1197](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1197), [#1203](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1203), [#1204](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1204), [#1207](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1207)

## Applied contracts

These facts are inputs. This spec does not revise them.

- Host-architecture §11 fixes the firmware region `0x00000000`–`0x000FFFFF` and its four ranges, the image path, the source path, the 64-byte header with magic `PCD64FW1`, initial mode `D64`, load address `0x00001000`, and the rule that a missing, corrupt or non-booting image is reported, starts no partitions and leaves the host usable.
- Instruction-set `MODE` values are 0 D64, 1 D32, 2 65C02, 3 65816 and 4 WDC 65832. At `Hypervisor` the decoding mode is always D64.
- `HVCALL` takes the service in `R0` and the operation in `R1`. Services 1–9 are the catalog. Services 10–12 are firmware-only. Partition indices start at 1. `SP` is `R15`.
- Host vector table entries, in order: Reset, IRQ, NMI, Exit, Fault, Privilege, Timer, HostService. `VBAR` is 4 KB aligned.
- Guest entry and exit, `ENTERG`, `RETX`, `IRET`, firmware vector entry and the event context are instruction-set §3. The eight exit reasons are host-architecture §4.
- One host thread runs each running partition. Firmware exits run on that thread. One firmware timer thread runs on the root timebase. Shared hypervisor state uses one hypervisor lock (host-architecture §7).
- After Milestone 1, architectural page tables occupy `0x00100000`–`0x080FFFFF` (host-architecture §5).

All multibyte fields in this spec are little-endian. Reserved fields are written as zero. A reader that finds a nonzero reserved field treats the record as `BadArgument`.

## 1. Boot and reset

The C# runtime loads the firmware image as section 3 specifies, then sets the host processor before the first firmware instruction:

| State | Value |
| --- | --- |
| Decoding mode | D64, because privilege is `Hypervisor` |
| Stored `MODE` | 0 |
| Privilege | `Hypervisor` (`SR` bits 1:0 = 2) |
| `VBAR` | `0x00000000` |
| `SP` (`R15`) | `0x000C0000` |
| `P` | `I` set; other defined flags clear |
| `R0`–`R14` | 0 |
| `PTBR` | 0 |
| `ASID` | 0 |
| `FAR` | 0 |
| `FSC` | 0 |
| `PC` | The 64-bit Reset entry at `VBAR` + 0 |

Reset loads `PC` from the Reset vector entry and does not push a frame (instruction-set §3). The C# runtime copies the first 64 bytes of the payload to `0x00000000` before that load, so the Reset entry is present.

The host vector table occupies `0x00000000`–`0x0000003F`. Each entry is a 64-bit firmware address. The payload begins with those eight entries, and the loader copies them to `VBAR`. The live table and the payload copy hold the same eight addresses after load.

| Index | Entry | Address | Handler |
| --- | --- | --- | --- |
| 0 | Reset | `VBAR` + 0 | Boot entry. The address is even and lies in `0x00001040`–`0x0007FFFF`. |
| 1 | IRQ | `VBAR` + 8 | Unexpected-vector handler. Milestone 1 raises no firmware IRQ. |
| 2 | NMI | `VBAR` + 16 | Unexpected-vector handler. Milestone 1 raises no firmware NMI. |
| 3 | Exit | `VBAR` + 24 | Exit dispatcher in section 6. |
| 4 | Fault | `VBAR` + 32 | Firmware Fault handler in section 9. |
| 5 | Privilege | `VBAR` + 40 | Unexpected-vector handler. A partition `PrivilegeViolation` enters through Exit. |
| 6 | Timer | `VBAR` + 48 | Timer handler in section 5. |
| 7 | HostService | `VBAR` + 56 | Host-request handler in section 5. |

The unexpected-vector handler reads `ReadEvent`, treats the entry as a firmware fault with `FSC` = 6, and follows section 9.

Boot runs on the firmware timer thread. That thread is the one additional host thread in host-architecture §7. No partition exists during boot, so no partition thread runs firmware boot.

The boot sequence, in order:

1. Check the header copy at `0x00000040`. The firmware reads magic, format version, initial mode and load address. A mismatch takes the Fault vector with `FSC` = 1 and `FAR` equal to the header-copy address.
2. Confirm `SP` is `0x000C0000`. Boot writes `SP` with a general-register instruction if the runtime value differs.
3. Write `VBAR` to `0x00000000` if the stored value differs. The live vector table is already filled by the loader.
4. Zero the partition-table header and every partition-table entry. Then write header version 1, live count 0, and lowest free index 1.
5. Zero timer state. No timer is armed.
6. Call service 12 operation 5 `QueryCatalog`. A failure takes the Fault vector with `FSC` = 1.
7. Write the ready flag at `0x00000080` to 1.
8. Call service 12 operation 0 `ReportReady`.
9. Execute `HALT`.

`ReportReady` is the host handshake. The ready flag is firmware-memory state. The host treats the firmware as ready only when `ReportReady` returns success. The host does not poll the ready flag. After a successful `ReportReady`, the flag stays 1 so diagnosis can read it. A boot that writes the flag and then faults before `ReportReady` is not ready.

The boot bound is 1,000,000,000 root ticks, one second of root time, measured from the Reset vector load. When `ReportReady` has not succeeded inside that bound, the host reports a non-booting image, starts no partitions, stops the boot thread, and leaves the process usable. A late `ReportReady` after the bound is ignored.

**Decision.** Boot starts in D64 mode at `Hypervisor` with `VBAR` = `0x00000000`, `SP` = `0x000C0000` and `PC` loaded from the Reset entry. Boot writes partition-table header version 1 and queries the catalog with service 12 `QueryCatalog`. The timer thread runs the boot sequence, `ReportReady` must succeed within 1,000,000,000 root ticks, and a missed bound is a reported boot failure that starts no partitions.

## 2. Firmware memory

Every item below lies inside its host-architecture §11 range. No two items overlap. The firmware stack is full descending and grows down from the 8-byte-aligned top `0x000C0000`. `SP` starts at that top. A push that would move `SP` below `0x000B1000` is a firmware fault with `FSC` = 7. That fault does not push on the overflowed stack. The core sets `SP` to the emergency fault-stack top `0x000B1000` and then enters the Fault vector, which pushes on the emergency stack. If the emergency stack itself cannot accept those pushes, the runtime contains the fault without a further vector entry, records `FSC` = 7, and marks the host failed.

The code range is write-protected after load, including against the firmware. A store into `0x00001000`–`0x0007FFFF` raises the Fault vector with `FSC` = 1. In Milestone 1, a firmware access outside `0x00000000`–`0x000FFFFF` also raises that fault. After Milestone 1, firmware may read and write the architectural page-table region `0x00100000`–`0x080FFFFF` and the rest of the hypervisor allotment `0x00000000`–`0x1FFFFFFFF`. Partitions still cannot see those regions.

### Range `0x00000000`–`0x00000FFF`

| Item | Address range |
| --- | --- |
| Host vector table | `0x00000000`–`0x0000003F` |
| Header copy | `0x00000040`–`0x0000007F` |
| Ready flag | `0x00000080`–`0x00000087` |
| Boot scratch | `0x00000088`–`0x00000FFF` |

The ready flag is an 8-byte little-endian integer. Value 0 means not ready. Value 1 means the firmware has finished boot setup. Section 1 states how the flag relates to `ReportReady`.

Boot scratch holds the create-record scratch at `0x00000088`–`0x00000107`, the `HVCALL` copy buffer at `0x00000108`–`0x00000507`, the fault scratch at `0x00000508`–`0x00000517`, the host-request record at `0x00000518`–`0x00000557`, and the profile-name scratch at `0x00000558`–`0x00000657`. The rest of boot scratch, `0x00000658`–`0x00000FFF`, stays zero after boot and is reserved.

### Range `0x00001000`–`0x0007FFFF`

| Item | Address range |
| --- | --- |
| Vector-table image | `0x00001000`–`0x0000103F` |
| Firmware code and read-only data | `0x00001040`–`0x0007FFFF` |

The vector-table image is the first 64 payload bytes. The loader copies it to the host vector table. Firmware code begins at `0x00001040`. The maximum payload length is 520,192 bytes (`0x7F000`).

### Range `0x00080000`–`0x000BFFFF`

| Item | Address range |
| --- | --- |
| Exit-frame slot 0, timer thread | `0x00080000`–`0x0008030F` |
| Exit-frame slot `n`, partition index `n` | `0x00080000` + `n` × `0x310` for `n` = 1..16 |
| Exit-frame slot 16 | `0x00083100`–`0x0008340F` |
| Timer state | `0x00083410`–`0x0008350F` |
| Reserved | `0x00083510`–`0x000AFFFF` |
| Emergency fault stack | `0x000B0000`–`0x000B0FFF` |
| Firmware stack | `0x000B1000`–`0x000BFFFF` |

Each exit-frame slot is 784 bytes. The exit-frame record occupies the first 780 bytes of the slot. The last 4 bytes of the slot are reserved and stay zero. Slot 0 belongs to the timer thread. Slot `n` belongs to partition index `n`.

Timer state holds 16 timer slots of 16 bytes. Slot `i` occupies `0x00083410` + `i` × 16 for `i` = 0..15.

| Offset | Width | Field |
| --- | --- | --- |
| 0 | 2 | Timer id. Slot `i` stores id `i` + 1. Id 0 is never a timer. |
| 2 | 1 | Armed: 0 idle, 1 armed. |
| 3 | 1 | Delivery: 0 none, 1 virtual IRQ, 2 virtual NMI, 3 host notice. |
| 4 | 2 | Partition index. 0 when delivery is a host notice with no partition. |
| 6 | 2 | Reserved. |
| 8 | 8 | Root-time deadline. |

### Range `0x000C0000`–`0x000FFFFF`

| Item | Address range |
| --- | --- |
| Partition-table header | `0x000C0000`–`0x000C000F` |
| Partition-table entries | `0x000C0010`–`0x000C100F` |
| Reserved | `0x000C1010`–`0x000C1FFF` |
| Trap-policy records | `0x000C2000`–`0x000C607F` |
| Reserved | `0x000C6080`–`0x000C60FF` |
| Milestone 1 map records | `0x000C6100`–`0x000C71FF` |
| Guest-state scratch slots | `0x000C7200`–`0x000C9FFF` |
| Reserved | `0x000CA000`–`0x000FFFFF` |

Partition-table entry `n` occupies `0x000C0010` + (`n` − 1) × 256 for `n` = 1..16. Each entry is 256 bytes.

Trap-policy record `n` occupies `0x000C2000` + (`n` − 1) × 1032 for `n` = 1..16. Each record is 1,032 bytes.

Milestone 1 map record `n` occupies `0x000C6100` + (`n` − 1) × 272 for `n` = 1..16. Each record is 272 bytes and holds a 16-entry 16-bit map.

Guest-state scratch slot `n` occupies `0x000C7200` + (`n` − 1) × 736 for `n` = 1..16. Each slot is 736 bytes. The guest-state record occupies the first 728 bytes.

The maximum live partition count is 16. `Create` returns `Busy` when 16 entries are live.

After Milestone 1, the four firmware ranges stay fixed. Architectural page tables occupy `0x00100000`–`0x080FFFFF` and do not enter the firmware region. Milestone 1 map records stay in `0x000C6100`–`0x000C71FF`. A 24-bit, 32-bit or 64-bit map uses the architectural table region. The firmware region load address `0x00001000` stays the code start.

**Decision.** Firmware memory is the item map above. The ready flag records boot setup, and `ReportReady` is the host handshake. A stack overflow switches to the emergency fault stack before Fault entry. Milestone 1 firmware accesses stay inside `0x00000000`–`0x000FFFFF`. After Milestone 1, firmware may access the hypervisor allotment, including the architectural page tables. The four §11 ranges stay fixed after Milestone 1.

## 3. Firmware image

The image is a 64-byte header followed by the raw payload. The header layout is:

| Offset | Width | Field | Value |
| --- | --- | --- | --- |
| 0 | 8 | Magic | ASCII `PCD64FW1` |
| 8 | 2 | Format version | 1 |
| 10 | 2 | Header size | 64 |
| 12 | 1 | Initial mode | 0 (`D64`) |
| 13 | 1 | Reserved | 0 |
| 14 | 2 | Flags | 0 |
| 16 | 8 | Load address | `0x00001000` |
| 24 | 4 | Payload length | Byte count of the payload |
| 28 | 4 | Payload CRC-32 | CRC-32 of the payload |
| 32 | 32 | Reserved | 0 |

The CRC-32 variant is CRC-32/ISO-HDLC: reflected polynomial `0xEDB88320`, initial value `0xFFFFFFFF`, final xor `0xFFFFFFFF`, computed over the payload only. The check value of ASCII `123456789` is `0xCBF43926`.

The #1164 assembler writes the raw payload. The firmware image pack step reads that payload, writes the 64-byte header, computes the CRC-32, and writes `src/BadMango.Emulator.Devices/Resources/d64-hypervisor.fw`. #1171 implements the pack step. The same source produces byte-identical payload and image bytes. CI rebuilds the payload, packs the image, and fails when the committed `.fw` bytes differ.

The loader checks, in order:

| Order | Check | Reported failure |
| --- | --- | --- |
| 1 | The embedded image exists and can be read. | Missing image. |
| 2 | The file is at least 64 bytes and bytes 0–7 equal `PCD64FW1`. | Bad magic. |
| 3 | Format version is 1 and header size is 64. | Unsupported version. |
| 4 | Initial mode is 0. | Initial mode other than `D64`. |
| 5 | Header bytes 13, 14–15 and 32–63 are zero. | Reserved header bytes. |
| 6 | Load address is `0x00001000`. | Load address other than `0x00001000`. |
| 7 | Payload length equals the file length minus 64, is at least 64, and is at most 520,192. | Payload length that does not match the file or does not fit the code range. |
| 8 | The payload CRC-32 matches the header. | CRC mismatch. |
| 9 | `ReportReady` succeeds within the boot bound in section 1. | No `ReportReady` within the boot bound. |

Format version 1 requires header bytes 13 (reserved), 14–15 (flags) and 32–63 (reserved) to be zero. The versioning design in [#1247](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1247) will define any future use of these bytes.

A Reset entry that is odd, or that lies outside `0x00001040`–`0x0007FFFF`, is a non-booting image. The loader reports that failure after check 8 and before starting the boot thread. Every failure in this section starts no partitions and leaves the host usable.

**Decision.** The image header is the 64-byte table above, format version 1, CRC-32/ISO-HDLC over the payload. The pack step prepends that header after the #1164 assembler writes the payload. The loader applies the nine checks in order and reports the named failure.

## 4. Partition table and records

The firmware owns the partition table in firmware memory. The C# runtime holds the matching `Machine`, bus, devices and thread. `MachineId` is the opaque 32-character lowercase hex string from `MachineId.New()`.

### Partition-table header

| Offset | Width | Field |
| --- | --- | --- |
| 0 | 2 | Version = 1 |
| 2 | 2 | Live entry count |
| 4 | 2 | Lowest free partition index, or 0 when the table is full |
| 6 | 2 | Reserved |
| 8 | 8 | Reserved |

### Partition-table entry

Each live entry is 256 bytes.

| Offset | Width | Field |
| --- | --- | --- |
| 0 | 2 | Partition index |
| 2 | 1 | Guest `MODE` |
| 3 | 1 | Power state: 0 `Off`, 1 `On`, 2 `ShuttingDown` |
| 4 | 1 | Run state: 0 `Created`, 1 `Running`, 2 `Paused`, 3 `Stopped`, 4 `Faulted`, 5 `Destroyed` |
| 5 | 1 | Trap checking: 0 off, 1 on |
| 6 | 2 | Reserved |
| 8 | 32 | `MachineId` ASCII bytes |
| 40 | 8 | Grant mask |
| 48 | 8 | Firmware address of the trap-policy record |
| 56 | 8 | Firmware address of the map record |
| 64 | 8 | Firmware address of the guest-state scratch slot |
| 72 | 8 | Firmware address of the exit-frame slot |
| 80 | 2 | Device-attachment count |
| 82 | 2 | Reserved |
| 84 | 128 | Sixteen attachment slots of 8 bytes |
| 212 | 44 | Reserved |

An attachment slot is:

| Offset | Width | Field |
| --- | --- | --- |
| 0 | 1 | Slot number |
| 1 | 1 | Unit |
| 2 | 1 | Window: 0 passthrough, 1 virtualized |
| 3 | 1 | Reserved |
| 4 | 4 | Device kind id |

Unused attachment slots are zero. Milestone 1 Pocket2e attachments are passthrough (host-architecture §8).

Power states and run states are the host-architecture §2 names. A destroyed entry is zeroed. `Create` assigns the lowest free index in 1–16. Index 0 is never stored. The next-index field is the lowest free index, or 0 when the table is full.

### Guest-state record

The guest-state record is 728 bytes. It covers every current guest mode's register file, the guest privilege and the guest's current mode. `R15` is stored as `SP`.

| Offset | Width | Field |
| --- | --- | --- |
| 0 | 2 | Version = 1 |
| 2 | 1 | Guest `MODE` |
| 3 | 1 | Guest privilege: 0 `User`, 1 `Kernel` |
| 4 | 4 | Reserved |
| 8 | 8 | `PC`. D64 and D32 store the 64-bit `PC`. 65xx modes store the guest `PC` zero-extended. |
| 16 | 8 | `SP`. D64 and D32 store `R15`. 65xx modes store 0 here and use the 65xx `S` field. |
| 24 | 2 | D64 `P` |
| 26 | 2 | `SR` |
| 28 | 4 | Reserved |
| 32 | 120 | `R0`–`R14`, 8 bytes each |
| 152 | 8 | `PTBR` |
| 160 | 2 | `ASID` |
| 162 | 2 | Reserved |
| 164 | 8 | Partition `VBAR` |
| 172 | 8 | `FAR` |
| 180 | 8 | `FSC` |
| 188 | 4 | 65xx `A`, zero-extended |
| 192 | 4 | 65xx `X`, zero-extended |
| 196 | 4 | 65xx `Y`, zero-extended |
| 200 | 2 | 65816 `D` |
| 202 | 2 | 65xx `S` |
| 204 | 2 | 65xx `P` |
| 206 | 1 | 65816 `E` |
| 207 | 1 | `DBR` |
| 208 | 1 | `PBR` |
| 209 | 1 | WDC 65832 `E8` |
| 210 | 1 | WDC 65832 `E16` |
| 211 | 1 | WDC 65832 interrupted-frame count, 0–16 |
| 212 | 4 | Reserved |
| 216 | 512 | Sixteen WDC 65832 interrupted-frame slots of 32 bytes |

A 65C02 record uses `A`, `X`, `Y`, `S`, 65xx `P` and 65xx `PC`. A 65816 record adds `D`, `E`, `DBR` and `PBR`. A WDC 65832 record adds `E8`, `E16`, the 32-bit `A`/`X`/`Y` fields and the interrupted-frame slots. A D64 or D32 record uses `R0`–`R14`, `SP`, D64 `P`, `SR`, `PTBR`, `ASID`, partition `VBAR`, `FAR`, `FSC` and `PC`. Fields that the current mode does not use are zero. `WriteGuestState` rejects a privilege other than `User` and other than `Kernel` (instruction-set §3).

Each WDC 65832 interrupted-frame slot is:

| Offset | Width | Field |
| --- | --- | --- |
| 0 | 2 | Stack pointer at interrupt entry |
| 2 | 2 | Return `PC` |
| 4 | 1 | `PBR` |
| 5 | 1 | `E8` |
| 6 | 2 | 65xx `P` |
| 8 | 2 | `A` bits 16–31 |
| 10 | 2 | Reserved |
| 12 | 4 | `X` |
| 16 | 4 | `Y` |
| 20 | 12 | Reserved |

#1158 owns the WDC 65832 restore rule. This record is the storage of the sixteen frames host-architecture §3 requires.

### Exit-frame record

The exit-frame record is 780 bytes. Reason values are:

| Value | Reason |
| --- | --- |
| 0 | `PrivilegeViolation` |
| 1 | `MmuFault` |
| 2 | `FirmwareIntercept` |
| 3 | `VirtualInterrupt` |
| 4 | `GuestHalt` |
| 5 | `PartitionFault` |
| 6 | `DebugBreak` |
| 7 | `HostRequest` |

| Offset | Width | Field |
| --- | --- | --- |
| 0 | 2 | Version = 1 |
| 2 | 2 | Exit reason |
| 4 | 2 | Partition index |
| 6 | 1 | Guest `MODE` |
| 7 | 1 | Guest privilege |
| 8 | 8 | Faulting address |
| 16 | 8 | Faulting `PC` |
| 24 | 8 | Following instruction `PC` |
| 32 | 8 | Cycle stamp |
| 40 | 8 | Attempted operation |
| 48 | 2 | Interrupt-mask state: guest `P` at exit |
| 50 | 2 | Reserved |
| 52 | 728 | Guest-state record saved at exit |

The attempted-operation field holds the first eight bytes of the faulting instruction, little-endian, zero-padded. For `HostRequest`, the field holds the request code: 0 `Create`, 1 `Start`, 2 `Pause`, 3 `Reset`, 4 `Stop`, 5 `Destroy`, 6 `Resume`, 7 `PowerOn`, 8 `PowerOff`, 9 `ShutDown`. For `VirtualInterrupt`, bits 7:0 hold the signal number 0 IRQ, 1 NMI or 2 RESET, and bit 8 holds 1 when the runtime asserted the line and 0 when the runtime withdrew it. The C# runtime writes those bits when it writes the exit frame. The handler reads bit 8 as the `SetSignal` `R4` value. For `FirmwareIntercept`, bits 31:0 hold the intercept key, bits 39:32 hold the intercept kind (0 trap address, 1 `VMCALL` selector, 2 catalog service), bits 47:40 hold the return method, and bits 63:48 hold the redirect address. Return method 0 resumes at the following `PC`. Return method 1 is `TrapReturnMethod.Rts`. Return method 2 is `TrapReturnMethod.Rti`. Return method 3 is `TrapReturnMethod.None` with a redirect address. The C# runtime copies the trap result's return method and redirect address into those bits when a call trap takes a full exit.

The saved guest-state record is the register file host-architecture §1 and §4 require. `ReadExitFrame` copies this record. `ReadGuestState` copies the live guest-state record, which the C# core also updates on exit.

### Create record

The create record is 128 bytes. Service 11 `Create` reads it from a firmware address.

| Offset | Width | Field |
| --- | --- | --- |
| 0 | 2 | Version = 1 |
| 2 | 1 | Guest `MODE` |
| 3 | 1 | Start paused: 0 start on power-on, 1 leave `Paused` |
| 4 | 1 | Trap checking: 0 off, 1 on |
| 5 | 1 | Privilege-violation policy: 0 recoverable, 1 fatal |
| 6 | 2 | Reserved |
| 8 | 8 | Initial grant mask |
| 16 | 8 | Firmware address of the UTF-8 profile name |
| 24 | 2 | Profile-name length |
| 26 | 2 | Reserved |
| 28 | 100 | Reserved |

The profile name is the machine-profile `name` field. Milestone 1 Pocket2e uses a 65C02 profile, `MODE` 2, trap checking 1, privilege-violation policy 1, and the grants that profile's devices require. `Create` returns `BadArgument` when `MODE` is outside 0–4.

### Policy record

The policy record is 1,032 bytes. Service 11 `SetTrapPolicy` reads it. The length argument equals 1,032.

| Offset | Width | Field |
| --- | --- | --- |
| 0 | 2 | Version = 1 |
| 2 | 1 | Trap checking: 0 off, 1 on |
| 3 | 1 | Privilege-violation policy: 0 recoverable, 1 fatal |
| 4 | 1 | Default path: 0 Direct, 1 full exit |
| 5 | 1 | Reserved |
| 6 | 2 | Entry count, 0–64 |
| 8 | 1,024 | Sixty-four policy entries of 16 bytes |

A policy entry is:

| Offset | Width | Field |
| --- | --- | --- |
| 0 | 1 | Kind: 0 trap address, 1 `VMCALL` selector, 2 catalog service |
| 1 | 1 | Path: 0 Direct, 1 full exit |
| 2 | 2 | Reserved |
| 4 | 4 | Key: trap address, selector, or service id |
| 8 | 4 | Operation id for kind 2; otherwise 0 |
| 12 | 4 | Reserved |

Unused entries are zero. Trap checking 0 means the partition runs with trap checking compiled out (#1197). Milestone 1 Pocket2e uses trap checking 1, default path Direct, and no full-exit entries, so its current traps stay on the C# fast path (host-architecture §15). A policy entry never names `KCALL` or `COP`. Those instructions stay inside the partition.

### Milestone 1 map record

The map record is 272 bytes.

| Offset | Width | Field |
| --- | --- | --- |
| 0 | 2 | Version = 1 |
| 2 | 2 | Entry count, 0–16 |
| 4 | 2 | Partition index |
| 6 | 2 | Reserved |
| 8 | 256 | Sixteen map entries of 16 bytes |
| 264 | 8 | Reserved |

A map entry is:

| Offset | Width | Field |
| --- | --- | --- |
| 0 | 4 | Guest page |
| 4 | 4 | Host physical page |
| 8 | 4 | Permission bits: bit 0 read, bit 1 write, bit 2 execute, bit 3 user |
| 12 | 4 | Reserved |

Milestone 1 Pocket2e uses 16 entries and identity host pages. `Map` and `Unmap` update this record and the partition `MainBus` table.

**Decision.** The partition table, guest-state record, exit-frame record, create record, policy record and Milestone 1 map record use the byte layouts above. Reserved fields are zero. The policy record expresses trap checking turned off.

## 5. Scheduling

The firmware does not run a time-sliced scheduler. Each running partition has its own host thread. Guest cycles advance that partition's clock. The C# runtime synchronizes 10,000-cycle quanta on the partition thread (host-architecture §7). A quantum is not an exit.

Firmware code runs on these threads:

| Event | Thread |
| --- | --- |
| Boot, then `HALT` | Firmware timer thread |
| Timer vector | Firmware timer thread |
| HostService vector | Firmware timer thread |
| Exit vector | The partition thread that exited |
| Fault, IRQ, NMI, Privilege on the timer thread | Firmware timer thread |
| Fault on a partition thread | That partition thread |

The hypervisor lock serializes firmware execution that uses the shared firmware stack and the shared partition table. A thread takes the lock before it runs a firmware handler and releases it after `IRET` or `RETX`. The lock is never taken on the 65C02 hot path. #1167 owns lock order, posted work and thread start, pause, stop and reset. This section is the contract that design satisfies: one stack, one lock, exits on the partition thread, timers and host-service wakes on the timer thread.

A host request reaches the firmware in one of two ways:

- When the target partition is `Running`, the C# runtime delivers `HostRequest` at the next instruction boundary. The partition exits. Firmware runs the HostRequest handler on that partition thread.
- When no target partition is running, including `Create`, the C# runtime wakes halted firmware through the HostService vector on the timer thread.

The HostService handler calls `ReadEvent`. Partition index 0 means the request is not bound to a live running partition. Before the wake, the C# runtime writes the host-request record at `0x00000518`. The handler reads that record, applies the request with the service 11 operation in section 6, and returns with `IRET`.

The host-request record is 64 bytes:

| Offset | Width | Field |
| --- | --- | --- |
| 0 | 2 | Version = 1 |
| 2 | 2 | Request code, the same values as the `HostRequest` attempted-operation field |
| 4 | 2 | Target partition index. 0 only for `Create`. |
| 6 | 2 | Reserved |
| 8 | 8 | Firmware address of the create record. `0x00000088` for `Create`; otherwise 0. |
| 16 | 8 | Firmware address of the UTF-8 profile name. `0x00000558` for `Create`; otherwise 0. |
| 24 | 2 | Profile-name length. 0 when the request is not `Create`. |
| 26 | 2 | Reserved |
| 28 | 36 | Reserved |

For `Create`, the runtime writes the create record at `0x00000088`, writes the profile-name bytes at `0x00000558`, and fills the host-request record before the HostService wake. For every other unbound request, the runtime writes the request code and the target partition index. The handler uses the target index from this record when `ReadEvent` returns partition index 0.

Firmware timers are armed with service 12 `ArmTimer` and cancelled with `CancelTimer`. The timer id is 1–16 and names the timer-state slot. The deadline is a root-time value from `ReadRootTime`. When the deadline arrives, the timer thread enters the Timer vector. The Timer handler calls `ReadEvent`, reads the matching timer slot, and delivers the result as a virtual interrupt or a host notice. Virtual delivery uses section 8. Delivery 3 calls service 12 `ReportTimerNotice` with the timer id, the slot's partition index, and notice code 3. A timer does not force a quantum exit. After delivery the handler marks the slot idle and returns with `IRET`. If firmware is halted, `IRET` continues at the instruction after `HALT`, and boot's idle path executes `HALT` again.

**Decision.** Firmware runs on the partition thread for exits and on the timer thread for boot, timers and unbound host requests. The host-request record carries the request code, target index, create record and profile name. The hypervisor lock serializes the shared stack and table. The firmware has no time-sliced scheduler. #1167 owns the detailed threading design.

## 6. Exit handling

Every exit writes the partition exit-frame slot, restores firmware state with `MODE` = 0 at `Hypervisor`, and enters the Exit vector on the partition thread. The Exit dispatcher calls `ReadEvent`, reads the exit frame with service 10 `ReadExitFrame` into that partition's slot, and branches to one handler. Each handler ends with `RETX` or `IRET` as instruction-set §3 requires.

### `PrivilegeViolation`

The handler reads partition index, guest `MODE`, privilege, faulting `PC`, following `PC`, attempted operation, cycle stamp and interrupt-mask state. It records the violation on the partition-table entry and calls service 11 `ReportNotice`.

The policy record selects the result. When privilege-violation policy is 0, the handler writes the following `PC` with service 10 `WriteGuestState` and resumes with `RETX`. The guest-visible fault is that the faulting instruction does not execute and execution continues at the following `PC`. A 65C02, 65816 or WDC 65832 guest has no privilege vector, so that skip is the guest-visible effect. A D32 recoverable fault uses the guest-visible delivery #1163 defines, and this handler resumes only after that delivery is arranged. A D64 `User` or `Kernel` recoverable fault uses the same skip. When privilege-violation policy is 1, the handler calls service 11 `Stop`, leaves the partition `Stopped`, and returns with `IRET`.

Milestone 1 Pocket2e uses policy 1. Pocket2e software has no hypervisor instruction, so this default does not change Pocket2e execution.

### `MmuFault`

The handler reads the faulting address, faulting `PC` and cycle stamp. It calls `ReportNotice`. Milestone 1 Pocket2e translation does not raise `MmuFault` for ordinary open-bus access. A non-canonical address or a failed translation calls service 11 `Fault`, which sets the partition `Faulted` and stores the fault record. The handler then returns with `IRET`. The handler does not resume the partition.

### `FirmwareIntercept`

The handler reads the intercept kind, key, return method and redirect address. It performs the intercept with catalog services 1–9 as the intercept requires, using the partition index from `ReadEvent`. Device models stay C# objects on the partition (host-architecture §15). When the intercept completes, the handler applies the return method and resumes with `RETX`. Return method 0 writes the following `PC`. Return method 1 performs the 65xx `RTS` return: it reads the guest stack with service 10 `Read`, writes the return `PC` plus 1, and matches `BlockDeviceRuntime.HandleProdos` and `Cpu65C02` `TrapReturnMethod.Rts`. Return method 2 performs the 65xx `RTI` return: it pulls guest `P`, then the return `PC`. Return method 3 writes the redirect address as `PC`. An instruction-shaped `VMCALL` or catalog-service intercept uses return method 0. When the intercept fails, the handler calls service 11 `Fault` and returns with `IRET`.

Milestone 1 Pocket2e policy takes no `FirmwareIntercept` exit. `KCALL` and `COP` never produce this exit.

### `VirtualInterrupt`

The handler reads the signal number and asserted bit from the attempted-operation field. It calls service 11 `SetSignal` with `R4` equal to that asserted bit, then resumes with `RETX` at the saved faulting `PC` so the guest samples the line. The handler uses no catalog service other than `SetSignal` and the exit-frame read.

### `GuestHalt`

The handler reads the faulting `PC`. Guest `STP`, and `WAI` with no wake source the firmware still owes, leave the partition `Stopped`. The handler calls service 11 `Stop` and returns with `IRET`. Resume from `Stopped` follows host-architecture §2.

### `PartitionFault`

The handler reads the faulting `PC`, faulting address and cycle stamp. The C# runtime has already placed the partition in `Faulted` and stored the fault record in host-architecture §2. The handler calls `ReportNotice` and returns with `IRET`. It does not resume the partition. A D64 guest invalid instruction uses this same handler (instruction-set §4).

### `DebugBreak`

The handler reads the faulting `PC`. It calls service 11 `Pause`, calls `ReportNotice`, and returns with `IRET`. The partition stays `Paused` with `PC` on the breaking instruction. #1166 owns the debugger console contract. This handler is the firmware observation of a debugger stop.

### `HostRequest`

The handler reads the request code and the target partition index. It applies one service 11 operation:

| Request | Operation | Arguments | Resulting state |
| --- | --- | --- | --- |
| `Create` | `Create` | `R2` = create-record address from the host-request record | Power `Off`, run state `Created` |
| `Start` | `Start` | `R2` = target index | Run state `Running` when the partition continues |
| `Pause` | `Pause` | `R2` = target index | Run state `Paused` |
| `Reset` | `Reset` | `R2` = target index | Host-architecture §2 reset result |
| `Stop` | `Stop` | `R2` = target index | Power `On`, run state `Stopped` |
| `Destroy` | `Destroy` | `R2` = target index | Run state `Destroyed` |
| `Resume` | `Resume` | `R2` = target index | Run state `Running` |
| `PowerOn` | `PowerOn` | `R2` = target index | Power `On`. Run state `Running`, or `Paused` when the partition was created start-paused. Allowed only from `Off`. |
| `PowerOff` | `PowerOff` | `R2` = target index | Power `Off`, run state `Created`. Epoch advances. |
| `ShutDown` | `ShutDown` | `R2` = target index | Power passes through `ShuttingDown`, then `Off`, run state `Created`. Epoch advances. |

`Start` and `Resume` write guest state and finish with `RETX` when the partition continues running. `Pause`, `Stop`, `Reset`, `Destroy`, `PowerOff` and `ShutDown` finish with `IRET` when the partition does not continue. `Create` is not delivered as a running-partition exit. `PowerOn` finishes with `RETX` when the resulting run state is `Running`, and with `IRET` when the resulting run state is `Paused`.

**Decision.** Each of the eight exit reasons has the one handler above. `PrivilegeViolation` follows the policy record: recoverable skip and `RETX`, or fatal `Stopped` and `IRET`. A full-exit call trap completes with the recorded RTS, RTI or redirect method. `MmuFault` and a failed intercept enter `Faulted` through service 11 `Fault`. Power requests use `PowerOn`, `PowerOff` and `ShutDown`.

## 7. Firmware-to-runtime interface

`HVCALL` is the only path from firmware to the C# runtime. Instruction-set §3.1 defines the argument registers, result registers, error codes and the service tables. This section maps each firmware need to that catalog. The firmware never receives a host pointer. Pointer arguments are firmware-region addresses.

| Firmware need | Service | Operation |
| --- | --- | --- |
| Partition memory read | 10 | `Read` |
| Partition memory write | 10 | `Write` |
| Partition map | 10 | `Map` |
| Partition unmap | 10 | `Unmap` |
| Guest state | 10 | `ReadGuestState`, `WriteGuestState` |
| Exit frames | 10 | `ReadExitFrame` |
| Partition control | 11 | `Create`, `Start`, `Pause`, `Reset`, `Stop`, `Destroy`, `Resume`, `Fault`, `PowerOn`, `PowerOff`, `ShutDown` |
| Trap policy | 11 | `SetTrapPolicy` |
| Grants | 11 | `SetGrants` |
| Signals | 11 | `SetSignal` |
| Notices | 11 | `ReportNotice` |
| Ready | 12 | `ReportReady` |
| Root time | 12 | `ReadRootTime` |
| Timers | 12 | `ArmTimer`, `CancelTimer` |
| Event context | 12 | `ReadEvent` |
| Catalog query at boot | 12 | `QueryCatalog` |
| Timer notice | 12 | `ReportTimerNotice` |
| Host failure | 12 | `ReportHostFailure` |

The firmware reaches C# device models through those catalog operations and through the partition's own device objects. I/O pages, soft switches, disk controllers and serial stay C# objects on the partition. The firmware does not reimplement them. A Milestone 1 Pocket2e access stays on the C# fast path unless policy requires `FirmwareIntercept`. When firmware must complete a catalog operation for a partition, it issues `HVCALL` with that partition index. Catalog services 1–9 run on the partition thread. Services 10–12 require `Hypervisor` privilege, need no catalog grant, and run on the calling firmware thread, including the firmware timer thread.

Guest `$42 $42` `VMCALL` stays the #870 encoding and resolves to services 1–9. Guest `VMCALL` cannot name services 10–12.

**Decision.** `HVCALL` is the only firmware-to-runtime path. Each firmware need maps to the service and operation in the table above. Catalog services 1–9 run on the partition thread. Services 10–12 run on the calling firmware thread, including the timer thread. C# device models stay on the partition and are reached through that catalog and the partition bus.

## 8. Virtual interrupts

Virtual IRQ, NMI and RESET are the partition's existing `SignalLine` values `IRQ`, `NMI` and `Reset`. Service 11 `SetSignal` uses signal 0 for IRQ, signal 1 for NMI and signal 2 for RESET. `R4` = 1 asserts the line. `R4` = 0 withdraws it. The C# runtime asserts the line on the partition thread.

A guest's interrupt masking is honored (host-architecture §6). The firmware does not inject an IRQ that the guest has masked. It leaves the virtual IRQ line asserted until the guest clears `I` or the firmware withdraws the line. NMI is not maskable. RESET is not maskable.

When the guest path can take the interrupt itself, delivery stays on the C# fast path and does not exit. The firmware takes `VirtualInterrupt` only when it must change a line, complete a delivery the guest path cannot see, or observe a host-requested reset.

Milestone 1 Pocket2e uses the existing 65C02 signal bus and the 65C02 vectors at `$FFFA`/`$FFFC`/`$FFFE`. The firmware raises a Pocket2e line only through `SetSignal`. Ordinary Pocket2e interrupt delivery stays on the current C# path.

A later D64 `User` or `Kernel` partition takes IRQ and NMI from its partition-local vector table. A later D32 partition uses the vector contract in #1163. Both still receive the line through `SetSignal`. The firmware does not write a guest vector table except through partition-memory `Write` when a later partition's create path installs that table.

A firmware timer that targets a partition delivers through this section. The Timer handler calls `SetSignal` for virtual IRQ or virtual NMI. Delivery 3 calls `ReportTimerNotice` and does not touch a guest line.

The firmware observes a line by reading the `VirtualInterrupt` exit frame. Bits 7:0 of the attempted-operation field are the signal number. Bit 8 is 1 when the line was asserted and 0 when it was withdrawn. Withdrawal is `SetSignal` with `R4` = 0.

**Decision.** The firmware raises, withdraws and observes virtual IRQ, NMI and RESET only through service 11 `SetSignal`, honors guest masking, and uses the same rule for Milestone 1 Pocket2e and for later D64 and D32 partitions. A `VirtualInterrupt` frame records the signal number and whether the line was asserted or withdrawn. A timer host notice uses `ReportTimerNotice`.

## 9. Faults

### Firmware faults

Only firmware at `Hypervisor` enters the host Fault vector. The Fault handler reads `FAR` and `FSC`, records them in boot scratch at `0x00000508`–`0x00000517`, and calls service 12 `ReportHostFailure` with `R2` = `FAR` and `R3` = `FSC`. That call is terminal: the runtime marks the host failed, pauses already-built partitions, and does not return to the Fault handler. The handler does not resume firmware execution.

The `FSC` values the firmware can see are:

| `FSC` | Name | Source |
| --- | --- | --- |
| 0 | No fault | Reset state |
| 1 | `FirmwareAddressFault` | Header-copy mismatch, boot catalog failure, non-canonical firmware address, a Milestone 1 access outside the firmware region, a later access outside the hypervisor allotment, or a store into the write-protected code range |
| 2 | `InvalidOpcode` | Instruction-set §6, including a failed `WRSYS` check |
| 3 | `UnalignedPc` | Odd firmware `PC` at fetch |
| 4 | `NoExitFrame` | `RETX` with no current exit frame |
| 5 | `BadPartition` | `ENTERG` or `INVTC` with a bad partition index |
| 6 | `UnexpectedVector` | IRQ, NMI or Privilege entry with no Milestone 1 source |
| 7 | `StackOverflow` | Firmware stack would grow below `0x000B1000` |

Instruction-set §4 and §6 name the faults for `FSC` 2, 4 and 5. This spec assigns `FSC` 1, 3, 6 and 7 to the firmware faults those sections name without a number, and to the address and stack faults this design adds.

A firmware fault stops new partition starts, marks the host failed, reports the cause, pauses already-built partitions, and leaves those partitions readable. The process does not crash. The host stays in a defined failed state. After the failed state, the host can still read partition memory, guest-state records, exit-frame records, the partition table and the recorded `FAR` and `FSC`. #1167 owns the detailed containment.

### Partition faults

A `PartitionFault` exit runs the section 6 handler. The partition enters `Faulted`, keeps memory, registers, devices, media and the fault record, and is reported to the host and clients. Other partitions and the firmware keep running. Reset from `Faulted` clears the fault and leaves the partition `Stopped`. Destruction releases it.

Every fault is contained and reported. The process does not crash. A crash is P0.

**Decision.** Firmware faults use the Fault vector and the `FSC` table above, fail the host through terminal `ReportHostFailure`, and do not crash the process. Partition faults use `PartitionFault` or service 11 `Fault`, enter `Faulted`, and stay inside that partition. #1167 owns the detailed isolation design.

## 10. Later work

### #1197 firmware modules, reload and trap-free partitions

This design keeps the firmware image as one payload in the fixed code range, write-protects that range, and never lets the firmware modify its own code. The policy record already expresses trap checking turned off. #1197 must keep `HVCALL` as the only firmware-to-host path, keep the firmware itself untrapped, and treat a reload as a replacement of the image this spec loads. Reload protocol, module units and trap-dispatch without a per-instruction check belong to #1197.

### #1207 per-partition `Kernel` layer

Partitions already run at `User` and `Kernel` only. The guest-state record stores guest privilege. A `Kernel` layer inside a partition stays inside that partition and does not enter `Hypervisor`. #1207 must not add a host `VBAR` entry for that layer and must not route `KCALL` to the firmware.

### #1203 `KCALL`

`KCALL` and `COP` stay inside the partition. No exit reason is added for them. The policy record has no `KCALL` kind. #1203 owns encoding, signature width, the guest frame and the return path.

### #1204 D16 and D8 partitions

`MODE` values 0–4 stay the instruction-set values. The guest-state record reserves no D16 or D8 `MODE` number. #1204 decides whether D16 and D8 are new `MODE` values or protection profiles of modes 2 and 3. Until that decision, `Create` accepts only `MODE` 0–4. The guest-state record's 65xx fields are the storage a 65C02 or 65816 protection profile would reuse.

### #1168 host save state

A host save state must include the firmware region bytes this spec names, the partition table, the four records, timer state, the ready flag and the host vector table. Partition save state includes the guest-state record. #1168 owns the save-state format and the restore order. Restore must rewrite each partition timebase anchor (host-architecture §7).

### #1196 decode cache

The firmware code range is write-protected and the firmware never modifies its own code. A firmware decode cache is filled from that range and flushed on firmware load, on a later reload, and on state load. #1196 owns cache organization. This design provides the fixed code range and the no-self-modify rule that cache needs.

**Decision.** Later work keeps the contracts in these six subsections. This spec does not decide the open questions those issues own.

## Implementation stories

The stories that follow, each sized M or smaller, in dependency order. This task does not file them.

1. **M.** Firmware boot payload: host vector table, boot sequence, ready flag and `HALT`. Depends on #1164. Blocks #1171.
2. **M.** Firmware `HVCALL` dispatcher and hypervisor services 10–12, as instruction-set §8 already lists. Depends on #1170. Blocks #1171.
3. **M.** Firmware vector entry, `IRET`, `RETX` frame pop, `HALT` wake, nested event context, and `EI`/`DI`, as instruction-set §8 already lists. Depends on #1170. Blocks #1171.
4. [#1171](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1171) carries the loader checks, the boot thread, the image pack step, the CI byte compare, the `ReportReady` bound, boot-failure reporting, and running the boot payload in D64 mode.
5. **M.** C# implementations of the partition table, the four records, the host-request record, the Milestone 1 map record, and services 10–12 for create, guest state, exit frames, trap policy, grants, fault, power, timer notice and host failure. Depends on #1171. Blocks #1172.
6. [#1172](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1172) carries Pocket2e as a 65C02 partition: `ENTERG` and `RETX`, the eight exit handlers on the partition thread, Milestone 1 trap policy with trap checking on, and virtual-interrupt delivery on the existing Pocket2e signal bus.
7. **M.** Firmware Fault handler, host-failed state, and readable diagnosis of `FAR`, `FSC` and paused partitions. Depends on #1171. #1167 owns the detailed isolation design.

**Decision.** Implementation maps onto #1171 and #1172 plus the M-sized stories above, in that dependency order.

## Rules

- Use project-native identifiers (PocketCore, D64, D32, D16, D8, Pocket2e, PocketGS). Apple and other trademark names appear only in description text and documentation, to indicate compatibility.
- Never ship third-party ROMs or disk images. The project's own ROMs and firmware, such as `pocket2-charset.rom`, `boot.rom` and the D64 hypervisor firmware, may ship.
- This spec changes [`PocketCore D64 Host Architecture.md`](PocketCore%20D64%20Host%20Architecture.md) only in the §11 firmware-to-runtime sentence, which names `HVCALL`.
- This fix round adds firmware-only operations to [`PocketCore D64 Instruction Set.md`](PocketCore%20D64%20Instruction%20Set.md) §3.1 and records the timer-thread rule in [`Host Services Boundary.md`](Host%20Services%20Boundary.md). Services 10–12 stay firmware-only.
