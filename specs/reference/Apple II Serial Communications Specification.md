# Apple II Serial Communications Specification

## Document information

| Field | Value |
| --- | --- |
| Version | 1.1 |
| Date | 2026-12-27 |
| Status | Superseded |
| Superseded by | [`PocketSerial Serial Port Specification.md`](PocketSerial%20Serial%20Port%20Specification.md) |

This draft is retained only as a pointer. It is not a contract for implementation.

The normative serial-port design is [`PocketSerial Serial Port Specification.md`](PocketSerial%20Serial%20Port%20Specification.md), written for [#450](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/450) under epic [#449](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/449).

## Corrections

The 1.0 draft had two errors that implementers must not follow:

1. **Register map.** The draft placed the 6551 data, status, command, and control registers at slot offsets `+$00`–`+$03`. On the Super Serial Card the ACIA is at `$C0n8`–`$C0nB`. `$C0n1` and `$C0n2` are the DIP-switch registers. PocketSerial uses that decode.
2. **DSR and DCD polarity.** The draft's status table said DSR and DCD are "active" when the bits are set. On the 6551 both bits are **active low**: 0 means the line is asserted. ProLine reads a set DSR bit as carrier lost.

IIc and IIgs serial ports remain out of scope of the PocketSerial spec, except that a later design may reuse the same host-service transport boundary.

## Document history

| Version | Date | Changes |
| --- | --- | --- |
| 1.0 | 2025-12-28 | Initial draft |
| 1.1 | 2026-12-27 | Superseded by the PocketSerial specification. Register offsets and DSR/DCD polarity corrected here so the old path does not keep the errors |
