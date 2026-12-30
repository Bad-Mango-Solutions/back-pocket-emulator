# PocketSerial Serial Port Specification

## Document information

| Field | Value |
| --- | --- |
| Version | 1.8 |
| Date | 2026-12-30 |
| Status | Normative design for epic [#449](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/449) |
| Design issue | [#450](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/450) |
| Applies to | Pocket2e slot serial. Pocket2c and PocketGS serial ports are out of scope except §16 |
| Path | `specs/reference/PocketSerial Serial Port Specification.md` |

This path sits with the other peripheral references under `specs/reference/`. Architecture pages stay summaries of implemented seams. This document is the contract those pages and the Machine Profile Configuration Guide point at.

The older draft [`Apple II Serial Communications Specification.md`](Apple%20II%20Serial%20Communications%20Specification.md) is superseded. That draft remains only as a historical pointer. Its register map and DSR/DCD polarity are wrong; §3 and §4 of this document replace them.

## 1. Purpose

PocketSerial is a complete serial port for the emulated machine:

- a register-accurate 6551 ACIA on a slot card, with Super Serial Card-compatible I/O decode, DIP-switch reads, and firmware options that never commit Apple or third-party ROM bytes;
- interrupt delivery through `SignalLine.IRQ` that matches the ProDOS interrupt-handler convention;
- scheduler-driven baud pacing and buffering;
- a host-service transport boundary for bytes and modem-side modem-control lines;
- a cable-wiring layer and a card jumper / DIP layer that map those modem-side lines onto the card DB-25 and then onto the 6551 pins.

When the epic's stories are implemented against this spec, the port must support ProLine 3.0 for local console use and for remote callers. The ten ProLine requirements in §14 are the acceptance contract.

Apple product names appear only in descriptive and compatibility prose. Code identifiers, profile `type` values, config keys, and type names are project-native, following `pocketwatch`, `driveport`, and `smartport`.

## 2. Names

| Kind | Name |
| --- | --- |
| Profile card `type` | `pocketserial` |
| Slot-card class | `PocketSerialCard` |
| ACIA model | `Acia6551` |
| Clean-room slot ROM | `PocketSerialRom` |
| Transport interface | `ISerialTransport` |
| Transport factory | `ISerialTransportFactory` |
| Profile config object | `PocketSerialConfig` |
| Debug command | `serial` (`[DeviceDebugCommand]`) |
| Device type string | `PocketSerial` |

`[DeviceType("superserial")]` is not a project-native name and must not be used.

Transport `kind` values: `null`, `local-ready`, `loopback`, `tcp-listener`, `tcp-client`, `hayes`, `host-serial`, `printer-sink`. `printer-sink` is not implemented yet; it is planned under [#1111](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1111). The built-in `SerialTransportFactory` provides the other listed kinds.

Line-policy values: `transport-default`, `hold-carrier`, `follow-session`, `pulse-carrier`.

Firmware-mode values: `stub`, `user-rom`, `traps`.

Jumper values: `modem`, `terminal`.

Cable values: `straight-modem`, `proline-ssc`, `null-modem`.

## 3. Current machine seams

Implementation lives on these existing types. This spec does not change them; it says how PocketSerial uses them.

| Seam | Role for PocketSerial |
| --- | --- |
| [`ISlotCard`](../../src/BadMango.Emulator.Core/Interfaces/ISlotCard.cs) | `PocketSerialCard` occupies slots 1–7. `IOHandlers` cover `$C0n0`–`$C0nF`. `ROMRegion` is `$Cn00`–`$CnFF`. `ExpansionROMRegion` is `$C800`–`$CFFF`. |
| [`SlotIOHandlers`](../../src/BadMango.Emulator.Core/SlotIOHandlers.cs) | Per-offset read/write handlers. Every one of the 16 offsets gets a handler so a present card never returns the floating-bus byte. |
| [`SlotManager`](../../src/BadMango.Emulator.Core/SlotManager.cs) | Installs those handlers through `IOPageDispatcher.InstallSlotHandlers`. |
| [`IOPageDispatcher`](../../src/BadMango.Emulator.Core/IOPageDispatcher.cs) | `$C000`–`$C0FF` dispatch. An unhandled read returns `IFloatingBusSource`. |
| [`CompositeIOTarget`](../../src/BadMango.Emulator.Core/CompositeIOTarget.cs) | Routes `$C000`–`$CFFF`, including slot ROM and expansion-ROM selection. |
| [`IFloatingBusSource`](../../src/BadMango.Emulator.Core/Interfaces/IFloatingBusSource.cs) | Empty-slot I/O reads. On `jmp-apple2` with nothing in slot 2, ProLine status polls mostly see `$A0`, and sometimes a byte with bit 6 set. |
| [`PocketWatchCard`](../../src/BadMango.Emulator.Devices/PocketWatchCard.cs) | Model for a slot card built from profile `config` through `FromProfileConfig`, a generated stub ROM, and slot-dependent call traps. |
| [`DeviceFactoryRegistry`](../../src/BadMango.Emulator.Devices/DeviceFactoryRegistry.cs) / [`DeviceFactoryExtensions`](../../src/BadMango.Emulator.Devices/DeviceFactoryExtensions.cs) | `[DeviceType("pocketserial")]` discovery. The discovered factory must pass the card `config` to `PocketSerialCard.FromProfileConfig`, as `pocketwatch` does. |
| Signal bus | The card asserts and deasserts `SignalLine.IRQ` with its own device id from the machine device registry. The line stays asserted while any source holds it. See [`specs/architecture/signals.md`](../architecture/signals.md). |
| [`IScheduler`](../../src/BadMango.Emulator.Core/Interfaces/IScheduler.cs) / [`IScheduledDevice`](../../src/BadMango.Emulator.Core/Interfaces/IScheduledDevice.cs) | Baud pacing uses `ScheduledEventKind.DeviceTimer`. Host bytes and line changes use `ScheduledEventKind.DeferredWork`. |
| [`IMachineDispatcher`](../../src/BadMango.Emulator.Core/Interfaces/IMachineDispatcher.cs) | Transport threads `Post` onto the machine thread. The posted drain schedules `DeferredWork`, matching [`KeyboardInput`](../../src/BadMango.Emulator.Devices/KeyboardInput.cs). |
| [`ITrapRegistry`](../../src/BadMango.Emulator.Core/Interfaces/ITrapRegistry.cs) | Firmware traps, when `firmware` is `traps`. A built machine's registry starts empty. |
| [`DeviceDebugCommand`](../../src/BadMango.Emulator.Devices/DeviceDebugCommandAttribute.cs) | `serial` commands in `BadMango.Emulator.Debug.Infrastructure/Commands/DeviceCommands`. |
| [`schemas/machine-profile.schema.json`](../../schemas/machine-profile.schema.json) | Slot cards under `devices.slots.cards[]`. Defines a closed `pocketserial` `config` shape. |

`PocketSerialCard` implements `ISlotCard`, `IScheduledDevice`, `IResetReceiver`, and `IDisposable`. It lives in `BadMango.Emulator.Devices`. Transports that open sockets, PTYs, or files live on the host-service boundary described by the [bpui Three-Hub Design](../ui/bpui%20Three-Hub%20Design.md) ("Printer and serial"). The device model sees only `ISerialTransport`.

`IPeripheral` already extends `IScheduledDevice`, so `Initialize(IEventContext)` is the place the card stores the scheduler, signal bus, trap registry, machine dispatcher, and device id.

No static mutable state. Each card instance owns its ACIA, buffers, transport, and trace ring. Shared factories are immutable after construction.

## 4. Slot I/O map

Slot `n` occupies `$C080 + n×$10`. Slot 2 is `$C0A0`–`$C0AF`.

The Super Serial Card places the 6551 at `$C0n8`–`$C0nB`. `$C0n1` and `$C0n2` are DIP-switch registers. The superseded draft's `+$00`–`+$03` map is wrong.

| Address | Read | Write |
| --- | --- | --- |
| `$C0n0` | `$00` | ignored |
| `$C0n1` | SW1 (§6.1) | ignored |
| `$C0n2` | SW2 and CTS (§6.2) | ignored |
| `$C0n3`–`$C0n7` | `$00` | ignored |
| `$C0n8` | receive data | transmit data |
| `$C0n9` | status | programmed reset (data ignored) |
| `$C0nA` | command | command |
| `$C0nB` | control | control |
| `$C0nC`–`$C0nF` | `$00` | ignored |

A present card drives every offset. Unused offsets return `$00` and ignore writes. They do not fall through to `IFloatingBusSource`.

Side-effect-free accesses (`BusAccess` debug/peek) return the current register or DIP value and do not clear RDRF, IRQ, or error bits, do not load the transmit register, and do not programmed-reset the ACIA.

## 5. Acia6551 register model

The model follows the Synertek SY6551. Guest-visible bits are normative.

### 5.1 Data register (`$C0n8`)

A read returns the receive holding register and clears RDRF (status bit 3). If the holding register was empty, the read returns the last received byte, or `$00` if none has been received since reset.

A write loads the transmit holding register and clears TDRE (status bit 4). A second write before the holding register moves into the shifter overwrites the holding register. The overwritten byte is lost. Software that waits for TDRE, as ProLine does, does not hit this path.

### 5.2 Status register (`$C0n9` read)

| Bit | Name | Meaning |
| --- | --- | --- |
| 7 | IRQ | 1 = this ACIA has an interrupt pending |
| 6 | DSR | **Active low.** 0 = DSR asserted (ready). 1 = DSR not asserted |
| 5 | DCD | **Active low.** 0 = DCD asserted (carrier present). 1 = DCD not asserted |
| 4 | TDRE | 1 = transmit holding register empty |
| 3 | RDRF | 1 = receive holding register full |
| 2 | OVRN | 1 = overrun |
| 1 | FE | 1 = framing error |
| 0 | PE | 1 = parity error |

The superseded draft's claim that DSR and DCD are "active" when set is wrong. On the 6551 both bits are active low. ProLine treats a set bit 6 (or bit 5 when configured) as carrier lost.

Which bits a status read clears:

| Bit | Status read |
| --- | --- |
| IRQ (7) | Cleared. The card deasserts its `SignalLine.IRQ` source if no interrupt condition remains after the clear. If the condition is still true, the next evaluation may set IRQ again. |
| DSR (6), DCD (5) | Not cleared. They reflect the current pins. |
| TDRE (4) | Not cleared. A transmit-data write clears it. |
| RDRF (3) | Not cleared. A receive-data read clears it. |
| OVRN, FE, PE (2–0) | Not cleared by the status read. They clear when software reads the receive data register and the next completed reception is error-free. Programmed reset clears OVRN only. Hardware reset clears all three. |

Parity, framing, and overrun do not themselves raise IRQ.

### 5.3 Programmed reset (`$C0n9` write)

A write of any value:

- clears command bits 0–4 (DTR off, receive IRQ disabled, transmitter control `00`, echo off);
- leaves command bits 5–7 (parity) unchanged;
- leaves the control register unchanged;
- clears OVRN;
- clears IRQ and deasserts this card's IRQ source;
- leaves DSR, DCD, TDRE, RDRF, FE, and PE as they were, except that IRQ is cleared;
- forces RTS high (not ready to send) because transmitter control becomes `00`;
- forces DTR high (ACIA disabled) because command bit 0 becomes 0.

### 5.4 Command register (`$C0nA`)

Readable and writable.

| Bit | Name | Function |
| --- | --- | --- |
| 0 | DTR | 1 = DTR asserted (pin low), receiver enabled, interrupt logic enabled. 0 = DTR not asserted, receiver disabled, all ACIA interrupts disabled |
| 1 | IRD | Receive IRQ disable. 0 = a set RDRF may raise IRQ. 1 = RDRF does not raise IRQ |
| 2–3 | TIC | Transmitter control (§5.4.1) |
| 4 | ECH | Echo. 1 = echo mode, and only when bits 2–3 are `00` |
| 5–7 | PAR | Parity (§5.4.2) |

ProLine's observed command `$09` is DTR on, receive IRQ enabled (bit 1 clear), RTS asserted, transmit IRQ disabled, and parity disabled (bits 5–7 clear). That matches this table: bit 1 is a disable, so `$09` enables receive interrupts, and `$09` selects no parity.

#### 5.4.1 Transmitter control (bits 2–3)

| Bits 3–2 | Transmitter | RTS pin | Transmit IRQ | Break |
| --- | --- | --- | --- | --- |
| `00` | Disabled | High (not ready) | Off | Off |
| `01` | Enabled | Low (ready) | On | Off |
| `10` | Enabled | Low (ready) | Off | Off |
| `11` | Disabled | Low (ready) | Off | TxD held in space |

ProLine handshake `$03` deasserts RTS by clearing bits 2–3 (`00`) and asserts RTS again by setting bit 3 (`10`).

#### 5.4.2 Parity (bits 5–7)

Bit 5 (`PMC0`) is the parity enable. When bit 5 is 0, parity is disabled regardless of bits 6 and 7.

| Bits 7–5 | Mode |
| --- | --- |
| `xx0` | Parity disabled. No parity bit is generated or checked |
| `001` | Odd parity |
| `011` | Even parity |
| `101` | Mark parity transmitted, parity check disabled |
| `111` | Space parity transmitted, parity check disabled |

`$09` has bits 7–5 clear, so ProLine's observed command selects no parity.

### 5.5 Control register (`$C0nB`)

Readable and writable.

| Bit | Name | Function |
| --- | --- | --- |
| 0–3 | SBR | Baud selection (§5.5.1). The transmitter always uses this selection |
| 4 | RCS | Receiver clock only. 1 = receiver clock is the on-chip baud generator selected by SBR. 0 = receiver clock is the external 16× clock. RCS does not change the transmitter clock |
| 5–6 | WL | Word length: `00` = 8, `01` = 7, `10` = 6, `11` = 5 |
| 7 | SBN | Stop bits. 0 = 1 stop bit. 1 = 2 stop bits, except 1.5 stop bits when word length is 5 and parity is disabled, and 1 stop bit when word length is 8 and parity is enabled |

#### 5.5.1 Baud selection (bits 0–3)

| Bits 3–0 | Rate |
| --- | --- |
| `0000` | 16× external clock |
| `0001` | 50 |
| `0010` | 75 |
| `0011` | 109.92 |
| `0100` | 134.58 |
| `0101` | 150 |
| `0110` | 300 |
| `0111` | 600 |
| `1000` | 1200 |
| `1001` | 1800 |
| `1010` | 2400 |
| `1011` | 3600 |
| `1100` | 4800 |
| `1101` | 7200 |
| `1110` | 9600 |
| `1111` | 19200 |

Transmit and receive rates are independent.

- Transmit rate: SBR. When SBR is `0000`, the transmitter uses `config.externalBaud` (default 9600). Otherwise the transmitter uses the SBR rate in §5.5.1.
- Receive rate: when RCS is 1, the receiver uses the same SBR selection as the transmitter, including `externalBaud` when SBR is `0000`. When RCS is 0, the receiver uses `config.externalBaud`, regardless of SBR.

Control `$0F` is SBR `1111` and RCS 0, so the transmitter runs at 19200 while the receiver runs at `externalBaud`. The profile value is the guest-visible rate, not the 16× pin clock.

### 5.6 Power-on and hardware reset

Hardware reset (`RES`, and machine reset / `IResetReceiver`) sets:

| Register | Value |
| --- | --- |
| Status | IRQ 0, TDRE 1, RDRF 0, OVRN 0, FE 0, PE 0. DSR and DCD reflect the current pins |
| Command | `$00` |
| Control | `$00` |
| Receive holding | empty |
| Transmit holding and shifter | empty |
| IRQ source | deasserted |

Control `$00` means the transmitter uses the 16× external clock (`externalBaud`), the receiver also uses that external clock because RCS is 0, 8 data bits, 1 stop bit. Firmware and guest software are expected to write control before using the port. ProLine's Serial 3.1 driver writes the 6551 registers itself.

Power-on is the same as hardware reset, then the attached transport applies its idle line state (§9).

### 5.7 DTR low

When command bit 0 is 0:

- the receiver ignores incoming frames and does not set RDRF;
- receive, transmit, and DSR/DCD-transition interrupts are disabled;
- the card deasserts its IRQ source;
- DTR toward the transport is not asserted.

TDRE and the transmitter still follow transmitter-control and CTS rules, so a guest that drops DTR while transmitting can finish the byte already in the shifter. Transports that treat DTR drop as hangup act when bit 0 falls from 1 to 0 (§9).

### 5.8 Echo, parity, word length, and break

Echo mode retransmits each received data bit on TxD when echo is enabled and transmitter control is `00`. Echoed bits are not loaded from the transmit holding register. Guest software can observe echo only as bytes that appear on the transport's outbound side without a transmit-data write. Tests cover that observation. ProLine does not enable echo.

Parity, word length, and stop bits change the frame size used for baud pacing (§8). A frame is one start bit, the data bits, an optional parity bit, and the stop bits. Transmit frame time uses the transmit rate. Receive frame time uses the receive rate. Those rates differ when RCS is 0 and SBR is not `0000`.

When the transport delivers whole bytes, as every required transport does, parity and framing errors are not synthesized from the bit stream. Debug injection may set PE or FE on a received byte so software that inspects those bits can be tested. Overrun is synthesized (§8.3).

Break (transmitter control `11`) holds the outbound line in space for as long as that control value remains. The transport sees `Break` true for that interval. A transport that cannot represent break still observes the flag; it may ignore it. Incoming break from a transport sets FE on the next received null if the transport reports break; otherwise incoming break is not synthesized.

### 5.9 CTS and DCD receiver gating

The 6551 has no CTS status bit. CTS is an input pin. The transmitter runs only while the 6551 CTS pin is asserted (pin low). If CTS is not asserted, a byte may sit in the holding register with TDRE clear, and the shifter does not start.

`$C0n2` bit 0 reports the card's CTS after the jumper mapping in §6.3: 0 = CTS asserted, 1 = CTS not asserted.

The 6551 `/DCD` input gates the receiver. While `/DCD` is not asserted, the receiver does not assemble frames and does not set RDRF. That rule is authentic and stays in force for every cable. Cable wiring decides which modem-side line drives the card's DB-25 DCD pin; the jumper and SW1-7 / SW2-7 then decide which card pin drives the 6551 `/DCD` input (§6.3, §6.5).

The ProLine 3.0 cable does not tie modem DCD to card CTS. It bridges modem CTS onto both card CTS and card DCD, and it routes modem DCD to card DSR. §6.5 defines that wiring as `proline-ssc`. With the modem jumper and SW1-7 ON / SW2-7 OFF, card DCD feeds 6551 `/DCD`, so the receiver stays enabled while modem CTS is asserted, including in Hayes command mode when modem DCD is still down.

A transport may deassert modem-side CTS for backpressure only when the selected cable does not also drive card DCD from that CTS. On `proline-ssc`, dropping modem CTS drops card DCD and stops the receiver. CTS-backpressure transports must account for that side effect (§6.5.3). Debug commands may set modem-side or card-side lines.

## 6. DIP switches, jumper, and firmware

### 6.1 SW1 at `$C0n1`

A closed (ON) switch reads as 0. An open (OFF) switch reads as 1. Bits 2 and 3 read as 0.

| Read bit | Switch | Role |
| --- | --- | --- |
| 7 | SW1-1 | Baud |
| 6 | SW1-2 | Baud |
| 5 | SW1-3 | Baud |
| 4 | SW1-4 | Baud |
| 3 | — | Always 0 |
| 2 | — | Always 0 |
| 1 | SW1-5 | Firmware mode |
| 0 | SW1-6 | Firmware mode |

SW1-7 is not readable. It participates in the DCD/SCTS wiring choice with SW2-7.

Firmware mode from SW1-5 and SW1-6:

| SW1-5 | SW1-6 | Mode |
| --- | --- | --- |
| OFF | ON | Printer |
| ON | ON | Communications |
| ON | OFF | SIC P8 emulation |
| OFF | OFF | SIC P8A emulation |

Default SW1 baud is 9600. Default firmware mode is Communications (SW1-5 ON, SW1-6 ON), matching ProLine.

Guest software that programs the 6551 directly, including ProLine Serial 3.1, does not have to read SW1. Firmware uses SW1 when the guest enters the slot ROM.

### 6.2 SW2 at `$C0n2`

| Read bit | Source | Role |
| --- | --- | --- |
| 7 | SW2-1 | 0 = ON. Stop-bit default used by firmware |
| 6 | — | Always 0 |
| 5 | SW2-2 | 0 = ON. Firmware delay after CR |
| 4 | — | Always 0 |
| 3 | SW2-3 | Line width, with SW2-4 |
| 2 | SW2-4 | Line width |
| 1 | SW2-5 | 0 = ON. Firmware generates LF after CR |
| 0 | CTS | 0 = CTS asserted |

SW2-6 is not readable. ON connects ACIA IRQ to the Apple II IRQ line. OFF leaves ACIA IRQ disconnected. Default is ON, matching ProLine ("interrupts on"). When SW2-6 is OFF, the card never asserts `SignalLine.IRQ`. Status bit 7 still reports the ACIA IRQ flag.

SW2-7 is not readable. Default is OFF, with SW1-7 ON, so DB-25 DCD feeds the ACIA DCD pin ("RS-232C signals on").

### 6.3 Jumper and SW1-7 / SW2-7

`config.jumper` is `modem` (default) or `terminal`. The Super Serial Card jumper block points to Modem for ProLine. This layer maps the card's DB-25 pins onto the 6551 and the DIP CTS read. It runs after cable wiring (§6.5).

MODEM position, card as DTE talking to a modem:

| Card DB-25 | 6551 / card input |
| --- | --- |
| TXD pin 2 | 6551 TxD |
| RXD pin 3 | 6551 RxD |
| RTS pin 4 | 6551 RTS |
| CTS pin 5 | 6551 CTS, and `$C0n2` bit 0 |
| DSR pin 6 | 6551 DSR |
| DTR pin 20 | 6551 DTR |
| DCD pin 8 | 6551 `/DCD` when SW1-7 is ON and SW2-7 is OFF |

TERMINAL position acts as a modem eliminator. Per the Super Serial Card manual, it swaps TXD and RXD (pins 2 and 3) and swaps the DTE/DCE control lines:

| Card DB-25 | 6551 / card input in TERMINAL |
| --- | --- |
| RXD pin 3 | 6551 TxD |
| TXD pin 2 | 6551 RxD |
| DCD pin 8 | 6551 RTS |
| DCD pin 8 | 6551 CTS |
| DTR pin 20 | 6551 DSR |
| DSR pin 6 | 6551 DTR |
| RTS pin 4 | 6551 `/DCD` |
| CTS pin 5 | 6551 `/DCD` when SW1-7 is OFF and SW2-7 is ON |

In TERMINAL the data pins themselves are crossed, so TXD and RXD swap with the control lines. ProLine requires the MODEM jumper.

SW1-7 ON and SW2-7 OFF is the default ("RS-232C signals on"): card DCD feeds 6551 `/DCD`. SW1-7 OFF and SW2-7 ON feeds secondary CTS onto `/DCD` instead. That alternate is not the ProLine setting.

### 6.4 Firmware strategy

No Apple or third-party ROM bytes are committed.

`config.firmware`:

| Value | `$Cn00`–`$CnFF` | `$C800`–`$CFFF` | Traps |
| --- | --- | --- | --- |
| `stub` (default) | Generated `PocketSerialRom` | Generated 2 KiB stub, `$00` fill with an RTS at `$CFFF` | none |
| `user-rom` | 256-byte image from `config.rom` (a `memory.rom-images` name or a host path the implementation story documents) | 2048-byte image from `config.expansionRom` when supplied; otherwise the stub | none, unless the user image is known to need them |
| `traps` | Same generated stub as `stub` | Same generated expansion stub | Slot-dependent call traps at the Pascal 1.1 entry points |

`PocketSerialRom` identification bytes, which Pascal 1.1 uses to recognize a serial firmware card:

| Address | Value |
| --- | --- |
| `$Cn05` | `$38` |
| `$Cn07` | `$18` |
| `$Cn0B` | `$01` |
| `$Cn0C` | `$31` |
| `$Cn11` | `$85` (nonzero: optional Pascal 1.1 control and interrupt entries are not supported) |

Pascal 1.1 entry offsets live at `$Cn0D` (init), `$Cn0E` (read), `$Cn0F` (write), and `$Cn10` (status). The stub points those offsets at RTS unless `firmware` is `traps`. The rest of the page is a NOP slide into RTS. These identification bytes are interface facts, not copied firmware.

`traps` implements Pascal 1.1 INIT, READ, WRITE, and STATUS well enough for a guest that calls those entries to send and receive bytes through `Acia6551`. BASIC `PR#n` / `IN#n` firmware commands (`Ctrl-A` / `Ctrl-I`) are not implemented and are not required for ProLine. Printer firmware belongs to the printing epic [#1111](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1111).

ProLine Serial 3.1, as loaded, does not read `$C0n1`/`$C0n2` and does not call `$Cn00` or `$C800`. Firmware is therefore not on the ProLine path. Firmware matters for Pascal, for `PR#` printer use, and for any guest that boots or initializes through the slot ROM.

A missing or unreadable user ROM fails machine build with a clear error. It does not silently fall back to a copyrighted image.

### 6.5 Cable wiring

Three physical layers stay separate:

1. The transport or modem drives modem-side control lines: `DCD`, `CTS`, `DSR`, and `RI`, plus the data pair.
2. Cable wiring maps those modem-side pins onto the card's DB-25 pins. `config.cable` selects the wiring.
3. The jumper block and SW1-7 / SW2-7 map the card's DB-25 pins onto the 6551 pins (§6.3).

Line policies in §9.3 describe modem-side lines only. The cable maps those lines onto the card. The 6551 then sees whatever the jumper presents. Status bits 5 and 6 report the 6551 `/DCD` and `/DSR` pins after both mappings.

#### 6.5.1 `straight-modem`

1:1 modem cable. Card pin N connects to modem pin N for TXD, RXD, RTS, CTS, DSR, DCD, GND, and DTR. Card DCD follows modem DCD, so the authentic 6551 rule that `/DCD` gates the receiver applies to session carrier. Hayes command-mode bytes are not received while modem DCD is deasserted.

#### 6.5.2 `proline-ssc`

The ProLine 3.0 Super Serial Card hardware-handshaking cable, DB-25 card DTE to DB-25 modem DCE, from the ProLine 3.0 manual pages 10–11:

| Connection | Wiring |
| --- | --- |
| TXD pin 2 | straight through |
| RXD pin 3 | straight through |
| RTS pin 4 | straight through |
| GND pin 7 | straight through |
| DTR pin 20 | straight through |
| Modem CTS pin 5 | card CTS pin 5, and bridged to card DCD pin 8 |
| Modem DCD pin 8 | card DSR pin 6 |
| Modem DSR pin 6 | unconnected |
| Modem RI pin 22 | card RI if the transport models RI; the 6551 has no RI pin |

Card DCD therefore follows modem CTS. With the MODEM jumper and SW1-7 ON / SW2-7 OFF, 6551 `/DCD` stays asserted while modem CTS is asserted, so the receiver stays enabled in command mode. ProLine reads real session carrier on 6551 status bit 6, because card DSR follows modem DCD.

The ModemWorks 3.1 manual's SSC cable text says DCD is tied to DSR. The ProLine 3.0 manual diagram and this spec follow the ProLine wiring above: modem CTS is bridged to card CTS and card DCD, and modem DCD is routed to card DSR.

#### 6.5.3 CTS backpressure on `proline-ssc`

Because card DCD follows modem CTS on `proline-ssc`, dropping modem CTS for flow control also drops card DCD and stops the 6551 receiver. Any transport that uses CTS backpressure must account for that.

On `proline-ssc`, a transport must not deassert modem CTS merely to pause inbound data. Inbound pause uses the receive FIFO, TCP window, and guest RTS rules in §8.4. Modem CTS stays asserted while the modem or virtual modem is ready, so the receiver stays enabled. A test that deasserts modem CTS on `proline-ssc` must observe card DCD deassert and the receiver stop.

On `straight-modem`, modem CTS drives only card CTS, so CTS backpressure does not stop the receiver.

#### 6.5.4 `null-modem`

DTE-to-DTE crossover, used when the far end is another terminal or computer rather than a modem:

| Card DB-25 | Far-end DTE |
| --- | --- |
| TXD pin 2 | RXD pin 3 |
| RXD pin 3 | TXD pin 2 |
| RTS pin 4 | CTS pin 5 |
| CTS pin 5 | RTS pin 4 |
| DTR pin 20 | DSR pin 6 and DCD pin 8 |
| DSR pin 6 | DTR pin 20 |
| DCD pin 8 | DTR pin 20 |
| GND pin 7 | GND pin 7 |

The far-end line state is the transport's modem-side DTR/RTS stand-in when the transport is `loopback` or `host-serial`. `null-modem` is not the ProLine modem cable.

#### 6.5.5 Defaults

| Transport | Default `cable` |
| --- | --- |
| `null` | `straight-modem` (lines already down) |
| `local-ready` | `straight-modem` |
| `loopback` | `null-modem` when `config.loopback.crossLines` is true; otherwise `straight-modem` |
| `tcp-listener` | `proline-ssc` |
| `tcp-client` | `proline-ssc` |
| `hayes` | `proline-ssc` |
| `host-serial` | `straight-modem` |
| `printer-sink` | `straight-modem` |

ProLine and Hayes configurations use `proline-ssc`. A profile may override `config.cable`.

## 7. Interrupts

### 7.1 ACIA interrupt conditions

The ACIA sets status bit 7 when command bit 0 is 1 and any of these is true:

- receive IRQ enabled (command bit 1 = 0) and RDRF set;
- transmit IRQ enabled (transmitter control `01`) and TDRE set;
- DSR or DCD changes state. The 6551 raises this IRQ when DTR is on, independent of the receive-IRQ disable bit.

SW2-6 does not gate status bit 7. SW2-6 disconnects only the card's bus `/IRQ` output. When SW2-6 is ON and status bit 7 is set, the card asserts `SignalLine.IRQ` with its device id. When SW2-6 is OFF, the card never asserts `SignalLine.IRQ`, and polling software still sees pending interrupts in status bit 7, matching §6.2.

The card holds its IRQ source while status bit 7 is set and SW2-6 is ON. It deasserts that source when status bit 7 clears, when SW2-6 is OFF, and when no other condition immediately sets the output again.

### 7.2 When IRQ is released

Status bit 7 clears, and the card re-evaluates the IRQ source, when:

- software reads the status register;
- software disables the interrupt that caused it (receive IRQ disable, transmitter control not `01`, or DTR off);
- programmed reset or hardware reset.

A receive-data read clears RDRF. If the handler reads status first, IRQ is already clear. If a second byte is already waiting, RDRF stays set only after that next byte is clocked into the holding register (§8).

### 7.3 CPU, ProDOS, and the handler convention

The 65C02 takes IRQ when `SignalLine.IRQ` is asserted and the interrupt mask is clear. Hardware loads PC from `$FFFE`/`$FFFF`. Apple II / ProDOS software then reaches the RAM vector at `$03FE`. The emulator does not own `$03FE`; guest ROM or ProDOS writes it.

ProDOS `ALLOC_INTERRUPT` (`$40`) installs a handler that:

- preserves registers;
- returns with carry clear when it handled the interrupt;
- returns with carry set when the interrupt is not its own.

ProLine Serial 3.1 registers such a handler. The handler starts with `CLD`, reads status, and returns with carry set when bit 7 is clear. When IRQ and RDRF are both set, it reads the data register into a 256-byte receive ring.

The emulator does not implement a ProDOS interrupt table. It delivers a level IRQ on the signal bus. Guest ProDOS, once loaded from user-supplied or otherwise lawfully present media, dispatches through `$03FE`. Tests that need that dispatch use our own handler installed at `$03FE`, or an `[Explicit]` ProLine run.

Interrupt delivery must work for this receive path. Polling-only support is not enough. Issue #969's statement that ProLine most likely polls, and that IRQ can be a follow-up, is superseded by the finding that Serial 3.1 is interrupt-driven.

While the CPU interrupt mask is set, the line may stay asserted. The handler runs after `CLI`. ProLine's polled status path, used with interrupts disabled, still sees RDRF and can read the data register.

## 8. Baud pacing and buffering

### 8.1 Frame time

Let `cpuClockHz` be the machine CPU clock (Pocket2e default 1,020,484). Let `txBaud` and `rxBaud` be the independent rates from §5.5. Let `frameBits` be start + data + parity + stop.

```
txCyclesPerFrame = max(1, round(cpuClockHz * frameBits / txBaud))
rxCyclesPerFrame = max(1, round(cpuClockHz * frameBits / rxBaud))
```

Transmit and receive each have their own shifter deadline on `IScheduler`, using `ScheduledEventKind.DeviceTimer`. A control-register write that changes SBR, RCS, or frame size reschedules a transfer that has not yet finished from the current cycle; it does not rewrite bytes already delivered.

### 8.2 Transmit path

1. A data write loads the holding register and clears TDRE.
2. If the shifter is idle, CTS is asserted, and transmitter control enables the transmitter (`01` or `10`), the holding register moves to the shifter, TDRE sets, and a transmit IRQ may raise.
3. After `txCyclesPerFrame`, the shifter delivers the byte to `ISerialTransport` and becomes idle.
4. If the transport cannot accept the byte, the card keeps it and retries on a later `DeviceTimer`. TDRE stays set once the holding register is free, matching the 6551: TDRE means the holding register can accept a byte, not that the remote peer has consumed it.

XON (`$11`) and XOFF (`$13`) are ordinary data bytes. The card does not interpret them. ProLine handshake `$02` sends them itself.

### 8.3 Receive path

The transport pushes bytes into a card receive FIFO (default 2048 bytes, `config.receiveBufferBytes`). The receive shifter runs independently of RDRF. When the shifter is idle, DTR is on, 6551 `/DCD` is asserted, and the FIFO has a byte, the shifter takes the next FIFO byte and schedules frame completion after `rxCyclesPerFrame`. It does not wait for RDRF to clear before starting that frame.

At frame completion:

- if RDRF is clear, the byte moves into the receive holding register, RDRF sets, and receive IRQ may raise;
- if RDRF is still set, OVRN sets and the new byte is lost. The previous holding-register byte remains.

That makes overrun reachable: two queued bytes and no guest read complete a second frame while RDRF is still set.

If 6551 `/DCD` is not asserted, the receiver does not start a new frame. Bytes may remain in the FIFO until `/DCD` asserts, unless the transport discards unread FIFO bytes on carrier loss. `follow-session` and `pulse-carrier` discard unread FIFO bytes on modem-side DCD loss so a later session does not see the previous caller's data. Hayes command-mode result bytes are not discarded merely because modem DCD is down; on `proline-ssc` those bytes still reach the receiver while modem CTS keeps 6551 `/DCD` asserted (§9.4).

### 8.4 Host speed, headless runs, and backpressure

Pacing is in emulated cycles. Running faster or slower than real time, or unthrottled, does not change guest-visible baud. A guest that waits for TDRE or RDRF sees the same cycle counts.

The receive FIFO absorbs host bursts. When the FIFO is full, the transport stops reading the peer (TCP window, serial read pause). With `honorRts: true`, RTS flow control is disarmed after power-on or hardware reset and does not pause inbound reads or receive framing until the guest asserts RTS at least once. Once RTS has been asserted since reset, deasserting RTS pauses buffered FIFO bytes before they begin a new receive frame. A frame already in flight may finish. Bytes already in the FIFO do not keep clocking in after RTS drops. That keeps a backlog from overflowing ProLine's 256-byte receive ring, which has about 64 bytes free when the driver deasserts RTS. When RTS asserts again, the shifter resumes from the FIFO. Power-on and hardware reset disarm RTS flow control again. A programmed reset deasserts RTS but does not disarm.

When the machine is paused, transport threads may fill the FIFO up to its cap and then apply backpressure. They do not clock the ACIA. Clocking happens only on the machine thread.

### 8.5 Flow control as the guest sees it

RTS follows transmitter control: `00` means RTS not asserted; `01`, `10`, and `11` mean RTS asserted. The transport is told of every RTS change.

With `honorRts: true`, RTS flow control is disarmed after power-on or hardware reset and does not pause inbound reads or receive framing until the guest asserts RTS at least once. Once RTS has been asserted since reset, deasserting RTS pauses new receive frames and transport socket/PTY reads (any in-flight frame still finishes), and reasserting RTS resumes them. Power-on and hardware reset disarm RTS flow control again. A programmed reset deasserts RTS but does not disarm.

CTS gates the 6551 transmitter (§5.9). On `proline-ssc`, CTS also feeds card DCD, so CTS backpressure is not used to pause inbound data (§6.5.3).

ProLine's default handshake in the loaded Serial 3.1 driver was `$03`, RTS/CTS. Handshake `$02` is XON/XOFF. Both must be able to run without data loss when the peer honors the same method. Requirement 7 covers that.

## 9. Transport boundary

### 9.1 Interface

`ISerialTransport` is the host-service contract. The card calls it only on the machine thread, except where a method is documented as thread-safe for enqueue.

Toward the cable (transport → modem-side pins):

- received bytes;
- modem-side DSR, DCD, CTS asserted or not;
- modem-side RI asserted or not (the 6551 has no RI status bit);
- optional break and optional PE/FE on a byte.

From the cable (card DB-25 → transport), after the jumper:

- transmitted bytes;
- DTR asserted or not;
- RTS asserted or not;
- break.

Line booleans in this interface are logical asserted/not-asserted on the modem side. The cable and jumper map them onto card pins. The ACIA converts the resulting 6551 DSR and DCD pins to the active-low status bits.

Suggested shape (implementation stories may refine names, not the contract):

```csharp
public interface ISerialTransport : IDisposable
{
    string Kind { get; }

    void Start(ISerialTransportHost host);

    void Stop();

    bool TryEnqueueTransmit(byte value);

    void SetDtr(bool asserted);

    void SetRts(bool asserted);

    void SetBreak(bool asserted);
}

public interface ISerialTransportHost
{
    bool PostReceive(byte value);

    void PostLines(SerialLineState lines);
}
```

`ISerialTransportHost.PostReceive` returns `true` when the byte was queued and `false` when the receive FIFO is full. A transport that sees `false` must keep the byte and retry after `ReceiveBackpressureChanged` reports that the card can accept again. After `Initialize`, `PostReceive` and `PostLines` are thread-safe. They enqueue into the card mailbox and `IMachineDispatcher.Post` a drain. The drain schedules `ScheduledEventKind.DeferredWork` that applies the queue on the machine thread, then the ACIA receive timer clocks bytes at baud rate. Transport I/O never touches the scheduler, the signal bus, or ACIA registers from a host thread.

`Start` receives the host. `Stop` runs on machine teardown and drops listeners, sockets, and threads. `IDisposable` is idempotent.

`ISerialTransportFactory` creates a transport from `PocketSerialConfig`. Tests inject a factory. Production hosts supply TCP, Hayes, printer, and optional host-serial implementations.

### 9.2 Threading

PocketSerial uses a single-owner model. Card and ACIA state mutate only on the machine thread. Host threads reach that state through one ingress mailbox.

1. Construction builds configuration, DIP, jumper, cable, firmware, and the ACIA, and creates the transport without starting it. The card is then a synchronous register and configuration object with no transport threads.
2. `Initialize` requires a context that implements `IMachineDispatcher`. It attaches the scheduler, dispatcher, signals, firmware, and line policy, replaces the unstarted transport when the machine supplies its own factory, and starts the transport once.
3. After `Initialize`, a host thread reads a socket, PTY, or test script and calls `PostReceive` / `PostLines` / the other host posts. Those methods take `mailboxGate` only long enough to enqueue work, update the O(1) receive occupancy count, and coalesce one drain post. They never invoke callbacks, ACIA methods, transport methods, or scheduler methods while holding that lock.
4. The posted drain callback schedules `ScheduledEventKind.DeferredWork`. At the next instruction boundary the machine thread swaps the mailbox queue, appends received bytes to the card FIFO, updates modem-side line pins, clocks receive and transmit frames, updates the line policy, and raises `ReceiveBackpressureChanged` when `ReceiveCanAccept` flips.
5. The ACIA is single-threaded, matching every other peripheral register block. Register reads and writes, IRQ, echo, and shifter events run on the machine thread and raise events directly after the matching state update.
6. Public card and ACIA members other than the `ISerialTransportHost` methods are machine-thread only. Debug commands marshal through the machine dispatcher.

Before `Initialize`, host posts apply immediately on the calling thread, and `ScheduleEmulatedDelay` throws. After `Initialize`, `ScheduleEmulatedDelay` marshals timer arming through `IMachineDispatcher.Post` when the caller is off the machine thread, and ignores calls after disposal.

`IScheduler.FlushPending` keeps `DeferredWork` by default, so a RESET does not drop already-posted host bytes. Power-off flushes them. The card's reset handler clears ACIA state and asks the transport to re-apply idle lines. Disposal stops background transport threads. Late `ScheduleEmulatedDelay` calls are ignored. Late `PostReceive` calls throw `ObjectDisposedException`; transports catch that exception so disposal does not surface it as an unhandled failure.

### 9.3 Line-state policy

ProLine treats deasserted DSR as carrier lost, including during a local `login:` with no remote caller. An inbound caller must still be detected, answered, and later seen as carrier loss. Those needs pull in different directions if DSR simply means "a TCP client is connected." Issue #970's rule — DSR set while a client is connected, clear on disconnect — is not sufficient for local `login:`.

The spec chooses a per-transport default, overridable with `config.linePolicy`. These policies describe **modem-side** lines. The cable maps them onto the card (§6.5).

| Policy | Idle (no remote session) | Inbound arrival | Session up | Remote disconnect |
| --- | --- | --- | --- | --- |
| `hold-carrier` | Modem DSR, DCD, CTS asserted. RI not asserted | No inbound path | same | same |
| `follow-session` | Modem DSR and DCD not asserted. CTS asserted. RI not asserted | Modem DSR and DCD assert. RI may pulse | Modem DSR, DCD, CTS asserted | Modem DSR and DCD deassert. CTS stays asserted |
| `pulse-carrier` | Modem DSR, DCD, CTS asserted. RI not asserted | Deassert modem DSR and DCD for `ringPulseMs` (default 250 ms of emulated time), assert RI for that pulse, then re-assert modem DSR and DCD. CTS stays asserted | Modem DSR, DCD, CTS asserted | Deassert modem DSR and DCD, then after the guest hangup path restore the idle asserted state. CTS stays asserted |
| `transport-default` | Use the transport's default from the table below | | | |

Default policy by transport:

| Transport | Default `linePolicy` |
| --- | --- |
| `null` | all lines not asserted, CTS not asserted |
| `local-ready` | `hold-carrier` |
| `loopback` | `hold-carrier` |
| `tcp-listener` | `pulse-carrier` |
| `tcp-client` | `follow-session` |
| `hayes` | `follow-session`, with Hayes result codes on the byte stream |
| `host-serial` | `follow-session` |
| `printer-sink` | `hold-carrier` |

`pulse-carrier` is the ProLine policy for a TCP listener. With `proline-ssc`, modem DCD becomes card DSR, which is the bit ProLine reads:

- With no caller, modem DCD stays asserted, so card DSR stays asserted and `Waiting` and local `login:` stay stable (requirements 1–3). Modem CTS stays asserted, so card DCD and the receiver stay enabled.
- An inbound caller drops modem DCD for one pulse and raises RI. Card DSR follows that pulse. NoModem `& FN 1` can observe the arrival. The 6551 reports the DSR transition as IRQ when DTR is on.
- After the pulse, modem DCD is asserted again so `& PICKUP` and `& WAIT FOR CARRIER` succeed and the caller receives the login prompt (requirement 4).
- Disconnect drops modem DCD so card DSR drops and ProLine returns to `Waiting` (requirement 5). After the drop is visible for one pulse, idle `pulse-carrier` restores asserted modem DCD so a later local `login:` still works.

`follow-session` remains available for a profile that wants modem DCD to mean "socket connected" and that accepts ProLine's force-carrier setting (`sm -s 7`) for local use. It is not the default for `tcp-listener`. Hayes uses `follow-session` with `proline-ssc` so command-mode bytes still arrive while modem DCD is down (§9.4).

ProLine 3.0's stock `Modem` module with `Std.Hayes.Modem` runs over `hayes` with `proline-ssc` and `follow-session`. `NoModem` with `Modem.Emulator` uses `tcp-listener` and tracks online state in software, requiring CR to answer and ignoring card DSR and carrier loss.

Modem CTS stays asserted in every policy except `null`, unless a debug command changes it. CTS backpressure is not used on `proline-ssc` (§6.5.3).

### 9.4 Required transports

#### Null / disconnected (`null`)

No peer. Modem-side DSR, DCD, CTS, and RI are not asserted. Transmitted bytes are discarded. DTR and RTS are ignored. Use this to represent an unplugged cable.

#### Local-ready (`local-ready`)

A present card with a stable idle line. Default policy `hold-carrier`. Default cable `straight-modem`. This is the case that fails today with an empty slot 2: floating-bus reads make ProLine see lost carrier at `login:`. Transmitted bytes are discarded. Received bytes arrive only through debug injection. A ProLine local-console profile sets `cable` to `proline-ssc` so card DSR follows modem DCD.

#### Loopback (`loopback`)

Deterministic. Each transmitted byte is queued for receive after the transmit frame time. Default policy `hold-carrier`. Default cable `null-modem` when `config.loopback.crossLines` is true (the default), which ties RTS to CTS and DTR to DSR and DCD. Unit and integration tests use this transport. No sockets.

#### TCP listener (`tcp-listener`)

Inbound connections. Default bind `127.0.0.1`. Default port 6502, overridable. One client at a time by default (`config.transport.maxClients` = 1); a further connection is closed. Modes: `raw` and `telnet` (`config.transport.mode`). An omitted `transport.mode` defaults to `telnet`. Default line policy `pulse-carrier`. Default cable `proline-ssc`.

Connect starts the arrival sequence in §9.3. Disconnect drops modem DCD. Guest DTR drop closes the client (`config.transport.dtrHangup`, default true). After RTS has been asserted since reset, RTS drop pauses socket reads and pauses new receive frames from the FIFO when `config.transport.honorRts` is true (default true). The listener does not deassert modem CTS for that pause.

Listen, accept, and socket I/O run off the machine thread.

#### TCP client (`tcp-client`)

Outbound connection to `config.transport.host` and `config.transport.port`. Default policy `follow-session`: modem DCD asserts when the connection is up and drops when it closes. Default cable `proline-ssc`. Used for dial-out without Hayes, and as the byte pipe under `hayes`.

#### Virtual Hayes-compatible modem (`hayes`)

A modem personality on the same transport boundary. It consumes AT commands from the guest while on-hook and idle, returns result codes, and switches to data mode after connect.

Required subset:

| Command | Behavior |
| --- | --- |
| `AT` | `OK` |
| `ATE0` / `ATE1` | echo off / on |
| `ATV0` / `ATV1` | numeric / verbal codes |
| `ATQ0` / `ATQ1` | result codes on / off |
| `ATH` / `ATH0` | hang up and clear off-hook |
| `ATH1` | in command mode while not online, go off-hook and return `OK`. Does not answer or drop a ringing caller. In online command mode, `ERROR` and no state change. A digit above 1 is `ERROR` |
| `ATA` | answer a ringing inbound call. In online command mode, `ERROR` and the session stays up |
| `ATD`, `ATDT`, `ATDP` | dial. `host:port` or a named target from `config.transport.dialTargets` opens `tcp-client` or a telnet client. In online command mode, `ERROR` and the session stays up |
| `ATS0=n` | auto-answer after n rings. `n` is 0–255. `S0=0` disables auto-answer |
| `ATS2=n` | escape byte. Default 43 (`+`). `n` is 0–255. Escape is disabled when `S2` is 128 or higher |
| `ATS3=n` | accepted and ignored. Default 13. `n` is 0–255. The line terminator stays `$0D` |
| `ATS7=n` | accepted and ignored. Default 50. `n` is 0–255 |
| `ATS9=n` | accepted and ignored. Default 6. `n` is 0–255 |
| `ATS12=n` | escape guard time in 20 ms units. Default 50. `n` is 0–255 |
| `ATX0`–`ATX4` | result level. Default `X0`. A digit above 4 is `ERROR`. `X1`–`X4` qualify verbal `CONNECT` with baud as described below |
| `ATM0`–`ATM3` | accepted and ignored. A digit above 3 is `ERROR` |
| `ATO` / `ATO0` | return to data mode from online command mode and emit the connect result. In command mode while not online, `NO CARRIER`. A digit other than 0 is `ERROR` |
| `+++` | while online in data mode and `S2` is 127 or lower, three consecutive guest `S2` bytes start the escape guard. After the guard, the modem enters online command mode and emits `OK` |
| `ATZ` / `ATZ0` | restore every setting to its default. Any other `Z` digit is `ERROR` |

Default cable is `proline-ssc`. Default line policy is modem-side `follow-session`: modem CTS stays asserted while the virtual modem is ready, and modem DCD stays deasserted until a data connection exists.

Inbound TCP on `config.transport.listenPort` produces `RING` at a 2-second emulated cadence while ringing, asserts RI, and leaves modem DCD down until `ATA` or auto-answer. Then modem DCD asserts and `CONNECT` is sent (verbal or numeric per `ATV`). Disconnect sends `NO CARRIER` and drops modem DCD. Modem CTS stays asserted across that drop so the receiver can still take `NO CARRIER`. DTR drop hangs up when `dtrHangup` is true.

When the result level is `X1` or higher and the guest ACIA baud is above 300, every verbal connect result from dial, `ATA`, auto-answer, and `ATO` is `CONNECT <baud>` with one space and the decimal baud. Otherwise the verbal text is `CONNECT`. The numeric code stays `1`, and quiet mode emits nothing. `X0` always gives `CONNECT`. The guest baud follows the ACIA and is 9600 until the card reports framing.

`+++` applies only in online data mode. The modem counts consecutive guest bytes equal to `S2` that the pipe accepts, still forwarding those bytes to the peer. No leading guard is required. A different byte resets the count. When the count reaches 3, the modem waits `max(20, S12 * 20)` milliseconds of emulated time. A further `S2` byte restarts that guard. A different byte cancels it. After the guard, the modem enters online command mode, keeps the session and modem DCD up, and emits `OK`. Guest bytes then parse as AT commands. Peer bytes received in online command mode are held by the Hayes transport so the pipe keeps reading the socket, and they are delivered in order after `ATO` behind the connect result. `ATH0` and `ATZ` hang up from online command mode. A peer close leaves online command mode, drops modem DCD, and emits `NO CARRIER`. Held peer bytes are discarded, including when the peer sent bytes before closing.

While off-hook after `ATH1`, new inbound connections are closed until `ATH0`, `ATZ`, or reset. Dialing, answering, connecting, a DTR hangup, and a peer close leave off-hook set.

With `proline-ssc` and modem-side `follow-session`, command-mode bytes (`OK`, `RING`, `NO CARRIER`) are received before any TCP session exists and on disconnect, because card DCD follows modem CTS and modem CTS stays asserted. Verification: with no TCP session, `AT` returns `OK` to the guest; an inbound listener produces `RING` before `ATA`; disconnect delivers `NO CARRIER`.

With `straight-modem`, card DCD follows modem DCD, so the authentic 6551 `/DCD` receiver gate applies. Command-mode bytes are not received while modem DCD is deasserted. That combination is valid hardware behavior and is not the Hayes default.

ProLine 3.0's stock `Modem` module with `Std.Hayes.Modem` runs over `hayes` with `proline-ssc` and `follow-session`. Hayes remains required for the epic and for Hayes modemcaps. `NoModem` with `Modem.Emulator` uses `tcp-listener` and tracks online state in software, requiring CR to answer and ignoring card DSR and carrier loss.

#### Host serial port or PTY (`host-serial`)

Optional host bridge. `config.transport.path` names a host serial device or an existing PTY slave on every desktop platform, for example `/dev/ttyUSB0`, `/dev/cu.usbserial`, `COM3`, or one side of a pair created by another tool. On Linux and macOS, `path` `auto` creates a new raw PTY pair, keeps the master, and reports the slave path in the log and in `serial status`. The pair stays alive while no peer is attached and when a peer closes and reopens the slave. On Windows and any other platform without POSIX PTY support, `auto` is not offered: configuring it logs a clear error naming the platform and the card behaves as disconnected. `HostSerialSupport.Query` reports existing-path support everywhere the transport can run, and created-PTY support only on Linux and macOS, so a later port picker can offer both options on macOS and Linux and only existing paths on Windows.

Bytes pass unchanged. The transport does not apply telnet framing or the TCP CR filters. An existing serial device follows the guest ACIA baud, data bits, parity, and stop bits when the port opens and whenever the guest changes them. Optional `config.transport.hostBaud` pins the host baud; other framing still follows the guest. If the device rejects a setting, the transport logs the failure and keeps the last accepted settings. A created PTY does not track baud or framing.

Where the host reports DSR, DCD, CTS, and RI, those inputs map 1:1 through `PostLines`, and guest DTR and RTS drive the host. `null-modem` takes far-end DTR and RTS stand-ins from the reported DSR and CTS (§6.5). If RI alone cannot be read, RI stays deasserted and the other reported lines still map. Hardware-reported lines remain the source of truth after a card reset and after `serial release-lines`. When the host cannot report those lines, including every PTY, the transport applies `follow-session` with "port open" as the session. Guest DTR drop does not close the host port. In fallback mode, after RTS has been asserted since reset, deasserted guest RTS pauses host reads when `honorRts` is on. The host uses no hardware or software flow control. Default cable `straight-modem`. Default line policy `follow-session`. If the path cannot be opened, the platform is unsupported, or the device is removed, the transport logs a clear error and leaves the card disconnected. Tests that need a real port or PTY are `[Explicit]`.

#### Printer sink (`printer-sink`)

Serial printer path planned under the printing epic [#1111](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1111); not implemented yet. When implemented, bytes the guest transmits are appended to `IPrinterSink`. Default policy `hold-carrier`, modem CTS asserted, default cable `straight-modem`, so printer firmware and direct 6551 writes can proceed. DTR drop does not discard already accepted bytes. §13 defines the sink contract. Rendering to PDF, PNG, and text belongs to [#1111](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1111).

### 9.5 Guest DTR and RTS

| Guest action | Transport effect |
| --- | --- |
| DTR asserted | Session may start or continue. Hayes may accept commands |
| DTR dropped | If `dtrHangup`, `tcp-listener`, `tcp-client`, and `hayes` close the session and apply the disconnect line change. `loopback` with `crossLines` deasserts DSR and DCD. `host-serial` drives host DTR low and keeps the port open |
| RTS asserted | Peer may send. Listener resumes socket reads. `host-serial` drives host RTS |
| RTS dropped | If `honorRts`, after RTS has been asserted since reset, listener pauses socket reads and pauses new receive frames from the FIFO. Loopback with `null-modem` deasserts CTS. `proline-ssc` does not drop modem CTS for this pause. `host-serial` drives host RTS low; in fallback mode with `honorRts`, after RTS has been asserted since reset, host reads pause |
| Break | Transport `SetBreak`. TCP transports ignore break. Hayes may treat a long break as a modem break; that is optional. `host-serial` drives host break where the port supports it |

## 10. Telnet and CR filtering

Telnet applies only when `config.transport.mode` is `telnet`. An omitted `transport.mode` defaults to `telnet`.

### 10.1 Input

- IAC IAC (`$FF $FF`) becomes one `$FF` for the guest.
- IAC WILL, WONT, DO, DONT, and subnegotiation (IAC SB … IAC SE) are removed from the guest stream.
- `TRANSMIT-BINARY` (RFC 856, option 0) is negotiated separately for each direction with RFC 1143 Q-method state, per connection:
  - When a telnet data session starts, the transport offers `IAC WILL 0` and `IAC DO 0` once. `tcp-listener` and `tcp-client` offer when the TCP connection is established. `hayes` offers only when entering online data mode after `CONNECT` / `ATA`, never during `RING` or command mode, and resets negotiation state on hangup or disconnect.
  - A peer `DO BINARY` is answered with `WILL BINARY` and enables outbound binary. A peer `DONT BINARY` disables outbound binary and replies `WONT BINARY` only when that direction was enabled.
  - A peer `WILL BINARY` is answered with `DO BINARY` and enables inbound binary. A peer `WONT BINARY` disables inbound binary and replies `DONT BINARY` only when that direction was enabled.
  - Repeated offers, acknowledgements, and refusals produce no extra replies, so negotiation cannot loop. A peer that refuses stays in NVT mode.
- Negotiation replies for every other option, sent to the client and never to the guest:

| Client | Reply |
| --- | --- |
| IAC DO *option* | IAC WONT *option* |
| IAC DONT *option* | no reply |
| IAC WILL *option* | IAC DONT *option* |
| IAC WONT *option* | no reply |
| IAC SB … IAC SE | no reply; payload discarded |
| IAC IP, AO, AYT, EC, EL, GA, NOP | ignored |
| IAC BRK | treated as break if the card is configured to observe incoming break; otherwise ignored |

ECHO (option 1) and SUPPRESS-GO-AHEAD (option 3) stay refused. In binary mode the only byte with special meaning is IAC, so IAC IAC still means one `$FF` in both directions.

### 10.2 Output

A guest transmit byte `$FF` is sent to the client as IAC IAC.

### 10.3 Null or LF after CR

`config.transport.stripNullAfterCr` (default true for `tcp-listener`, `tcp-client`, and `hayes` unless `mode` is `raw`) drops a `$00` immediately after `$0D`.

`config.transport.stripLfAfterCr` (default true for `tcp-listener`, `tcp-client`, and `hayes` unless `mode` is `raw`) drops a `$0A` immediately after `$0D`. Telnet CR LF therefore arrives at the guest as CR.

Both filters keep one pending CR flag across reads, so `$0D` at the end of one socket read and `$00` or `$0A` at the start of the next still strip. Other nulls and line feeds pass through. Raw mode leaves both filters off unless the profile turns them on.

While inbound `TRANSMIT-BINARY` is active on a connection, both CR filters are bypassed, so `$0D $00` and `$0D $0A` reach the guest unchanged, including when the pair is split across reads. Enabling inbound binary clears any pending NVT `$0D` so a following `$00` or `$0A` is not swallowed. Negotiating inbound binary off restores the configured filters. Every new connection starts in NVT mode.

## 11. Machine profile configuration

Card entry:

```json
{
  "slot": 2,
  "type": "pocketserial",
  "config": {
    "firmware": "stub",
    "jumper": "modem",
    "cable": "straight-modem",
    "externalBaud": 9600,
    "receiveBufferBytes": 2048,
    "linePolicy": "transport-default",
    "dip": {
      "sw1": { "baud": 9600, "mode": "communications", "dcdSource": "dcd" },
      "sw2": { "stopBits": 1, "delayAfterCr": false, "lineWidth": 80, "lfAfterCr": false, "interrupts": true, "sctsForDcd": false }
    },
    "transport": {
      "kind": "local-ready"
    }
  }
}
```

Omitted `config` uses those defaults: communications mode, interrupts on, RS-232C DCD, modem jumper, `straight-modem` cable, stub firmware, `local-ready`. That default is enough for a present card with stable carrier. Remote callers need an explicit transport. ProLine and Hayes configurations set `cable` to `proline-ssc`.

TCP listener example for slot 2, ProLine / NoModem:

```json
{
  "slot": 2,
  "type": "pocketserial",
  "config": {
    "jumper": "modem",
    "cable": "proline-ssc",
    "transport": {
      "kind": "tcp-listener",
      "bind": "127.0.0.1",
      "port": 6502,
      "mode": "telnet",
      "stripNullAfterCr": true,
      "stripLfAfterCr": true,
      "maxClients": 1,
      "dtrHangup": true,
      "honorRts": true
    }
  }
}
```

Hayes example for slot 2:

```json
{
  "slot": 2,
  "type": "pocketserial",
  "config": {
    "jumper": "modem",
    "cable": "proline-ssc",
    "linePolicy": "follow-session",
    "transport": {
      "kind": "hayes",
      "listenPort": 6502,
      "mode": "telnet"
    }
  }
}
```

Host serial example for slot 2, existing path:

```json
{
  "slot": 2,
  "type": "pocketserial",
  "config": {
    "jumper": "modem",
    "cable": "straight-modem",
    "transport": {
      "kind": "host-serial",
      "path": "/dev/ttyUSB0",
      "hostBaud": 9600,
      "honorRts": true
    }
  }
}
```

On Linux and macOS, `"path": "auto"` creates a PTY and `serial status` reports the slave path. Windows opens existing paths only.

No ProLine-specific profile is required. Checked-in Pocket2e profiles are not changed by this design. Slot 2 is empty on current Pocket2e profiles so a serial card can be added later. For `tcp-listener`, `tcp-client`, and `hayes`, an omitted `transport.mode` defaults to `telnet`.

`schemas/machine-profile.schema.json` defines the closed `pocketserial` card configuration:

- it rejects unknown keys;
- it requires `rom` when `firmware` is `user-rom`;
- it requires `port` for `tcp-listener`, `host` and `port` for `tcp-client`, `listenPort` for `hayes`, and `path` for `host-serial`;
- it accepts the `cable` values `straight-modem`, `proline-ssc`, and `null-modem`.

The [Machine Profile Configuration Guide](Machine%20Profile%20Configuration%20Guide.md) documents every `pocketserial` key.

`PocketSerialCard.FromProfileConfig` follows `PocketWatchCard.FromProfileConfig`: a null, non-object, or unreadable config keeps defaults and logs a warning when a logger is present.

## 12. Debug and observability

Debug commands may inspect internals the guest path does not expose, as memory-bus debug read/write and peek/poke do. Commands post to the machine thread. They live on a `[DeviceDebugCommand]` class named for `serial`.

| Command | Result |
| --- | --- |
| `serial status [slot]` | Slot, ACIA data/status/command/control registers, baud and framing (transmit and receive rates, data bits, parity, stop bits), IRQ flag, IRQ source asserted or not, SW1/SW2, jumper, cable, firmware mode, transport kind, line policy, transmit rate, receive rate. `host-serial` also reports the host path or created PTY slave path and whether the port is open |
| `serial lines [slot]` | Modem-side DSR, DCD, CTS, RI; card DB-25 DSR, DCD, CTS; 6551 DSR, DCD, CTS; DTR, RTS, break; plus the active-low status bits the guest would read |
| `serial buffers [slot]` | Receive FIFO count and a hex dump, transmit holding/shifter state, overrun count |
| `serial inject [slot] <bytes>` | Push received bytes into the FIFO as the transport would |
| `serial set-line [slot] dsr\|dcd\|cts\|ri on\|off` | Force a modem-side line until `serial release-lines`. The cable maps the forced line onto the card |
| `serial pulse [slot] dsr\|dcd\|cts\|ri [ms]` | Pulse a modem-side line for the given emulated milliseconds |
| `serial release-lines [slot]` | Return line control to the transport policy |
| `serial trace [slot] [on\|off\|show]` | Recent register accesses and line changes |

The trace ring is per card, capped (default 256 entries), and holds cycle, address or line name, direction, and value. It is not static.

`serial status` reports the ACIA register state concretely: the data, status, command, and control registers; baud and framing (transmit and receive rates, data bits, parity, and stop bits); and line state. Inspection uses side-effect-free reads.

`--json` output uses the existing `emudbg/v1` envelope when the debug host is in JSON mode.

## 13. Printer boundary

The serial port ends at bytes and modem-control lines. Printer cards, printer firmware, printer languages, and page rendering belong to the printing epic [#1111](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1111). This spec defines only the sink contract that [#1111](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1111) builds on.

```csharp
public interface IPrinterSink
{
    void Write(ReadOnlySpan<byte> bytes);

    void Flush();
}
```

`printer-sink` is an `ISerialTransport` that forwards transmitted bytes to an `IPrinterSink`. ImageWriter and Epson ESC/P interpretation, PDF, PNG, and plain-text capture consume that sink. They do not access `Acia6551`.

The parallel printer card is a separate slot device planned under [#1111](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1111) ([#1095](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1095)). It uses `IPrinterSink` and the printer renderer, with its own registers and interface instead of the 6551 registers, DIP switches, and `ISerialTransport`.

Serial printer firmware (`PR#n` in printer mode) is planned under [#1111](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1111) and builds on the firmware path in §6.4. Direct 6551 writes need only the register model and `printer-sink` ([#1094](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1094)).

[`Apple II Printing Specification.md`](Apple%20II%20Printing%20Specification.md) remains a historical draft. The design story [#1112](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1112) under [#1111](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1111) writes its replacement.

## 14. ProLine compatibility requirements

Each requirement is verifiable. CI covers the hardware and transport halves with synthetic tests. The ProLine halves run only in the opt-in acceptance test in requirement 10.

Findings recorded from ProLine 3.0 modules, disassembly, and `login` traces, confirmed against the ProLine 3.0 manual where the manual speaks:

- Serial 3.1 drives `$C0n8`–`$C0nB` directly. On slot 2 that is `$C0A8`–`$C0AB`.
- The driver is interrupt-driven through a ProDOS interrupt handler and enables receive interrupts.
- Default flow control in the loaded driver is RTS/CTS (handshake `$03`). Handshake `$02` is XON/XOFF.
- Carrier is DSR (status bit 6) by default, or DCD (bit 5) when configured. Both bits are active low.
- The installed modem module is NoModem 3.1. It does not send Hayes AT commands.
- `& IOCTL(28)` is `ioMTextOff`, a ModemWorks screen command. `& IOCTL` controls local and remote screen handling, not serial registers.
- `& READ` at `login:` uses ModemWorks console input, which polls carrier and received bytes as well as the keyboard.
- With no card in slot 2, floating-bus reads make ProLine see lost carrier at `login:`.
- The manual requires the SSC jumper at Modem, Communications mode, interrupts on, and RS-232C signals on. The ProLine 3.0 cable (`proline-ssc`) bridges modem CTS to card CTS and card DCD, and routes modem DCD to card DSR. ProLine reads that DSR bit for carrier.
- `sm -s 7` and `& USR 7` force the serial port to report carrier. They are ProLine configuration, not a substitute for a correct idle line state.

Manual wording difference: the ModemWorks 3.1 manual's SSC cable text says DCD is tied to DSR. The ProLine 3.0 manual pages 10–11 say card DCD is tied to the CTS line so the 6551 believes carrier is present, and the modem's real DCD is mapped to card DSR. This spec follows the ProLine manual. Modem CTS stays asserted; ProLine reads card DSR for carrier.

Console input needs from the serial port: stable asserted carrier while the session is valid, interrupt-driven or polled receive of caller bytes, and no stray RDRF from an empty slot. Screen handling stays in ModemWorks.

| # | Requirement | Verification |
| --- | --- | --- |
| 1 | With the serial card present and no remote caller, ProLine's `Waiting` screen and local `login:` prompt stay stable. `login:` does not fall back to `Waiting` because of a spurious carrier loss. | Unit: `local-ready` with `proline-ssc`, and idle `tcp-listener` with `pulse-carrier` and `proline-ssc`, keep card DSR asserted (status bit 6 clear). Explicit ProLine: boot to `Waiting`, enter local `login:`, wait several seconds, confirm the prompt remains. |
| 2 | At the local `login:` prompt, `& READ B$` accepts keyboard input, and a typed user name is read. | Explicit ProLine: type a user name at `login:` and confirm it is echoed and accepted. CI stand-in: a guest program that reads `$C000` while also polling `$C0n9` still sees keyboard strobes. |
| 3 | The console input path's carrier checks see DSR (or DCD, when selected) asserted while the session is valid. | Unit: with `proline-ssc`, status bit 6 clear while idle under `hold-carrier` and `pulse-carrier`; bit 5 clear while modem CTS keeps card DCD asserted. Explicit ProLine: local `login:` does not take the disconnect path. |
| 4 | An inbound TCP or telnet caller is detected by `login` (`& FN 1` ring, `& PICKUP`, `& WAIT FOR CARRIER`), and the caller receives the ProLine login prompt. | Transport tests: inbound connect runs the `pulse-carrier` arrival sequence. Explicit ProLine: connect to the Hayes listener and wait for ProLine to answer `RING` with `ATA` and emit `login: `. |
| 5 | A remote disconnect is seen as carrier loss, and ProLine returns to `Waiting`. | Transport tests: disconnect deasserts modem DCD, which `proline-ssc` maps to card DSR. Explicit ProLine: an abrupt TCP disconnect drops carrier and returns ProLine to `Waiting`. |
| 6 | `& HANGUP` and DTR drop end the remote connection. | Unit/transport: command bit 0 clear closes the TCP client when `dtrHangup` is true. Explicit ProLine: remote `logout` hangs up, closes the TCP connection, and returns ProLine to `Waiting`. |
| 7 | Interrupt-driven receive delivers caller input to `& READ`, and ProLine's flow control (XON/XOFF or RTS) does not lose data. | Loopback guest program using a ProDOS-style IRQ handler and a 256-byte ring. After RTS has been asserted since reset, RTS deassert pauses `tcp-listener` reads and pauses new receive frames from the FIFO, so a backlog cannot overflow the ring. Burst larger than the ring still arrives intact. Explicit ProLine: remote typing reaches the guest. |
| 8 | Telnet negotiation and a null or LF after CR do not corrupt input. | Telnet unit tests for IAC handling, IAC IAC, split `$0D $00`, and optional `$0D $0A`. Explicit ProLine: log in with `CR NUL` before enabling telnet binary mode for the 8-bit XMODEM round trip. |
| 9 | `& IOCTL` and `& INT ON` / `& INT STOP` / `& ON INT GOTO` behave as ProLine expects, with the serial interrupt path working underneath. | Unit: receive IRQ reaches the CPU and a `$03FE` handler can claim it. Interrupt-driven guest tests from [#971](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/971) cover this path. `& IOCTL` is not required to touch serial registers. |
| 10 | End-to-end verification: an opt-in `[Explicit]` ProLine acceptance run with user-supplied images covers local login and remote telnet login. ProLine media is licensed for personal use only and is never committed. | `[Explicit]` test. Missing images or ROMs: `Assume.That` or `Assert.Inconclusive`. Never `Assert.Ignore`. Never commit ProLine disks, manuals, or source. |

## 15. Testing strategy

- Unit tests for every register, status bit, reset, DIP read, CTS gate, DCD receiver gate, parity encoding, independent TX/RX rates, and interrupt condition, with synthetic data and no ROMs. SW2-6 OFF still leaves status bit 7 visible. Overrun is reachable with two queued bytes and no guest read.
- Cable tests for `straight-modem`, `proline-ssc`, and `null-modem`, including the `proline-ssc` side effect that dropping modem CTS drops card DCD and stops the receiver.
- Hayes tests with `proline-ssc` and `follow-session`: `OK`, `RING`, and `NO CARRIER` reach the guest before a TCP session and on disconnect. The same Hayes command-mode bytes do not reach the guest on `straight-modem` while modem DCD is deasserted.
- Loopback tests through a small guest program of our own, including the interrupt-driven receive path, a 256-byte ring, and RTS or XON/XOFF flow control. RTS deassert pauses new receive frames from the FIFO.
- Transport tests on ephemeral loopback ports, with `try` / `finally` cleanup.
- Tests that depend on optional host or external preconditions, such as user-supplied firmware, a host serial port, a PTY, or ProLine images, are NUnit `[Explicit]` and report unmet preconditions with `Assume.That` or `Assert.Inconclusive`, never `Assert.Ignore`.
- No Apple ROM and no ProLine media in the repository.
- `dotnet build BackPocketEmulator.slnx -c Release -warnaserror` must pass for every change to this implementation.

## 16. Out of scope

- Printer cards, printer firmware, printer languages, and printed-document rendering belong to [#1111](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1111).
- Apple IIgs Z8530 ports and Apple IIc serial ports are outside this specification. This spec does not define their registers.

## 17. Implementation history

All serial, modem, and telnet stories under [#449](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/449) are completed:

| Story | Delivered | Status |
| --- | --- | --- |
| [#450](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/450) | Serial port design and specification | Completed in [#1084](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/pull/1084) |
| [#969](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/969) | 6551 ACIA register-level emulation | Completed in [#1096](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/pull/1096) |
| [#970](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/970) | TCP listener, raw and telnet modes | Completed in [#1102](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/pull/1102) |
| [#971](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/971) | Self-contained guest loopback, interrupt-driven receive, dual-slot isolation | Completed in [#1119](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/pull/1119) |
| [#972](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/972) | Opt-in ProLine 3.0 acceptance tests | Completed in [#1130](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/pull/1130) |
| [#1085](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1085) | Interrupt delivery through `SignalLine.IRQ` | Completed in [#1101](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/pull/1101) |
| [#1086](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1086) | DIP switches, jumper, cables, firmware modes | Completed in [#1097](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/pull/1097) |
| [#1087](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1087) | Baud pacing and buffering | Completed in [#1099](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/pull/1099) |
| [#1088](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1088) | `ISerialTransport` host-service seam, `null`, `local-ready`, `loopback` | Completed in [#1098](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/pull/1098) |
| [#1089](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1089) | Modem-side line-state policies | Completed in [#1100](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/pull/1100) |
| [#1090](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1090) | TCP client and Hayes modem | Completed in [#1107](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/pull/1107) |
| [#1091](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1091) | Host serial and PTY bridge | Completed in [#1110](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/pull/1110) |
| [#1092](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1092) | Serial debug commands | Completed in [#1109](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/pull/1109) |
| [#1093](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1093) | Profile schema and configuration guide | Completed in [#1103](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/pull/1103) |
| [#1106](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1106) | Telnet `TRANSMIT-BINARY` | Completed in [#1108](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/pull/1108) |
| [#1113](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1113) | Single machine-thread owner for card and ACIA | Completed in [#1115](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/pull/1115) |
| [#1114](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1114) | Shared transport code and deterministic serial tests | Completed in [#1116](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/pull/1116) |
| [#1118](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1118) | Interrupt latching and receive backpressure ordering | Completed in [#1133](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/pull/1133) |
| [#1120](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1120) | Language Card `$C011` and `$C012` status reads | Completed in [#1123](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/pull/1123) |
| [#1121](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1121) | `honorRts` armed by the first RTS assertion | Completed in [#1124](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/pull/1124) |
| [#1122](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1122) | Hayes commands, baud-qualified `CONNECT`, escape sequence | Completed in [#1125](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/pull/1125) |
| [#1128](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1128) | Telnet CR LF delivered as CR | Completed in [#1129](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/pull/1129) |
| [#1131](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1131) | ProLine fixture support for slot sets | Completed in [#1132](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/pull/1132) |

Printing belongs to the separate printing epic [#1111](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1111):

| Story | Scope |
| --- | --- |
| [#1112](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1112) | Printing design and specification |
| [#1094](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1094) | `printer-sink` and `IPrinterSink` |
| [#1095](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1095) | Parallel printer card sharing `IPrinterSink` |

## Document history

| Version | Date | Changes |
| --- | --- | --- |
| 1.0 | 2026-12-27 | Normative PocketSerial design for #450 / #449 |
| 1.1 | 2026-12-27 | Cable wiring layer, ProLine 3.0 cable, SY6551 parity and independent RX clock, SW2-6 IRQ output gate, receive-shifter overrun, RTS FIFO pause, Hayes command-mode receive on `proline-ssc` |
| 1.2 | 2026-12-28 | Telnet `TRANSMIT-BINARY` offer and accept with RFC 1143 Q-method, CR-filter bypass while inbound binary is active, omitted `transport.mode` defaults to `telnet`, `stripNullAfterCr` default applies to `tcp-client` and `hayes` as well as `tcp-listener` |
| 1.3 | 2026-12-28 | §12 `serial status` names the concrete ACIA register state (control, command, status, baud/framing, line state) in place of the undefined “programmed shadows” phrase |
| 1.4 | 2026-12-29 | §9.4, §9.5, §11, and §12 describe the optional `host-serial` bridge: existing paths, `auto` PTY creation on Linux and macOS, `hostBaud`, line mapping, and status reporting |
| 1.5 | 2026-12-29 | §8.4, §8.5, §9.4, §9.5, and §14 arm `honorRts` flow control only after the guest first asserts RTS since power-on or hardware reset |
| 1.6 | 2026-12-30 | §9.4 adds Hayes `X`, `M`, `H1`, S-registers, `O`, baud-qualified `CONNECT`, `+++` escape, and online command mode for the stock `Std.Hayes.Modem` modemcap |
| 1.7 | 2026-12-30 | §10.3 defaults `stripLfAfterCr` on for `tcp-listener`, `tcp-client`, and `hayes` unless `mode` is `raw`, so telnet CR LF arrives at the guest as CR |
| 1.8 | 2026-12-30 | Updates §3, §6.4, §9.4, §11, §13, §15, §16, and §17 to describe the completed #449 implementation and links the remaining printing work to #1111 |
