# Architecture Index

This index is the entry point for architecture docs in this repository.

GitHub project [Bad-Mango-Solutions/back-pocket-emulator#3](https://github.com/orgs/Bad-Mango-Solutions/projects/3) is the living roadmap.

Target assembly/module layout comes from [#478](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/478) and [`specs/Solution Consolidation Design.md`](specs/Solution%20Consolidation%20Design.md). Architecture page coverage/status comes from [#536](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/536) and [`specs/Architecture Docs Restructure Proposal.md`](specs/Architecture%20Docs%20Restructure%20Proposal.md).

## Current-location convention (for pending #477 moves)

Use this note beside any target-location pointer that has not moved yet:

> **Current location (until #NNN):** `<existing path or project>`; target: `<surviving project/path>` (namespace unchanged).

## System picture

The emulator is split into CPU/bus core logic, devices/storage/rendering/systems, two hosts (`bpui`, `emudbg`), one MCP host (`emudbg-mcp`), and the always-headless process host (`emuhost`).

`bpui` remains a host shell and does not reference the machine. `emudbg-mcp` keeps only `Debug.Infrastructure` as a direct project reference.

## Source assembly map

The table and graph match the `src/` projects and `.csproj` references on `main`. The #478 consolidation is the layout those projects now follow.

```mermaid
graph TD
  Core[BadMango.Emulator.Core]
  Devices[BadMango.Emulator.Devices]
  Storage[BadMango.Emulator.Storage]
  Rendering[BadMango.Emulator.Rendering]
  RendAv[BadMango.Emulator.Rendering.Avalonia]
  Systems[BadMango.Emulator.Systems]
  UI[BadMango.Emulator.UI]
  TextEd[BadMango.Emulator.TextEditor]
  DbgInfra[BadMango.Emulator.Debug.Infrastructure]
  DbgUI[BadMango.Emulator.Debug.UI]
  Debug[BadMango.Emulator.Debug]
  Mcp[BadMango.Emulator.Debug.Mcp]
  HostApi[BadMango.Emulator.Host.Contracts]
  Host[BadMango.Emulator.Host]
  HostServer[BadMango.Emulator.Host.Server]

  Core --> Storage
  Devices --> Core
  Devices --> Storage
  Rendering --> Core
  Rendering --> Devices
  RendAv --> Rendering
  Systems --> Core
  Systems --> Devices
  Systems --> Rendering
  UI --> Core
  DbgInfra --> Core
  DbgInfra --> Devices
  DbgInfra --> Rendering
  DbgInfra --> Storage
  DbgInfra --> Systems
  DbgUI --> Core
  DbgUI --> DbgInfra
  DbgUI --> Devices
  DbgUI --> Rendering
  DbgUI --> RendAv
  DbgUI --> TextEd
  Debug --> Core
  Debug --> DbgInfra
  Debug --> DbgUI
  Mcp --> DbgInfra
  Host --> HostApi
  Host --> Core
  Host --> Systems
  Host --> DbgInfra
  HostServer --> Core
  HostServer --> Systems
```

| Assembly | Role | Direct project references |
| --- | --- | --- |
| `BadMango.Emulator.Core` | CPU + bus + emulation core | `BadMango.Emulator.Storage` |
| `BadMango.Emulator.Devices` | machine devices / slot devices; video layers 1–2 (scanner, outputs, signals) | `BadMango.Emulator.Core`, `BadMango.Emulator.Storage` |
| `BadMango.Emulator.Storage` | disk/file-system/media support | none |
| `BadMango.Emulator.Rendering` | frame providers, Display Surfaces, and presenters; no Avalonia reference | `BadMango.Emulator.Core`, `BadMango.Emulator.Devices` |
| `BadMango.Emulator.Rendering.Avalonia` | Avalonia bitmap presenters | `BadMango.Emulator.Rendering` |
| `BadMango.Emulator.Systems` | machine/profile composition helpers | `BadMango.Emulator.Core`, `BadMango.Emulator.Devices`, `BadMango.Emulator.Rendering` |
| `BadMango.Emulator.UI` (`bpui`) | UI host shell (absorbs Configuration/Infrastructure/UI.Abstractions) | `BadMango.Emulator.Core` |
| `BadMango.Emulator.TextEditor` | reusable Avalonia text editor | none |
| `BadMango.Emulator.Debug.Infrastructure` | debugger contracts + command/session infrastructure (absorbs Debug.Abstractions) | `BadMango.Emulator.Core`, `BadMango.Emulator.Devices`, `BadMango.Emulator.Rendering`, `BadMango.Emulator.Storage`, `BadMango.Emulator.Systems` |
| `BadMango.Emulator.Debug.UI` | debugger windows/editor surface (absorbs TextEditor) | `BadMango.Emulator.Core`, `BadMango.Emulator.Debug.Infrastructure`, `BadMango.Emulator.Devices`, `BadMango.Emulator.Rendering`, `BadMango.Emulator.Rendering.Avalonia`, `BadMango.Emulator.TextEditor` |
| `BadMango.Emulator.Debug` (`emudbg`) | debug console executable host | `BadMango.Emulator.Core`, `BadMango.Emulator.Debug.Infrastructure`, `BadMango.Emulator.Debug.UI` |
| `BadMango.Emulator.Debug.Mcp` (`emudbg-mcp`) | MCP stdio host | `BadMango.Emulator.Debug.Infrastructure` only |
| `BadMango.Emulator.Host.Contracts` | Host API leaf (control, presentation, input). Added by #734. Not a #478 fold target. The stub loopback is test support. | none |
| `BadMango.Emulator.Host` | Real in-process host transport that binds Host.Contracts to live machines. | `BadMango.Emulator.Host.Contracts`, `BadMango.Emulator.Core`, `BadMango.Emulator.Systems`, `BadMango.Emulator.Debug.Infrastructure` |
| `BadMango.Emulator.Host.Server` (`emuhost`) | Always-headless emulator host executable. Process shell and composition root; no UI, Avalonia, or host-audio packages. | `BadMango.Emulator.Core`, `BadMango.Emulator.Systems` |

> **Current location (until #561):** `src/BadMango.Emulator.TextEditor`; target: `src/BadMango.Emulator.Debug.UI` (namespace `BadMango.Emulator.TextEditor` unchanged).

### Extension seams (#473)

- CPU seam: CPU implementation boundary (`65C02` now; `65816`/`65832` companions documented separately).
- Bus-device / slot-card seam: device registration and page-target routing boundary.
- Firmware/trap seam: expansion-ROM and trap registration boundary.
- Display/audio-sink seam: rendering output and speaker/audio output boundaries. The video pipeline is specified in [`VIDEO-PIPELINE-PRD.md`](VIDEO-PIPELINE-PRD.md); mode references live under [`specs/video/`](specs/video/). GPU CRT display shaders on the CRT Display Surface are specified in [`specs/video/GPU CRT Display Shaders Specification.md`](specs/video/GPU%20CRT%20Display%20Shaders%20Specification.md).
- Debugger-extension seam: shared debug session/command extension boundary.

Versioned module host support is **not** claimed as implemented yet.

## Where to look

| Task | Target location | Current location |
| --- | --- | --- |
| Add a new opcode | `src/BadMango.Emulator.Core/Cpu/` | `src/BadMango.Emulator.Core/Cpu/` |
| Add a new device | `src/BadMango.Emulator.Devices/` | `src/BadMango.Emulator.Devices/` |
| Serial port (PocketSerial, 6551, transports) | [`specs/reference/PocketSerial Serial Port Specification.md`](specs/reference/PocketSerial%20Serial%20Port%20Specification.md) | [`src/BadMango.Emulator.Devices/PocketSerialCard.cs`](src/BadMango.Emulator.Devices/PocketSerialCard.cs), [`Acia6551.cs`](src/BadMango.Emulator.Devices/Acia6551.cs), and [`SerialTransportFactory.cs`](src/BadMango.Emulator.Devices/SerialTransportFactory.cs). The older [`Apple II Serial Communications Specification.md`](specs/reference/Apple%20II%20Serial%20Communications%20Specification.md) is superseded |
| Bus faults (`FaultKind`, fault registers, `ABORT`) | `src/BadMango.Emulator.Core/` + `specs/Bus Fast Path and Fault Registers Specification.md` | `src/BadMango.Emulator.Core/` + `specs/Bus Fast Path and Fault Registers Specification.md` |
| Soft switches / I/O page behavior | `src/BadMango.Emulator.Devices/` with machine wiring in `src/BadMango.Emulator.Systems/` | `src/BadMango.Emulator.Devices/` with machine wiring in `src/BadMango.Emulator.Systems/` |
| Host API (control, presentation, input) | `src/BadMango.Emulator.Host.Contracts/` and [`specs/architecture/host-api.md`](specs/architecture/host-api.md) | `src/BadMango.Emulator.Host.Contracts/` and [`specs/architecture/host-api.md`](specs/architecture/host-api.md) |
| Video pipeline | [`VIDEO-PIPELINE-PRD.md`](VIDEO-PIPELINE-PRD.md), [`specs/video/`](specs/video/), [`specs/video/GPU CRT Display Shaders Specification.md`](specs/video/GPU%20CRT%20Display%20Shaders%20Specification.md), and [`specs/video/Streamable Video Signals and Frames Specification.md`](specs/video/Streamable%20Video%20Signals%20and%20Frames%20Specification.md) | `Devices` layers 1–2, `Rendering` frame providers and Display Surfaces, `Rendering.Avalonia` and `Debug.UI` consumers, `Host.Contracts/Presentation` for host streaming |
| CPU, bus, emulation, and Pocket2e tests | `tests/BadMango.Emulator.Core.Tests/` | `tests/BadMango.Emulator.Core.Tests/` (namespace `BadMango.Emulator.Tests` unchanged) |
| Debugger and guest-OS boot monitor tests | `tests/BadMango.Emulator.Debug.Infrastructure.Tests/` | `tests/BadMango.Emulator.Debug.Infrastructure.Tests/` (boot monitor namespace `BadMango.Emulator.Tests` unchanged) |

## Architecture pages and issue tracking

The child architecture pages are listed below with their issues and canonical file paths; every tracked page has landed.

| Issue | Architecture page | Status |
| --- | --- | --- |
| [#539](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/539) | [`specs/architecture/cpu.md`](specs/architecture/cpu.md) | landed |
| [#540](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/540) | [`specs/architecture/cpu-65816.md`](specs/architecture/cpu-65816.md) | landed |
| [#920](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/920) | [`specs/architecture/protected-65816.md`](specs/architecture/protected-65816.md) | design |
| [#541](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/541) | [`specs/architecture/cpu-65832.md`](specs/architecture/cpu-65832.md) | landed |
| [#542](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/542) | [`specs/architecture/bus-mmu.md`](specs/architecture/bus-mmu.md) | landed |
| [#543](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/543) | [`specs/architecture/signals.md`](specs/architecture/signals.md) | landed |
| [#544](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/544) | [`specs/architecture/scheduler.md`](specs/architecture/scheduler.md) | landed |
| [#545](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/545) | [`specs/architecture/devices.md`](specs/architecture/devices.md) | landed |
| [#546](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/546) | [`specs/architecture/rom-traps.md`](specs/architecture/rom-traps.md) | landed |
| [#547](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/547) | [`specs/architecture/compat.md`](specs/architecture/compat.md) | landed |
| [#548](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/548) | [`specs/architecture/observability.md`](specs/architecture/observability.md) | landed |
| [#549](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/549) | [`specs/architecture/machine.md`](specs/architecture/machine.md) | landed |
| [#550](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/550) | [`specs/architecture/host-ui.md`](specs/architecture/host-ui.md) | landed |
| [#551](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/551) | [`CONTRIBUTING.md`](CONTRIBUTING.md) | landed |

## Architecture vs. other docs

- Architecture design/index: this file (`ARCHITECTURE.md`) and the tracked pages above.
- Serial, modem, and printer host-service contract: [`specs/reference/PocketSerial Serial Port Specification.md`](specs/reference/PocketSerial%20Serial%20Port%20Specification.md). Profile keys for the `pocketserial` card are listed in [`specs/reference/Machine Profile Configuration Guide.md`](specs/reference/Machine%20Profile%20Configuration%20Guide.md). Printing is planned under [#1111](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1111).
- Video pipeline design: [`VIDEO-PIPELINE-PRD.md`](VIDEO-PIPELINE-PRD.md), with hardware mode references in [`specs/video/`](specs/video/) and the GPU CRT shader design in [`specs/video/GPU CRT Display Shaders Specification.md`](specs/video/GPU%20CRT%20Display%20Shaders%20Specification.md).
- Project list and contributor standards: [`CONTRIBUTING.md`](CONTRIBUTING.md).
- Legacy Applesoft BASIC architecture: [back-pocket-basic-legacy](https://github.com/Bad-Mango-Solutions/back-pocket-basic-legacy).
