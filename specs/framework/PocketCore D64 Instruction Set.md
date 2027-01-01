# PocketCore D64 Instruction Set

This document is the normative instruction set and encoding of the PocketCore D64 Processor. It is the design deliverable of [#1162](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1162) and applies [`PocketCore D64 Host Architecture.md`](PocketCore%20D64%20Host%20Architecture.md). The one host-architecture edit in this design is the §3 `SP` row, which now names `SP` as the alias of `R15`.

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
- [`src/BadMango.Emulator.Devices/Interfaces/IClockSource.cs`](../../src/BadMango.Emulator.Devices/Interfaces/IClockSource.cs)
- [#870](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/870) (`$42 $42` `VMCALL`)
- [#1164](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1164), [#1170](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1170), [#1171](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1171)
- Decisions already made: firmware is never trapped and reaches the C# host only through an explicit host-call instruction (Josh, 2026-12-31, #1165); firmware never modifies its own code (#1197); instruction length is determinable from the first opcode unit; instruction meaning depends on no mutable state other than `MODE` and privilege (#1196, #1198)

## Applied contracts

These host-architecture facts are inputs. This spec encodes instructions over them.

- Register file: `R0`–`R15`, `PC`, `P`, `SR`, `PTBR`, `ASID`, `VBAR`, `FAR`, `FSC`, `MODE`. `SP` is the architectural name for `R15`.
- `P` bits: `C` (0), `Z` (1), `I` (2), `D` (3), `B` (4), `V` (6), `N` (7). Bit 5 and bits 8–15 read as zero. Reset sets `I` and clears the other defined flags. `I` masks IRQ.
- `SR` bits 1:0 hold privilege. Other `SR` bits read as zero.
- Host vector table at `VBAR`: Reset, IRQ, NMI, Exit, Fault, Privilege, Timer, HostService. Entries are 64-bit. `VBAR` is 4 KB aligned.
- A mode change only repoints the active opcode table.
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

### Decoding mode

The decoding mode is the single mode used for fetch, dispatch, instruction length, payload widths, payload extension, arithmetic width, flag width, and firmware translation.

- At `Hypervisor`, the decoding mode is always D64.
- At `Kernel` and at `User`, the decoding mode is the stored `MODE` register.

`WRSYS MODE` writes the `MODE` register. `RDSYS MODE` returns that stored value. Firmware at `Hypervisor` keeps decoding as D64 after it writes `MODE`. After firmware writes 1 to `MODE`, the next `ADDI` is still 6 bytes. `ENTERG` starts the guest in the stored `MODE`. An exit restores firmware `MODE` to 0. That restored value is not the guest resume mode.

## 1. Encoding format

D64 instructions use a variable-length encoding whose opcode unit is 16 bits, little-endian. All multibyte data in this architecture is little-endian: the low byte occupies the lowest address. That rule applies to instruction payloads, loads, stores, `CALL`, `RET`, `PUSH`, `POP`, firmware interrupt frames, `IRET`, host-call transfers of structured data, host vector reads, and partition vector reads. Bytes `$34 $12` load with `LD16` as `$1234`.

`PC` is always even. An odd firmware `PC` at fetch follows the firmware fault path in §6. An odd D64 guest `PC` follows the guest invalid-instruction path in §4.

The first opcode unit determines the instruction length together with the decoding mode. Privilege decides whether the instruction executes. Privilege does not change the decoded operation.

### First unit

| Bits | Field |
| --- | --- |
| 15:10 | Opcode, 0–63 |
| 9:8 | Form |
| 7:4 | `Rd` (`R0`–`R15`) |
| 3:0 | `Rs` (`R0`–`R15`) |

Unused `Rd` and `Rs` fields are encoded as 0. A nonzero unused field is a reserved encoding and takes the invalid-opcode path in §6. Form-2 `JMP` and form-2 `CALL` encode `Rd` = 0 and `Rs` = 0. `PUSH` encodes `Rd` = 0. `POP` encodes `Rs` = 0. Implied instructions encode `Rd` = 0 and `Rs` = 0.

### Forms and length

| Form | Role | Bytes when decoding mode is D64 | Bytes when decoding mode is D32 |
| --- | --- | --- | --- |
| 0 | Register, implied, system-register, stack, `[Rs]` | 2 | 2 |
| 1 | Immediate, base displacement, PC-relative branch, `MOVE`, `FILL` | 2 + W | 2 + w |
| 2 | Absolute address, absolute branch, `LEA` PC-relative | 2 + A | 2 + a |
| 3 | Scaled indexed memory | 8 | 6 |

`W` is 8 when the opcode is `MOVI64`, and 4 for every other form-1 opcode. `w` is 4 when the opcode is `MOVI32`, and 2 for every other form-1 opcode. `A` is 8. `a` is 4. Immediate, displacement and address payloads follow the first unit with no padding.

Form 3 is legal only for `LD8`–`LD64`, `ST8`–`ST64`, `LEA`, and the memory-indirect `JMP` and `CALL` opcodes. For every other opcode, form 3 is invalid. A form-3 payload is one 16-bit index unit followed by a signed displacement. The displacement is 4 bytes when the decoding mode is D64 and 2 bytes when the decoding mode is D32. In the index unit, bits 3:0 are `Ri`, bits 5:4 are the log2 of the scale, and bits 15:6 must be 0. Scale values are 1, 2, 4 and 8, encoded as log2 values 0, 1, 2 and 3. A nonzero bit in bits 15:6 takes the invalid-opcode path in §6. The effective address is `Rs + (Ri << scale) + disp`, wrapping modulo 2^64. Canonical checks apply as they do for the other memory forms.

`MOVI64` is a D64 opcode. When the decoding mode is D32, it is an invalid opcode.

### 64-bit immediates and addresses

A 64-bit immediate is the 8-byte payload of `MOVI64`. A 32-bit immediate is the 4-byte payload of `MOVI32`, zero-extended to 64 bits. An ALU immediate is a 4-byte payload when the decoding mode is D64, sign-extended to 64 bits.

A 64-bit address is the 8-byte payload of a form-2 memory instruction, a form-2 direct `JMP`, a form-2 direct `CALL`, and a form-2 branch. That payload is the absolute target of those instructions. A base-plus-displacement address is `Rs` plus a 4-byte signed displacement when the decoding mode is D64. A form-2 `LEA` payload is a signed displacement from the next `PC`, 8 bytes when the decoding mode is D64 and 4 bytes when the decoding mode is D32.

### Separate opcode space

The D64 opcode space is separate from the 65C02 opcode space, the 65816 opcode space, and the WDC 65832 opcode space. The decoding mode selects the table. The same numeric first unit therefore names a D64 instruction when the decoding mode is D64 and a 65xx opcode in a 65xx state. Consequences:

- A decoder requires the decoding mode. A disassembler requires the decoding mode. An assembler requires the decoding mode. A byte stream is not self-describing.
- The 65C02 state keeps today's `Cpu65C02OpcodeTableBuilder` table unchanged.
- D64 dispatch indexes a table compiled from the definitions in this spec. It does not share slots with 65xx opcodes.
- Guest `$42 $42` `VMCALL` exists only in 65xx states. D64 firmware uses `HVCALL`.

### Decisions

- Encoding is variable length. The opcode unit is 16 bits, little-endian. Length comes from the first unit and the decoding mode.
- All multibyte data is little-endian.
- 64-bit immediates and 64-bit addresses are little-endian payloads of the forms above.
- Form 3 is the scaled indexed memory form. Its length is 8 bytes in D64 and 6 bytes in D32.
- The D64 opcode space is separate from every 65xx opcode space.

## 2. D32 forms

A D32 encoding is the D64 encoding with the narrower immediate and address forms selected when the decoding mode is D32. The first unit layout, opcodes, forms, mnemonics and privilege rules stay the same.

| Field | Decoding mode D64 | Decoding mode D32 |
| --- | --- | --- |
| Form-1 ALU immediate | 4-byte signed | 2-byte signed |
| Form-1 memory displacement | 4-byte signed | 2-byte signed |
| Form-1 PC-relative branch displacement | 4-byte signed, from the next `PC` | 2-byte signed, from the next `PC` |
| Form-1 `MOVE` and `FILL` payload | 4-byte | 2-byte |
| Form-2 absolute address | 8-byte | 4-byte, zero-extended to the D32 address width that #1163 defines |
| Form-2 `LEA` displacement | 8-byte signed, from the next `PC` | 4-byte signed, from the next `PC` |
| Form-3 index displacement | 4-byte signed | 2-byte signed |
| Memory-indirect target width | 8-byte | 4-byte, zero-extended |
| `MOVI32` payload | 4-byte, zero-extended | 4-byte |
| `MOVI64` | 8-byte payload | Invalid opcode |

D32 form-0 instructions stay 2 bytes. D32 form-3 instructions are 6 bytes. #1163 owns the 32-bit view of the 64-bit registers and every further D32 instruction. This section is only the mapping of narrower immediates and addresses. Firmware at `Hypervisor` never uses these narrower forms, including after `WRSYS MODE` stores 1.

If the protected 65816 or any 65xx extension adds general registers, only `X` and `Y` index, and the added registers never create new indexed addressing modes. D64 and D32 are not bound by that rule: any `R` register can index through form 3.

### Decisions

- D32 uses the D64 first unit and opcodes. The decoding mode selects the narrower payload widths and lengths in the table above.
- `MOVI64` is invalid when the decoding mode is D32.
- The 65xx index rule above does not bind D64 or D32.

## 3. Minimum firmware instruction set

Each row is one instruction. Encoding names opcode, form, and which first-unit fields are live. Cycle rules use the names in §5. Flag "-" means no `P` bit changes. `N` and `Z` follow the width of the result the instruction writes: 64 bits when the decoding mode is D64, except `LD8`/`LD16`/`LD32`, whose flag width is the memory width.

`Rd` is the destination. `Rs` is the source. Store instructions use `Rd` as the value register.

### Move, immediate, ALU, compare

| Mnemonic | Encoding | Operands | Semantics | Flags | Privilege | Cycles |
| --- | --- | --- | --- | --- | --- | --- |
| `NOP` | op 0, form 0 | none | No register change. No memory change. | - | Any | 1 |
| `MOV` | op 1, form 0 | `Rd`, `Rs` | `Rd` ← `Rs`. | N,Z from `Rd` | Any | 1 |
| `MOVI32` | op 2, form 1 | `Rd`, `#imm32` | `Rd` ← zero-extended imm32. | N,Z from `Rd` | Any | 2 |
| `MOVI64` | op 3, form 1 | `Rd`, `#imm64` | `Rd` ← imm64. Invalid when the decoding mode is D32. | N,Z from `Rd` | Any | 2 |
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

Carry for `ADD`/`ADDI` is unsigned carry out. Carry for `SUB`/`SUBI`/`CMP`/`CMPI` is set when no borrow occurs. Overflow is signed overflow. `D` and `B` stay unchanged. Arithmetic is binary. `D` has no effect. Arithmetic width and flag width follow the decoding mode.

### Load and store

Memory addresses are computed as follows.

| Form | Address when decoding mode is D64 | Address when decoding mode is D32 |
| --- | --- | --- |
| 0 | `Rs` | `Rs` |
| 1 | `Rs` + signed displacement | `Rs` + signed displacement |
| 2 | Absolute address payload | Absolute address payload |
| 3 | `Rs + (Ri << scale) + disp`, wrapping modulo 2^64 | `Rs + (Ri << scale) + disp`, wrapping modulo 2^64 |

A non-canonical D64 address raises `MmuFault` as host-architecture §5 states. Loads zero-extend to 64 bits. Stores write the low bits of `Rd` for the mnemonic width. Access width is the mnemonic width. Multibyte loads and stores use the little-endian rule in §1. Unaligned access executes and costs the unaligned extra in §5.

| Mnemonic | Encoding | Operands | Semantics | Flags | Privilege | Cycles |
| --- | --- | --- | --- | --- | --- | --- |
| `LD8` | op 16, forms 0–3 | `Rd`, memory | `Rd` ← zero-extended byte at address. | N,Z at width 8 | Any | 2 + mem; form 3 adds 1 |
| `LD16` | op 17, forms 0–3 | `Rd`, memory | `Rd` ← zero-extended 16-bit value. | N,Z at width 16 | Any | 2 + mem; form 3 adds 1 |
| `LD32` | op 18, forms 0–3 | `Rd`, memory | `Rd` ← zero-extended 32-bit value. | N,Z at width 32 | Any | 2 + mem; form 3 adds 1 |
| `LD64` | op 19, forms 0–3 | `Rd`, memory | `Rd` ← 64-bit value. | N,Z at width 64 | Any | 2 + mem; form 3 adds 1 |
| `ST8` | op 20, forms 0–3 | `Rd`, memory | Store low 8 bits of `Rd`. | - | Any | 2 + mem; form 3 adds 1 |
| `ST16` | op 21, forms 0–3 | `Rd`, memory | Store low 16 bits of `Rd`. | - | Any | 2 + mem; form 3 adds 1 |
| `ST32` | op 22, forms 0–3 | `Rd`, memory | Store low 32 bits of `Rd`. | - | Any | 2 + mem; form 3 adds 1 |
| `ST64` | op 23, forms 0–3 | `Rd`, memory | Store `Rd`. | - | Any | 2 + mem; form 3 adds 1 |
| `LEA` | op 50, forms 0, 1, 3 | `Rd`, memory address | `Rd` ← effective address. No memory access. | - | Any | form 0: 1; form 1: 2; form 3: 3 |
| `LEA` | op 50, form 2 | `Rd`, `[PC+disp]` | `Rd` ← next `PC` + signed displacement. | - | Any | 2 |
| `MOVE` | op 51, form 1 | `[Rd]`, `[Rs]`, `Rc` | Copy the byte count in register `Rc` from the address in `Rs` to the address in `Rd`, correct for overlapping ranges. | - | Any | 2 + mem per chunk read and per chunk write |
| `FILL` | op 52, form 1 | `[Rd]`, `Rs`, `Rc` | Store the low byte of `Rs` into the byte count in register `Rc`, starting at the address in `Rd`. | - | Any | 2 + mem per chunk write |

Firmware reaches partition memory through `HVCALL` (host-architecture §11). A firmware load uses the firmware translation of the decoding mode. A firmware store uses that same translation. Milestone 1 firmware translation is identity over the firmware region `0x00000000`–`0x000FFFFF`.

`MOVE` and `FILL` name the count register `Rc`. The payload holds that register number in bits 3:0 of the first payload byte. Every other payload bit must be 0, or the instruction takes the invalid-opcode path in §6. Both instructions are restartable. Each step transfers one chunk of at most 8 bytes, then advances `Rd` and, for `MOVE`, `Rs`, and counts the `Rc` register down. The count lives in `Rc`, not in the instruction bytes. An interrupt or exit can land between chunks. `PC` stays on the instruction until `Rc` is 0, so a resume continues the operation. Each `MOVE` chunk copies from a snapshot of the remaining range, which keeps the overlap rule. A starting `Rc` of 0 completes without a memory access.

### Branch, call, return, stack

Branch displacement is signed, counted from the `PC` of the next instruction, and must be even. An odd displacement is a reserved encoding. A form-2 branch target is an absolute address and must be even. An odd form-2 branch target is a reserved encoding.

| Mnemonic | Encoding | Operands | Semantics | Flags | Privilege | Cycles |
| --- | --- | --- | --- | --- | --- | --- |
| `B` | op 24, form 1 | label | `PC` ← next `PC` + displacement. | - | Any | 1 + taken |
| `B` | op 24, form 2 | address | `PC` ← address. | - | Any | 1 + taken |
| `BEQ` | op 25, forms 1–2 | label or address | Branch when `Z` = 1. | - | Any | 1 + taken |
| `BNE` | op 26, forms 1–2 | label or address | Branch when `Z` = 0. | - | Any | 1 + taken |
| `BCS` | op 27, forms 1–2 | label or address | Branch when `C` = 1. | - | Any | 1 + taken |
| `BCC` | op 28, forms 1–2 | label or address | Branch when `C` = 0. | - | Any | 1 + taken |
| `BMI` | op 29, forms 1–2 | label or address | Branch when `N` = 1. | - | Any | 1 + taken |
| `BPL` | op 30, forms 1–2 | label or address | Branch when `N` = 0. | - | Any | 1 + taken |
| `BVS` | op 31, forms 1–2 | label or address | Branch when `V` = 1. | - | Any | 1 + taken |
| `BVC` | op 32, forms 1–2 | label or address | Branch when `V` = 0. | - | Any | 1 + taken |
| `JMP` | op 33, form 0 | `Rs` | `PC` ← `Rs`. | - | Any | 2 |
| `JMP` | op 33, form 2 | address | `PC` ← address. | - | Any | 2 |
| `JMP` | op 48, forms 0–3 | memory | Read the little-endian target from memory, then `PC` ← that target. | - | Any | 2 + mem |
| `CALL` | op 34, form 0 | `Rs` | Push next `PC` on `R15`; `PC` ← `Rs`. | - | Any | 3 + mem |
| `CALL` | op 34, form 2 | address | Push next `PC` on `R15`; `PC` ← address. | - | Any | 3 + mem |
| `CALL` | op 49, forms 0–3 | memory | Read the little-endian target from memory, push next `PC` on `R15`, then `PC` ← that target. | - | Any | 3 + 2 × mem |
| `RET` | op 35, form 0 | none | Pop `PC` from `R15`. | - | Any | 3 + mem |
| `PUSH` | op 36, form 0 | `Rs` | `R15` ← `R15` − 8; store `Rs` at `R15`. | - | Any | 2 + mem |
| `POP` | op 37, form 0 | `Rd` | Load `Rd` from `R15`; `R15` ← `R15` + 8. When `Rd` is `R15`, the loaded value is the new `R15` and the add is not applied. | N,Z from `Rd` | Any | 2 + mem |

The stack is full descending. `PUSH`, `POP`, `CALL`, `RET`, firmware vector entry, `IRET` and `RETX` use `R15` and 8-byte little-endian slots. `RET` pops the address `CALL` pushed. Each of those stack accesses adds the unaligned extra in §5 when `R15` is not aligned to 8 bytes. A memory-indirect target is 8 bytes when the decoding mode is D64. When the decoding mode is D32, the target is 4 bytes, zero-extended. Brackets always mean a memory access. Direct `JMP` and `CALL` operands are written without brackets.

Opcodes 53–63 and every reserved form are invalid.

### System registers

System-register ids occupy the `Rs` field of `RDSYS` and the `Rd` field of `WRSYS`. The other register field names the general register.

| Id | Register | Width written to `Rd` |
| --- | --- | --- |
| 0 | `P` | 16, zero-extended |
| 1 | Reserved | invalid |
| 2 | `SR` | 16, zero-extended |
| 3 | `PTBR` | 64 |
| 4 | `ASID` | 16, zero-extended |
| 5 | `VBAR` | 64 |
| 6 | `FAR` | 64 |
| 7 | `FSC` | 64 |
| 8 | `MODE` | 8, zero-extended |
| 9–15 | Reserved | invalid |

Privilege is checked before a privileged instruction's operand values are validated. A guest executing `WRSYS` therefore always exits with `PrivilegeViolation`.

At `Hypervisor`, `WRSYS` of `VBAR` requires bits 11:0 clear. `WRSYS` of `PTBR` requires 4 KB alignment. `WRSYS` of `MODE` accepts only values 0–4 and writes the `MODE` register. `WRSYS` of `SR` accepts only the value 2 in bits 1:0 and requires the other bits to be zero. Writing any other `SR` value, including 0 and 1, leaves `SR` unchanged and raises the firmware Fault vector with `FSC` = 2. `RDSYS SR` remains available. A failed `WRSYS` check is a reserved encoding.

Guest privilege is set only through the guest-state record with service 10 `WriteGuestState`. That operation rejects a guest privilege other than `User` and other than `Kernel` with `BadArgument` and no side effects.

| Mnemonic | Encoding | Operands | Semantics | Flags | Privilege | Cycles |
| --- | --- | --- | --- | --- | --- | --- |
| `RDSYS` | op 38, form 0 | `Rd`, sysreg | `Rd` ← named system register. `RDSYS MODE` returns the stored `MODE`. | - | Hypervisor | 2 |
| `WRSYS` | op 39, form 0 | sysreg, `Rs` | Named system register ← `Rs`, subject to the checks above. | `WRSYS P` replaces defined `P` bits from `Rs` | Hypervisor | 2 |

Host-architecture §12 names read and write of `SR`, `PTBR`, `VBAR`, `FAR`, `FSC` and `MODE`. `P` and `ASID` are in the host-architecture §3 register file. Firmware boot writes `SP` as `R15` with a general-register instruction. Translation tagging uses `ASID`. `P` and `ASID` are included so the firmware can initialize the fixed register file. `RDSYS` and `WRSYS` of system-register id 1 are invalid.

### Guest entry, exit, cache, interrupts, host call, halt

| Mnemonic | Encoding | Operands | Semantics | Flags | Privilege | Cycles |
| --- | --- | --- | --- | --- | --- | --- |
| `ENTERG` | op 40, form 0 | `Rs` | Enter the guest partition whose index is in `Rs`, in the stored `MODE`. | - | Hypervisor | 8 |
| `RETX` | op 41, form 0 | none | Resume the current exit using the guest-state record. | Restored from the Exit frame `P` | Hypervisor | 8 + 2 × mem |
| `INVTC` | op 42, form 0 | `Rs` | Invalidate the derived translation cache and translation TLB. | - | Hypervisor | 4 |
| `EI` | op 43, form 0 | none | Clear `P.I`. | I ← 0 | Hypervisor | 1 |
| `DI` | op 44, form 0 | none | Set `P.I`. | I ← 1 | Hypervisor | 1 |
| `IRET` | op 45, form 0 | none | Pop `PC`, then pop `P`. | Restored from the stacked `P` | Hypervisor | 4 + 2 × mem |
| `HVCALL` | op 46, form 0 | none | Issue the host-service call in §3.1. | C,Z as §3.1 | Hypervisor | 8 |
| `HALT` | op 47, form 0 | none | Stop firmware fetch. A timer wakes the firmware. A host request wakes the firmware. | - | Hypervisor | 1 |

#### `ENTERG` and `RETX`

`ENTERG` matches host-architecture §3 "Guest entry and exit". The firmware writes `MODE` with `WRSYS MODE`, writes the guest-state record with service 10 operation 5, installs guest memory mappings with service 10 `Map` and `Unmap`, installs trap policy with service 11 operation 6 (`SetTrapPolicy`), then executes `ENTERG`. The C# core saves the firmware register file, loads the guest state, sets the guest `MODE` from the stored `MODE` value, and transfers execution to the C# guest state. The saved firmware continuation is the instruction after `ENTERG`.

On exit the C# core writes the guest register file, the exit reason, the faulting address and the cycle stamp into the partition exit frame, stores the guest's faulting `PC` in the guest-state record, stores both the faulting `PC` and the following instruction's `PC` in the exit-frame record, restores the firmware register file with `MODE` = 0 at `Hypervisor`, and enters firmware through the Exit vector. Firmware identifies the partition with service 12 `ReadEvent`.

`RETX` resumes that partition. A successful `RETX` requires the two-slot Exit vector frame at the top of the firmware stack. It pops that frame, restores its `P`, saves its firmware `PC` as the firmware continuation, clears the current-exit state, writes the guest-state record back, and re-enters the guest in the guest's current mode from that record. Resume `PC` is the `PC` currently in the guest-state record. When firmware completed the faulting operation, firmware writes the following `PC` from the exit-frame record with service 10 `WriteGuestState` before `RETX`. When firmware skipped the faulting operation, firmware writes that same following `PC` before `RETX`. Firmware `MODE` during the exit handler is 0 and is not the resume mode. `RETX` with no current exit frame raises the Fault vector with `FSC` = 4 (`NoExitFrame`) and leaves the stack unchanged.

An Exit handler that does not resume the partition finishes with the two-slot Exit vector frame at the top of the firmware stack and executes `IRET`. `IRET` pops that frame and continues firmware execution at the stacked firmware `PC`. That stacked `PC` is the instruction after the `ENTERG` that entered the guest. After a successful `RETX`, that stacked `PC` is the instruction after that `RETX`.

`ENTERG` with partition index 0 raises the Fault vector with `FSC` = 5 (`BadPartition`). `ENTERG` with an unknown partition index raises that same fault.

#### `INVTC`

`Rs` = 0 invalidates every partition's derived lookup cache and translation TLB. A nonzero `Rs` invalidates the partition whose index is in `Rs`. Milestone 1 Pocket2e uses the flat `MainBus` table and does not consult those layers. The instruction still exists because host-architecture §12 requires it. An unknown nonzero partition index raises `FSC` = 5.

#### `HALT`

`HALT` advances `PC` to the next instruction, then stops firmware instruction fetch. The root timebase continues. A firmware timer wakes the firmware through the Timer vector. A host request wakes the firmware through the HostService vector. Firmware vector entry stacks that next `PC`. After the handler returns with `IRET`, execution continues at the instruction after `HALT`. The handler is ordinary firmware. `HALT` itself charges 1 cycle. Wait time is root time. Wait time is not instruction cycles.

#### Firmware vector entry

This rule applies only to firmware at `Hypervisor`. IRQ, NMI, Exit, Fault, Privilege, Timer and HostService entry push `P` zero-extended to 64 bits on `R15`, then push `PC` on `R15`, set `I`, and load `PC` from the host vector at `VBAR` + 8 × index. Index 0 is Reset. Reset loads `PC` from the Reset entry and does not push a frame. Vector reads are little-endian 8-byte reads. The cost of this entry is the rule in §5.

Each host thread holds one firmware event context: vector index, partition index, and timer id. Every firmware vector entry sets that context. A nested firmware interrupt saves the previous context and restores it when the nested handler returns. Service 12 `ReadEvent` returns the current context.

NMI is not masked by `I`. IRQ is taken only when `I` is clear.

A D64 partition takes IRQ and NMI from its partition-local vector table. Those 64-bit entries are little-endian. A D64 guest never enters the host Fault vector. A D32 guest never uses the host `VBAR`. D32 invalid-instruction and vector behavior belongs to #1163.

### 3.1 Host-service call

`HVCALL` is the only path from firmware to the C# host. The firmware is never a trap target. Guest `$42 $42` `VMCALL` stays the #870 encoding. This section maps both encodings onto the catalog in [`Host Services Boundary.md`](Host%20Services%20Boundary.md).

`HVCALL` was formerly `HCALL`.

#### Naming

Firmware names the service in `R0` and the operation in `R1`. Both are unsigned 16-bit values in the low bits. High bits of `R0` and `R1` are ignored.

Guest `VMCALL IDENT` (`$42 $42 $EA`) resolves to service 9 operation 0 (`Capabilities.Query`). Every other guest selector that #870 assigns resolves to exactly one `(service, operation)` pair in the tables below. #870 owns the selector bytes. This spec owns the pair those selectors resolve to.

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
| `R8`–`R14` | Preserved | Preserved | Preserved |
| `R15` (`SP`) | Preserved | Preserved | Preserved |

Unused argument registers are 0. A successful call clears `C` and sets `Z`. A failed call sets `C` and clears `Z`. `N`, `V`, `D`, `B` and `I` stay unchanged. Completion is the return of `HVCALL`. Catalog operations run synchronously on the calling thread. The firmware timer thread does not run catalog operations 1–9. Firmware services 10–12 run on the calling firmware thread, including the firmware timer thread. Structured data transferred by a host call uses the little-endian rule in §1.

Error codes:

| Code | Name | Meaning |
| --- | --- | --- |
| 1 | `BadService` | `R0` is not a defined service. |
| 2 | `BadOperation` | `R1` is not a defined operation of that service. |
| 3 | `CapabilityDenied` | The grant for that operation is absent. No side effects. |
| 4 | `BadArgument` | An argument is out of range. A pointer is unusable. A reserved field is nonzero. A guest privilege is outside `User` and `Kernel`. A grant mask contains an undefined bit. |
| 5 | `NotFound` | The named partition does not exist. Partition index 0 on a partition-specific call other than `Capabilities.Query`, `ReadEvent` and `ReportTimerNotice`. The named unit does not exist. The named slot does not exist. The named path does not exist. |
| 6 | `Busy` | The target is in a state that rejects the operation. |
| 7 | `Failed` | The host operation failed after the arguments were accepted. |

A denied guest `VMCALL` keeps the catalog rule: carry set, documented error code, no side effects. Guest error codes stay the #870 set. Firmware `HVCALL` uses the table above.

#### Partition index 0

Service 11 `Create` returns partition indices starting at 1. Index 0 is never a partition. Index 0 means all partitions for `INVTC`. Index 0 means the firmware itself for `Capabilities.Query` and for `ReadEvent`. Index 0 means no partition for `ReportTimerNotice`. Every other partition-specific call with index 0 returns `NotFound`.

#### Catalog map

Service ids 1–9 are the Host Services Boundary catalog. Service ids 10–12 are hypervisor operations the firmware needs to boot, reach partition memory, and report ready. Guest `VMCALL` cannot name services 10–12. A guest selector that resolved to those ids would be a #870 bad selector.

Pointer arguments from firmware are firmware-region addresses. Pointer arguments from a guest `VMCALL` are guest addresses. The C# runtime copies through the catalog. The firmware never receives a host pointer.

| Service | Id | Operation | Id | Firmware arguments | Firmware results | Guest resolution |
| --- | --- | --- | --- | --- | --- | --- |
| Block storage | 1 | `ReadBlock` | 0 | `R2` unit, `R3` block, `R4` partition index, `R5` guest buffer address | `R1` status code; 512 bytes written at that guest buffer | `$Cn80` / `$Cn83` and the #870 block selector |
| Block storage | 1 | `WriteBlock` | 1 | `R2` unit, `R3` block, `R4` partition index, `R5` guest buffer address | `R1` status code | same |
| Block storage | 1 | `Status` | 2 | `R2` unit, `R3` partition index | `R1` status code | same |
| Block storage | 1 | `ReadSector` | 3 | `R2` unit, `R3` track, `R4` sector, `R5` partition index, `R6` guest buffer address | 256 bytes written at that guest buffer; `R1` RWTS status | DrivePort RWTS READ and the #870 sector selector |
| Block storage | 1 | `WriteSector` | 4 | same as `ReadSector` | `R1` RWTS status | DrivePort RWTS WRITE and the #870 sector selector |
| Clock | 2 | `Now` | 0 | `R2` partition index | `R1` `DateTime.Ticks` of that partition's `IClockSource.CurrentTime` | `$BF06`, PocketWatch, #870 clock selector |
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
| Capabilities | 9 | `Query` | 0 | `R2` partition index, 0 for the firmware itself | `R1` catalog version = 1, `R2` grant mask | `VMCALL IDENT` |
| Partition memory | 10 | `Read` | 0 | `R2` partition index, `R3` guest address, `R4` firmware dest, `R5` length | bytes copied into firmware memory | Firmware only |
| Partition memory | 10 | `Write` | 1 | `R2` partition index, `R3` guest address, `R4` firmware source, `R5` length | none | Firmware only |
| Partition memory | 10 | `Map` | 2 | `R2` partition index, `R3` guest page, `R4` host physical page, `R5` permission bits | none | Firmware only |
| Partition memory | 10 | `Unmap` | 3 | `R2` partition index, `R3` guest page | none | Firmware only |
| Partition memory | 10 | `ReadGuestState` | 4 | `R2` partition index, `R3` firmware dest of the guest-state record | record written | Firmware only |
| Partition memory | 10 | `WriteGuestState` | 5 | `R2` partition index, `R3` firmware source of the guest-state record | none | Firmware only |
| Partition memory | 10 | `ReadExitFrame` | 6 | `R2` partition index, `R3` firmware dest of the exit-frame record | record written | Firmware only |
| Partition control | 11 | `Create` | 0 | `R2` firmware address of the create record | `R1` partition index, starting at 1 | Firmware only |
| Partition control | 11 | `Start` | 1 | `R2` partition index | none | Firmware only |
| Partition control | 11 | `Pause` | 2 | `R2` partition index | none | Firmware only |
| Partition control | 11 | `Reset` | 3 | `R2` partition index | none | Firmware only |
| Partition control | 11 | `Stop` | 4 | `R2` partition index | none | Firmware only |
| Partition control | 11 | `Destroy` | 5 | `R2` partition index | none | Firmware only |
| Partition control | 11 | `SetTrapPolicy` | 6 | `R2` partition index, `R3` firmware address of the policy record, `R4` length | none | Firmware only |
| Partition control | 11 | `SetGrants` | 7 | `R2` partition index, `R3` grant mask | none | Firmware only |
| Partition control | 11 | `SetSignal` | 8 | `R2` partition index, `R3` signal, `R4` 1 to assert and 0 to withdraw | none | Firmware only |
| Partition control | 11 | `ReportNotice` | 9 | `R2` partition index | none | Firmware only |
| Partition control | 11 | `Fault` | 10 | `R2` partition index | none | Firmware only |
| Partition control | 11 | `PowerOn` | 11 | `R2` partition index | none | Firmware only |
| Partition control | 11 | `PowerOff` | 12 | `R2` partition index | none | Firmware only |
| Partition control | 11 | `ShutDown` | 13 | `R2` partition index | none | Firmware only |
| Partition control | 11 | `Resume` | 14 | `R2` partition index | none | Firmware only |
| Host control | 12 | `ReportReady` | 0 | none | none | Firmware only |
| Host control | 12 | `ReadRootTime` | 1 | none | `R1` root-time nanoseconds | Firmware only |
| Host control | 12 | `ArmTimer` | 2 | `R2` timer id, `R3` root-time deadline | none | Firmware only |
| Host control | 12 | `CancelTimer` | 3 | `R2` timer id | none | Firmware only |
| Host control | 12 | `ReadEvent` | 4 | none | `R1` vector index, `R2` partition index, `R3` timer id | Firmware only |
| Host control | 12 | `QueryCatalog` | 5 | none | `R1` catalog version = 1, `R2` firmware grant mask | Firmware only |
| Host control | 12 | `ReportTimerNotice` | 6 | `R2` timer id, `R3` partition index, `R4` notice code | none | Firmware only |
| Host control | 12 | `ReportHostFailure` | 7 | `R2` `FAR`, `R3` `FSC` | none; the call is terminal | Firmware only |

Grant mask bits, low bit first: `block.read`, `block.write`, `clock.read`, `serial.read`, `serial.write`, `media.mount`, `display.present`, `audio.out`, `input.inject`, `memory.bulk`. `SetGrants` rejects any other bit with `BadArgument` and no side effects. Firmware services 10–12 require `Hypervisor` privilege and no catalog grant.

`Clock.Now` returns that partition's configured calendar time from its existing [`IClockSource.CurrentTime`](../../src/BadMango.Emulator.Devices/Interfaces/IClockSource.cs): host time, frozen time, and offset time. `R1` is `DateTime.Ticks`, 100-nanosecond units since 0001-01-01 00:00:00. The returned calendar fields are preserved. No time-zone conversion is applied. `$BF06`, PocketWatch, and the guest clock selector resolve to the same partition clock and keep their existing guest-visible formats. Root-time scheduling uses service 12 `ReadRootTime`.

`SetSignal` uses signal 0 for IRQ, signal 1 for NMI, and signal 2 for RESET, following host-architecture §6. `ReportNotice` reads that partition's saved exit frame and reports its exit reason and faulting `PC` as a partition notice. Firmware uses `ReportNotice` to report a privilege violation.

`Fault` sets the named partition to run state `Faulted`, leaves power `On`, and stores the fault record from that partition's saved exit frame. `PowerOn` is allowed only from power `Off`. It sets power `On` and run state `Running`, or run state `Paused` when the partition was created start-paused. `PowerOff` sets power `Off` and run state `Created` and advances that partition's epoch. `ShutDown` moves power through `ShuttingDown` to `Off`, sets run state `Created`, and advances that partition's epoch. `Resume` moves `Paused` or `Stopped` to `Running`. From `Stopped`, `Resume` warm-resets first.

`QueryCatalog` returns the catalog version and the firmware grant mask. Boot uses `QueryCatalog` on the firmware timer thread. `ReportTimerNotice` reports a timer notice. `R3` may be 0 when the timer has no partition. `ReportHostFailure` marks the host failed with the supplied `FAR` and `FSC`, pauses already-built partitions, and does not return to firmware.

`ReadEvent` returns partition index 0 when the current entry has no partition. It returns timer id 0 when the current entry is not a Timer event.

`HostKey.None` is rejected with `BadArgument`. Map permission bits are bit 0 read, bit 1 write, bit 2 execute, bit 3 user. The guest-state record, exit-frame record, create record and policy record are firmware-memory byte arrays named by the pointer arguments above. The guest-state record includes the guest privilege, the guest's current mode, and `R15` carried as `SP` as required fields. The exit-frame record includes the faulting `PC` and the following instruction's `PC` as required fields. #1165 defines the byte layout of those four records. This spec fixes the pointer arguments, the required fields, and the service numbers.

`ReportReady` is the boot handshake in host-architecture §11. The C# runtime treats a missing ready report as a boot failure.

Firmware `HVCALL` has no mouse operation and no capture operation. Those host-session members stay on the C# host-session API. Milestone 1 Pocket2e input stays on the current C# path.

### Decisions

- The minimum firmware instruction set is the rows in this section. Every host-architecture §12 function maps to at least one row with mnemonic, encoding, operands, semantics, flags, privilege and cycles filled in.
- `HVCALL` names service in `R0` and operation in `R1`, takes arguments in `R2`–`R7`, returns status in `R0` and results in `R1`–`R5`, reports success with `C` clear and failure with `C` set, and completes on return.
- Guest `$42 $42` `VMCALL` and firmware `HVCALL` resolve to the same catalog services 1–9. Services 10–12 are firmware-only.
- `ENTERG` and `RETX` implement guest entry and resume. `INVTC` invalidates the derived translation cache. `HALT` waits for a timer. `HALT` waits for a host request.
- Partition index 0 is never a partition. `Create` returns indices starting at 1.
- `SP` is `R15`. Form 3, `LEA`, memory-indirect `JMP` and `CALL`, `MOVE`, and `FILL` are part of the minimum set.

## 4. Privilege and exits

Hypervisor-only instructions are `RDSYS`, `WRSYS`, `ENTERG`, `RETX`, `INVTC`, `EI`, `DI`, `IRET`, `HVCALL` and `HALT`. Every remaining instruction in §3 runs at `User`, at `Kernel`, and at `Hypervisor`, subject to translation.

Privilege is checked before a privileged instruction's operand values are validated. At `Kernel`, a hypervisor-only instruction does not execute. At `User`, a hypervisor-only instruction does not execute. The C# core takes a full exit with reason `PrivilegeViolation` (host-architecture decisions 4, 12 and 13, and §4). The exit saves the partition identity, the execution mode, the running privilege level, the guest register file, the faulting program counter, the attempted operation, the guest cycle stamp, and the interrupt-mask state. The firmware records the violation and reports it with service 11 `ReportNotice`. When the partition policy treats a privilege violation as recoverable, the firmware writes the following `PC` with service 10 `WriteGuestState` and resumes with `RETX`, with a guest-visible fault. When the partition policy treats a privilege violation as fatal, the firmware leaves the partition `Stopped` and returns with `IRET`.

A partition never runs at `Hypervisor`. A guest privilege outside `User` and `Kernel` is rejected by `WriteGuestState`. Firmware `WRSYS SR` cannot lower the live firmware privilege.

Firmware execution stays at `Hypervisor`. Only firmware at `Hypervisor` enters the host Fault vector directly. A firmware invalid opcode raises the firmware Fault vector. An unaligned firmware `PC` raises the firmware Fault vector. A failed `WRSYS` check raises the firmware Fault vector. `RETX` with no exit frame raises the firmware Fault vector. `ENTERG` with a bad partition index raises the firmware Fault vector. `INVTC` with a bad nonzero partition index raises the firmware Fault vector. That path is a firmware fault under host-architecture §11 if the firmware cannot continue. It is not a partition `PrivilegeViolation`.

For a D64 guest at `Kernel` and at `User`, an invalid opcode, a reserved opcode, and an odd `PC` do not execute. The C# core saves the guest state and the faulting `PC` into that partition's exit frame, restores firmware state with `MODE` = 0 at `Hypervisor`, and enters firmware through the Exit vector. The exit reason is `PartitionFault`. Firmware marks only that partition `Faulted` and does not resume it. Host-architecture §4 describes `PartitionFault` as a run-loop failure and as a device failure. This spec uses that existing reason for a D64 guest invalid instruction so that no ninth exit reason is added.

D32 `Kernel` execution of firmware `HVCALL` exits with `PrivilegeViolation`. D32 `User` execution of firmware `HVCALL` exits with `PrivilegeViolation`. The D32 guest-facing host-call instruction belongs to #1163. That instruction preserves the policy in host-architecture §1: a D32 `User` call is a privilege violation; a permitted D32 `Kernel` call uses the C# fast path unless policy requires an exit. That instruction maps to services 1–9. A D32 guest never uses the host `VBAR`.

Guest `$42 $42` `VMCALL` from a 65C02 guest stays on the C# fast path when the profile enables the gateway, unless trap policy marks that selector as a full exit. Guest `$42 $42` `VMCALL` from a 65816 guest stays on the C# fast path when the profile enables the gateway, unless trap policy marks that selector as a full exit. Guest `$42 $42` `VMCALL` from a WDC 65832 guest stays on that same 65xx gateway path.

### Decisions

- The hypervisor-only instructions are the ten named above.
- At `Kernel` each of those instructions exits with `PrivilegeViolation` and the saved state listed above. At `User` each of those instructions exits with `PrivilegeViolation` and the saved state listed above.
- Firmware faults use the firmware Fault vector. Partition privilege failures use exit reason `PrivilegeViolation` and `ReportNotice`.
- A D64 guest invalid instruction exits with `PartitionFault`, marks that partition `Faulted`, and does not resume it.
- D32 guest-facing host calls belong to #1163. Firmware `HVCALL` at D32 `Kernel` and at D32 `User` exits with `PrivilegeViolation`.

## 5. Cycle rules

Firmware instruction costs are counted in root ticks on the root timebase. One named cycle is one root tick. Guest 65C02 cycle counts stay the current `Cpu65C02` counts. D64 cycle rules do not apply to the 65C02 state. Guest rejection costs in this section are root ticks and are not mixed with 65C02 guest cycle counts.

| Name | Cost |
| --- | --- |
| Base | The Cycles column in §3, before extras |
| `mem` | 1 for an aligned access that hits the firmware region. 1 for an aligned access that hits a cached translation. 4 for an aligned access that walks translation. 8 for an access that raises `MmuFault` before the fault is taken. |
| Unaligned extra | 1 when the access address is not aligned to the access width. For an 8-byte stack access, 1 when `R15` is not aligned to 8 bytes. |
| Form 3 | 1 base root tick more than the form-1 version of the same instruction |
| `taken` | 1 when a conditional branch is taken, and 1 for every `B` |
| Host service | 0 extra firmware cycles. `HVCALL` costs 8. The service runs synchronously inside that instruction. |

`CALL`, `RET`, `PUSH`, `POP`, `IRET` and `RETX` add `mem` once per 8-byte stack access, plus the unaligned extra for that access when `R15` is not aligned to 8 bytes. A memory-indirect `JMP` or `CALL` adds `mem` for the pointer read on top of the direct cost.

Firmware vector entry for IRQ, NMI, Exit, Fault, Privilege, Timer and HostService costs 2 base root ticks, plus two 8-byte stack writes, plus one 8-byte vector read. Each of those three accesses adds its own `mem` cost. Each stack write adds the unaligned extra when `R15` is not aligned to 8 bytes. Reset costs 2 plus one vector read.

`MOVE` costs 2 base root ticks plus `mem` for each chunk read and each chunk write. `FILL` costs 2 base root ticks plus `mem` for each chunk write. A chunk is at most 8 bytes.

A firmware invalid instruction, a firmware reserved instruction, a failed `WRSYS`, and every other firmware fault charge none of the instruction's normal base cost. They charge only the cost of the failing access when this section already defines one, plus the Fault entry cost. A faulting memory access uses `mem` = 8.

A guest privileged instruction rejected with `PrivilegeViolation` charges no normal instruction cost. A guest invalid instruction charges no normal instruction cost. Each of those paths charges 2 root ticks for the control transfer, plus the firmware Exit entry cost.

A taken branch pays base 1 plus `taken` 1. An untaken conditional branch pays 1.

Milestone 1 firmware data accesses hit the dedicated region and use `mem` = 1 when aligned.

### Decisions

- Each instruction has the cycle rule in its §3 row, plus the extras in this section.
- Costs are root ticks. Memory operands add `mem` and the unaligned extra. A taken branch adds 1. Form 3 adds 1 base root tick over the form-1 cost.
- Firmware vector entry, Reset, firmware faults, guest rejection, `MOVE`, and `FILL` use the costs in this section.

## 6. Dispatch

`CpuD64` dispatches from one table compiled from the definitions in this spec. The table index is the opcode field of the first unit, bits 15:10. Each entry names the handler, the legal forms, and the length rule for the decoding mode. Fetch reads the first unit, looks up that entry, reads the remaining bytes the length rule names, and runs the handler. A change of decoding mode only repoints the active table.

The 65C02 state uses today's 256-entry table unchanged. The D32 state uses a table compiled from the same definitions with the D32 length rule. At `Hypervisor` the active table is the D64 table even when the stored `MODE` is not 0.

An invalid opcode is opcode 53–63. An invalid opcode is form 3 on an opcode that does not list form 3. An invalid opcode is a form-3 index unit whose bits 15:6 are not 0. An invalid opcode is a `MOVE` or `FILL` payload with any bit set outside the `Rc` register number. An invalid opcode is a form the opcode does not list. An invalid opcode is a nonzero unused register field. An invalid opcode is a reserved system-register id, including id 1. An invalid opcode is a failed `WRSYS` check at `Hypervisor`. An invalid opcode is an odd branch displacement. An invalid opcode is an odd form-2 branch target. An invalid opcode is `MOVI64` when the decoding mode is D32. At `Hypervisor`, the invalid-opcode path sets `FSC` = 2 (`InvalidOpcode`), `FAR` = faulting `PC`, and takes the firmware Fault vector. `PC` of the faulting instruction is the stacked `PC`. At D64 `Kernel` and at D64 `User`, an invalid opcode follows the guest invalid-instruction path in §4.

A reserved encoding is an invalid opcode. There is no separate reserved-instruction trap.

The firmware step loop performs no trap check. Firmware code is never a trap target.

### Decisions

- Dispatch uses the per-state table selected by the decoding mode, indexed by the first unit's opcode field, with length from that unit and the decoding mode.
- A firmware invalid opcode takes the Fault vector with `FSC` = 2 and `FAR` equal to the faulting `PC`. A firmware reserved opcode takes that same Fault path.
- A D64 guest invalid opcode follows §4.

## 7. Assembly syntax

The minimal firmware assembler follows the PocketASM source format wherever that format applies: line fields, `;` comments, labels with optional colon, local labels, `=` and `.EQU`, `*` as the current program counter, `$` hex, decimal, `@` octal, `%` binary, character literals, `.ORG`, `.BYTE` / `.DB`, `.WORD` / `.DW`, `.INCLUDE`, `.CPU`.

Firmware source begins with `.CPU "D64"`.

### Mnemonics and operands

Mnemonics are the §3 names, case-insensitive. Operands are comma-separated.

| Operand | Syntax | Example |
| --- | --- | --- |
| General register | `R0`–`R15` | `MOV R1, R2` |
| Register alias | `A`, `X`, `Y`, `D`, `SP` | `LD8 A, [D+$12]` |
| Immediate | `#` expression | `MOVI32 R0, #$1000` |
| System register | `P`, `SR`, `PTBR`, `ASID`, `VBAR`, `FAR`, `FSC`, `MODE` | `RDSYS R0, VBAR` |
| Memory, register | `[Rs]` | `LD64 R1, [R2]` |
| Memory, displacement | `[Rs+disp]` | `ST32 R1, [R2+$10]` |
| Memory, displacement | `[Rs-disp]` | `ST32 R1, [R2-$10]` |
| Memory, absolute | `[address]` | `LD8 R0, [$000C0000]` |
| Memory, indexed | `[Rs+Ri]` | `LD8 A, [D+X]` |
| Memory, scaled index | `[Rs+Ri*s]` | `JMP [R5+X*8]` |
| Memory, scaled index and displacement | `[Rs+Ri*s+disp]` | `LD8 A, [D+X+$12]` |
| Memory, scaled index and negative displacement | `[Rs+Ri*s-disp]` | `LD8 A, [D+X-$12]` |
| `LEA` PC-relative | `expr` | `LEA R4, TABLE` |
| `LEA` PC-relative | `[PC+disp]` | `LEA R4, [PC+16]` |
| `LEA` PC-relative | `[PC-disp]` | `LEA R4, [PC-16]` |
| Branch target | label | `BNE LOOP` |
| Branch target | `*` expression | `BNE *+8` |
| Branch target | absolute address | `BNE $00001000` |
| Jump target | `Rs` | `JMP R3` |
| Jump target | absolute address | `JMP $00001000` |
| Jump target | label | `JMP LOOP` |
| Jump target | memory | `JMP [R5]` |
| Call target | `Rs` | `CALL R3` |
| Call target | absolute address | `CALL $00001000` |
| Call target | label | `CALL LOOP` |
| Call target | memory | `CALL [R5]` |
| Block move | `[Rd], [Rs], Rc` | `MOVE [R4], [R5], R6` |
| Block fill | `[Rd], Rs, Rc` | `FILL [R4], R5, R6` |

`HVCALL`, `RET`, `RETX`, `EI`, `DI`, `IRET`, `HALT`, `NOP` take no operands.

The assembler and this spec accept these fixed aliases. An alias is a name only. It has no width and no behavior of its own. Any register can be a base or an index. D64 and D32 both accept the aliases. The disassembler prints `R0`–`R14` and `SP`.

| Alias | Register |
| --- | --- |
| `A` | `R0` |
| `X` | `R1` |
| `Y` | `R2` |
| `D` | `R3` |
| `SP` | `R15` |

65xx-familiar code uses those aliases:

```assembly
LD8 A, [D+$12]      ; LDA dp
LD8 A, [D+X+$12]    ; LDA dp,X
LD8 A, [R4+Y]       ; LDA (dp),Y with the pointer in R4
JMP [R5+X*8]        ; JMP (abs,X)
```

The assembler emits op 48 for a bracketed `JMP` operand and op 49 for a bracketed `CALL` operand. The assembler emits `LEA` form 2 for `LEA Rd, expr`, where `expr` is a target address expression encoded as the signed offset from the address after the 10-byte instruction. `MOVE` and `FILL` take `Rc` as a register name. The assembler encodes that register number in the payload.

### Directives

The assembler implements `.ORG`, `.BYTE` / `.DB`, `.WORD` / `.DW`, `.LONG`, `.QUAD`, `.SPACE` / `.DS`, `.EQU` / `=`, `.INCLUDE` and `.CPU`. `.LONG` writes 4 little-endian bytes. `.QUAD` writes 8 little-endian bytes. Host vector entries are `.QUAD` values.

### Deviations from PocketASM

- Mnemonics are longer than three letters.
- Registers are `R0`–`R15` and the named system registers. There is no accumulator-only form. The aliases `A`, `X`, `Y`, `D` and `SP` name `R0`, `R1`, `R2`, `R3` and `R15`.
- Immediates of 32 and 64 bits are required.
- Memory syntax uses brackets. Brackets always mean a memory access. Direct jumps and calls are written without brackets. 65C02 addressing-mode spellings are not D64 syntax.
- `.QUAD` is added for 64-bit data.
- `.CPU "D64"` selects this instruction set.
- Macros, conditional assembly, linker directives and 65C02 opcodes are outside the minimal firmware assembler (#1164). They stay PocketASM features for #439.
- Scaled indexed addressing, `LEA`, memory-indirect jumps and calls, `MOVE` and `FILL` are D64 syntax with no PocketASM equivalent.

### Decisions

- Assembly syntax is PocketASM line structure, literals, comments, labels and the directives listed above, with the D64 operand syntax in this section.
- The deviations are the eight items listed above.
- The aliases are `A` = `R0`, `X` = `R1`, `Y` = `R2`, `D` = `R3`, and `SP` = `R15`.

## 8. Implementation stories

Existing stories, in dependency order:

1. [#1164](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1164) Minimal firmware assembler, targeting the encodings in this spec, including the register aliases, form 3, `LEA`, and memory-indirect operands.
2. [#1170](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1170) `CpuD64` with its D64 state and a 65C02 state, implementing the original §3 rows, `SP` = `R15`, the decoding-mode rule, and the cycle rules in §5.
3. [#1171](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1171) D64 host loads and boots firmware in D64 mode.

Extra stories, sized M, in dependency order. This task does not file them.

4. **M.** D64 indexed addressing, LEA, indirect jumps, MOVE/FILL. Implements form 3, `LEA`, memory-indirect `JMP` and `CALL`, absolute branches, `MOVE`, and `FILL`. Depends on #1170.
5. **M.** Implement the firmware `HVCALL` dispatcher and hypervisor services 10–12, including `ReportReady`, `ReadEvent`, `QueryCatalog`, `SetGrants`, `SetSignal`, `ReportNotice`, `Fault`, `PowerOn`, `PowerOff`, `ShutDown`, `Resume`, `ReportTimerNotice`, `ReportHostFailure`, partition-memory copy, guest-state records and exit-frame reads. Depends on #1170. Blocks #1171, because boot reports ready through `HVCALL`.
6. **M.** Implement firmware vector entry, `IRET`, `RETX` frame pop, `HALT` wake through the Timer and HostService vectors, nested event-context save and restore, and `EI`/`DI`. Depends on #1170. Blocks #1171.

#1172 remains the Milestone 1C story that runs Pocket2e as a 65C02 partition. `ENTERG` and `RETX` land in #1170 as instruction handlers and are exercised by #1172. #1172 also carries D64 guest `PartitionFault` exits for invalid guest instructions.

### Decisions

- Implementation maps onto #1164, #1170 and #1171, plus the three M-sized stories above, in that dependency order.

## Rules

- Use project-native identifiers (PocketCore, D64, D32, Pocket2e, PocketGS). Apple and other trademark names appear only in description text, to indicate compatibility.
- Never ship third-party ROMs and disk images. The project's own ROMs and firmware, such as `pocket2-charset.rom`, `boot.rom` and the D64 hypervisor firmware, ship with the product.
- This spec changes [`PocketCore D64 Host Architecture.md`](PocketCore%20D64%20Host%20Architecture.md) only in the §3 `SP` row, which names `SP` as the alias of `R15`.
- This spec adds one decision sentence to [`specs/architecture/protected-65816.md`](../architecture/protected-65816.md).
