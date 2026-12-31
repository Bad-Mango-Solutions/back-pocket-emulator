# Protected 65816 Profile

This page defines an opt-in protected profile for a future 65816 core. It is the
24-bit, M1 form of the 65832 privileged architecture: a stock-compatible CPU
until protection is enabled, with user/kernel privilege, paged memory
protection, and restartable ABORT faults.

**Covers:** the frozen protected-65816 feature set; architectural state; paging,
faults, traps, vectors, and the `$42` system group; its relationship to the
65832 M1 personality; and the implementation work that remains.

**Does not cover:** implementation of a CPU, MMU, opcode, or page-table type;
the baseline 65816 instruction set; the 65832 native ISA and ABI; device
hardware; or the later transparent-translation, PAN, and H-profile work.

**Authority:** [#920](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/920)
and its Decisions table are binding. The 65832 M1 behavior in this page wins
over older text in the
[privileged architecture draft](../../reference/Privileged%20architecture%20spec%20v0.1%20for%2065832.md).

## 1. Profile boundary and frozen feature set

**Status: Design, decided**

The protected 65816 is a separate CPU profile. A machine selects its table and
`Step` variant at build time, so the stock 65816 table and `Step` path remain
cycle-identical to a real 65816. The protected path performs no
per-instruction mode poll and, until `CR0.UM` is enabled, preserves stock
observable behavior.

The supported M1/K profile is frozen at:

- 24-bit legacy 65816 effective addresses, zero-extended for the MMU;
- U/K privilege in a system status word (SR), with H reserved;
- `CR0`, `PTBR`, `VBAR`, `ASID`, `FAR`, `FSC`, `USP`, and `SSP`;
- 4 KB, two-level paging using the 65832 PTE format;
- R/W/X/U/P/A/D/G/DEV page attributes and the reserved PTE bits;
- restartable faults through ABORT and a mode-clean native M1/K trap entry;
- stock 65816 interrupts plus `COP`, with the protected `RTE`;
- the reserved `$42 $F0`–`$42 $FF` system group;
- U/K TLB views, slow-path walks, and a no-cost translated fast path; and
- the debugger-visible `FaultKind` mirror described below.

Items explicitly outside the frozen set are PAN enforcement, transparent
translation windows, a third active ring, 32-bit general registers, hardware
task switching, nested translation, and a 32-bit vector format.

## 2. Architectural state

**Status: Design, mixed decisions and profile policy**

Privilege is not stored in `P`: `P` has no spare bit, and exposing privilege
through `PHP`, `PLP`, or stock `RTI` would create a privilege-escalation path.
The protected profile instead has a 16-bit system status word, `SR`:

| Bits | Meaning |
| --- | --- |
| 1:0 | Current privilege: 0 = U, 1 = K, 2 = H reserved, 3 = reserved invalid |
| 15:2 | Reserved; implementations must read as zero |

The hidden 65816 emulation flag `E` remains 65816 architectural mode state. A
saved trap-frame SR word uses the `SR` privilege field and encodes saved `E` in
bit 8; bits outside that representation are zero. This frame representation is
not a user-readable privilege transfer in `P`.

`USP` and `SSP` are 16-bit stack values in bank 0:

- `USP` stores S for a user context.
- `SSP` stores S for the supervisor context.
- Trap entry swaps S to SSP, and `RTE` selects the pointer for the restored
  privilege.
- Kernel code may save and restore both values while changing tasks.

### 2.1 System registers

All system registers except the unprivileged feature instruction are K-only.
The protected M1 register IDs are stable so the same `$42` encodings can be
used by M2:

| ID | Register | Architectural width/view | Notes |
| ---: | --- | ---: | --- |
| 0 | CR0 | 16 in M1 | Control bits below |
| 1 | PTBR | 24 architecturally | Physical L1-table address |
| 2 | VBAR | 24 architecturally | 64 KB-aligned virtual base |
| 3 | ASID | 16 | Reserved architecturally; writes do not alter mappings |
| 4 | FAR | 24 architecturally | Faulting virtual address |
| 5 | FSC | 16 | Numbered fault cause |
| 6 | USP | 16 | User stack pointer |
| 7 | SSP | 16 | Supervisor stack pointer |
| 8 | — | — | Reserved |
| 9 | PTBR high byte | 8 zero-extended in M1 | M1 alias for ID 1 |
| 10 | VBAR high byte | 8 zero-extended in M1 | M1 alias for ID 2 |
| 11 | — | — | Reserved |
| 12 | FAR high byte | 8 zero-extended in M1 | M1 alias for ID 4 |
| 13–255 | — | — | Reserved in this profile; access raises `illegal-instruction` |

In M1, 24-bit registers use paired operand IDs: ID 1/2/4 selects the low 16
bits and ID 9/10/12 selects the high byte for PTBR/VBAR/FAR. The high-byte
result is zero-extended in C; the low register byte is preserved when `MSR`
writes a high byte. In M2, the base ID addresses the whole 32-bit register in
A, and paired high-byte IDs are reserved. IDs 9/10/12 are therefore M1-only
aliases, not additional architectural registers.

`CR0` bits are:

| Bit | Name | Meaning |
| ---: | --- | --- |
| 0 | PG | Enable page translation |
| 1 | UM | Enable U/K protection; while clear, U behaves as K |
| 2 | NXE | Enforce execute permission |
| 3 | PAN | Reserved for a future privileged-access-to-user guard |
| 15:4 | — | Reserved, must be zero |

### 2.2 Reset

**Decisions 3, 4, and 9:**

- privilege is K;
- the 65816 is in stock emulation mode (`E=1`);
- `CR0.PG=0`, `CR0.UM=0`, `CR0.NXE=0`, and reserved `CR0.PAN=0`;
- `PTBR`, `ASID`, `FAR`, and `FSC` are zero;
- `VBAR=$000000`; and
- the reset PC comes from stock offset `$FFFC`.

Vectors are read using the protected profile's P816 vector view. Soft reset is
the same as hard reset for the CPU protection state. Machine devices retain
their separate reset contracts.

## 3. MMU and translation

**Status: Design, Decisions 5 and 8**

The MMU is a bus-side, clocked device in front of `MainBus`. It is not a
permission test embedded in opcode handlers and it owns the architectural
FAR/FSC state. CPU handlers continue to form addresses using 65816 bank,
direct-page, stack, and DBR/PBR rules. The MMU then translates:

```text
legacy 24-bit virtual address
    -> 32-bit zero-extended virtual address
    -> page-table translation
    -> physical address
    -> MainBus
```

With `CR0.PG=0`, translation is identity and the stock 24-bit address width is
unchanged. When protection is disabled by `CR0.UM=0`, the profile still uses K
semantics for access checks, so bring-up remains compatible with stock code.

### 3.1 Page tables

The PTE is the 65832 PTE, not a 65816-specific format:

| Bits | Field |
| ---: | --- |
| 0 | P (present) |
| 1 | R |
| 2 | W |
| 3 | X |
| 4 | U |
| 5 | A (accessed) |
| 6 | D (dirty) |
| 7 | G (global) |
| 8 | DEV |
| 11:9 | Reserved |
| 31:12 | PFN, or Device Page ID when DEV=1 |

The 32-bit virtual address split is 10-bit L1, 10-bit L2, and 12-bit offset. A
24-bit VA uses only L1 entries 0–3, each representing 4 MB. Both levels use the
same 32-bit page-table entry representation. PTBR points to the L1 table in
physical address space; page-table reads are physical and never translated.

L1 and PTE reserved bits are faults, not software-defined on the protected
65816. A/D are architectural hints but the frozen M1 walker does not
auto-write them. This preserves a read-only table walk unless a future profile
deliberately extends it.

### 3.2 K/U views and the host fast path

The MMU derives two VA-indexed host `PageEntry[]` views from the architectural
tables:

- the K view includes all present pages permitted to K;
- the U view includes only U pages;
- an absent K-only page in the U view records privilege failure, not a generic
  hole.

K data access to a U page is allowed. K instruction fetch from a U page is not:
the table builder leaves its U-page execute path unavailable in the K view
while retaining the read/write mapping. This is the frozen behavior behind the
reserved PAN decision.

Trap entry and `RTE` swap the active view pointer; no privilege branch is added
to a translated 4 KB fast-path access. PTBR, ASID, PTE, and explicit TLB
invalidate events rebuild or lazily repopulate the affected view. ASID is
reserved now, so the frozen profile behaves as a single address space.

The stock `PageEntry` table remains the host routing representation. Privilege
minimums are consumed while constructing the K/U views; `MainBus` is not the
owner of the architectural PTE format.

### 3.3 TLB and timing

**Decision 5:**

- a translated TLB fast-path hit adds no cycles;
- a full miss costs exactly **two cycles**, one for each of the L1 and L2 table
  reads;
- the two cycles are charged on the slow path before completing or faulting the
  access; and
- an unselected stock profile has none of this work and remains cycle-identical.

Permission and privilege checks occur before DEV dispatch. Instruction fetch
requires P, X when `CR0.NXE=1`, and privilege-compatible U; data access
requires R or W as applicable. DEV pages use a Device Page ID and retain the
permission-first rule from the 65832 draft.

Multi-byte accesses translate one byte at a time. The first failing byte latches
the fault; completed earlier writes remain written, and later bytes are not
issued. `FaultKind.BankCrossing` is debug detail, not an architectural cause.

## 4. Fault status and restart

**Status: Design, Decisions 7 and 8**

FSC is an architectural numbered code. Zero is unambiguously “no fault”; no
causal code uses zero.

| FSC | Architectural meaning | Mirrored `FaultKind` |
| ---: | --- | --- |
| 0 | No fault | `None` |
| 1 | Not present | `Unmapped` |
| 2 | Read violation | `Permission` |
| 3 | Write violation | `Permission | Write` |
| 4 | Execute violation | `Nx | Fetch` |
| 5 | Privilege violation | `Privilege`, plus `Write` or `Fetch` for that access |
| 6 | Reserved-bit violation | `Permission` |
| 7 | Device fault | `DeviceFault`, plus `Write` or `Fetch` for that access |

`FaultKind` remains the host/debug encoding. It may also carry
`BankCrossing` as diagnostic detail. FSC is the source of architectural truth.
On a failed access the MMU:

1. first-fault latches FAR and FSC;
2. mirrors the corresponding flags into the `MainBus` fault registers;
3. asserts `SignalLine.Abort`; and
4. prevents the CPU from retiring the access.

A K-only `MSR` clear of FSC clears FAR, deasserts ABORT, and clears the host
mirror. Host/debug clearing remains available through `IMemoryBus`.

### 4.1 Emulator restart contract

A faulting instruction commits no architectural register change. Its stack
entry contains the address of the faulting instruction, so protected `RTI` and
`RTE` resume it. Completed memory writes remain completed unless the
instruction is one of the multi-write instructions that requires preflight.

`PEA`, `PEI`, `PER`, `JSL`, `JSR (a,X)`, and hardware interrupt entry probe all
stack writes before performing the first write. If probing fails, none of that
operation's writes commits. `MVN`/`MVP` deliberately commit per byte and retain
their updated X/Y/C state, so retry resumes at the faulting byte. For every
other instruction, register and status updates that depend on the failed
access are deferred until the access succeeds.

If a fault occurs while MMU fault entry itself is in progress, including a
fault on the SSP page, the result is a double fault. **Decision 7:** the CPU
halts and requests a debugger break with a report; it does not recurse or use
a second vector.

### 4.2 Verified 65C816 ABORT facts and uncertainty

The repository's
[WDC 65816 emulator reference](../../reference/WDC%2065816%20Emulator%20Reference.md)
records these silicon-level facts:

- ABORTB aborts the current instruction without modifying registers
  ([Interrupt Handling](../../reference/WDC%2065816%20Emulator%20Reference.md#42-interrupt-handling));
- the address of the aborted instruction is pushed, and RTI retries it
  ([ABORT Handling](../../reference/WDC%2065816%20Emulator%20Reference.md#abort-handling));
- the documented vectors are native `$FFE8/$FFE9` and emulation
  `$FFF8/$FFF9`.

The local reference does not enumerate the exact per-instruction restartable
set, does not define the write-cycle suppression protocol in sufficient
detail, and does not establish ABORT priority against NMI and IRQ. The WDC
reference also labels ABORT “native only” in its vector-table note while
listing an emulation vector and a general ABORTB mechanism. Those points
remain **uncertain** pending a primary datasheet check.

The emulator contract is stronger and explicit: the transactional behavior in
§4.1 is mandatory, protected fault entry is always mode-clean native M1, and
ABORT outranks IRQ and NMI in the protected profile. The stock 65816 keeps its
independent baseline behavior.

## 5. Traps, system calls, vectors, and frames

**Status: Design, Decisions 3, 7, and 11**

`COP imm8` is the M1 system call. The immediate is a class (class 0 is core),
and the 16-bit C accumulator contains the syscall number. This is the M1 twin
of M2's `SYS imm8`, whose number is in R0. `BRK` remains the breakpoint path.
`COP`, `BRK`, IRQ, NMI, and ABORT all enter K.

### 5.1 Mode-clean entry

When `CR0.UM=1` and a trap or interrupt arrives from U:

1. snapshot E, SR, S, P, PBR, and the next or restart PC according to the
   source;
2. store S in USP and select SSP;
3. switch to K and native M1 (`E=0`);
4. clear D, set I, and select the native vector;
5. push the stock native frame and the extra saved-SR word to SSP; and
6. transfer to the handler.

The stock native frame is PBR, PC, and P. The extra 16-bit SR frame word stores
saved privilege and saved E and is pushed only when `CR0.UM=1`. A K-to-K trap
does not need a frame privilege transition, but it still uses the stock native
frame and native entry.

Entry is deliberately native because emulation mode confines stack operations
to page 1; the protected profile needs a full 16-bit supervisor stack and may
place SSP in a K-only page.

### 5.2 VBAR and vector layout

**Decision 3:** VBAR is relocatable and resets to the stock vector base. The P816
view is a bank-granular, 64 KB-aligned virtual base plus the stock 16-bit vector
offsets:

| Event | Offset | Entry mode |
| --- | ---: | --- |
| COP | `$FFE4` | native |
| BRK | `$FFE6` | native |
| ABORT/page or privilege fault | `$FFE8` | native |
| NMI | `$FFEA` | native |
| IRQ | `$FFEE` | native |
| RESET | VBAR + `$FFFC` | stock reset |
| Emulation COP | `$FFF4` | stock compatibility only |
| Emulation ABORT | `$FFF8` | stock compatibility only |
| Emulation NMI | `$FFFA` | stock compatibility only |
| Emulation IRQ/BRK | `$FFFE` | stock compatibility only |

Protected trap entry always uses the native row, even when the interrupted
context had `E=1`. PAGEFAULT and PRIVILEGE share ABORT; no new vector is spent.
The reserved native `$FFEC` and emulation `$FFF6` slots stay unused.

The 65832 M2 view of the same VBAR register is the draft's 4 KB-aligned table of
32-bit entries. The M1 and M2 views share the register and relocation policy,
not an identical table layout.

### 5.3 Return

`RTE` is K-only. It restores the saved frame word, the saved PBR/PC/P, and saved
E, then selects USP for U or SSP for K. Restoring K privilege is allowed only
from a frame produced on the active K stack; user code cannot fabricate a
privilege transition with stock `RTI`.

Stock `RTI` remains a real 65816 instruction. Under enabled protection:

- it may restore M, X, and the ordinary flags;
- it traps only if the restored value would change I; and
- it never restores SR privilege or selects a different stack.

Thus U may use `RTI` to leave user-controlled interrupt wrappers, but not to
mask interrupts or raise privilege.

## 6. Privileged and controlled operations

**Status: Design, Decisions 6 and 11**

The rows apply to U while `CR0.UM=1`; U behaves as K for bring-up while UM is
clear.

| Operation | In U | Rule |
| --- | --- | --- |
| MRS/MSR on system registers | fault | All system-register access is K-only |
| TLB invalidate, all or one VA | fault | K-only |
| `RTE` | fault | K-only |
| `XCE` that changes E | fault | No-op XCE is allowed; U cannot flip its mode |
| `SEI`/`CLI`/`REP`/`SEP`/`PLP`/`RTI` that changes I | fault | Trap on change, never silently mask |
| `RTI` that preserves I | allowed | Other flags, including M and X, are restored |
| `STP`, `WAI` | fault | **Decision 6:** the kernel emulates WAI/yield if desired |
| `H.CALL` (`$42 $42 xx`) | fault | Kernel-only whenever a ring exists |
| `PROBE` | fault | K-only user-pointer validation |
| `COP`, `BRK` | allowed | Enter K as syscall or breakpoint |
| PHP, flag operations not changing I, stock instructions | allowed | Privilege is outside P |
| Unassigned `$42 xx` | NOP | Consumes the prefix and `xx` |
| `$42 $F0 $EA` feature probe | allowed | Reports the protected profile |

Fail loudly: a sensitive operation never becomes a silent no-op in U.

## 7. `$42` system encoding

**Status: Design, Decision 2**

`$42` is a profile-enabled prefix, independent of `CP`. With no profile enabled,
it remains stock WDM/NOP. `$43` remains `EOR d,S` and `$44` remains `MVP`.
`$42 $42 <selector>` is H.CALL and therefore has no opcode bank beneath it;
`Bank4242` is not part of the architecture.

The protected system group is contiguous:

| Bytes | Provisional mnemonic | Operand | Privilege | Meaning |
| --- | --- | --- | --- | --- |
| `$42 $F0 $EA` | PFEAT | fixed `$EA` | U | Set C if the protected profile is present; on a stock CPU WDM consumes `$42 $F0`, `$EA` runs as NOP, and C is unchanged |
| `$42 $F1 id` | MRS | register ID | K | Read the selected system register/view into C |
| `$42 $F2 id` | MSR | register ID | K | Write C to the selected system register/view |
| `$42 $F3` | RTE | none | K | Return from protected trap |
| `$42 $F4` | TLBIVA | none | K | Invalidate DBR:C |
| `$42 $F5` | TLBIA | none | K | Invalidate all non-global entries |
| `$42 $F6` | PROBER | none | K | Probe DBR:C for U read; set C to a boolean result |
| `$42 $F7` | PROBEW | none | K | Probe DBR:C for U write; set C to a boolean result |
| `$42 $F8` | — | — | — | Reserved unassigned; NOP |
| `$42 $F9` | — | — | — | Reserved unassigned; NOP |
| `$42 $FA` | — | — | — | Reserved unassigned; NOP |
| `$42 $FB` | — | — | — | Reserved unassigned; NOP |
| `$42 $FC` | — | — | — | Reserved unassigned; NOP |
| `$42 $FD` | — | — | — | Reserved unassigned; NOP |
| `$42 $FE` | — | — | — | Reserved unassigned; NOP |
| `$42 $FF` | — | — | — | Reserved unassigned; NOP |

### 7.1 Operand-byte caveat and detection

Stock WDM is a two-byte instruction: it consumes `$42` and the one byte after
it. A three-byte protected instruction therefore cannot be issued safely until
software knows that the profile is present: on a stock CPU its operand would be
executed as another opcode.

PFEAT avoids this the same way `H.CALL IDENT` (`$42 $42 $EA`) does. It is
encoded as `$42 $F0 $EA`, with a fixed trailing `$EA`. On a stock 65816 the WDM
consumes `$42 $F0` and the `$EA` then executes as a one-byte NOP, so the whole
sequence is harmless. Software detects the profile with:

```text
CLC
$42 $F0 $EA   ; PFEAT
BCS protected
```

C remains clear on a stock CPU, so the probe fails closed. PFEAT is the
CPU-level twin of `H.CALL IDENT`, which detects the host. System instructions
that carry a real operand byte (`MRS id`, `MSR id`) are valid only after a
successful PFEAT check; H.CALL selectors carry the same detect-then-use rule.

The disassembler shows assigned names only after the extension has been
selected; otherwise `$42 $xx` remains WDM plus its signature byte. This
preserves existing WDM users when no profile enables the prefix.

## 8. Path to the 65832

**Status: Design, Decisions 1–3**

M1/K is a supported profile, not a temporary compatibility shim. Its system
model becomes the 65816 personality of the theoretical 65832.

| Carries into 65832 unchanged | 65832 M2 adds |
| --- | --- |
| U/K ordering and H seam | Active hypervisor behavior, later |
| PTE fields, two-level walker, DEV semantics | Wider active VA, not a second translation model |
| FSC numbering and `FaultKind` mirror | Additional optional diagnostic fields |
| CR0/PTBR/VBAR/ASID/FAR/FSC register IDs | 32-bit views and 32-bit VBAR entries |
| `$42` F0–FF system group | Wider implementations of the same system operations |
| COP/class + number syscall split | SYS immediate and R0 number |
| RTE, PROBE, TLBI | 32-bit register and address operands |
| User/kernel MMU views | R0–R7 and save-always frames |
| Legacy effective-address formation before translation | Flat 32-bit M2 addressing |

Under an M2 kernel, M0/M1 contexts are U compatibility contexts and trap to the
M2/K handler. On a protected 65816 machine, the same trap policy runs natively
in M1/K. This is the per-profile form of the older “all traps enter M2” rule.

## 9. Rationale: best of the 680x0, x86, and 658xx

**Status: Design rationale**

Sources are the
[65816 emulator reference](../../reference/WDC%2065816%20Emulator%20Reference.md),
the [65832 privileged draft](../../reference/Privileged%20architecture%20spec%20v0.1%20for%2065832.md),
the [fault/ABORT contract](../Bus%20Fast%20Path%20and%20Fault%20Registers%20Specification.md),
and [#920](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/920)'s
680x0/x86 comparison.

| Family | Adopt | Reject or defer |
| --- | --- | --- |
| 680x0 | Separate U/K and USP/SSP state, relocatable VBAR, restart as a first-class contract, privileged-on-change operations | Privilege in P; a large microarchitectural state frame; variable-depth table formats |
| x86 | Two-level 4 KB paging, U/S permission, R/W, A/D, CR2/FAR-style fault data, invalidation, and compat tasks that trap sensitive operations | Segments, selectors, call gates, hardware task switching, four rings, and silent IF masking |
| 658xx | 24-bit bank addressing below a page MMU, ABORT restart, COP syscall, E-compatible contexts, and WDM `$42` as the extension door | Bank-level protection, using P for privilege, or copying ambiguities in the real-chip ABORT notes |
| Cross-family security | Execute permission plus a ring check at table build time; fail-loud sensitive operations; one architectural fault code set | Relying only on hidden bus policy or host-only fault values |

The 680x0 and x86 rows are architectural precedents, not instruction-level
compatibility claims. The 658xx rows are constrained by the repository's WDC
reference and the existing bus/fault specification.

## 10. Decisions from #920

**Status: Decided**

These decisions are copied from
[#920](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/920)
and are not open design questions.

| # | Question | Decision |
| ---: | --- | --- |
| 1 | Is a 65816-only protected kernel real? | Yes. M1/K is a supported profile with a frozen feature set and is not retired by 65832. |
| 2 | Amend `$42`; choose the block? | Yes. `$42` is a prefix when a profile enables it, regardless of CP. The system group is `$42 $F0`–`$42 $FF`. |
| 3 | Vector table? | VBAR is relocatable and resets to the stock vector location. P816 uses stock 16-bit offsets; M2 uses 32-bit entries. |
| 4 | CR0.UM at reset? | 0. The CPU starts stock-compatible. |
| 5 | Page-table walk cost? | TLB hits add no cycles. Full walks cost cycles on the slow path only; P816 fixes this at two cycles. |
| 6 | WAI in U? | WAI traps. |
| 7 | Double fault? | Halt and break into the debugger; no dedicated vector or reboot. |
| 8 | Fault codes? | Numbered FSC is architectural; `FaultKind` is the host/debug view, with this page's mapping table. |
| 9 | PAN-style guard? | Not active now; reserve one CR0 bit. Kernel fetch from a U page still faults. |
| 10 | Transparent translation windows? | Later. Nothing is reserved now. |
| 11 | RTI in U? | Trap only if it would change I; it may restore other flags, including M and X. |

If the protected 65816 or any 65xx extension adds general registers, only `X` and `Y` index, and the added registers never create new indexed addressing modes.

## 11. Proposed implementation children

**Status: Proposed work breakdown; do not file automatically**

Each child is intended to remain below size L:

1. **MMU device and PTE walker:** bus-side device, CR0/PTBR/ASID/FAR/FSC
   ownership, physical page-table reads, DEV dispatch, slow-path timing, and
   ABORT assertion.
2. **Privilege-aware host views:** build K/U `PageEntry` tables from PTEs,
   swap views on trap/RTE, honor privilege minimums, and invalidate/rebuild on
   table events.
3. **Protected 65816 profile:** separate table/Step selection, SR, USP/SSP,
   reset, mode-clean trap entry, VBAR, stock frame plus SR word, RTE, and COP
   syscall entry.
4. **System-group opcodes and tooling:** `$42 $F0`–`$42 $FF`, H.CALL gate,
   disassembler and assembler mnemonics, with feature-first operand handling
   tracked under #439.
5. **Fault and restart tests:** all FSC mappings, first-fault behavior,
   multi-byte partial writes, preflight instructions, block moves, double
   fault, VBAR relocation, and WAI/RTI privilege rules.
6. **Synthetic user/kernel kernel:** a test program assembled from repository
   source that proves U memory denial, syscall entry, K page-table control, and
   restart after an ABORT; no third-party firmware or binary fixtures.
