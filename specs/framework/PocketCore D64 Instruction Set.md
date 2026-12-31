# PocketCore D64 Instruction Set

This document is the normative instruction set and encoding of the PocketCore D64 Processor. It is the design deliverable of [#1162](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1162) and applies [`PocketCore D64 Host Architecture.md`](PocketCore%20D64%20Host%20Architecture.md) without revising it.

The spec is scoped to the Milestone 1 hypervisor firmware subset named by function in host-architecture §12, plus the D32 mapping of that same encoding. D32 guest partitions come after Milestone 1. `CpuD32` ([#1163](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1163)) owns the D32 register model and every D32 instruction outside this subset.

Future deliverables named here, and not yet in the repository, are:

- The minimal firmware assembler produced by [#1164](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1164).
- `CpuD64` produced by [#1170](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1170).
- The hypervisor firmware design produced by [#1165](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1165).
- The `CpuD32` specification produced by #1163.

## Sources

- [`specs/framework/PocketCore D64 Host Architecture.md`](PocketCore%20D64%20Host%20Architecture.md) §3, §4, §7, §10, §12, §15
- [`specs/framework/Host Services Boundary.md`](Host%20Services%20Boundary.md) §4
- [`specs/coding/PocketASM Assembly Language Source Format Specification.md`](../coding/PocketASM%20Assembly%20Language%20Source%20Format%20Specification.md)
- [#870](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/870) (`$42 $42` `H.CALL`)
- [#1164](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1164), [#1170](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1170), [#1171](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1171)
- Decisions already made: firmware is never trapped and reaches the C# host only through an explicit host-call instruction (Josh, 2026-12-31, #1165); firmware never modifies its own code (#1197); instruction length is determinable from the first opcode unit; instruction meaning depends on no mutable state other than `MODE` and privilege (#1196, #1198)

## Applied contracts

These host-architecture facts are inputs. This spec encodes instructions over them.

- Register file: `R0`–`R15`, `PC`, `SP`, `P`, `SR`, `PTBR`, `ASID`, `VBAR`, `FAR`, `FSC`, `MODE`.
- `P` bits: `C` (0), `Z` (1), `I` (2), `D` (3), `B` (4), `V` (6), `N` (7). Bit 5 and bits 8–15 read as zero. Reset sets `I` and clears the other defined flags. `I` masks IRQ.
- `SR` bits 1:0 hold privilege. Other `SR` bits read as zero.
- Host vector table at `VBAR`: Reset, IRQ, NMI, Exit, Fault, Privilege, Timer, HostService. Entries are 64-bit. `VBAR` is 4 KB aligned.
- `MODE` selects the active per-state opcode table. A mode change only repoints that table.
- D64 implements 48 virtual address bits. A D64 address is canonical when bits 63:48 are the sign extension of bit 47.
- One root tick is one nanosecond of root time.
- Privilege order is `User` < `Kernel` < `Hypervisor`. A check uses `current >= required`.

`MODE` numeric values, which host-architecture §3 names and does not number:

| Value | Mode |
| --- | --- |
| 0 | D64 |
| 1 | D32 |
| 2 | 65C02 |
| 3 | 65816 |
| 4 | WDC 65832 |
| 5–255 | Reserved |

`SR` bits 1:0 use the existing `PrivilegeLevel` values: `User` = 0, `Kernel` = 1, `Hypervisor` = 2. Value 3 is not a running level.

## 1. Encoding format

D64 instructions use a variable-length encoding whose opcode unit is 16 bits, little-endian. `PC` is always even. An odd `PC` at fetch raises the Fault vector with `FSC` = 1 (`UnalignedPc`) and `FAR` = `PC`.

The first opcode unit determines the instruction length together with `MODE`. No other mutable state participates in length. No other mutable state participates in meaning. Privilege decides whether the instruction executes. Privilege does not change the decoded operation.

### First unit

| Bits | Field |
| --- | --- |
| 15:10 | Opcode, 0–63 |
| 9:8 | Form |
| 7:4 | `Rd` (`R0`–`R15`) |
| 3:0 | `Rs` (`R0`–`R15`) |

Unused `Rd` and `Rs` fields are encoded as 0. A nonzero unused field is a reserved encoding and takes the invalid-opcode path in §6. Form-2 `JMP` and form-2 `CALL` encode `Rd` = 0 and `Rs` = 0. `PUSH` encodes `Rd` = 0. `POP` encodes `Rs` = 0. Implied instructions encode `Rd` = 0 and `Rs` = 0.

### Forms and length

| Form | Role | Bytes in D64 | Bytes in D32 |
| --- | --- | --- | --- |
| 0 | Register, implied, system-register, stack | 2 | 2 |
| 1 | Immediate, base displacement, PC-relative | 2 + W | 2 + w |
| 2 | Absolute address | 2 + A | 2 + a |
| 3 | Reserved | invalid | invalid |

`W` is 8 when the opcode is `MOVI64`, and 4 for every other form-1 opcode. `w` is 4 when the opcode is `MOVI32`, and 2 for every other form-1 opcode. `A` is 8. `a` is 4. Immediate, displacement and address payloads are little-endian and follow the first unit with no padding.

`MOVI64` is a D64 opcode. In D32 it is an invalid opcode.

### 64-bit immediates and addresses

A 64-bit immediate is the 8-byte payload of `MOVI64`. A 32-bit immediate is the 4-byte payload of `MOVI32`, zero-extended to 64 bits. An ALU immediate is a 4-byte payload in D64, sign-extended to 64 bits.

A 64-bit address is the 8-byte payload of a form-2 memory instruction, a form-2 `JMP`, and a form-2 `CALL`. That payload is the absolute target of those instructions. A base-plus-displacement address is `Rs` plus a 4-byte signed displacement in D64.

### Separate opcode space

The D64 opcode space is separate from the 65C02 opcode space, the 65816 opcode space, and the WDC 65832 opcode space. `MODE` selects the table. The same numeric first unit therefore names a D64 instruction in D64 mode and a 65xx opcode in a 65xx state. Consequences:

- A decoder requires `MODE`. A disassembler requires `MODE`. An assembler requires `MODE`. A byte stream is not self-describing.
- The 65C02 state keeps today's `Cpu65C02OpcodeTableBuilder` table unchanged.
- D64 dispatch indexes a table compiled from the definitions in this spec. It does not share slots with 65xx opcodes.
- Guest `$42 $42` `H.CALL` exists only in 65xx states. D64 firmware uses `HCALL`.

### Decisions

- Encoding is variable length. The opcode unit is 16 bits, little-endian. Length comes from the first unit and `MODE`.
- 64-bit immediates and 64-bit addresses are little-endian payloads of the forms above.
- The D64 opcode space is separate from every 65xx opcode space.

## 2. D32 forms

A D32 encoding is the D64 encoding with the narrower immediate and address forms selected by `MODE` = 1. The first unit layout, opcodes, forms, mnemonics and privilege rules stay the same.

| Field | D64 | D32 |
| --- | --- | --- |
| Form-1 ALU immediate, `PUSH`/`POP` unused | 4-byte signed | 2-byte signed |
| Form-1 memory displacement | 4-byte signed | 2-byte signed |
| Form-1 PC-relative branch displacement | 4-byte signed, from the next `PC` | 2-byte signed, from the next `PC` |
| Form-2 absolute address | 8-byte | 4-byte, zero-extended to the D32 address width that #1163 defines |
| `MOVI32` payload | 4-byte, zero-extended | 4-byte |
| `MOVI64` | 8-byte payload | Invalid opcode |

D32 form-0 instructions stay 2 bytes. #1163 owns the 32-bit view of the 64-bit registers and any further D32 instruction. This section is only the mapping of narrower immediates and addresses.

### Decisions

- D32 uses the D64 first unit and opcodes. `MODE` selects the narrower payload widths and lengths in the table above.
- `MOVI64` is invalid in D32.

## 3. Minimum firmware instruction set

Each row is one instruction. Encoding names opcode, form, and which first-unit fields are live. Cycle rules use the names in §5. Flag "-" means no `P` bit changes. `N` and `Z` follow the width of the result the instruction writes: 64 bits in D64, except `LD8`/`LD16`/`LD32`, whose flag width is the memory width.

`Rd` is the destination. `Rs` is the source. Store instructions use `Rd` as the value register.

### Move, immediate, ALU, compare

| Mnemonic | Encoding | Operands | Semantics | Flags | Privilege | Cycles |
| --- | --- | --- | --- | --- | --- | --- |
| `NOP` | op 0, form 0 | none | No register change. No memory change. | - | Any | 1 |
| `MOV` | op 1, form 0 | `Rd`, `Rs` | `Rd` ← `Rs`. | N,Z from `Rd` | Any | 1 |
| `MOVI32` | op 2, form 1 | `Rd`, `#imm32` | `Rd` ← zero-extended imm32. | N,Z from `Rd` | Any | 2 |
| `MOVI64` | op 3, form 1 | `Rd`, `#imm64` | `Rd` ← imm64. Invalid in D32. | N,Z from `Rd` | Any | 2 |
| `ADD` | op 4, form 0 | `Rd`, `Rs` | `Rd` ← `Rd` + `Rs`. | N,Z,C,V | Any | 1 |
| `ADDI` | op 5, form 1 | `Rd`, `#imm` | `Rd` ← `Rd` + sign-extended imm. | N,Z,C,V | Any | 2 |
| `SUB` | op 6, form 0 | `Rd`, `Rs` | `Rd` ← `Rd` − `Rs`. | N,Z,C,V | Any | 1 |
| `SUBI` | op 7, form 1 | `Rd`, `#imm` | `Rd` ← `Rd` − sign-extended imm. | N,Z,C,V | Any | 2 |
| `AND` | op 8, form 0 | `Rd`, `Rs` | `Rd` ← `Rd` ∧ `Rs`. | N,Z | Any | 1 |
| `ANDI` | op 9, form 1 | `Rd`, `#imm` | `Rd` ← `Rd` ∧ sign-extended imm. | N,Z | Any | 2 |
| `OR` | op 10, form 0 | `Rd`, `Rs` | `Rd` ← `Rd` ∨ `Rs`. | N,Z | Any | 1 |
| `ORI` | op 11, form 1 | `Rd`, `#imm` | `Rd` ← `Rd` ∨ sign-extended imm. | N,Z | Any | 2 |
| `XOR` | op 12, form 0 | `Rd`, `Rs` | `Rd` ← `Rd` ⊕ `Rs`. | N,Z | Any | 1 |
| `XORI` | op 13, form 1 | `Rd`, `#imm` | `Rd` ← `Rd` ⊕ sign-extended imm. | N,Z | Any | 2 |
| `CMP` | op 14, form 0 | `Rd`, `Rs` | Flags from `Rd` − `Rs`. Registers unchanged. | N,Z,C,V | Any | 1 |
| `CMPI` | op 15, form 1 | `Rd`, `#imm` | Flags from `Rd` − sign-extended imm. `Rd` unchanged. | N,Z,C,V | Any | 2 |

Carry for `ADD`/`ADDI` is unsigned carry out. Carry for `SUB`/`SUBI`/`CMP`/`CMPI` is set when no borrow occurs. Overflow is signed overflow. `D` and `B` stay unchanged. D64 arithmetic is binary. `D` has no effect.

### Load and store

Memory addresses are computed as follows.

| Form | Address in D64 | Address in D32 |
| --- | --- | --- |
| 0 | `Rs` | `Rs` |
| 1 | `Rs` + signed displacement | `Rs` + signed displacement |
| 2 | Absolute address payload | Absolute address payload |

A non-canonical D64 address raises `MmuFault` as host-architecture §5 states. Loads zero-extend to 64 bits. Stores write the low bits of `Rd` for the mnemonic width. Access width is the mnemonic width. Unaligned access executes and costs the unaligned extra in §5.

| Mnemonic | Encoding | Operands | Semantics | Flags | Privilege | Cycles |
| --- | --- | --- | --- | --- | --- | --- |
| `LD8` | op 16, forms 0–2 | `Rd`, memory | `Rd` ← zero-extended byte at address. | N,Z at width 8 | Any | 2 + mem |
| `LD16` | op 17, forms 0–2 | `Rd`, memory | `Rd` ← zero-extended 16-bit value. | N,Z at width 16 | Any | 2 + mem |
| `LD32` | op 18, forms 0–2 | `Rd`, memory | `Rd` ← zero-extended 32-bit value. | N,Z at width 32 | Any | 2 + mem |
| `LD64` | op 19, forms 0–2 | `Rd`, memory | `Rd` ← 64-bit value. | N,Z at width 64 | Any | 2 + mem |
| `ST8` | op 20, forms 0–2 | `Rd`, memory | Store low 8 bits of `Rd`. | - | Any | 2 + mem |
| `ST16` | op 21, forms 0–2 | `Rd`, memory | Store low 16 bits of `Rd`. | - | Any | 2 + mem |
| `ST32` | op 22, forms 0–2 | `Rd`, memory | Store low 32 bits of `Rd`. | - | Any | 2 + mem |
| `ST64` | op 23, forms 0–2 | `Rd`, memory | Store `Rd`. | - | Any | 2 + mem |

Firmware reaches partition memory through `HCALL` (host-architecture §11). A firmware load uses the firmware translation of the current `MODE`. A firmware store uses that same translation. Milestone 1 firmware translation is identity over the firmware region `0x00000000`–`0x000FFFFF`.

### Branch, call, return, stack

Branch displacement is signed, counted from the `PC` of the next instruction, and must be even. An odd displacement is a reserved encoding.

| Mnemonic | Encoding | Operands | Semantics | Flags | Privilege | Cycles |
| --- | --- | --- | --- | --- | --- | --- |
| `B` | op 24, form 1 | label | `PC` ← next `PC` + displacement. | - | Any | 1 + taken |
| `BEQ` | op 25, form 1 | label | Branch when `Z` = 1. | - | Any | 1 + taken |
| `BNE` | op 26, form 1 | label | Branch when `Z` = 0. | - | Any | 1 + taken |
| `BCS` | op 27, form 1 | label | Branch when `C` = 1. | - | Any | 1 + taken |
| `BCC` | op 28, form 1 | label | Branch when `C` = 0. | - | Any | 1 + taken |
| `BMI` | op 29, form 1 | label | Branch when `N` = 1. | - | Any | 1 + taken |
| `BPL` | op 30, form 1 | label | Branch when `N` = 0. | - | Any | 1 + taken |
| `BVS` | op 31, form 1 | label | Branch when `V` = 1. | - | Any | 1 + taken |
| `BVC` | op 32, form 1 | label | Branch when `V` = 0. | - | Any | 1 + taken |
| `JMP` | op 33, form 0 | `Rs` | `PC` ← `Rs`. | - | Any | 2 |
| `JMP` | op 33, form 2 | address | `PC` ← address. | - | Any | 2 |
| `CALL` | op 34, form 0 | `Rs` | Push next `PC`; `PC` ← `Rs`. | - | Any | 3 + mem |
| `CALL` | op 34, form 2 | address | Push next `PC`; `PC` ← address. | - | Any | 3 + mem |
| `RET` | op 35, form 0 | none | Pop `PC`. | - | Any | 3 + mem |
| `PUSH` | op 36, form 0 | `Rs` | `SP` ← `SP` − 8; store `Rs` at `SP`. | - | Any | 2 + mem |
| `POP` | op 37, form 0 | `Rd` | Load `Rd` from `SP`; `SP` ← `SP` + 8. | N,Z from `Rd` | Any | 2 + mem |

The stack is full descending. `PUSH`, `POP`, `CALL`, `RET`, interrupt entry and `IRET` use 8-byte slots. `RET` pops the address `CALL` pushed.

### System registers

System-register ids occupy the `Rs` field of `RDSYS` and the `Rd` field of `WRSYS`. The other register field names the general register.

| Id | Register | Width written to `Rd` |
| --- | --- | --- |
| 0 | `P` | 16, zero-extended |
| 1 | `SP` | 64 |
| 2 | `SR` | 16, zero-extended |
| 3 | `PTBR` | 64 |
| 4 | `ASID` | 16, zero-extended |
| 5 | `VBAR` | 64 |
| 6 | `FAR` | 64 |
| 7 | `FSC` | 64 |
| 8 | `MODE` | 8, zero-extended |
| 9–15 | Reserved | invalid |

`WRSYS` of `VBAR` requires bits 11:0 clear. `WRSYS` of `PTBR` requires 4 KB alignment. `WRSYS` of `MODE` accepts only values 0–4. `WRSYS` of `SR` accepts only privilege values 0–2 in bits 1:0 and requires the other bits to be zero. A failed check is a reserved encoding.

While `SR` privilege is `Hypervisor`, instruction fetch stays on the D64 table. `WRSYS MODE` stores the value used by the next `ENTERG`. Fetch stays D64 through `ENTERG`. An exit restores `MODE` to 0.

| Mnemonic | Encoding | Operands | Semantics | Flags | Privilege | Cycles |
| --- | --- | --- | --- | --- | --- | --- |
| `RDSYS` | op 38, form 0 | `Rd`, sysreg | `Rd` ← named system register. | - | Hypervisor | 2 |
| `WRSYS` | op 39, form 0 | sysreg, `Rs` | Named system register ← `Rs`. | `WRSYS P` replaces defined `P` bits from `Rs` | Hypervisor | 2 |

Host-architecture §12 names read and write of `SR`, `PTBR`, `VBAR`, `FAR`, `FSC` and `MODE`. `P`, `SP` and `ASID` are in the §3 register file. Firmware boot writes `SP`. Translation tagging uses `ASID`. Those three ids are included so the firmware can initialize the fixed register file.

### Guest entry, exit, cache, interrupts, host call, halt

| Mnemonic | Encoding | Operands | Semantics | Flags | Privilege | Cycles |
| --- | --- | --- | --- | --- | --- | --- |
| `ENTERG` | op 40, form 0 | `Rs` | Enter the guest partition whose index is in `Rs`. | - | Hypervisor | 8 |
| `RETX` | op 41, form 0 | none | Resume the partition whose exit the firmware is handling. | - | Hypervisor | 8 |
| `INVTC` | op 42, form 0 | `Rs` | Invalidate the derived translation cache and translation TLB. | - | Hypervisor | 4 |
| `EI` | op 43, form 0 | none | Clear `P.I`. | I ← 0 | Hypervisor | 1 |
| `DI` | op 44, form 0 | none | Set `P.I`. | I ← 1 | Hypervisor | 1 |
| `IRET` | op 45, form 0 | none | Pop `PC`, then pop `P`. | Restored from the stacked `P` | Hypervisor | 4 + 2 × mem |
| `HCALL` | op 46, form 0 | none | Issue the host-service call in §3.1. | C,Z as §3.1 | Hypervisor | 8 |
| `HALT` | op 47, form 0 | none | Stop firmware fetch. A timer wakes the firmware. A host request wakes the firmware. | - | Hypervisor | 1 |

Opcodes 48–63 and every reserved form are invalid.

#### `ENTERG` and `RETX`

`ENTERG` matches host-architecture §3 "Guest entry and exit". The firmware writes the guest register file for that partition through `HCALL` service 10, installs the guest bus and trap policy through the same service, then executes `ENTERG`. The C# core saves the firmware register file, loads the guest state, sets `MODE` from the stored `MODE` value, and transfers execution to the C# guest state. The saved firmware `PC` is the instruction after `ENTERG`.

On exit the C# core writes the guest register file, the exit reason, the faulting address and the cycle stamp into the partition exit frame, restores the firmware register file and `MODE` = 0, sets `PC` from the Exit vector, and runs the firmware on the same thread.

`RETX` resumes that partition: the core writes the possibly updated guest state back and re-enters the guest. Resume `PC` is the saved program counter when the firmware left the faulting operation incomplete. Resume `PC` is the next instruction when the firmware completed the faulting operation. `RETX` with no current exit frame raises the Fault vector with `FSC` = 4 (`NoExitFrame`).

`ENTERG` with an unknown partition index raises the Fault vector with `FSC` = 5 (`BadPartition`).

#### `INVTC`

`Rs` = 0 invalidates every partition's derived lookup cache and translation TLB. A nonzero `Rs` invalidates the partition whose index is in `Rs`. Milestone 1 Pocket2e uses the flat `MainBus` table and does not consult those layers. The instruction still exists because host-architecture §12 requires it. An unknown partition index raises `FSC` = 5.

#### `HALT`

`HALT` advances `PC` to the next instruction, then stops firmware instruction fetch. The root timebase continues. A firmware timer wakes the firmware through the Timer vector. A host request wakes the firmware through the HostService vector. Interrupt entry stacks that next `PC`. After the handler returns with `IRET`, execution continues at the instruction after `HALT`. The handler is ordinary firmware. `HALT` itself charges 1 cycle. Wait time is root time. Wait time is not instruction cycles.

#### Interrupt entry

IRQ, NMI, Exit, Fault, Privilege, Timer and HostService entry push `P` zero-extended to 64 bits, then push `PC`, set `I`, and load `PC` from `VBAR` + 8 × index. Index 0 is Reset. Reset loads `PC` from the Reset entry and does not push a frame. `IRET` pops `PC`, then pops `P`, and keeps only the defined `P` bits.

NMI is not masked by `I`. IRQ is taken only when `I` is clear.

### 3.1 Host-service call

`HCALL` is the only path from firmware to the C# host. The firmware is never the target of a `TrapRegistry` entry. The firmware is never the target of a read trap. The firmware is never the target of a write trap. The firmware is never the target of a call trap. Guest `$42 $42` `H.CALL` stays the #870 encoding. This section maps both encodings onto the catalog in [`Host Services Boundary.md`](Host%20Services%20Boundary.md).

#### Naming

Firmware names the service in `R0` and the operation in `R1`. Both are unsigned 16-bit values in the low bits. High bits of `R0` and `R1` are ignored.

Guest `H.CALL IDENT` (`$42 $42 $EA`) resolves to service 9 operation 0 (`Capabilities.Query`). Every other guest selector that #870 assigns resolves to exactly one `(service, operation)` pair in the tables below. #870 owns the selector bytes. This spec owns the pair those selectors resolve to.

#### Argument and result registers

| Register | Call | Return on success | Return on error |
| --- | --- | --- | --- |
| `R0` | Service id | 0 | Error code |
| `R1` | Operation id | First result | Unchanged from the call |
| `R2` | Argument 0 | Second result | Unchanged |
| `R3` | Argument 1 | Third result | Unchanged |
| `R4` | Argument 2 | Fourth result | Unchanged |
| `R5` | Argument 3 | Fifth result | Unchanged |
| `R6` | Argument 4 | 0 | Unchanged |
| `R7` | Argument 5 | 0 | Unchanged |
| `R8`–`R15` | Preserved | Preserved | Preserved |

Unused argument registers are 0. A successful call clears `C` and sets `Z`. A failed call sets `C` and clears `Z`. `N`, `V`, `D`, `B` and `I` stay unchanged. Completion is the return of `HCALL`. Catalog operations run synchronously on the calling thread. The firmware timer thread does not run catalog operations.

Error codes:

| Code | Name | Meaning |
| --- | --- | --- |
| 1 | `BadService` | `R0` is not a defined service. |
| 2 | `BadOperation` | `R1` is not a defined operation of that service. |
| 3 | `CapabilityDenied` | The grant for that operation is absent. No side effects. |
| 4 | `BadArgument` | An argument is out of range. A pointer is unusable. A reserved field is nonzero. |
| 5 | `NotFound` | The named partition does not exist. The named unit does not exist. The named slot does not exist. The named path does not exist. |
| 6 | `Busy` | The target is in a state that rejects the operation. |
| 7 | `Failed` | The host operation failed after the arguments were accepted. |

A denied guest `H.CALL` keeps the catalog rule: carry set, documented error code, no side effects. Guest error codes stay the #870 set. Firmware `HCALL` uses the table above.

#### Catalog map

Service ids 1–9 are the Host Services Boundary catalog. Service ids 10–12 are hypervisor operations the firmware needs to boot, reach partition memory, and report ready. Guest `H.CALL` cannot name services 10–12. A guest selector that resolved to those ids would be a #870 bad selector.

Pointer arguments from firmware are firmware-region addresses. Pointer arguments from a guest `H.CALL` are guest addresses. The C# runtime copies through the catalog. The firmware never receives a host pointer.

| Service | Id | Operation | Id | Firmware arguments | Firmware results | Guest resolution |
| --- | --- | --- | --- | --- | --- | --- |
| Block storage | 1 | `ReadBlock` | 0 | `R2` unit, `R3` block, `R4` partition index, `R5` guest buffer address | 512 bytes written at that guest buffer | `$Cn80` / `$Cn83` and the #870 block selector |
| Block storage | 1 | `WriteBlock` | 1 | `R2` unit, `R3` block, `R4` partition index, `R5` guest buffer address | none | same |
| Block storage | 1 | `Status` | 2 | `R2` unit, `R3` partition index | `R1` status code | same |
| Block storage | 1 | `ReadSector` | 3 | `R2` unit, `R3` track, `R4` sector, `R5` partition index, `R6` guest buffer address | 256 bytes written at that guest buffer; `R1` RWTS status | DrivePort RWTS READ and the #870 sector selector |
| Block storage | 1 | `WriteSector` | 4 | same as `ReadSector` | `R1` RWTS status | DrivePort RWTS WRITE and the #870 sector selector |
| Clock | 2 | `Now` | 0 | none | `R1` root-time nanoseconds | `$BF06`, PocketWatch, #870 clock selector |
| Serial | 3 | `ReadByte` | 0 | `R2` partition index | `R1` byte | PocketSerial Pascal READ, #870 serial selector |
| Serial | 3 | `WriteByte` | 1 | `R2` partition index, `R3` byte | none | PocketSerial Pascal WRITE, #870 serial selector |
| Serial | 3 | `Status` | 2 | `R2` partition index | `R1` ready flags, `R2` status code | PocketSerial Pascal STATUS, #870 serial selector |
| Files and mount | 4 | `Mount` | 0 | `R2` partition index, `R3` slot, `R4` unit, `R5` firmware address of a UTF-8 path, `R6` path length, `R7` write-protect 0/1 | none | Host-session disk API. A guest ROM trap does not mount media. |
| Files and mount | 4 | `Eject` | 1 | `R2` partition index, `R3` slot, `R4` unit | none | Host-session disk API |
| Files and mount | 4 | `Flush` | 2 | `R2` partition index, `R3` slot, `R4` unit | none | Host-session disk API |
| Files and mount | 4 | `SetWriteProtect` | 3 | `R2` partition index, `R3` slot, `R4` unit, `R5` value 0/1 | none | Host-session disk API |
| Display | 5 | `PublishFrame` | 0 | `R2` partition index | none | Presentation plane |
| Display | 5 | `GetScreenText` | 1 | `R2` partition index, `R3` firmware buffer address, `R4` buffer length | `R1` bytes written | Text snapshot |
| Audio | 6 | `PlayPcm` | 0 | `R2` partition index, `R3` firmware address of the PCM block, `R4` byte length | none | `IAudioOutput` |
| Input | 7 | `KeyDown` | 0 | `R2` partition index, `R3` `HostKey`, `R4` modifiers | none | `IHostInput` |
| Input | 7 | `KeyUp` | 1 | `R2` partition index, `R3` `HostKey`, `R4` modifiers | none | `IHostInput` |
| Input | 7 | `InjectText` | 2 | `R2` partition index, `R3` firmware address of UTF-8 text, `R4` length | `R1` accepted, `R2` skipped | `IHostInput` |
| Input | 7 | `SetPaddle` | 3 | `R2` partition index, `R3` paddle 0–3, `R4` value 0–255 | none | `IHostInput` |
| Input | 7 | `SetButton` | 4 | `R2` partition index, `R3` button 0–3, `R4` pressed 0/1 | none | `IHostInput` |
| Input | 7 | `SetJoystick` | 5 | `R2` partition index, `R3` stick 0–1, `R4` x, `R5` y, each axis a signed 16-bit value with −32767 = −1 and 32767 = 1 | none | `IHostInput` |
| Input | 7 | `TypeKeys` | 6 | `R2` partition index, `R3` firmware address of UTF-8 text, `R4` length | `R1` receipt code | `IMachineIoSession.TypeKeys` |
| Memory | 8 | `Copy` | 0 | `R2` partition index, `R3` source guest address, `R4` dest guest address, `R5` length | none | Future fast-path trap and #870 memory selector |
| Memory | 8 | `Fill` | 1 | `R2` partition index, `R3` dest guest address, `R4` length, `R5` byte value | none | same |
| Capabilities | 9 | `Query` | 0 | `R2` partition index, 0 for the firmware itself | `R1` catalog version = 1, `R2` grant mask | `H.CALL IDENT` |
| Partition memory | 10 | `Read` | 0 | `R2` partition index, `R3` guest address, `R4` firmware dest, `R5` length | bytes copied into firmware memory | Firmware only |
| Partition memory | 10 | `Write` | 1 | `R2` partition index, `R3` guest address, `R4` firmware source, `R5` length | none | Firmware only |
| Partition memory | 10 | `Map` | 2 | `R2` partition index, `R3` guest page, `R4` host physical page, `R5` permission bits | none | Firmware only |
| Partition memory | 10 | `Unmap` | 3 | `R2` partition index, `R3` guest page | none | Firmware only |
| Partition memory | 10 | `ReadGuestState` | 4 | `R2` partition index, `R3` firmware dest of the guest-state record | record written | Firmware only |
| Partition memory | 10 | `WriteGuestState` | 5 | `R2` partition index, `R3` firmware source of the guest-state record | none | Firmware only |
| Partition memory | 10 | `ReadExitFrame` | 6 | `R2` partition index, `R3` firmware dest of the exit-frame record | record written | Firmware only |
| Partition control | 11 | `Create` | 0 | `R2` firmware address of the create record | `R1` partition index | Firmware only |
| Partition control | 11 | `Start` | 1 | `R2` partition index | none | Firmware only |
| Partition control | 11 | `Pause` | 2 | `R2` partition index | none | Firmware only |
| Partition control | 11 | `Reset` | 3 | `R2` partition index | none | Firmware only |
| Partition control | 11 | `Stop` | 4 | `R2` partition index | none | Firmware only |
| Partition control | 11 | `Destroy` | 5 | `R2` partition index | none | Firmware only |
| Partition control | 11 | `SetTrapPolicy` | 6 | `R2` partition index, `R3` firmware address of the policy record, `R4` length | none | Firmware only |
| Host control | 12 | `ReportReady` | 0 | none | none | Firmware only |
| Host control | 12 | `ReadRootTime` | 1 | none | `R1` root-time nanoseconds | Firmware only |
| Host control | 12 | `ArmTimer` | 2 | `R2` timer id, `R3` root-time deadline | none | Firmware only |
| Host control | 12 | `CancelTimer` | 3 | `R2` timer id | none | Firmware only |

Grant mask bits, low bit first: `block.read`, `block.write`, `clock.read`, `serial.read`, `serial.write`, `media.mount`, `display.present`, `audio.out`, `input.inject`, `memory.bulk`. Firmware services 10–12 require `Hypervisor` privilege and no catalog grant.

`HostKey.None` is rejected with `BadArgument`. Map permission bits are bit 0 read, bit 1 write, bit 2 execute, bit 3 user. The guest-state record, exit-frame record, create record and policy record are firmware-memory byte arrays named by the pointer arguments above. #1165 defines the byte layout of those four records. This spec fixes the pointer arguments and the service numbers.

`ReportReady` is the boot handshake in host-architecture §11. The C# runtime treats a missing ready report as a boot failure.

Firmware `HCALL` has no mouse operation and no capture operation. Those host-session members stay on the C# host-session API. Milestone 1 Pocket2e input stays on the current C# path.

### Decisions

- The minimum firmware instruction set is the rows in this section. Every host-architecture §12 function maps to at least one row with mnemonic, encoding, operands, semantics, flags, privilege and cycles filled in.
- `HCALL` names service in `R0` and operation in `R1`, takes arguments in `R2`–`R7`, returns status in `R0` and results in `R1`–`R5`, reports success with `C` clear and failure with `C` set, and completes on return.
- Guest `$42 $42` `H.CALL` and firmware `HCALL` resolve to the same catalog services 1–9. Services 10–12 are firmware-only.
- `ENTERG` and `RETX` implement guest entry and resume. `INVTC` invalidates the derived translation cache. `HALT` waits for a timer. `HALT` waits for a host request.

## 4. Privilege and exits

Hypervisor-only instructions are `RDSYS`, `WRSYS`, `ENTERG`, `RETX`, `INVTC`, `EI`, `DI`, `IRET`, `HCALL` and `HALT`. Every remaining instruction in §3 runs at `User`, at `Kernel`, and at `Hypervisor`, subject to translation.

At `Kernel`, a hypervisor-only instruction does not execute. At `User`, a hypervisor-only instruction does not execute. The C# core takes a full exit with reason `PrivilegeViolation` (host-architecture decisions 4, 12 and 13, and §4). The exit saves the partition identity, the execution mode, the running privilege level, the guest register file, the faulting program counter, the attempted operation, the guest cycle stamp, and the interrupt-mask state. The firmware records the violation and reports it. When the partition policy treats a privilege violation as recoverable, the firmware resumes the guest at the instruction after the faulting operation with a guest-visible fault. When the partition policy treats a privilege violation as fatal, the firmware leaves the partition `Stopped`.

A partition never runs at `Hypervisor`. Writing `SR` to `Hypervisor` from a partition is itself a hypervisor-level operation and takes `PrivilegeViolation`.

Firmware execution stays at `Hypervisor`. A firmware invalid opcode raises the firmware Fault vector. An unaligned `PC` raises the firmware Fault vector. A failed `WRSYS` check raises the firmware Fault vector. `RETX` with no exit frame raises the firmware Fault vector. `ENTERG` with a bad partition index raises the firmware Fault vector. `INVTC` with a bad partition index raises the firmware Fault vector. That path is a firmware fault under host-architecture §11 if the firmware cannot continue. It is not a partition `PrivilegeViolation`.

Guest `H.CALL` from a D32 `User` context is a privilege violation under the #870 ring rule. Guest `H.CALL` from a D32 `Kernel` context stays on the C# fast path unless trap policy marks that selector as a full exit. Guest `H.CALL` from a 65C02 guest stays on the C# fast path when the profile enables the gateway, unless trap policy marks that selector as a full exit. Guest `H.CALL` from a 65816 guest stays on the C# fast path when the profile enables the gateway, unless trap policy marks that selector as a full exit.

### Decisions

- The hypervisor-only instructions are the ten named above.
- At `Kernel` each of those instructions exits with `PrivilegeViolation` and the saved state listed above. At `User` each of those instructions exits with `PrivilegeViolation` and the saved state listed above.
- Firmware faults use the firmware Fault vector. Partition privilege failures use exit reason `PrivilegeViolation`.

## 5. Cycle rules

Firmware instruction costs are counted in root ticks on the root timebase. One named cycle is one root tick. Guest 65C02 cycle counts stay the current `Cpu65C02` counts. D64 cycle rules do not apply to the 65C02 state.

| Name | Cost |
| --- | --- |
| Base | The Cycles column in §3, before extras |
| `mem` | 1 for an aligned access that hits the firmware region. 1 for an aligned access that hits a cached translation. 4 for an aligned access that walks translation. 8 for an access that raises `MmuFault` before the fault is taken. |
| Unaligned extra | 1 when the access address is not aligned to the access width |
| `taken` | 1 when a conditional branch is taken, and 1 for every `B` |
| Host service | 0 extra firmware cycles. `HCALL` costs 8. The service runs synchronously inside that instruction. |

`CALL`, `RET`, `PUSH`, `POP`, interrupt entry and `IRET` add `mem` once per 8-byte stack access. Interrupt entry performs two stack writes and therefore adds `2 × mem`.

A taken branch pays base 1 plus `taken` 1. An untaken conditional branch pays 1.

Milestone 1 firmware data accesses hit the dedicated region and use `mem` = 1 when aligned.

### Decisions

- Each instruction has the cycle rule in its §3 row, plus the extras in this section.
- Costs are root ticks. Memory operands add `mem` and the unaligned extra. A taken branch adds 1.

## 6. Dispatch

`CpuD64` dispatches D64 mode from one table compiled from the definitions in this spec. The table index is the opcode field of the first unit, bits 15:10. Each entry names the handler, the legal forms, and the length rule for the active `MODE`. Fetch reads the first unit, looks up that entry, reads the remaining bytes the length rule names, and runs the handler. A mode change only repoints the active table.

The 65C02 state uses today's 256-entry table unchanged. The D32 state uses a table compiled from the same definitions with the D32 length rule.

An invalid opcode is opcode 48–63. An invalid opcode is form 3. An invalid opcode is a form the opcode does not list. An invalid opcode is a nonzero unused register field. An invalid opcode is a reserved system-register id. An invalid opcode is a failed `WRSYS` check. An invalid opcode is an odd branch displacement. An invalid opcode is `MOVI64` in D32. The invalid-opcode path sets `FSC` = 2 (`InvalidOpcode`), `FAR` = faulting `PC`, and takes the Fault vector. `PC` of the faulting instruction is the stacked `PC`.

A reserved encoding is an invalid opcode. There is no separate reserved-instruction trap.

The firmware step loop performs no trap check. Firmware code is never a trap target.

### Decisions

- D64 mode decodes through its per-state table, indexed by the first unit's opcode field, with length from that unit and `MODE`.
- An invalid opcode takes the Fault vector with `FSC` = 2 and `FAR` equal to the faulting `PC`. A reserved opcode takes that same Fault path.

## 7. Assembly syntax

The minimal firmware assembler follows the PocketASM source format wherever that format applies: line fields, `;` comments, labels with optional colon, local labels, `=` and `.EQU`, `*` as the current program counter, `$` hex, decimal, `@` octal, `%` binary, character literals, `.ORG`, `.BYTE` / `.DB`, `.WORD` / `.DW`, `.INCLUDE`, `.CPU`.

Firmware source begins with `.CPU "D64"`.

### Mnemonics and operands

Mnemonics are the §3 names, case-insensitive. Operands are comma-separated.

| Operand | Syntax | Example |
| --- | --- | --- |
| General register | `R0`–`R15` | `MOV R1, R2` |
| Immediate | `#` expression | `MOVI32 R0, #$1000` |
| System register | `P`, `SP`, `SR`, `PTBR`, `ASID`, `VBAR`, `FAR`, `FSC`, `MODE` | `RDSYS R0, VBAR` |
| Memory, register | `[Rs]` | `LD64 R1, [R2]` |
| Memory, displacement | `[Rs+disp]` | `ST32 R1, [R2+$10]` |
| Memory, displacement | `[Rs-disp]` | `ST32 R1, [R2-$10]` |
| Memory, absolute | `[address]` | `LD8 R0, [$000C0000]` |
| Branch target | label | `BNE LOOP` |
| Branch target | `*` expression | `BNE *+8` |
| Jump target | `Rs` | `JMP R3` |
| Jump target | absolute address | `JMP [$00001000]` |
| Call target | `Rs` | `CALL R3` |
| Call target | absolute address | `CALL [$00001000]` |

`HCALL`, `RET`, `RETX`, `EI`, `DI`, `IRET`, `HALT`, `NOP` take no operands.

### Directives

The assembler implements `.ORG`, `.BYTE` / `.DB`, `.WORD` / `.DW`, `.LONG`, `.QUAD`, `.SPACE` / `.DS`, `.EQU` / `=`, `.INCLUDE` and `.CPU`. `.LONG` writes 4 little-endian bytes. `.QUAD` writes 8 little-endian bytes. Host vector entries are `.QUAD` values.

### Deviations from PocketASM

- Mnemonics are longer than three letters.
- Registers are `R0`–`R15` and the named system registers. There is no accumulator-only form.
- Immediates of 32 and 64 bits are required.
- Memory syntax uses brackets. 65C02 addressing-mode spellings are not D64 syntax.
- `.QUAD` is added for 64-bit data.
- `.CPU "D64"` selects this instruction set.
- Macros, conditional assembly, linker directives and 65C02 opcodes are outside the minimal firmware assembler (#1164). They stay PocketASM features for #439.

### Decisions

- Assembly syntax is PocketASM line structure, literals, comments, labels and the directives listed above, with the D64 operand syntax in this section.
- The deviations are the seven items listed above.

## 8. Implementation stories

Existing stories, in dependency order:

1. [#1164](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1164) Minimal firmware assembler, targeting the encodings in this spec.
2. [#1170](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1170) `CpuD64` with its D64 state and a 65C02 state, implementing every §3 row.
3. [#1171](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1171) D64 host loads and boots firmware in D64 mode.

Extra stories, sized M, in dependency order. This task does not file them.

4. **M.** Implement the firmware `HCALL` dispatcher and hypervisor services 10–12, including `ReportReady`, partition-memory copy, guest-state records and exit-frame reads. Depends on #1170. Blocks #1171, because boot reports ready through `HCALL`.
5. **M.** Implement firmware interrupt entry, `IRET`, `HALT` wake through the Timer and HostService vectors, and `EI`/`DI`. Depends on #1170. Blocks #1171.

#1172 remains the Milestone 1C story that runs Pocket2e as a 65C02 partition. `ENTERG` and `RETX` land in #1170 as instruction handlers and are exercised by #1172.

### Decisions

- Implementation maps onto #1164, #1170 and #1171, plus the two M-sized stories above, in that dependency order.

## Rules

- Use project-native identifiers (PocketCore, D64, D32, Pocket2e, PocketGS). Apple and other trademark names appear only in description text, to indicate compatibility.
- Never ship third-party ROMs and disk images. The project's own ROMs and firmware, such as `pocket2-charset.rom`, `boot.rom` and the D64 hypervisor firmware, ship with the product.
- This spec does not change [`PocketCore D64 Host Architecture.md`](PocketCore%20D64%20Host%20Architecture.md).
