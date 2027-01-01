# BackPocket Emulator

<p align="center">
  <img src="back-pocket-logo.png" alt="BackPocket Emulator Logo" width="200">
</p>

A .NET emulator for the WDC 65C02 (Apple IIe-class "Pocket2e" machine), with an architecture built to grow into the 65816 and a theoretical 32-bit 65832.

![.NET](https://img.shields.io/badge/.NET-11.0-512BD4)
![License](https://img.shields.io/badge/license-MIT-green)

> **Looking for the Applesoft BASIC interpreter?** It now lives in its own repository, with history preserved: [back-pocket-basic-legacy](https://github.com/Bad-Mango-Solutions/back-pocket-basic-legacy).

## Features

### Multi-CPU Emulation (65C02/65816/65832)

- **Unified CPU Architecture**: Single codebase supports multiple CPU variants through runtime mode detection
- **65C02 Support**: Full WDC 65C02 instruction set (70 instructions, 15 addressing modes)
- **65816-Ready**: Architecture prepared for Apple IIgs 65816 emulation
- **65832-Ready**: Foundation for future 32-bit 65832 support
- **Extension Methods**: Size-aware register access (byte/word/dword views) adapts to CPU mode
- **Runtime Mode Detection**: Instructions adapt behavior based on CPU flags (E, M, X)

## Getting Started

### Prerequisites

- [.NET 11.0 SDK](https://dotnet.microsoft.com/download/dotnet/11.0) (pinned to 11.0.100 by `global.json`)

### Building

```bash
# Clone the repository
git clone https://github.com/Bad-Mango-Solutions/back-pocket-emulator.git
cd back-pocket-emulator

# Build the solution
dotnet build BackPocketEmulator.slnx

# Run tests
dotnet test BackPocketEmulator.slnx

# Run tests with statement coverage
dotnet test BackPocketEmulator.slnx --collect "XPlat Code Coverage"
```

## Architecture

### Project Structure

```
back-pocket-emulator/
├── src/
│   ├── BadMango.Emulator.Core/                 # CPU, bus, and emulation; Bus and Emulation namespaces stay
│   │   └── Cpu/
│   ├── BadMango.Emulator.Host.Contracts/       # Host API contracts, including Presentation/
│   ├── BadMango.Emulator.Host/                 # In-process host transport
│   ├── BadMango.Emulator.Devices/              # Peripherals (video, keyboard, speaker, Disk II, cards)
│   ├── BadMango.Emulator.Storage/              # Disk images, block media, GCR nibblizing
│   ├── BadMango.Emulator.Rendering/            # Frame providers and presenters; no Avalonia
│   ├── BadMango.Emulator.Rendering.Avalonia/   # Avalonia bitmap presenters
│   ├── BadMango.Emulator.Systems/              # Pocket2e machine composition
│   ├── BadMango.Emulator.UI/                   # Avalonia host (bpui); event aggregator, settings, UI contracts
│   ├── BadMango.Emulator.TextEditor/           # Avalonia editor
│   ├── BadMango.Emulator.Debug.Infrastructure/ # REPL, commands, breakpoints, trace; Debug.Abstractions namespace stays
│   ├── BadMango.Emulator.Debug.UI/             # Avalonia windows for the console debugger
│   ├── BadMango.Emulator.Debug/                # Console host (emudbg)
│   ├── BadMango.Emulator.Debug.Mcp/            # Stdio MCP host (emudbg-mcp)
│   └── BadMango.Emulator.Host.Server/          # Headless host (emuhost)
│
├── tests/
│   ├── BadMango.Unit.Components/               # Shared test helpers
│   ├── BadMango.Emulator.Core.Tests/           # CPU, bus, emulation, and Pocket2e tests
│   ├── BadMango.Emulator.Host.Contracts.Testing/ # Stub loopback used by host-contract tests
│   ├── BadMango.Emulator.Host.Contracts.Tests/ # Host API loopback tests
│   ├── BadMango.Emulator.Debug.Infrastructure.Tests/
│   ├── BadMango.Emulator.Debug.Tests/
│   ├── BadMango.Emulator.Debug.UI.Tests/
│   ├── BadMango.Emulator.Devices.Tests/
│   ├── BadMango.Emulator.Rendering.Tests/
│   ├── BadMango.Emulator.Storage.Tests/
│   ├── BadMango.Emulator.TextEditor.Tests/
│   └── BadMango.Emulator.UI.Tests/
│
├── profiles/                          # Machine profile JSON
├── schemas/                           # machine-profile.schema.json
├── roms/                              # Apple II ROM images
├── disks/                             # Sample disk images
├── samples/                           # Sample machine-code programs
├── specs/                             # Architecture and device specifications
├── reference/                         # Design notes
├── references/                        # Additional reference notes
├── wiki/                              # GitHub Wiki documentation
└── BackPocketEmulator.slnx            # Solution file
```

How these projects reference each other is described in [CONTRIBUTING.md](CONTRIBUTING.md#project-structure). The scanner → output → frame provider pipeline and the unified machine window are specified in [VIDEO-PIPELINE-PRD.md](VIDEO-PIPELINE-PRD.md).

### Technologies Used

- **.NET 11.0** - Runtime and SDK
- **Avalonia UI 12** - Cross-platform GUI framework (Emulator UI)
- **Microsoft.Extensions.Hosting** - Application hosting model
- **Serilog** - Structured logging
- **Autofac** - Dependency injection
- **CommunityToolkit.Mvvm** - MVVM implementation (Emulator UI)
- **NUnit** - Unit testing framework
- **Moq** - Mocking framework

### Key Components

#### Advanced Emulator Framework

1. **CPU Core** (`BadMango.Emulator.Core`) - Abstract CPU definitions and interfaces
   - `Registers` - Universal register set supporting 8/16/32-bit modes
   - `ProcessorStatusFlags` - Status flag management
   - `OpcodeTable` - Instruction dispatch infrastructure
2. **CPU Implementations** (`BadMango.Emulator.Emulation`)
   - `Cpu65C02` - Full WDC 65C02 implementation
   - `Cpu65816` - Apple IIgs 65816 support (stub)
   - `Cpu65832` - Hypothetical 32-bit 65832 support (stub)
   - `AddressingModes` - Shared addressing mode implementations
   - `Instructions` - Organized by category (Arithmetic, Branch, Compare, etc.)
3. **System Bus** (`BadMango.Emulator.Bus`) - Memory management and device routing
   - `MainBus` - System bus with layered memory mapping
   - `PhysicalMemory` - RAM/ROM management
   - `DeviceRegistry` - Peripheral device registration
4. **Devices** (`BadMango.Emulator.Devices`) - Peripheral implementations
   - Keyboard, Speaker, Video Mode controllers
   - Disk II, SmartPort, SCSI, and DrivePort storage controllers
   - Thunderclock and PocketWatch cards
5. **UI** (`BadMango.Emulator.UI`) - Avalonia-based graphical interface

#### Storage Profile Examples

The `profiles/` directory includes `pocket2e-a2-enh-disk.json` for a Disk II
configuration, `pocket2e-a2-enh-hd.json` for a SmartPort hard disk, RAM volume,
and empty 3.5-inch bay, and `pocket2e-a2-enh-scsi.json` for a SCSI hard disk.
Their `library://disks/` image paths are placeholders under `~/.backpocket/disks/`
that must exist before the machine builds; put local synthetic or user-owned media
there without committing images to the repository.

## Logging

Logs are written to:
- **Console**: Warnings and errors only
- **File**: `logs/backpocket-<date>.log` with full debug information

## Future Enhancements

- [ ] 65816 extended processor mode
- [ ] Disk image support

## Contributing

Contributions are welcome! Please see our [Contributing Guide](CONTRIBUTING.md) for details on:

- How to set up your development environment
- Coding standards and guidelines
- How to submit pull requests
- Reporting bugs and requesting features

### Quick Links

- **[Contributing Guide](CONTRIBUTING.md)** - Comprehensive contribution guidelines
- **[Architecture](ARCHITECTURE.md)** - Assembly map and architecture index
- **[Video pipeline](VIDEO-PIPELINE-PRD.md)** - Scanner → output → frame provider pipeline and the unified machine window
- **[Setup Guide](SETUP_GUIDE.md)** - Repository configuration and branch protection setup
- **[Security Policy](.github/SECURITY.md)** - How to report security vulnerabilities

## Support

If this project has been useful to you, you can help keep it going:

- [GitHub Sponsors](https://github.com/sponsors/jpactor)
- [Buy Me a Coffee](https://buymeacoffee.com/7aomgvkpsz)
- [Patreon](https://www.patreon.com/cw/JoshPactor)
- [Ko-fi](https://ko-fi.com/F1F8158UA)

## License

This project is licensed under the MIT License - see the [LICENSE](LICENSE) file for details.

Third-party components distributed with the application, and their licenses, are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

## Acknowledgments

- Apple II and Applesoft BASIC are trademarks of Apple Inc.
- This is an educational project and is not affiliated with Apple Inc.
- Thanks to the retro computing community for preserving Apple II documentation
