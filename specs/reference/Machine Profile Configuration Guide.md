# Machine Profile Configuration Guide

## Document Information

| Field        | Value                                              |
|--------------|----------------------------------------------------|
| Version      | 1.4                                                |
| Date         | 2026-12-28                                         |
| Status       | Initial Draft                                      |
| Applies To   | Pocket2e (Apple IIe), including DrivePort and PocketSerial |

---

## 1. Overview

This document explains how to create a fully functional machine profile that configures all required components for an Apple IIe-compatible emulator, including video, character generation, Language Card, and the Extended 80-Column Card.

Machine profiles are JSON files that define the complete configuration of an emulated system, including:

- **CPU type and clock speed**
- **ROM images to load**
- **Physical memory allocations**
- **Memory region mappings**
- **Motherboard devices**
- **Slot cards**
- **Boot configuration**

---

## 2. Profile Structure

A machine profile is organized into the following major sections:

```json
{
    "$schema": "...",
    "name": "...",
    "displayName": "...",
    "description": "...",
    "cpu": { ... },
    "addressSpace": 16,
    "memory": {
        "rom-images": [ ... ],
        "physical": [ ... ],
        "regions": [ ... ]
    },
    "devices": {
        "motherboard": [ ... ],
        "slots": { ... }
    },
    "boot": { ... }
}
```

---

## 3. Section Reference

### 3.1 CPU Configuration

The `cpu` section defines the processor type and clock speed.

```json
"cpu": {
    "type": "65C02",
    "clockSpeed": 1020484
}
```

| Field | Description |
|-------|-------------|
| `type` | CPU type: `"6502"`, `"65C02"`, or `"65816"` |
| `clockSpeed` | Clock frequency in Hz (Apple IIe standard: 1,020,484 Hz ≈ 1.02 MHz) |

---

### 3.2 Memory: ROM Images

The `memory.rom-images` section declares ROM files that will be loaded and made available for use by physical memory regions and devices.

```json
"rom-images": [
    {
        "name": "boot-rom",
        "source": "embedded://BadMango.Emulator.Devices/BadMango.Emulator.Devices.Resources.boot.rom",
        "size": "0x0800",
        "required": true,
        "on_verification_fail": "stop"
    },
    {
        "name": "basic",
        "source": "library://roms/basic.rom",
        "size": "0x2800",
        "required": true,
        "on_verification_fail": "fallback"
    },
    {
        "name": "character-rom",
        "source": "embedded://BadMango.Emulator.Devices/BadMango.Emulator.Devices.Resources.pocket2-charset.rom",
        "size": "0x1000",
        "required": true,
        "on_verification_fail": "stop"
    }
]
```

| Field | Description |
|-------|-------------|
| `name` | Unique identifier for referencing this ROM elsewhere in the profile |
| `source` | ROM file location (see Source Types below) |
| `size` | Size of the ROM in hexadecimal bytes |
| `required` | Whether the emulator should fail if this ROM cannot be loaded |
| `on_verification_fail` | Action on checksum failure: `"stop"` or `"fallback"` |

#### Source Types

| Prefix | Description | Example |
|--------|-------------|---------|
| `embedded://` | Embedded resource in assembly | `embedded://BadMango.Emulator.Devices/...Resources.boot.rom` |
| `library://` | ROM library path | `library://roms/basic.rom` |
| `file://` | Local filesystem path | `file:///path/to/rom.bin` |
| `app://` | Application base path | `app://profiles/pocket2e-lite.json` |

---

### 3.3 Memory: Physical Allocations

The `memory.physical` section defines physical memory blocks that will be mapped into the address space.

```json
"physical": [
    {
        "name": "main-ram-48k",
        "size": "0xC000",
        "fill": "0x00"
    },
    {
        "name": "system-rom-12k",
        "size": "0x3000",
        "sources": [
            {
                "type": "rom-image",
                "name": "basic",
                "rom-image": "basic",
                "offset": "0x0000"
            },
            {
                "type": "rom-image",
                "name": "boot-rom",
                "rom-image": "boot-rom",
                "offset": "0x2800"
            }
        ]
    }
]
```

| Field | Description |
|-------|-------------|
| `name` | Unique identifier for this physical memory block |
| `size` | Size of the allocation in hexadecimal bytes |
| `fill` | Initial fill value for RAM (optional, default `0x00`) |
| `sources` | Array of ROM images to load into this block (for ROM regions) |

#### Source Entry Fields

| Field | Description |
|-------|-------------|
| `type` | Always `"rom-image"` |
| `name` | Descriptive name |
| `rom-image` | Name of the ROM image from `rom-images` section |
| `offset` | Byte offset within the physical block to load the ROM |

---

### 3.4 Memory: Regions

The `memory.regions` section maps physical memory to the CPU's address space.

```json
"regions": [
    {
        "name": "main-ram",
        "type": "ram",
        "start": "0x0000",
        "size": "0xC000",
        "permissions": "rwx",
        "source": "main-ram-48k",
        "source-offset": "0x0000"
    },
    {
        "name": "io-region",
        "type": "composite",
        "start": "0xC000",
        "size": "0x1000",
        "handler": "composite-io"
    },
    {
        "name": "system-rom",
        "type": "rom",
        "start": "0xD000",
        "size": "0x3000",
        "permissions": "rx",
        "source": "system-rom-12k",
        "source-offset": "0x0000"
    }
]
```

| Field | Description |
|-------|-------------|
| `name` | Unique identifier for this region |
| `type` | Region type: `"ram"`, `"rom"`, or `"composite"` |
| `start` | Starting address in CPU address space |
| `size` | Size of the region |
| `permissions` | Access permissions: `r` (read), `w` (write), `x` (execute) |
| `source` | Physical memory block name to map |
| `source-offset` | Offset within the physical block |
| `handler` | For composite regions, the I/O handler name |

#### Region Types

| Type | Description |
|------|-------------|
| `ram` | Read/write RAM region |
| `rom` | Read-only ROM region |
| `composite` | Special I/O region with multiple handlers (soft switches, slot I/O) |

---

### 3.5 Devices: Motherboard

The `devices.motherboard` section configures built-in devices that are always present on the motherboard.

```json
"motherboard": [
    { "type": "keyboard", "name": "Keyboard", "enabled": true },
    {
        "type": "video",
        "name": "Video Device",
        "enabled": true
    },
    {
        "type": "character",
        "name": "Character Generator",
        "enabled": true,
        "config": {
            "character-rom": "character-rom"
        }
    },
    {
        "type": "speaker",
        "name": "Speaker",
        "enabled": true
    },
    {
        "type": "languagecard",
        "name": "Language Card",
        "enabled": true
    },
    {
        "type": "extended80column",
        "name": "Extended 80-Column Card",
        "enabled": true,
        "config": {
            "expansion-rom": "80col-expansion-rom"
        }
    }
]
```

| Field | Description |
|-------|-------------|
| `type` | Device type identifier (see Device Types below) |
| `name` | Display name for the device |
| `id` | Optional alias for a disk controller this device exposes. Not the display name. Commands accept `<id>:<unit>`. An integer is reserved for a logical slot |
| `enabled` | Whether the device is active |
| `config` | Device-specific configuration options |

#### Device Types

| Type | Description |
|------|-------------|
| `keyboard` | Keyboard controller ($C000, $C010) |
| `video` | Video display controller |
| `character` | Character generator (ROM/RAM and ALTCHAR switch) |
| `speaker` | Speaker toggle ($C030) |
| `languagecard` | Language Card 16KB RAM ($C080-$C08F) |
| `extended80column` | Extended 80-Column Card with 64KB auxiliary RAM |
| `prodos-clock` | Slotless ProDOS 8 clock. Off unless listed. Answers `DATETIME` at `$BF06` when no clock card is installed |

#### Device Configuration: Character Generator

The `character` device requires a ROM image reference:

```json
{
    "type": "character",
    "name": "Character Generator",
    "enabled": true,
    "config": {
        "character-rom": "character-rom"
    }
}
```

| Config Field | Description |
|--------------|-------------|
| `character-rom` | Name of the ROM image containing character bitmaps (4KB) |

#### Device Configuration: Extended 80-Column Card

The `extended80column` device provides 64KB auxiliary RAM and 80-column text support:

```json
{
    "type": "extended80column",
    "name": "Extended 80-Column Card",
    "enabled": true,
    "config": {
        "expansion-rom": "80col-expansion-rom"
    }
}
```

| Config Field | Description |
|--------------|-------------|
| `expansion-rom` | (Optional) Name of the ROM image for expansion ROM at $C100-$CFFF |

The Extended 80-Column Card controls these soft switches:

| Address | Name | Function |
|---------|------|----------|
| $C000/$C001 | 80STORE | PAGE2 controls display memory bank selection |
| $C002/$C003 | RAMRD | Read from auxiliary RAM ($0200-$BFFF) |
| $C004/$C005 | RAMWRT | Write to auxiliary RAM ($0200-$BFFF) |
| $C006/$C007 | INTCXROM | Internal ROM at $C100-$CFFF |
| $C008/$C009 | ALTZP | Alternate zero page and stack |
| $C00A/$C00B | SLOTC3ROM | Slot 3 ROM control |
| $C00C/$C00D | 80COL | 80-column display mode |

#### Device Configuration: ProDOS Clock

`prodos-clock` is a motherboard device. It is absent unless the profile lists it. When guest-OS detection reports a ProDOS 8 session, and ProDOS left `RTS` (`$60`) at `$BF06` because it found no clock card, a call to `DATETIME` writes ProDOS `DATE`/`TIME` at `$BF90`–`$BF93`. The year byte is `year % 100`. A clock card stays in charge when ProDOS installs `JMP` (`$4C`) there.

The trap is installed only after a ProDOS session is detected, so the profile also turns on `guestOs.detect` or `guestOs.bootLog`. A cold start drops the trap until the next ProDOS session.

Time uses the same fields as a PocketWatch card. `timezoneOffset` null, the default, is the host's local time, including daylight saving time. A number, including zero, is UTC plus that many minutes and does not follow daylight saving time. `frozen` uses `frozenTime` and ignores the offset.

```json
{
    "type": "prodos-clock",
    "name": "ProDOS Clock",
    "enabled": true,
    "config": {
        "timeSource": "host",
        "timezoneOffset": null,
        "frozenTime": null
    }
}
```

| Config Field | Description |
|--------------|-------------|
| `timeSource` | `host` (default), `frozen`, or `ntp` (`ntp` uses the host clock) |
| `timezoneOffset` | Minutes from UTC. Null uses local time. A value, including 0, is a fixed UTC offset |
| `frozenTime` | ISO 8601 time used when `timeSource` is `frozen` |

```json
"guestOs": { "detect": true, "bootLog": true, "callLog": "off" }
```

`callLog` is `off` (the default), `mli`, `dos`, or `all`. `on` means `all`. `off` installs nothing and does not watch calls. Any other value installs the boot monitor when `bootLog` is false, because the call log reads that monitor's observe-only hooks. Recorded calls are Debug log lines, `os calls`, and the MCP tool `get_os_calls`.

---

### 3.6 Devices: Slots

The `devices.slots` section configures the peripheral slot system.

```json
"slots": {
    "io-region": "io-region",
    "enabled": true,
    "internalC3Rom": false,
    "internalCxRom": false,
    "defaultSet": "game",
    "cards": [
        {
            "slot": 6,
            "type": "disk-ii-compatible"
        }
    ],
    "sets": {
        "game": {
            "description": "Mockingboard setup",
            "cards": [
                { "slot": 4, "type": "mockingboard" }
            ]
        },
        "workstation": {
            "description": "Clock setup",
            "cards": [
                { "slot": 4, "type": "pocketwatch" }
            ]
        },
        "minimal": {
            "description": "No card in slot 4",
            "cards": [
                { "slot": 4, "type": null }
            ]
        }
    }
}
```

For backward compatibility, profiles may still provide only `cards` with no named sets.

```json
"slots": {
    "io-region": "io-region",
    "enabled": true,
    "internalC3Rom": false,
    "internalCxRom": false,
    "cards": [
        {
            "slot": 4,
            "type": "pocketwatch"
        }
    ]
}
```

| Field | Description |
|-------|-------------|
| `io-region` | Accepted by the schema and not applied. The composite region's `handler` selects the I/O page |
| `enabled` | Enable/disable slot system |
| `internalC3Rom` | Use internal ROM at $C300 instead of slot 3 card |
| `internalCxRom` | Use internal ROM at $C100-$CFFF instead of peripheral ROMs |
| `cards` | Base array of slot card configurations |
| `defaultSet` | (Optional) Name of the default set to apply when `sets` is configured. The match ignores case, and the active set keeps the profile's set-name casing. |
| `sets` | (Optional) Named slot-set overlays for runtime switching. Names that differ only by case are rejected. |

#### Slot Card Configuration

```json
{
    "slot": 4,
    "type": "pocketwatch",
    "config": { ... }
}
```

| Field | Description |
|-------|-------------|
| `slot` | Slot number (1-7). Guest software sees this as the logical slot |
| `type` | Card type identifier. `driveport` is documented below. It does not replace `disk-ii-compatible`, `smartport`, or `scsi`. `pocketserial` is the serial slot card; its keys are documented below |
| `id` | Optional alias for a disk controller this card exposes. Commands accept `<id>:<unit>` as well as `<slot>:<unit>`. A profile card registers its own `slot` plus its `id`; profiles have no syntax for extra logical slots. An integer is reserved for a logical slot |
| `preset` | Preset configuration name |
| `config` | Card-specific configuration |

#### Slot Set Card Override

When using named sets, set an entry's `type` to `null` to clear that slot in that set.

```json
{
    "slot": 4,
    "type": null
}
```

#### Storage Cards

Storage-card profiles use `config.drives[]` as the only drive list. The retired `drive1` and `drive2` keys are rejected. Card-level `config` is closed for the card types in this table and for `pocketserial`; unrelated card types remain open.

| Card type | Allowed `config` keys |
|-----------|-----------------------|
| `disk-ii-compatible` | `drives`, `rom` |
| `smartport` | `drives`, `timing`, `cyclesPerBlock` |
| `scsi` | `drives`, `timing`, `cyclesPerBlock` |
| `workstation` | `drives`, `timing`, `cyclesPerBlock` |
| `driveport` | `drives`, `rom`, `timing`, `cyclesPerBlock`, `maxUnits` |

Every unit needs a numeric `unit`. Disk II accepts units 1 and 2. SmartPort, SCSI, and workstation accept units 1 through 8. Units must be unique and do not have to be dense. The schema checks shape, range, and values; parsing and machine build additionally enforce uniqueness and other cross-unit constraints.

The supported block-card kind tokens are `floppy525`, `floppy35`, `harddisk`, `pocketdrive`, `ram`, and `network`. `scsi` rejects `network`; SmartPort and the schema-only workstation shape accept it. `backing` is `image` or `ram`. With an omitted `kind`, `backing: "ram"` infers `ram`, `removable: true` infers `floppy35`, and all other cases infer `harddisk`. An omitted `backing` is inferred as `ram` for an explicit `kind: "ram"` and as `image` otherwise. `writeProtect` opens image-backed media read-only. `saveImage` is the optional save path for a RAM-backed unit.

| Kind | Rules |
|------|-------|
| `floppy525` on a block card | Removable and image-backed. `removable: false` is rejected. Set `kind` explicitly for block-mode 5.25" media. When `blocks` is present it must be null or one of the 5.25" values in the `MediaFormats` table below |
| `floppy35` | Removable and image-backed. `removable: false` is rejected. When `blocks` is present it must be null or one of the 3.5" values in the `MediaFormats` table below |
| `harddisk` | Fixed by default and image-backed. `image` must be supplied by the end of machine build |
| `pocketdrive` | Removable hard-disk-style unit. `removable: false` is rejected. It is image-backed and uses the hard-disk size range (1 through 65535 blocks) |
| `ram` | RAM-backed. `saveImage` is optional, and `blocks` supplies the RAM volume size |
| `network` | Fixed block storage. Workstation uses this kind; it is also accepted at schema level for SmartPort |

`removable` defaults to true for `floppy35`, `floppy525`, and `pocketdrive`; it defaults to false for the other kinds. Removable media may be declared in the profile or mounted at runtime. A non-removable unit must be declared in the profile and must have media by the end of machine build.

For SmartPort, SCSI, and workstation, `timing` is `instant` (the default) or `approximate`. `cyclesPerBlock` is a positive integer and is accepted only with `timing: "approximate"`.

Disk II is the narrower shape. A drive's `kind`, when present, is `floppy525`; `backing`, when present, is `image`; and `removable`, when present, is true. Disk II drive items do not accept `blocks` or `saveImage`. The optional card-level `rom` names an entry in `memory.rom-images`.

Disk II in slot 6:

```json
{
    "slot": 6,
    "type": "disk-ii-compatible",
    "config": {
        "rom": "a2-enh-diskii-s6-rom",
        "drives": [
            { "unit": 1, "kind": "floppy525", "image": "library://disks/game.dsk" },
            { "unit": 2 }
        ]
    }
}
```

SmartPort with a hard disk, RAM volume, empty 3.5" bay, and explicit block-mode 5.25" unit:

```json
{
    "slot": 7,
    "type": "smartport",
    "config": {
        "timing": "approximate",
        "cyclesPerBlock": 4096,
        "drives": [
            { "unit": 1, "kind": "harddisk", "image": "library://disks/hd.po", "blocks": 65535 },
            { "unit": 2, "kind": "ram", "blocks": 2048, "saveImage": "library://disks/ram.po" },
            { "unit": 3, "kind": "floppy35" },
            { "unit": 4, "kind": "floppy525", "blocks": 280 }
        ]
    }
}
```

SCSI hard disk:

```json
{
    "slot": 7,
    "type": "scsi",
    "config": {
        "timing": "instant",
        "drives": [
            { "unit": 1, "kind": "harddisk", "image": "library://disks/scsi.po", "blocks": 8192 }
        ]
    }
}
```

The `workstation` card is not implemented yet, but the profile shape reserves a block-storage network unit:

```json
{
    "slot": 5,
    "type": "workstation",
    "config": {
        "drives": [
            { "unit": 1, "kind": "network", "image": "library://disks/server.po" }
        ]
    }
}
```

For floppy `blocks` values, use the existing `MediaFormats` table in the DrivePort subsection below. That table is shared by SmartPort, SCSI, workstation, and DrivePort.

#### PocketSerial

`pocketserial` is the project-native serial slot card implemented by `PocketSerialCard`. The normative contract is [`PocketSerial Serial Port Specification.md`](PocketSerial%20Serial%20Port%20Specification.md). Card-level `config` is closed: unknown keys are rejected. Omitted `config` uses the defaults below. Current checked-in Pocket2e profiles leave slot 2 empty so a serial card can be added later; those profiles are not changed here.

Default card in slot 2:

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
        "ringPulseMs": 250,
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

Omitted keys use those defaults: communications mode, interrupts on, RS-232C DCD, modem jumper, `straight-modem` cable, stub firmware, `local-ready`. That default is enough for a present card with stable carrier. Remote callers need an explicit transport. Compatibility prose may mention the Super Serial Card; profile `type` values and config keys stay `pocketserial`.

| Key | Default | Meaning |
|-----|---------|---------|
| `firmware` | `stub` | `stub`, `user-rom`, or `traps` |
| `rom` | omitted | User-supplied 256-byte slot ROM name or path. Required when `firmware` is `user-rom`. Third-party ROM bytes are never committed |
| `expansionRom` | omitted | Optional user-supplied 2048-byte expansion ROM name or path |
| `jumper` | `modem` | `modem` or `terminal`. `terminal` swaps TXD/RXD and the DTE/DCE control lines |
| `cable` | transport default | `straight-modem`, `proline-ssc`, or `null-modem`. Omitted selects the serial-port specification §6.5.5 default for the transport. Compatibility configurations that follow the ProLine Super Serial Card cable use `proline-ssc` |
| `externalBaud` | 9600 | Receive rate when RCS selects the external clock, and transmit rate when SBR is `0000` |
| `receiveBufferBytes` | 2048 | Card receive FIFO size |
| `linePolicy` | `transport-default` | `transport-default`, `hold-carrier`, `follow-session`, or `pulse-carrier` |
| `ringPulseMs` | 250 | Inbound ring pulse in milliseconds of emulated time |
| `dip.sw1.baud` | 9600 | Firmware default baud selected by SW1-1 through SW1-4. Accepted values are 50, 75, 109, 110, 134, 135, 150, 300, 600, 1200, 1800, 2400, 3600, 4800, 7200, 9600, and 19200 |
| `dip.sw1.mode` | `communications` | `communications`, `printer`, `sic-p8`, or `sic-p8a` |
| `dip.sw1.dcdSource` | `dcd` | `dcd` or `scts` |
| `dip.sw2.stopBits` | 1 | Firmware default stop-bit count, 1 or 2 |
| `dip.sw2.delayAfterCr` | false | Firmware delays after CR |
| `dip.sw2.lineWidth` | 80 | Firmware line width: 40, 72, 80, or 132 |
| `dip.sw2.lfAfterCr` | false | Firmware emits LF after CR |
| `dip.sw2.interrupts` | true | SW2-6 connects ACIA IRQ to the bus |
| `dip.sw2.sctsForDcd` | false | SW2-7 selects secondary CTS for `/DCD` |
| `loopback.crossLines` | true | Loopback crosses control lines as a null-modem |
| `transport.kind` | `local-ready` | `null`, `local-ready`, `loopback`, `tcp-listener`, `tcp-client`, `hayes`, `host-serial`, `printer-sink`. `printer-sink` is not implemented yet; it is planned under the printing epic [#1111](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1111) |
| `transport.bind` | `127.0.0.1` | TCP listener bind address |
| `transport.port` | 6502 | TCP listener or client port. Required for `tcp-listener` and `tcp-client` |
| `transport.host` | omitted | TCP client dial host. Required for `tcp-client` |
| `transport.mode` | `telnet` | `raw` or `telnet`. An omitted `transport.mode` defaults to `telnet` |
| `transport.stripNullAfterCr` | true for `tcp-listener`, `tcp-client`, and `hayes` unless `mode` is `raw` | Drop `$00` immediately after `$0D`, including across reads. Raw mode leaves the filter off unless the profile turns it on. Inbound `TRANSMIT-BINARY` bypasses the filter for that connection |
| `transport.stripLfAfterCr` | true for `tcp-listener`, `tcp-client`, and `hayes` unless `mode` is `raw` | Drop `$0A` immediately after `$0D`, including across reads. Raw mode leaves the filter off unless the profile turns it on. Inbound `TRANSMIT-BINARY` bypasses the filter for that connection |
| `transport.maxClients` | 1 | TCP listener client cap |
| `transport.dtrHangup` | true | Guest DTR drop hangs up a session |
| `transport.honorRts` | true | After the guest first asserts RTS since reset, an RTS drop pauses inbound data |
| `transport.listenPort` | 6502 | Hayes inbound listen port. Required for `hayes` |
| `transport.dialTargets` | omitted | Named Hayes dial targets. Each value is a `host:port` string |
| `transport.path` | omitted | Host serial device or PTY path. Required for `host-serial`. `auto` creates a PTY on Linux and macOS; Windows opens existing paths only |
| `transport.hostBaud` | omitted | Optional host baud that pins an existing serial device. Framing still follows the guest ACIA |

`PocketSerialCard.FromProfileConfig` accepts every schema-valid config. A null, non-object, or unreadable config keeps the defaults. An invalid value logs a warning and falls back to the matching default.

TCP listener in slot 2, with the cable used by ProLine / NoModem:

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

Hayes modem in slot 2:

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

#### DrivePort

`driveport` (no dash) is a slot-card type of its own. It does not replace `disk-ii-compatible` (`DiskIIController`), `smartport` (`SmartPortCard`), `scsi`, the workstation card, or the Back Pocket block cards. A machine may install DrivePort beside any of those.

The shared storage rules and examples are documented above. This section covers DrivePort-specific units, numbering, modes, and firmware. The floppy sizes below are the shared `MediaFormats` names.

`config.drives[]` is the only drive list. `drive1` and `drive2` are rejected. Units are profile ids from 1 through `config.maxUnits` and must be unique. `maxUnits` is an integer from 1 through 127 and defaults to 8. Omitting it therefore preserves the 1-through-8 DrivePort limit; setting it to 127 allows profile ids through 127. Units do not have to be dense, and `floppy525` may sit anywhere in the list. Kinds are `floppy35`, `harddisk`, `pocketdrive`, `ram`, and at most two `floppy525` units of any mode. `network` is rejected. An omitted kind is inferred: `backing` `ram` becomes `ram`, a removable unit becomes `floppy35`, and anything else becomes `harddisk`.

```json
{
    "slot": 5,
    "type": "driveport",
    "id": "driveport",
    "config": {
        "maxUnits": 127,
        "timing": "instant",
        "drives": [
            { "unit": 4, "kind": "floppy525", "mode": "auto" },
            { "unit": 1, "kind": "harddisk", "image": "volume.po", "blocks": 8192 },
            { "unit": 3, "kind": "floppy35" },
            { "unit": 2, "kind": "ram", "backing": "ram", "blocks": 1600 },
            { "unit": 8, "kind": "floppy525", "mode": "nibble" }
        ]
    }
}
```

`id` is the profile alias. `disk insert driveport:4` and `disk insert 5:4` are the same profile unit. The number after the colon is that profile id, not a SmartPort number. An all-digit `id` is reserved for a logical slot, and the alias cannot contain a colon or whitespace. On this card the logical slot is the slot guest software sees. The registry can hold a controller on zero or more logical slots, but a profile card registers its own `slot` plus its `id`. Profiles have no syntax for extra logical slots. A PCIe-style `bus:device.function` address is not accepted.

| Field | Rule |
|-------|------|
| `floppy525` | Always removable and `backing` `image`. `image` omitted or null leaves the bay empty. `removable` false, `backing` `ram`, a `saveImage` path, and a non-null `blocks` are rejected |
| `floppy35` | Removable SmartPort block device. Not 800K-only. `blocks`, when set, must be a 3.5" size from the list below. An omitted image leaves the bay empty |
| `harddisk` | Fixed by default. An image is required. Block count is 1 through 65535 and is not on the floppy lists |
| `pocketdrive` | Removable hard-disk-style unit. `removable` false is rejected. `image` omitted or null leaves the bay empty. Block count is 1 through 65535 and is not on the floppy lists |
| `ram` | Requires `backing` `ram` and is not removable. Block count is 1 through 65535. `saveImage` is the optional save path |
| `mode` | `floppy525` only. `auto` (the default), `nibble`, `sector`, or `block`. Any other kind that sets `mode` is rejected |
| `writeProtect` | Opens the image read-only. Default false |
| `timing` | `instant` (the default) or `approximate` |
| `cyclesPerBlock` | Positive integer, default 4096, and only with `timing` `approximate` |
| `maxUnits` | Highest accepted profile unit id, 1 through 127. Default 8. This key is supported only by DrivePort |
| `rom` | Optional `memory.rom-images` name of a user-supplied 256-byte Disk II P5A image. Omitted or empty keeps the clean-room firmware |

`floppy35` and block-mounted `floppy525` share the `MediaFormats` sizes with `SmartPortCard` (`BlockDriveMediaSizes`). Block size is 512 bytes.

For `pocketdrive`, create a ProDOS block image with `disk create` and mount it with `disk insert`. Use either `--size 1M..32M` or an explicit block count in `1..65535`; no `--kind pocketdrive` option is required.

| Kind | Allowed sizes |
|------|----------------|
| `floppy35` | 800 blocks (400K), 1440 (720K), 1600 (800K), 2880 (1.44MB) |
| `floppy525` block image | 280 (Apple 140K), 288 (Apple 147K), 320 (PC 160K), 360 (PC 180K), 640 (PC 320K), 720 (PC 360K), 1440 (PC 720K), 2400 (PC 1.2MB) |

Apple 160K is the 40-track, 16-sector, 6-and-2 disk: 40 tracks, 163,840 bytes, 320 blocks. It is registered next to PC 160K, which is the same length and the same 320 blocks, so the list shows one 320-block line and names it PC 160K. `auto` still tells them apart. Apple 160K (and Apple 140K and Apple 147K) is 6-and-2 GCR with 16 sectors of 256 bytes, so it takes the nibble path, including the 40-track image. PC 160K is MFM and takes the block path. A 320-block count alone is ambiguous and is not given a single format name. PC 720K on the 5.25" list is the 3.5" 720K format; the list allows that block count on a `floppy525` block image too.

`mode` chooses the path for one `floppy525` profile unit:

| Mode | What it does |
|------|----------------|
| `nibble` | The IWM holds the track image. SmartPort does not see the unit. Scan boot reads track 0, sector 0 when the geometry is 16 sectors of 256 bytes, which includes 35-track Apple 140K, 36-track Apple 147K, and 40-track Apple 160K |
| `block` | SmartPort holds the block image and the IWM bay is empty. Scan boot reads block 0. The profile must have reserved a SmartPort number (`block` or `auto`) |
| `sector` | Nibble-side DOS 3.3 sector-mode offering. It requires an Apple 140K/147K/160K 16-sector 256-byte 6-and-2 image and keeps the track image on IWM. Explicit `sector` accepts both DOS-order and ProDOS-order variants |
| `auto` | Resolved when the image is mounted. DOS-order Apple 140K/147K/160K offers `sector` (active path still nibble-side until recognition arms). ProDOS-order variants of those formats resolve to `block`. Track-only media resolves to `nibble`. Other known 5.25" block media resolve to `block`. An empty `auto` bay stays on the SmartPort side until nibble-side media is inserted. An unknown format, a format that is not 5.25", or a block resolution with no block view is rejected |

A profile `nibble` or `sector` unit does not reserve a SmartPort number. `disk mode` cannot create one: switching that unit to `block` fails and leaves the unit on the nibble-side path. `block` and `auto` reserve a SmartPort number for the life of the machine. Reset does not move it, and the profile kind cannot later change between `floppy525` and any other kind, or between `nibble`/`sector` and `block`/`auto`. `disk mode <slot|alias>:<unit> <nibble|sector|block|auto> [--force]` changes routing of the mounted image and keeps a number that was already reserved. `auto` at runtime resolves again from the mounted `MediaFormat` and geometry sector order. `disk-mode` and `diskmode` are the same command.

`disk insert`, `disk eject`, and `disk mode` on a DrivePort `floppy525` unit take the smart-drive busy lock. A nibble unit is busy while the motor is on or the current track has unsaved writes. A block unit is busy while a SmartPort command is in flight or block writes are unflushed. The command is rejected and names the reason. `--force` flushes first and then continues. A failed flush rejects the command and leaves the image mounted. `disk force-eject` is the forced eject. `--force` does not make a hard disk removable.

DrivePort's configured SmartPort units above 8 remain reachable through SmartPort calls. ProDOS 8 `DEVLST` can hold at most 14 total devices. On a machine with `/RAM` (the normal 128K case), `/RAM` takes one entry, so, with no other block devices installed, ProDOS lists at most 13 DrivePort units. A machine without `/RAM` (for example, one with less than 128K) can list one additional DrivePort unit, and each block device in another slot takes one entry away from DrivePort. Any remaining DrivePort units stay reachable through SmartPort.

For the example above the SmartPort numbers, assigned once and then fixed, are:

| Profile unit | Kind and mode | SmartPort number |
|--------------|---------------|------------------|
| 1 | `harddisk` | 1 |
| 2 | `ram` | 3 |
| 3 | `floppy35` | 2 |
| 4 | `floppy525` `auto` | 4 |
| 8 | `floppy525` `nibble` | none |

Non-`floppy525` units are numbered in `drives[]` order, starting at 1. In the example that is the hard disk, then the 3.5" unit, then RAM. `floppy525` units whose profile mode is `block` or `auto` are appended after those, still in `drives[]` order, so unit 4 is SmartPort 4. The table is sorted by profile id so it can be read next to `disk drives`. `disk drives` lists rows by profile id in numeric order (1, then 2, then 3, then 4, then 8). A row prints `smartport-unit=` when that profile unit has a SmartPort mapping. That includes non-`floppy525` units and `floppy525` units whose profile mode is `block` or `auto`, even when a runtime `auto` resolution is currently nibble. A profile `nibble` unit keeps omitting `smartport-unit=`. SmartPort `STATUS` and DIB use the SmartPort number. Unit 0 `STATUS` returns the 8-byte host status list, and a successful `STATUS` or `READ` returns the transferred byte count in X and Y. The bytes and the X/Y table are [DISK-EMULATION-PRD.md](../../DISK-EMULATION-PRD.md) §13.5. On DrivePort that unit number is the SmartPort number, so a `nibble` bay is not part of the unit-0 count.

Scan-initiated boot on this card tries inserted 5.25" units, then 3.5", then hard disk and other fixed units. Within a class the order is `drives[]` order. Empty units are skipped. If a `boot.bootOrder` entry names one profile unit and that unit is empty or cannot boot, that targeted scan gives up without trying another unit. `PR#n`, `IN#n`, and a direct `JMP $Cn00` now run the same per-slot plan, including configured `bootOrder` entries for that slot; a one-shot `bootscan override` remains scan-only. If nothing on the card boots, scan returns with `JMP $FABA`, while the direct entry reboots the machine through the full boot order. A second direct-entry failure within five emulated seconds does not reboot again: the card restores the screen and keyboard, beeps, prints `NO BOOT VOLUME FOUND`, and returns to the BASIC prompt (warm start).

The shipped slot firmware is the clean-room C# image. `config.rom` may name a user-supplied 256-byte Disk II P5A image from `memory.rom-images`. That image replaces the whole slot page, so the card presents as a plain Disk II: the ProDOS and SmartPort entries are gone, and block units are not reachable from guest software. While it is loaded, the scan trap does not handle `$Cn10`, so the clean-room `JMP $FABA` give-up does not run. Profile modes `block` and `sector` are rejected while that override is set. `auto` mounts nibble-capable media, including 40-track Apple 160K, as nibble, and rejects block-only media. The bytes must be supplied by the user. This repository does not ship a P5A ROM.

IIgs and IIc host binding, and an IWM async handshake, are later. A PCIe-style address is the same kind of later note: it is not a form the commands accept today.

Named slot sets use the same `driveport` shape. `"type": null` still clears the slot in that set.

---

### 3.7 Boot Configuration

The `boot` section controls startup behavior.

```json
"boot": {
    "autoStart": false,
    "skipEmptyDrives": true,
    "removableMediaPrecedence": false,
    "bootOrder": ["6", "5:1", "7"],
    "autoVideoWindowOpen": true,
    "powerOnMemory": {
        "pattern": "apple-iie",
        "seed": 12345
    }
}
```

| Field | Description |
|-------|-------------|
| `autoStart` | Start emulation automatically when profile loads (default: `false`; omitted means stay powered off) |
| `skipEmptyDrives` | Skip empty scan-initiated boot targets. This is the only thing the flag does. Default `true`, including when `boot` is omitted |
| `removableMediaPrecedence` | When `true`, inserted removable media boot before fixed disks machine-wide: 5.25", then 3.5", then hard disk, RAM, and network, regardless of slot. Within a class the higher slot is first. When `false` (the default), the scan keeps slot order 7 down to 1 |
| `bootOrder` | Optional list of `<slot>` or `<slot>:<unit>` targets. Replaces both slot order and `removableMediaPrecedence`. Empty entries are skipped only when `skipEmptyDrives` is true. After the list is exhausted, remaining slots are scanned with the other two settings. A unit-specific entry consumes the slot-level retry; later units remain eligible |
| `autoVideoWindowOpen` | Open the video display window automatically |
| `startupSlot` | Accepted by the schema and not applied. Guest ROM autostart owns the boot slot |
| `powerOnMemory.pattern` | Power-on RAM pattern: `zero`, `apple-iie`, `alternating-00-ff`, or `random` |
| `powerOnMemory.seed` | (Optional) Deterministic seed; omitted uses a host-clock seed for each power-on |

The three scan settings are independent. Defaults behave like real hardware except that empty drives are skipped. `skipEmptyDrives: false` with the other two left off leaves the monitor ROM's own slot scan in place, so an empty Disk II hangs in `$Cn00` when it is the highest match. Disk II autostart boots drive 1, so `6:2` is rejected. SmartPort, SCSI, and workstation cards accept configured block units 1 through 8. DrivePort accepts a configured profile unit. Direct `PR#n`, `IN#n`, and `JMP $Cn00` entries use the same per-slot order as scan, including configured `bootOrder` entries that name the slot. A one-shot debugger override is excluded. When nothing on a direct entry boots, the card reboots the machine through the full boot order. A second such failure within five emulated seconds restores the screen and keyboard, beeps, prints `NO BOOT VOLUME FOUND`, and returns to the BASIC prompt (warm start) instead of rebooting again. The `bootscan` debugger command shows the effective order and can set a one-shot override for the next scan.

---

## 4. Complete Example: Pocket2e with Extended 80-Column Card

This example shows a complete profile based on `pocket2e-lite.json` with the Extended 80-Column Card configured for 80-column text and 128KB total RAM.

```json
{
    "$schema": "https://bad-mango-solutions.github.io/schemas/machine-profile.schema.json",
    "name": "pocket2e-80col",
    "displayName": "Pocket2e with 80-Column Card",
    "description": "Pocket2e system with Extended 80-Column Card providing 64KB auxiliary RAM, 80-column text display, double hi-res graphics, and full peripheral emulation.",

    "cpu": {
        "type": "65C02",
        "clockSpeed": 1020484
    },

    "addressSpace": 16,

    "memory": {
        "rom-images": [
            {
                "name": "boot-rom",
                "source": "embedded://BadMango.Emulator.Devices/BadMango.Emulator.Devices.Resources.boot.rom",
                "size": "0x0800",
                "required": true,
                "on_verification_fail": "stop"
            },
            {
                "name": "basic",
                "source": "library://roms/basic.rom",
                "size": "0x2800",
                "required": true,
                "on_verification_fail": "fallback"
            },
            {
                "name": "character-rom",
                "source": "embedded://BadMango.Emulator.Devices/BadMango.Emulator.Devices.Resources.pocket2-charset.rom",
                "size": "0x1000",
                "required": true,
                "on_verification_fail": "stop"
            },
            {
                "name": "80col-expansion-rom",
                "source": "library://roms/80col-expansion.rom",
                "size": "0x0F00",
                "required": false,
                "on_verification_fail": "fallback"
            }
        ],
        "physical": [
            {
                "name": "main-ram-48k",
                "size": "0xC000",
                "fill": "0x00"
            },
            {
                "name": "system-rom-12k",
                "size": "0x3000",
                "sources": [
                    {
                        "type": "rom-image",
                        "name": "basic",
                        "rom-image": "basic",
                        "offset": "0x0000"
                    },
                    {
                        "type": "rom-image",
                        "name": "boot-rom",
                        "rom-image": "boot-rom",
                        "offset": "0x2800"
                    }
                ]
            }
        ],
        "regions": [
            {
                "name": "main-ram",
                "type": "ram",
                "start": "0x0000",
                "size": "0xC000",
                "permissions": "rwx",
                "source": "main-ram-48k",
                "source-offset": "0x0000"
            },
            {
                "name": "io-region",
                "type": "composite",
                "start": "0xC000",
                "size": "0x1000",
                "handler": "composite-io"
            },
            {
                "name": "system-rom",
                "type": "rom",
                "start": "0xD000",
                "size": "0x3000",
                "permissions": "rx",
                "source": "system-rom-12k",
                "source-offset": "0x0000"
            }
        ]
    },

    "devices": {
        "motherboard": [
            {
                "type": "keyboard",
                "name": "Keyboard",
                "enabled": true
            },
            {
                "type": "video",
                "name": "Video Device",
                "enabled": true
            },
            {
                "type": "character",
                "name": "Character Generator",
                "enabled": true,
                "config": {
                    "character-rom": "character-rom"
                }
            },
            {
                "type": "speaker",
                "name": "Speaker",
                "enabled": true
            },
            {
                "type": "languagecard",
                "name": "Language Card",
                "enabled": true
            },
            {
                "type": "extended80column",
                "name": "Extended 80-Column Card",
                "enabled": true,
                "config": {
                    "expansion-rom": "80col-expansion-rom"
                }
            }
        ],
        "slots": {
            "io-region": "io-region",
            "enabled": true,
            "internalC3Rom": false,
            "internalCxRom": false,
            "cards": [
                {
                    "slot": 4,
                    "type": "pocketwatch"
                }
            ]
        }
    },

    "boot": {
        "autoStart": false,
        "skipEmptyDrives": true,
        "autoVideoWindowOpen": true
    }
}
```

---

## 5. Extended 80-Column Card Memory Model

When the Extended 80-Column Card is enabled, the system has access to 128KB of RAM:

### 5.1 Memory Banks

| Bank | Size | Address Range | Purpose |
|------|------|---------------|---------|
| Main | 64KB | $0000-$FFFF | Primary RAM, ROM, I/O |
| Auxiliary | 64KB | $0000-$BFFF | Secondary RAM for 80-col, double hi-res |

### 5.2 Bank Switching

The Extended 80-Column Card creates memory layers that overlay main memory:

| Layer | Address | Soft Switch | Purpose |
|-------|---------|-------------|---------|
| AUX_ZP | $0000-$01FF | ALTZP | Alternate zero page and stack |
| AUX_RAM | $0200-$BFFF | RAMRD/RAMWRT | General auxiliary RAM |
| AUX_TEXT | $0400-$07FF | 80STORE+PAGE2 | 80-column text page |
| AUX_HIRES1 | $2000-$3FFF | 80STORE+PAGE2+HIRES | Double hi-res page 1 |
| INT_CXROM | $C100-$CFFF | INTCXROM | Internal expansion ROM |

### 5.3 80-Column Text Memory Interleaving

In 80-column mode, text characters are interleaved between main and auxiliary memory:

| Column Position | Memory Bank | Address Range |
|-----------------|-------------|---------------|
| Even (0, 2, 4...) | Auxiliary | $0400-$07FF |
| Odd (1, 3, 5...) | Main | $0400-$07FF |

This allows 80 characters per line using the standard 40-column memory layout in each bank.

---

## 6. References

- [Apple II 80-Column Card Specification](../video/Apple%20II%2080-Column%20Card%20Specification.md)
- [Apple II Soft Switches Reference](Apple%20II%20Soft%20Switches%20Reference.md)
- [Apple II Language Card Technical Reference](Apple%20II%20Language%20Card%20Technical%20Reference%20and%20Memory%20Mapping%20Analysis.md)
- [DISK-EMULATION-PRD.md](../../DISK-EMULATION-PRD.md) §13.5 for SmartPort unit-0 status and the STATUS / READ transferred-byte count
- [`schemas/machine-profile.schema.json`](../../schemas/machine-profile.schema.json)
- [PocketSerial Serial Port Specification](PocketSerial%20Serial%20Port%20Specification.md)
- [Apple II Serial Communications Specification](Apple%20II%20Serial%20Communications%20Specification.md) (superseded)
