# Devices and Soft Switches

## Summary

This page describes the $C000-$CFFF I/O page, the soft-switches and
peripherals registered in it, the seven expansion slots, and the composite
target that routes accesses across the page. The $C000-$C0FF region contains
side-effecting device registers and status reads; $C100-$C7FF contains slot
ROM; and $C800-$CFFF contains one selected expansion ROM or internal-ROM
overlay.

**Status legend:** **Implemented** means the audited behavior has working
code in the current tree. **Partly implemented** means the core or most
addresses work, but one or more behavior ranges are missing or inaccurate.
**Incomplete** means some addresses in the named range are implemented while
others are still missing. **Aspirational** means no implementation of the
described behavior exists. **Superseded** means older specification text is retained only as
historical context and must not override the current implementation or
linked normative specification.

## Covers

- The historical memory-mapped I/O and soft-switch model (§1.3–§1.3.4).
- The I/O page layout and read/write dispatch (§7.1–§7.1.3).
- Soft-switch sub-regions, the language card, slot I/O, and the peripheral
  interface (§7.2–§7.4).
- The I/O-device portion of the Pocket2e memory map (§7.5).
- `CompositeIOTarget`, `IOPageDispatcher`, slot handling, and internal-ROM
  soft switches (§7.6 and §7.7.4).
- The audited soft-switch summary ranges in Appendix A.3.
- DrivePort `floppy525` block mode, as shipped, and the DOS 3.3 sector-mode
  design. There is no DrivePort design document under `specs/`.

## Does not cover

- CPU and MMU internals: separate architecture work is tracked for
  [CPU](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/539)
  and
  [bus/MMU](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/542).
- Expansion-ROM selection lifecycle and the trap registry: separate work is
  tracked in
  [#546](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/546).
  This page only identifies the overlap with the composite I/O target.
- Full machine/profile assembly: separate work is tracked in
  [#549](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/549).
- IIc-specific firmware personalities: separate work is tracked in
  [#547](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/547).
- Video rendering, character generation, disk media formats, and storage
  implementations belong to their separate Rendering or Storage pages and
  specifications.

## Target layout

The target layout is defined by
[`Solution Consolidation Design.md`](../Solution%20Consolidation%20Design.md)
and issue
[#478](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/478).

Peripheral, card, and device implementations—including the keyboard, video,
game I/O, language card, Disk II controller, clocks, character device, and
speaker/audio—target `BadMango.Emulator.Devices`, retaining the existing
`BadMango.Emulator.Devices` namespace.

I/O-page bus plumbing targets `BadMango.Emulator.Core`, retaining the existing
`BadMango.Emulator.Bus` namespace. This includes `IOPageDispatcher`,
`CompositeIOTarget`, `SlotManager`, and the slot/peripheral interfaces.
Machine/profile composition remains in `BadMango.Emulator.Systems`.
Machine-level tests that exercise devices on a built machine live in
`tests/BadMango.Emulator.Core.Tests` (namespace `BadMango.Emulator.Tests`
unchanged). Device unit tests stay in `tests/BadMango.Emulator.Devices.Tests`.

The storage assembly remains separate for disk and media implementations.
The Rendering assembly remains separate for display-pipeline output. Speaker
audio remains in Devices.

## 1.3 Historical context — Implemented

### 1.3.1 Memory-mapped I/O — Implemented

The Apple II has no separate I/O instruction space: the CPU communicates with
hardware through addresses. The $C000-$CFFF page is therefore routed to
memory-mapped device and ROM targets rather than ordinary RAM.

The current plumbing is `IOPageDispatcher` for $C000-$C0FF and
`CompositeIOTarget` for the complete $C000-$CFFF page. Devices register read
and write handlers instead of exposing array-backed I/O bytes.

### 1.3.2 Soft-switch concept — Implemented

A soft switch is state controlled by access to a memory-mapped address. Reads,
writes, or both may have side effects. `ISoftSwitchProvider` supplies switch
names and registration data, while `IOPageDispatcher` invokes registered
handlers on read and write.

For example, `VideoDevice` registers $C050-$C051 as any-access text/graphics
toggles. A read from a switch can therefore have a side effect even when its
returned value is not meaningful.

### 1.3.3 Floating bus — Partly implemented

Unregistered soft-switch reads currently return `0xFF`. Unregistered writes are
ignored.

This does not yet model the Apple II's last-bus or video-fetch open-bus
behavior. Such a model is not a valid substitute for the implemented $FF
fallback.

### 1.3.4 Seven slots — Implemented

Slots 1-7 provide 16 bytes of I/O at $C090-$C0FF and 256 bytes of slot ROM at
$Cn00-$CnFF. Slot 0 is reserved for the language-card/I/O region at
$C080-$C08F and is not one of the seven expansion-slot entries.
`SlotManager.SlotCount` is 7, as specified for the built Pocket2e layout.

## 7.1 The Apple II I/O page — Implemented

### 7.1.1 Layout — Implemented

The $Cxxx page is split by address:

| Range | Purpose | Implementation status |
|---|---|---|
| $C000-$C0FF | Soft switches and slot 0-7 I/O | Implemented; two ranges have gaps listed below |
| $C100-$C7FF | Per-slot 256-byte ROM regions | Implemented dispatch; normal device ROM contents vary |
| $C800-$CFFF | Shared expansion ROM | Implemented selection and default-ROM layering |

`CompositeIOTarget` dispatches the three regions and masks offsets to $0FFF.
The lower half of the page is side-effecting, and ROM accesses participate in
slot selection.

### 7.1.2 Selection protocol — Implemented

Access to a $Cn00-$CnFF slot-ROM address selects slot n for the shared
$C800-$CFFF expansion-ROM region. An access to $CFFF deselects the active slot
and restores the default expansion-ROM layer. The protocol runs for reads and
writes at the bus-target boundary.

### 7.1.3 Read versus write behavior — Implemented

`IOPageDispatcher` uses separate read and write handler delegates. A missing
read returns $FF; a missing write is a no-op. ROM regions ignore writes, but
address snooping still participates in slot selection where that behavior is
required.

## 7.2 Soft-switch sub-regions — Implemented

### 7.2.1 System switches ($C000-$C07F) — Partly implemented

The built-in dispatcher registers:

- Keyboard data and strobe: $C000 and $C010.
- Speaker toggle: $C030.
- Graphics and annunciator switches: $C050-$C05F.
- Pushbuttons: $C060-$C063.
- Paddle reads: $C064-$C067.
- Paddle trigger mirrors: $C070-$C07F.
- Apple IIe auxiliary-memory, status, and character switches in their
  respective devices.

Missing behavior is explicit:

- Cassette output at $C020: **Aspirational**, no cassette device.
- $C040 game I/O strobes: **Aspirational**, no $C040 handler.
- $C068-$C06F: **No handler**.
- Speaker mirrors $C031-$C03F: **Incomplete**; only $C030 is registered.

The same status is retained in Appendix A.3 below.

### 7.2.2 Language card switches — Implemented

Slot 0's $C080-$C08F range is owned by `LanguageCardDevice`. It changes ROM/RAM
read source, write enable, and bank selection. Odd-address write enable uses
the two-consecutive-read R×2 protocol. Aliases at $C084-$C087 and
$C08C-$C08F implement the corresponding bank encodings.

Writes to the language-card switch range do not themselves enable the bank
through this switch; the read-based protocol and implemented remap methods
control it.

#### 7.2.2.1 Language card and CPU vectors — Implemented

When language-card RAM is selected for reading, the $D000-$FFFF range is bus-
routed to language-card RAM, including vector addresses. There is no CPU-
specific vector exception. The 65C02 reads $FFFA/$FFFC/$FFFE through the
normal bus path.

### 7.2.3 Slot-device I/O — Implemented

Slots 1-7 have 16-byte MMIO ranges:

| Slot | Range |
|---|---|
| 1 | $C090-$C09F |
| 2 | $C0A0-$C0AF |
| 3 | $C0B0-$C0BF |
| 4 | $C0C0-$C0CF |
| 5 | $C0D0-$C0DF |
| 6 | $C0E0-$C0EF |
| 7 | $C0F0-$C0FF |

`SlotManager.InstallSlotHandlers` registers a card's `SlotIOHandlers` with
`IOPageDispatcher`. Empty or unwired offsets retain the $FF read/no-op write
behavior.

## 7.3 Peripheral interface — Implemented

The slot-card seam uses `ISlotCard`, and the shared device contract uses
`IPeripheral` and `IMotherboardDevice`. Peripherals can expose MMIO handlers,
slot ROM, and expansion ROM; reset and initialization participate in machine
device lifecycle.

The concrete target layout does not imply that every historical peripheral
card is implemented. Card implementations in the tree include Disk II and
clock/Thunderclock families, and other slot cards remain profile-dependent.

## 7.4 Slot manager — Implemented

`SlotManager` is the routing owner for:

- installation and removal of cards in slots 1-7;
- registration of slot I/O handlers;
- slot-ROM access and expansion-ROM selection;
- the default $C800-$CFFF ROM under selected slot ROM; and
- reset/deselection state.

Slot 0 is not in `SlotManager`'s seven-card array.

## 7.5 I/O portion of the Pocket2e memory map — Partly implemented

The built Pocket2e profile maps the I/O page to the composite target. Main,
auxiliary, language-card, slot-ROM, and expansion-ROM routing is bus-wired by
`Pocket2eMachineBuilderExtensions`.

The complete address map, including RAM, ROM, auxiliary memory, and profile
assembly, is outside this page; it belongs to the machine architecture work
tracked in
[#549](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/549).
The implemented Pocket2e map is the built 128KB machine. PocketGS and PocketME
maps are not built.

## 7.6 Composite I/O page handler — Implemented

`CompositeIOTarget` is the composite bus target for $C000-$CFFF. It routes:

- $C000-$C0FF to `IOPageDispatcher`;
- $C100-$C7FF to slot-ROM targets and `SlotManager` selection; and
- $C800-$CFFF to the selected expansion-ROM target or default/internal ROM.

It also carries the IIe INTCXROM, INTC3ROM, and INTC8ROM overlays. Internal
ROM and slot-ROM routing are resolved through `IInternalRomHandler`.

## 7.7.4 Internal ROM soft switches — Implemented

The Apple IIe internal-ROM controls are implemented on
`Extended80ColumnDevice`:

| Address | Function |
|---|---|
| $C006 | SETSLOTCX: peripheral slot ROM visible |
| $C007 | SETINTCX: internal ROM overlay visible |
| $C00A | SETINTC3: internal C3 ROM enabled |
| $C00B | SETSLOTC3: slot 3 ROM enabled |

`CompositeIOTarget` carries INTCXROM and INTC3ROM state and the INTC8ROM
access latch. This is IIe 80-column card behavior, not a claim of a built IIc
personality.

## Appendix A.3 Soft-switch summary — Partly implemented

The following twelve ranges are the normative summary from the architecture
appendix. Status names below match the audit.

### A.3 / Keyboard ($C000-$C01F) — Partly implemented

$C000 owns keyboard data and $C010 clears the keyboard strobe in
`AppleIIeKeyboard`. Apple IIe status reads $C013-$C01F are split across
auxiliary-memory, video, and character devices.

### A.3 / Cassette ($C020-$C02F) — Aspirational

No cassette-output or cassette-input device is implemented. Unregistered I/O
reads return $FF and writes are no-op.

### A.3 / Speaker ($C030-$C03F) — Partly implemented

`SpeakerController` implements the any-access toggle at $C030. **Speaker
mirrors $C031-$C03F are incomplete**; they are not currently registered.

### A.3 / Utility strobes ($C040-$C04F) — Aspirational

No $C040 game-I/O strobe handler is implemented. **$C040 is unimplemented**.
Unregistered reads return $FF and writes are ignored.

### A.3 / Graphics mode switches ($C050-$C057) — Implemented

`VideoDevice` implements $C050-$C057: text/graphics, mixed/full, page 1/page
2, and lo-res/hi-res. Both reads and writes trigger the same switch behavior.

### A.3 / Annunciator outputs ($C058-$C05F) — Implemented

`VideoDevice` implements $C058-$C05F for AN0-AN3. $C05E and $C05F also provide
the implemented double-hi-res side of the annunciator 3 pair.

### A.3 / Pushbutton and joystick ($C060-$C06F) — Partly implemented

`GameIOController` implements pushbuttons $C060-$C063 and paddle reads
$C064-$C067. $C068-$C06F has no handler.

### A.3 / Paddle trigger ($C070-$C07F) — Implemented

Any access in $C070-$C07F invokes `TriggerPaddles`. Paddle timing uses
`CyclesPerPaddleUnit = 11`.

### A.3 / Language card and bank switching ($C080-$C08F) — Implemented

The 16 switch addresses control ROM/RAM read source, write enable, and language-
card bank 1 or bank 2. Odd-address write enable requires the R×2 double-read
protocol. Bus remapping swaps $D000-$FFFF accordingly.

### A.3 / Slot I/O ($C090-$C0FF) — Implemented

`SlotManager` installs each card's 16-byte I/O range. Empty slots continue to
read $FF and ignore writes.

### A.3 / Apple IIe auxiliary-memory switches ($C000-$C00F) — Implemented

`Extended80ColumnDevice` owns $C000-$C00D for 80STORE, RAMRD, RAMWRT, INTCXROM,
ALTZP, SLOTC3ROM, and 80COL. `CharacterDevice` owns $C00E/$C00F for alternate
character-set switching. `AuxiliaryMemoryController` owns the main/auxiliary
bank routing.

### A.3 / Apple IIe status reads ($C011-$C01F) — Partly implemented

$C013-$C018 are implemented on `Extended80ColumnDevice`; $C019-$C01D and
$C01F are implemented on `VideoDevice`; $C01E is implemented on
`CharacterDevice`.

**$C011 and $C012 remain incomplete**: `StatusFlag.RDLCBNK2` and
`RDLCRAM` are declared, but no dispatcher registration implements them.

## DrivePort floppy525 access modes

`specs/` has no DrivePort design document. The Machine Profile Configuration
Guide is the shipped user text, and it links
[DISK-EMULATION-PRD.md](../../DISK-EMULATION-PRD.md) §13.5 for SmartPort
unit-0 status, not for `floppy525` modes. This section is the design home.
`DiskIIController` is unchanged: it still has no RWTS trap. Sector mode is
DrivePort only, and it is not shipped. Profiles and `disk mode` still accept
only `auto`, `nibble`, and `block`. The storage PRD (epic #219) records the
same split in G1, §5, and FR-D6: Disk II stays trap-free and #443 stays its
speed path. DrivePort sector mode is the opt-in exception.

### Block mode — Implemented

Block mode is the SmartPort path for one DrivePort `floppy525` unit. The
profile and runtime values are `Floppy525Mode`: `auto`, `nibble`, and
`block`. `Floppy525UnitPolicy.ResolveMountedMode` sends a mounted image to
nibble when it has a 16-by-256 track view and the `MediaFormat` is absent or
is 5.25" `Gcr62`. Every other 5.25" format with a block view, including PC
MFM, goes to block. The policy does not read `SectorOrder`. A DOS-order
image and a ProDOS-order image of Apple 140K, Apple 147K, or Apple 160K
both take the nibble path today.

`UnitTable` gives SmartPort numbers to non-`floppy525` units first, then to
`floppy525` units whose declaration is `block` or `auto`. A declaration of
`nibble` is not numbered, is absent from SmartPort `STATUS` and DIB, and is
not part of the unit-0 count. `disk mode` can change routing and keeps a
number that already exists. It cannot create one. `block` and `auto` reserve
the number for the life of the table.

The trap is the card's own slot ROM. `DrivePortCard` registers call traps at
the `$Cn` ProDOS and SmartPort entries and handles them in
`BlockDeviceRuntime`. The guest does not supply that firmware. Cycle cost
comes from `BlockTimingOptions`: `config.timing` is `instant` (the default)
or `approximate`, and `cyclesPerBlock` (default 4096) is added once per
transferred block only in approximate mode. Fixed costs are 64 cycles for a
read or a write and 32 for status.

`disk insert`, `disk eject`, and `disk mode` take the busy lock in
`DrivePortCard.EnsureFloppyHostReady`. A nibble unit is busy while the motor
is on or the cached track is dirty. A block unit is busy while
`BlockDeviceRuntime.IsBusy` is set or that unit has `WritePending` block
writes. `--force` flushes first. A failed flush rejects the command and
leaves the image mounted. While the active path is block, the IWM bay is
empty. A user P5A image (`config.rom`) rejects `mode` `block` and forces
nibble-capable `auto` media onto the nibble path.

### Sector mode (DOS 3.3 RWTS trap) — Aspirational

Sector mode traps stock DOS 3.3 RWTS and copies one 256-byte sector to or
from the mounted image. It is the same idea as block mode, on DOS sectors
instead of 512-byte ProDOS blocks, with one difference that controls the
design: block mode traps firmware this card owns, and sector mode traps
guest code DOS loads into RAM. The host offers sector mode. It runs only
after the stock prologue is recognized. Until then the unit stays on the
nibble path.

Part of [#871](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/871).
Design issue
[#931](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/931).
Related:
[#905](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/905),
[#911](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/911),
[#915](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/915).

#### 1. Mode and policy

`sector` is a fourth `Floppy525Mode` value, in the profile and at runtime.
It is not added to the schema by this design.

Sector mode is nibble-side. It reserves no SmartPort number, it is absent
from SmartPort `STATUS` and DIB, and it is not part of the unit-0 count.
`UnitTable` treats a declaration of `sector` the way it treats `nibble`.
Replacing a declaration may cross between `nibble` and `sector`. It may not
cross between that pair and `block` or `auto`, which is the rule that
already keeps numbers stable. `auto` still reserves a number, because `auto`
can still resolve to block.

`disk mode` follows the same split, and it does not rebuild `UnitTable`.
`SetFloppyProfileUnitMode` only changes the runtime request. A unit that
already has a number may switch among `auto`, `block`, `nibble`, and
`sector` and keeps the number. While the active path is `nibble` or
`sector`, that number is not published, which is how `auto` that resolves
to nibble works today. A unit declared `nibble` or `sector` has no number,
so `disk mode` to `block` or `auto` fails and leaves the path unchanged.

`auto` consults `MediaFormat` and the opened image's `DiskGeometry.SectorOrder`.
The order comes from the open (`DiskImageFactory`), not from the file
extension alone, so a sniffed `.dsk` follows the order the factory stored.
This replaces today's rule that every `Gcr62` image is nibble.

| Format | Order | What `auto` offers |
| --- | --- | --- |
| Apple 140K, Apple 147K, Apple 160K | `Dos33` | Sector, then nibble until the prologue matches |
| Apple 140K, Apple 147K, Apple 160K | `ProDos` | Block |
| Apple 13-sector (`Gcr53`) | — | Not sector. DOS 3.2 is out of scope. Today's resolution stays |
| PC MFM (`PC 160K` through `PC 1.2MB`, and `PC 720K` on the 5.25" list) | — | Block, as today |
| Track view only, no 16×256 sector image | — | Nibble. `.nib` and `.woz` are this row when they open that way |
| `config.rom` P5A override | any | Nibble. A declaration of `sector` is rejected, as `block` is today |

Explicit `sector` is accepted for Apple 140K, Apple 147K, and Apple 160K in
either sector order. Any other image fails the mount with the same shape as
`mode 'nibble' requires a 5.25" track view`: the message says `sector`
requires a 16-sector 256-byte 6-and-2 image. An empty `sector` bay stays on
the IWM, with no SmartPort number and with the trap disarmed.

The IOB sector at the external entry is the DOS logical sector, before
RWTS applies its translate table. The trap passes that sector to the same
map `SectorImageSectorReader` already uses: `SectorSkew.LogicalToPhysical`
with `SectorOrder.Dos33`, then `SectorImageMedia.ReadSectorPhysical` or
`WriteSectorPhysical`. Those methods apply the image's own order, so a
`.do` and a `.po` of the same disk return the same bytes for the same IOB
sector. The skew is not applied a second time.
`SectorImageSectorReader` has no write method. The write calls
`WriteSectorPhysical`.

The trap ignores IOB `$0A` and `$0B`. Real RWTS always transfers 256 bytes
and does not read those two fields. DOS's file manager can leave `$0B` as
`$01`. Honoring that byte would copy one byte per call. Every READ and
every WRITE moves 256 bytes through `BusBlockCopy`.

#### 2. RWTS recognition

Stock 48K DOS 3.3 only. The compare is the whole 13-byte window, so a
32K image, a relocated slave, Diversi-DOS, Pronto-DOS, and any other
prologue fail it and stay on the nibble path. Variant signatures are future
work, a later sibling of
[#931](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/931)
under [#871](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/871).
They are not part of the issues below.

Recognition does not trap the fixed address `$B7B5`. On a 48K map that is
where the window sits. A slave disk or a smaller machine moves the target.
The page-3 address does not move. The match still requires the 48K bytes,
including the absolute `JSR` below, so a moved copy does not arm.

The locator is the page-3 vector at `$03D9`. The reference says that vector
is a `JMP`. The absolute `JMP` opcode is `$4C`
(`Cpu65C02OpcodeTableBuilder`). The next two bytes are the entry address.
The boot-sector bytes `01 A5 27 C9 09` are not this signature. They identify
track 0 sector 0, and `disk boot` already uses them.

The prologue is the 13-byte `ENTERWTS` window at the `JMP` target. On the
48K map that window is `$B7B5`–`$B7C1`. The bytes, from the Anatomy of DOS
3.3 listing, are:

`08 78 20 00 BD B0 03 28 18 60 28 38 60`

| Bytes | Instruction |
| --- | --- |
| `08` | `PHP` |
| `78` | `SEI` |
| `20 00 BD` | `JSR $BD00` |
| `B0 03` | `BCS` +3 |
| `28 18 60` | `PLP`, `CLC`, `RTS` |
| `28 38 60` | `PLP`, `SEC`, `RTS` |

The `JSR` operand is absolute. Only a stock 48K image, with the internal
RWTS at `$BD00`, matches. A 32K or relocated DOS has a different operand and
stays on the nibble path. The constant in the implementation cites the
Anatomy of DOS 3.3 listing. The DOS 3.3 reference in this repo describes the
span as "disable interrupts and call RWTS" and does not list these bytes.
Do not cite Beneath Apple DOS chapter 8 for them. A looser "any `SEI` then
`JSR`" scan is not the signature.

Arming:

- Write traps on `$03D9`, `$03DA`, and `$03DB`, operation
  `TrapOperation.Write`, scope `TrapScope.Machine`.
  `TrapRegistry.ResolveMemoryContext` returns `MemoryContexts.Rom` for every
  address below `$D000`, including main RAM. `MemoryContexts.MainRam` is
  never selected, so the traps are not registered in that context. A
  data-write trap does not distinguish auxiliary RAM from main RAM. A write
  to the vector in auxiliary memory is the same limitation as fallback 11.
- After a write, re-read the three bytes. If they are `$4C` and a target
  below `$D000`, compare the 13 bytes at the target with the constant.
  Stock master boot copies RWTS into place and then stores this vector, so
  the bytes are present when the write trap runs. A program that stores
  `$03D9` first fails that compare. While sector mode is offered and the
  entry trap is not armed, a call trap on `$03D9` re-runs the same compare
  on the first fetch. A match arms the entry trap and returns `NotHandled`
  for that fetch, so the `JMP` lands on the armed entry and that call is
  serviced. A miss stays disarmed. The `$03D9` probe is removed once the
  entry trap is armed.
- On a match, unregister any previous entry trap and register one call
  trap at the target. The name is `DRIVEPORT_RWTS`, the category is
  `TrapCategory.OperatingSystem`, and the scope is
  `TrapScope.GuestOsSession`. One trap serves every DrivePort. The handler
  dispatches on the IOB slot byte.
- `BootSequenceMonitor.TakeSession` already calls
  `UnregisterScope(GuestOsSession)` when a guest session ends. That drops
  the entry trap. The page-3 write traps stay, because their scope is
  `Machine`, and the next write of the vector can arm again.
- `OnResetReleased` re-reads `$03D9` as well. A warm reset that left DOS in
  place re-arms. A vector that no longer matches stays disarmed.
- Each handled fetch re-reads the 13 bytes. If they no longer match, the
  handler unregisters itself and returns `TrapResult.NotHandled` for that
  fetch, so the guest opcode runs.
- The write traps are installed only while at least one DrivePort
  `floppy525` unit is offering sector (a `sector` declaration, or `auto`
  that resolved to the sector offer). A P5A card does not install them.

The IOB is checked on the call, from the pointer in `Y` (low) and `A`
(high). The trap does not call `$03E3`. All of these values are in the
DOS 3.3 reference:

- Offset `$00` is table type `$01`.
- Offset `$0C` is `$00` SEEK, `$01` READ, `$02` WRITE, or `$04` FORMAT.
- The device-characteristics table, from the pointer at `$06`, has device
  type `$00` and phases per track `$01` at its first two bytes.
- The motor-on bytes in that table are not part of the check. The reference
  leaves their byte order unresolved.

A mismatch returns `NotHandled` for that call and does not disarm. The
guest RWTS then runs. Tests build the `JMP`, the 13-byte `ENTERWTS`
constant, and an IOB in synthetic RAM. They do not open a DOS image. A
one-byte prologue change, a `JSR` operand other than `$BD00`, a non-`JMP`
vector, a device type other than `$00`, or a command outside the four
values leaves the nibble path.

#### 3. What forces the nibble path

`NotHandled`, or no armed trap, means the guest RWTS runs against the IWM.
Any one of these is enough:

1. The declaration is `nibble`, or `auto` resolved to `nibble` or `block`.
2. `config.rom` is a P5A override.
3. The image is not Apple 140K, Apple 147K, or Apple 160K. That includes
   MFM, Apple 13-sector, and an unknown format.
4. The open has a track view and no 16×256 sector image. `.nib` and `.woz`
   stay here. Decoding them into sector mode is out of scope.
5. `$03D9` is not a `$4C` `JMP`, the target is `$D000` or above, or the
   13-byte prologue does not match. Stock DOS 3.3 keeps RWTS below `$C000`.
   Language-card RAM is not armed.
6. The prologue matched earlier and no longer matches on entry.
7. The IOB table type, device type, phases per track, or command fails the
   check in section 2. FORMAT (`$04`) is in this list on purpose: it is a
   track operation, and the guest RWTS runs it.
8. The IOB slot byte is not this card's slot times 16, the drive byte is
   not `$01` or `$02`, or that drive's active path is not sector.
9. Diversi-DOS, Pronto-DOS, a patched RWTS, or any other prologue.
10. Copy protection, raw-nibble readers, and timing-dependent readers. They
    do not call this entry, so no extra detector is required.
11. RWTS executing from auxiliary RAM. `ResolveMemoryContext` does not
    distinguish that bank, and this design does not try to.

#### 4. Coherence with the nibble view

The image stays mounted on `Drive525`. Sector mode does not empty the IWM
bay. Block mode does. The trap does not read or write the IWM. It does not
change phases, the motor, the latch, or the nibble stream. `Drive525` still
owns the cached track. Checked against
[#914](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/914)
([#936](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/pull/936)):
that move puts `DiskIIController` on a locked `IwmRegisterBlock` and leaves
`Drive525.FlushOrThrow`, `InvalidateTrackCache`, `IsTrackDirty`, and
`QuarterTrack` in place. `IwmRegisterBlock.Flush` still calls
`FlushOrThrow` and writes only a dirty cached track. DrivePort stays on the
unlocked block. The names below are those methods, so they still apply
after that move. `DiskIIController` stays trap-free either way.

A read of a track whose cached quarter-track is dirty
(`cachedQuarterTrack == track * 4` and `IsTrackDirty`) calls
`Drive525.FlushOrThrow` first, then reads the sector from the image. A
clean cache is left in place.

A write:

1. If the dirty cache is this track, `FlushOrThrow` commits those nibble
   edits before the sector write.
2. The sector is written with `WriteSectorPhysical` after the DOS logical
   to physical skew.
3. The cache for that track is dropped without a second flush.
   `InvalidateTrackCache` flushes and then drops, so calling it after the
   sector write would store the old nibbles over the new sector. The sector
   path needs a drop that does not flush. A dirty cache for a different
   track is flushed and kept, which is the head-step rule already in
   `Drive525`.
4. The unit is marked unflushed until the image `Flush` runs.
   `SectorImageMedia.Flush` forwards to the backing store.
   `IwmRegisterBlock.Flush` writes only a dirty cached track. The sector
   path also calls the image `Flush` from the host flush
   (`FlushFloppyProfileUnit` and `IStorageController.Flush`).

SEEK does not move the head. `Drive525.QuarterTrack` has a private setter,
and the head moves when the IWM changes phases. The trap does not do that.
A later nibble read uses the quarter-track the IWM last stepped to. The
sector transfer itself does not depend on that head.

Busy locking stays on `EnsureFloppyHostReady`, shared with
[#915](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/915).
An active sector unit is busy when any of these is true:

| Reason reported to the command | When |
| --- | --- |
| motor is on | The IWM motor is already on. The trap does not turn it on. Same text as nibble |
| current track has unsaved writes | The nibble cache is dirty. Same text as nibble |
| a sector command is in flight | The handler is on the stack. Same shape as `IsBusy` |
| sector writes are unflushed | A trapped write has not reached `Flush` |

Real RWTS turns the motor on itself. This trap skips that code and does not
touch the IWM, so a trapped call leaves the motor, the head, and the nibble
stream where they were. `disk drives` keeps reporting that IWM state
(`motor=`, quarter-track, selected). The Disk II status window and
`DiskActivitySnapshot` count IWM accesses and the nibble stream on
`DiskIIController`. DrivePort does not feed those counters, and a trapped
sector call does not increment them.

The lock applies to `disk insert`, `disk eject`, and `disk mode`. The trap
is not a host command, so it is not rejected when the motor is already on.
`--force` flushes the dirty cache and then the image, and then continues. A
failed flush rejects the command and leaves the image mounted. A sector unit
does not consult `BlockDeviceRuntime.IsBusy`.

#### 5. Trap mechanics

The trap is armed after DOS has stored the page-3 `JMP` and the target
matches the prologue. It is not armed at machine build, and it is not armed
for the scan-boot sector reader (`DRIVEPORT_DISK_SECTOR`). Re-detection is
the vector write traps, `OnResetReleased`, and the per-call prologue check.
`TakeSession` drops the entry trap when the guest session ends.

The intercept is a call trap at the `JMP` target. Callers execute
`JSR $03D9`. The `JMP` pushes nothing. `JSR` already pushed the return
address. `TrapResult.Success` uses `TrapReturnMethod.Rts`: the CPU pops
that address, adds one, and charges 6 cycles on top of `CyclesConsumed`
(`Cpu65C02.Step`). The return skips the prologue, including `SEI`. The
handler does not change the interrupt flag and does not write zero-page
`$48`. The reference says the caller sets `$48` to `$00` after the call.

On a handled call the handler writes IOB `$0D` and sets carry from that
byte. Carry is set when the code is nonzero, which is the reference's
return rule. `A`, `X`, and `Y` are left as they were. The reference does
not say `A` holds the code on exit, so this design does not put it there.
On a call that selected this drive, including an error after that
selection, the handler writes `$0F` (slot times 16) and `$10` (drive).
Every successful call writes the cached disk volume to `$0E`, including
when the caller passed `$00` in the expected-volume field. A volume
mismatch writes the same cached byte to `$0E` when the cache has one.

Cycles reuse the card's `BlockTimingOptions`. There is no new profile key.
Instant mode uses the fixed costs already configured: SEEK uses
`StatusCycles` (32), READ uses `ReadCycles` (64), and WRITE uses
`WriteCycles` (64). Approximate mode adds `cyclesPerBlock` once per handled
READ or WRITE. A sector is half of a 512-byte block. The charge is still
one unit of the existing per-block figure, not a measured RWTS count. SEEK
does not add it. FORMAT is not handled, so it is not charged.

`disk drives` does not print a mode today. `DiskDriveSnapshot` has no mode
field. A `floppy525` row gains `mode=<declaration> active=<nibble|block|sector>`.
When sector is offered and the prologue has not matched, `active` is
`nibble` and the row adds `rwts=off`. When the trap is armed, the row adds
`rwts=` and the entry address. The trap monitor already receives
`TrapRegistered` and `TrapInvoked`. The name there is `DRIVEPORT_RWTS`.
There is no new window. `disk mode` accepts the token `sector`.

#### 6. Error mapping

The codes below are the RWTS return codes in
[the DOS 3.3 reference](../os/DOS%203.3%20Reference.md), from Beneath Apple
DOS chapter 6. Chapter 8's note on `$B7F5` lists `$10`, `$20`, `$40`, and
`$80`, and does not mention `$08`. The trap writes the code at IOB `$0D`
and sets carry when it is nonzero.

| What happened | `$0D` | Carry | Why this code |
| --- | --- | --- | --- |
| SEEK, READ, or WRITE completed | `$00` | clear | Chapter 6, no error |
| WRITE while the media is read-only or the declaration is write-protected | `$10` | set | Chapter 6, write protected. READ and SEEK still succeed |
| IOB `$03` is not `$00`, and it differs from the VTOC volume | `$20` | set | Chapter 6, volume mismatch. `$00` matches any volume |
| IOB `$03` is not `$00`, and track 17 sector 0 fails `Dos33Layout.IsVtoc` | `$20` | set | Design choice. A sector image has no address field. See below |
| Track or sector is outside the geometry, or the image throws `IOException`, `UnauthorizedAccessException`, `InvalidOperationException`, or `ArgumentException` | `$40` | set | Chapter 6, drive error. Both chapters list `$40`. Chapter 6 has no separate bad-sector code |

The volume byte is VTOC track 17, sector 0, offset `$06`
(`Dos33Layout.Vtoc.VolumeOffset`). `IsVtoc` accepts a volume from 1 through
254. The trap reads that byte once per mounted image and keeps it. Mount
refreshes the cache. A write of track 17 sector 0 refreshes it from the
sector just written. Real RWTS compares the address-field volume. A sector
image does not store address fields. INIT writes the same number into the
VTOC, and the cached byte is the comparison this trap can make. On `$20`,
the cached byte is stored at IOB `$0E`. If the cache is empty, `$0E` is
left as the caller set it. A success with an empty cache also leaves `$0E`
unchanged, because there is no volume byte to store.

`$08` (error during initialization) is not returned. The trap does not run
RWTS initialization, and chapter 8 omits the code. `$80` (read error) is
not returned. Chapter 6 marks it obsolete. A failed read uses `$40`, which
both chapters list.

Guest memory copies go through `BusBlockCopy`.

#### Out of scope

- Track-level transfers. RWTS asks for one sector per call. FORMAT falls
  through to the guest.
- Decoding `.nib` or `.woz` into sector mode.
- DOS 3.2 (13-sector, `Gcr53`).
- Diversi-DOS, Pronto-DOS, and other patched RWTS routines. A later
  sibling of #931 under #871 can add a signature. Not these issues.
- A `DiskIIController` RWTS trap. Acceleration for that card stays #443.
  The storage PRD's G1, §5, and FR-D6 keep that contract and name this
  section as the DrivePort exception.
- A new `cyclesPerSector` profile key.
- Shipping `sector` in the schema. That lands with the first implementation
  issue below.

#### Open questions

1. `auto` on a ProDOS-order Apple 140K, 147K, or 160K image changes from
   nibble, which is what `Floppy525UnitPolicy` does today, to block. That
   matches [#931](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/931).
   Explicit `sector` still works on that image through `SectorSkew`. The
   mode-policy issue below requires a test of that change.
2. `A` is left unchanged on return. The Anatomy of DOS 3.3 `ENTERWTS`
   window ends in `PLP` / `CLC` or `PLP` / `SEC` and does not show `A`
   loaded with the code. The implementation does not write `A` unless a
   later listing shows that the body does.
3. Approximate timing charges one full `cyclesPerBlock` per sector.
4. A non-zero expected volume and no recognizable VTOC return `$20`.
5. SEEK does not move `Drive525`'s head. The trap does not touch the IWM.

#### Resolved

6. The 13-byte `ENTERWTS` window is the Anatomy of DOS 3.3 listing in
   section 2. It is not taken from Beneath Apple DOS chapter 8.
7. Accepted 2026-12-07. The storage PRD amendment stands. G1, §5, FR-D6,
   decision 10, and §22.5 keep `DiskIIController` trap-free, leave #443 as
   the Disk II speed path, and allow DrivePort `floppy525` sector mode as
   the opt-in RWTS trap. It arms only when stock 48K RWTS is recognized and
   otherwise stays on the nibble path.

#### Proposed implementation issues

These are not filed. After this design is accepted, file each one as a
direct sub-issue of epic
[#871](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/871),
a sibling of
[#931](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/931).
Do not open another epic.

##### DrivePort: resolve `sector` in the floppy525 mode policy — Size S

Add `Floppy525Mode.Sector`. `Floppy525UnitPolicy` applies the `auto` table
in section 1, including `SectorOrder`, and rejects `sector` on anything
other than Apple 140K, 147K, or 160K, and when a P5A override is set.
`UnitTable` groups `sector` with `nibble` for SmartPort numbers.
`disk mode` accepts the token. The schema and the Machine Profile
Configuration Guide start accepting `sector` here, with the "planned, not
shipped" line removed. No trap is armed. An `auto` DOS-order image reports
sector as offered and nibble as active.

This issue changes `auto` for a ProDOS-order Apple 140K, 147K, or 160K
image from nibble, which `Floppy525UnitPolicy` does today, to block. A
DOS-order image of those formats offers sector and stays nibble until the
recognizer arms. Explicit `sector` on the ProDOS-order image stays
available through `SectorSkew`.

Acceptance: the `auto` table above. One test mounts a ProDOS-order Apple
140K, 147K, and 160K image on an `auto` unit and gets block, where the
current policy gets nibble. A declared `sector` unit has no SmartPort
number. Runtime `nibble` ↔ `sector` works. `sector` → `block` fails when no
number was reserved. `auto` → `sector` keeps a number that already exists.
P5A rejects `sector`. Tests use synthetic geometry and do not open a DOS
image.

##### DrivePort: recognize stock DOS 3.3 RWTS by signature — Size M

Depends on the mode issue. Add the page-3 write traps, the 13-byte
`ENTERWTS` constant from the Anatomy of DOS 3.3 listing, the first-use
re-check on `$03D9`, arm and disarm, the `GuestOsSession` entry trap, reset
re-check, and the per-call IOB and DCT check. Stock 48K DOS 3.3 only.

Acceptance: a synthetic `JMP` plus `08 78 20 00 BD B0 03 28 18 60 28 38 60`
arms `DRIVEPORT_RWTS` at the target, not at `$B7B5` and not at `$03D9`. A
one-byte change, a `JSR` target other than `$BD00`, a non-`JMP` vector, a
target at `$D000` or above, a device type other than `$00`, or a command
other than `$00`, `$01`, `$02`, and `$04` does not arm, or returns
`NotHandled`. Storing `$03D9` before the 13 bytes, then placing the bytes
and fetching `$03D9`, arms on that fetch. Reset and
`UnregisterScope(GuestOsSession)` drop the entry trap, and a later vector
write can arm it again. No DOS image is opened.

##### DrivePort: service a trapped DOS 3.3 sector call — Size M

Depends on recognition. Handle SEEK, READ, and WRITE. FORMAT returns
`NotHandled`. Copy 256 bytes through `SectorSkew` and `SectorImageMedia`.
Ignore IOB `$0A` and `$0B`. Map errors as in section 6. Charge
`BlockTimingOptions`. Set the in-flight and unflushed busy reasons, and
share `--force` with the existing lock. Return with `TrapResult.Success`.
Write `$0D`, carry, `$0E`, `$0F`, and `$10` as in section 5. Leave `A`,
`X`, and `Y` unchanged. Cache the VTOC volume per mounted image.

Acceptance: a synthetic caller that `JSR`s a stub `JMP` gets the 256 bytes
that `SectorImageSectorReader` would return for that DOS logical sector, on
both a DOS-order and a ProDOS-order image. A file-manager-style IOB with
`$0B` = `$01` still copies all 256 bytes, not one. Write-protect returns
`$10` and does not modify the image. A bad track returns `$40`. Volume
`$00` skips the check, and a successful call still stores the cached VTOC
volume at `$0E`. A mismatched VTOC volume returns `$20` and stores that
volume at `$0E`. A write of track 17 sector 0 refreshes the cache. Instant
and approximate cycle totals match `BlockTimingOptions`. A busy `disk mode`
without `--force` is rejected. The trap does not change `IwmRegisterBlock`
motor state. No DOS image is opened.

##### DrivePort: invalidate the nibble cache on a trapped sector write — Size S

Depends on the service issue. Flush a dirty cache for the written track
before the sector write, drop it afterwards without flushing again, and
flush the image from the host flush path.

Acceptance: a dirty cached track is committed, the sector write is then
visible to the next nibble read of that track, and a second flush does not
put the pre-write nibbles back. A read while the cache is dirty sees the
nibble edits. `disk flush` and `--force` clear the unflushed-sector reason.
A failed image flush leaves the image mounted.

##### DrivePort: show floppy525 sector mode in the debugger — Size S

Depends on the mode issue, and on recognition for the `rwts=` address.
Lands after
[#934](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/934),
which adds `smartport-unit=` to `disk drives` for `floppy525` units in
`block` or `auto`. This issue extends that same `DiskDriveSnapshot` and the
same `disk drives` row with `mode`, `active`, and `rwts=off` or `rwts=`
plus the entry address. `disk mode` already prints the resolved name once
the token exists.

Acceptance: a sector-offered unit before the prologue matches prints
`active=nibble` and `rwts=off`. After the synthetic prologue matches, the
same row prints `active=sector` and the entry address. A block unit and a
nibble unit print their active path and no `rwts=` field. JSON for
`disk drives` includes the same fields.

## Code paths

The primary audited implementation paths are:

- [IOPageDispatcher](../../src/BadMango.Emulator.Core/IOPageDispatcher.cs)
- [CompositeIOTarget](../../src/BadMango.Emulator.Core/CompositeIOTarget.cs)
- [SlotManager](../../src/BadMango.Emulator.Core/SlotManager.cs)
- [ISlotCard](../../src/BadMango.Emulator.Core/Interfaces/ISlotCard.cs)
- [IPeripheral](../../src/BadMango.Emulator.Core/Interfaces/IPeripheral.cs)
- [AppleIIeKeyboard](../../src/BadMango.Emulator.Devices/AppleIIeKeyboard.cs)
- [Extended80ColumnDevice](../../src/BadMango.Emulator.Devices/Extended80ColumnDevice.cs)
- [LanguageCardDevice](../../src/BadMango.Emulator.Devices/LanguageCardDevice.cs)
- [VideoDevice](../../src/BadMango.Emulator.Devices/VideoDevice.cs)
- [SpeakerController](../../src/BadMango.Emulator.Devices/Speaker/SpeakerController.cs)
- [GameIOController](../../src/BadMango.Emulator.Devices/GameIOController.cs)
- [DiskIIController](../../src/BadMango.Emulator.Devices/DiskIIController.cs)

## Source and test pointers

Target homes are listed above.

- Bus I/O-page types and slot types live in
  `src/BadMango.Emulator.Core` (namespace `BadMango.Emulator.Bus`).
- Peripherals and soft-switch devices remain under
  `src/BadMango.Emulator.Devices`; that is a surviving target assembly
  and keeps the existing namespaces.
- Bus tests live in `tests/BadMango.Emulator.Core.Tests` (namespace
  `BadMango.Emulator.Bus.Tests`).
- Machine-level device tests live in `tests/BadMango.Emulator.Core.Tests`
  (namespace `BadMango.Emulator.Tests` unchanged).

Current test areas include `IOPageDispatcherTests`,
`CompositeIOTargetTests`, `SlotManagerTests`, `LanguageCardDeviceTests`,
`Extended80ColumnDeviceTests`, `SpeakerControllerTests`, and
`GameIOControllerTests`. The bus tests and the machine-level device tests are
in `BadMango.Emulator.Core.Tests`. Device unit tests stay in
`BadMango.Emulator.Devices.Tests`.
