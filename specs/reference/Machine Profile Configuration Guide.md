# Machine Profile Configuration Guide

## Document Information

| Field        | Value                                              |
|--------------|----------------------------------------------------|
| Version      | 1.0                                                |
| Date         | 2026-01-14                                         |
| Status       | Initial Draft                                      |
| Applies To   | Pocket2e (Apple IIe)                               |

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
| `type` | Card type identifier |
| `id` | Optional alias for a disk controller this card exposes. Commands accept `<id>:<unit>` as well as `<slot>:<unit>`. An integer is reserved for a logical slot |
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

The three scan settings are independent. Defaults behave like real hardware except that empty drives are skipped. `skipEmptyDrives: false` with the other two left off leaves the monitor ROM's own slot scan in place, so an empty Disk II hangs in `$Cn00` when it is the highest match. Disk II autostart boots drive 1, so `6:2` is rejected. SmartPort, SCSI, and workstation cards accept configured block units 1 through 8. `PR#n`, `IN#n`, and a direct `JMP $Cn00` still enter an empty card. The `bootscan` debugger command shows the effective order and can set a one-shot override for the next scan.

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
