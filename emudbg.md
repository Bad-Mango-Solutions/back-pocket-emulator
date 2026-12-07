# emudbg

`emudbg` is the debug console for the Back Pocket emulator. It is a REPL for people and a batch host for scripts and agents. Inspection commands call the shared `IDebugSession`. With `--json`, their output is one `emudbg/v1` envelope from `DebugSessionJsonContext`.

## Launch

```bash
dotnet run --project src/BadMango.Emulator.Debug/BadMango.Emulator.Debug.csproj
```

Option names are case-insensitive (`--JSON` and `--json` are the same flag).

| Option | Meaning |
| --- | --- |
| `-p, --profile <name>` | Load this machine profile at startup |
| `-e, --exec <commands>` | Run semicolon- or newline-separated commands, then exit |
| `-f, --file <path>` | Run commands from a file (`#` starts a comment), then exit |
| `--json, -j` | Write session command results as `emudbg/v1` JSON |
| `--no-banner` | Suppress the banner and prompt |
| `--headless` | Do not load the Avalonia debug UI |
| `--agent` | Headless, JSON, and non-interactive |
| `--max-cycles <n>` | Default cycle budget for `run`, `run-until`, and `step` |
| `--export-root <dir>` | Directory `disk read --to` may write into |
| `--seed <n>` | Rejected. The machine has no seeded random-number source |
| `-h, --help` | Show usage and exit 0 |

A missing value, an unknown flag, or a bad number is a usage error: the message goes to stderr and the process exits 2. A missing script file also goes to stderr and exits 1. The exit code of a batch is the last command: 0 success, 1 failure, 2 usage error.

## Examples

```bash
emudbg --profile pocket2e-lite --exec "regs;step 4;exit" --no-banner
emudbg --file scripts/boot-check.emudbg --json --agent
emudbg --headless --max-cycles 100000 --exec "run-until --until-cycles=1000;exit"
```

## Commands that use the session

`regs`, `mem`, `peek`, `dasm`, `step`, `run`, `run-until`, `bp`, `watch`, `reset`, `abort`, and `maptrace` call the process-wide `IDebugSession`. `disk drives`, `disk fsinfo`, `disk cat`, `disk read`, `disk check`, and `disk repair` use the same envelope when `--json` is set or the process was started with `--json`. `run-until` accepts a PC (`$0801`), `bp`, `watch`, `mem <addr> <byte>`, and `--until-cycles=<n>`. A bad `run-until` argument is exit code 2.

`bootscan` shows scan-initiated boot policy from the monitor-ROM `SLOOP` trap (`$FABA`): armed state, `skipEmptyDrives`, `removableMediaPrecedence`, configured `boot.bootOrder`, any pending one-shot override, and the effective preview order. `bootscan override <targets...>` sets a one-shot host override for the next scan-initiated boot, and `bootscan clear` removes it. Targets are `<slot>` or `<slot>:<unit>` (for example `6` or `5:3`). Disk II scan boot is drive 1, so `6:2` is rejected. SmartPort, SCSI, and workstation block cards accept configured units 1 through 8.

`skipEmptyDrives` defaults to on and only skips empty targets. `removableMediaPrecedence` defaults to off; when on, inserted media boot as 5.25", then 3.5", then fixed disks, regardless of slot. `bootOrder` and a one-shot override replace both of those orders. After that list is exhausted, the scan and the preview continue with the remaining slots, still honoring the other two settings. A unit-specific entry consumes only the slot-level retry; later units on the same card remain eligible. With the defaults, the preview is slot 7 down to 1 with empty drives omitted. With skip-empty off and the other two settings unset, the preview says the monitor ROM scans slots 7 down to 1 itself.

## Disk files

`disk fsinfo`, `disk cat`, and `disk read` recognize a DOS 3.3, ProDOS, or Pascal volume. The source is a mounted `slot:drive` (`disk fsinfo 6:1`) or an offline image (`disk fsinfo --image game.dsk`) with no machine. `disk fsinfo` prints the container and used, free, and total space. The container is the kind and a friendly size with the byte count (`140K (143360 bytes)`). A 2IMG image adds the full header: creator, version, format code and name, flags, the locked bit, the DOS volume number when flag bit 8 is set, the stored block count, data offset and length, and whether a comment or creator-data chunk is present (with its length and offset). A DiskCopy 4.2 image adds the name, data size, tag size, data and tag checksums, encoding byte and description, format byte, and magic. A headerless `.po`, `.hdv`, `.do`, or `.dsk` image adds the sector order when it is a 5.25" image. ProDOS adds the volume creation stamp (`<NO DATE>` when the date word is zero) and the volume-header file count. Pascal adds the header file count. DOS 3.3 prints the VTOC volume number. Space is three lines, `Used:`, `Free:`, and `Total:`, each a friendly size and a unit count (`Used: 100K (200 blocks)`). ProDOS and Pascal count 512-byte blocks. DOS 3.3 counts 256-byte sectors. A size under 1024 KiB is an integer `K`; a larger size is `M` with one decimal, rounded half away from zero. An unrecognized image still lists the probes and does not invent a space line. `--image` of a path that is already mounted reads the tracked image and does not open the file again. `disk catalog` is `disk cat`. A missing path lists the volume root. A ProDOS path such as `SUB` lists that directory. DOS 3.3 and Pascal are flat. A ProDOS catalog prints the 2.4.3 columns (named type or `$xx`, blocks, modified, created, endfile, and `A=$xxxx` when the aux type is not zero) and a blocks free/used/total footer from the volume bitmap. DOS 3.3 prints the type letter, sector count, and a VTOC sectors free/used/total footer. A zero ProDOS date word is `<NO DATE>`. Years 40–99 are 19xx and years 0–39 are 20xx. When `disk cat` or `disk read` does not recognize a volume, the error is `No DOS 3.3, ProDOS, or Pascal volume was recognized.` `--verbose` appends each probe's reason, including a ProDOS header whose `total_blocks` exceeds the media.

`disk read 6:1 HELLO` prints the logical file: a DOS A/I/B header is removed and the payload is trimmed to the header length. `--raw` keeps the on-disk bytes. `--hex` prints a hex dump. `--verbose` adds probe reasons when the volume is unrecognized. `--` ends options, so `disk read --image game.dsk -- -HELLO` reads a name that starts with `-`. This command does not replace the memory `read` command.

`disk boot <dest> --from <src>` copies only a boot region onto an existing image or mounted unit. `<dest>` and `<src>` accept either `slot:drive` or an image path. If a destination path is already mounted, the write is routed through that live mounted media, not a second file open. Defaults are blocks `0-1` for block/ProDOS destinations and tracks `0-2` by physical sector for DOS 3.3 sector-image destinations; override with `--blocks 0|1|0-1` or `--tracks 0|0-2`. `--dry-run` prints the planned copy and writes nothing, including not flushing a dirty source track. Source regions that are all `$00/$FF` or do not begin with the ProDOS (`01 38 B0 03`) or DOS 3.3 (`01 A5 27 C9 09`) signatures are rejected unless `--force`. Write-protected destinations (a read-only file, a 2MG write-protect flag, or a `--write-protect` mount) are refused. A mounted Disk II drive is flushed before the boot bytes are written through its live sector image, then its cached track is dropped, including when `--blocks` forces block mode, so a later flush cannot put the old track back. A Disk II unit mounted without `disk insert`, or a path that is locked because it is mounted but not tracked, is refused with a message that names `slot:drive` and `disk insert`. A failed copy restores boot blocks or sectors already written.

Inverse catalog characters display as `\i{A}`, flashing characters as `\f{B}`, and high-bit controls (`$80`–`$9F`) as `\c{G}`. The lookup name stays the visible glyph, so lowercase DOS text such as `Hello` is read with `disk read Hello`.

`--to name` writes the selected view under `--export-root`. The path must stay inside that directory. A rooted path, a `..` segment, or a symlink that leaves the root is refused. Without `--export-root`, `--to` fails.

A mounted drive with unflushed track data is flushed before fsinfo, the catalog, or a file is read. If that flush fails, the command stops and names the drive. A nibble image has no file system view; the command reports that and leaves the mounted file open.

`disk eject` and `disk force-eject` always mark a removable block unit empty after an accepted eject. If the image backend was already closed, `disk eject` prints a plain recovery message (`Slot <slot> drive <drive>: the image file was already closed; the drive has been marked empty.`) instead of a .NET exception type. That recovery is a successful eject: the drive is empty, and host or automation callers do not see an error. While the machine is running, the mounted image file stays open until the controller's deferred finish has flushed and dropped the media. That finish is block `FinishEject`, or Disk II `ApplyEject` (including a motor-on eject that waits one cycle). Inserting over a mounted image waits the same way before the previous file is closed. A stopped machine still flushes dirty data before the file is closed.

`abort` shows or sets how a 65C02 treats `SignalLine.Abort`. With no argument it prints the current reaction. `abort noop` selects `NoOp` (the default: the line is ignored and an unmapped fetch still stops with STP). `abort hostbreak` selects `HostBreak` (the next instruction boundary requests a host stop and does not set STP). The command does not pulse the line. A machine reset does not clear the setting. `HostBreak` is rejected when the attached CPU is not a 65C02. With `--json`, the result is one `emudbg/v1` envelope whose payload is `{ "reaction": "NoOp" }` or `{ "reaction": "HostBreak" }`.

`maptrace` shows or sets mapping trace. With no argument it prints whether trace is on, the optional address range, and the fixed ring. `maptrace on` records remaps and slow-path accesses and does not change a range. `maptrace range $start $end` turns trace on and forces every 4 KB page the range intersects onto the slow path. `maptrace range clear` restores those pages and leaves trace on. `maptrace off` clears the range, restores those pages, and then disables trace. With `--json`, the result is one `emudbg/v1` envelope.

`mem` and `peek` keep going across bus faults. Text shows `??` for each unreadable byte. JSON adds a `faults` hex mask beside `data`: `00` means that data byte is valid, and any non-zero byte is a bitmask of fault flags (`0x01` Unmapped, `0x02` Permission, `0x04` Nx, `0x08` Misaligned, `0x10` DeviceFault). A faulted data byte is 0 and is not memory contents. The mask is omitted when every byte is `00`.

JSON for those commands looks like:

```json
{
  "schema": "emudbg/v1",
  "payload": {},
  "timestamp": "2020-01-01T00:00:00+00:00"
}
```

## Disk check and repair

`disk check <image|slot:drive>` reads a ProDOS volume header (block 2), a DOS 3.3 VTOC (track 17 sector 0), a Pascal volume header (block 2), and a 2MG container. It does not write. Each finding has a severity (`error`, `warning`, or `info`), a stable code, and a suggested fix. `--json` is one `emudbg/v1` envelope whose payload lists `findings` plus `errorCount`, `warningCount`, and `infoCount`.

ProDOS findings cover `total_blocks` (zero, larger than the media, or smaller than the media), `bitmap_pointer` (outside the media, or inside the volume directory chain), bitmap length (`ceil(total_blocks / 4096)` versus the media), bitmap bits at or past the media end left free, `entry_length` other than `$27`, `entries_per_block` other than `$0D`, an invalid storage/name-length nibble, an illegal volume name, broken directory links, and a `file_count` that does not match the live entries. `total_blocks` of `$EAEA` (60138), the #861 block-card signature, is the additional finding `prodos-eaea-signature`.

DOS 3.3 findings cover tracks per disk, sectors per track, and bytes per sector that do not match the media, and a catalog track/sector pointer outside the media. The Pascal check covers `numBlocks` only: the volume block-count word, not a separate last-block field. A volume name length outside 1–7 is also reported. Container findings cover a ProDOS-order (format 1) 2MG block count of 0 or any other count that does not match the data length. A DOS-order (format 0) block count of 0 is not an error and is not patched. Also reported: a data offset or length past EOF, a 2MG format code that does not match the sniffed 5.25" sector order, and an image size that is not a whole number of blocks or sectors.

A mounted `slot:drive`, or an image path that is already mounted, is flushed before the check when that drive has unflushed changes. If the flush fails, the command stops and names the drive.

`disk repair <image>` applies only data-safe fixed-offset patches. An oversized ProDOS `total_blocks` is set to the media size only when the directory chain and bitmap pointer are usable, and bitmap bits at or past that size are cleared only in the bitmap blocks ProDOS will read after the shrink. Blocks after that bitmap are not modified. Bitmap blocks the old total reserved stay allocated; the repair prints a note and does not free them. The ProDOS-order 2MG block count at file offset `$14` is recomputed from the data length. `file_count` is recomputed from the live directory entries. Everything else is report-only.

Without `--in-place`, the original file is not modified. The repaired bytes are written to `--to`, or to `<name>.repaired.<ext>` beside the original (`volume.2mg` becomes `volume.repaired.2mg`). `--dry-run` prints each short patch as `block <n> offset $<hex>: <old> → <new>` (a 2MG field is `2MG header offset $<hex>`). A patch longer than 8 bytes is one line with the offset and the number of bytes changed. `--json` still carries the full old and new hex. `--dry-run` writes nothing. `disk repair` refuses a `slot:drive` and any image path that is currently mounted, including `--in-place` and `--dry-run`. Unmount the image first.

## Guest OS boot

`os` prints the detected guest operating system and the boot stage. `os boot` prints the milestone log. `os on` installs the boot monitor when the profile left it off. `boot --log` and a cold `reset --log` (`reset --hard --log` or `reset --cold --log`) install that monitor and record from reset. The first milestone is `RomInitEntered` (stage `Init`): the reset-vector target read from `$FFFC`/`$FFFD`, and `cold` or `warm`. A cold start is power-on, `reset --hard`, or Open Apple held when RESET releases (`reset --cold`). The detail also says `open-apple` in that last case. A warm reset is logged and does not move the stage unless execution then enters slot firmware.

The next milestone on the first `$Cn00` transfer is `BootDeviceSelected` (stage `Boot device` in `statmon`), then `BootFirmwareEntered` (stage `Boot ROM`). The device detail names the slot, the card, and `method autostart` (the transferring instruction was fetched from ROM), `method user` (it was fetched from RAM, or the host set PC onto the firmware), or `method open-apple`. Later stages are `Boot1`, `Loader`, and `Ready`. `CustomBoot`, `Unknown`, and `NoBootDevice` are terminal.

`NoBootDevice` (`No boot device` in `statmon`) means init reached the ROM keyboard wait without entering boot firmware. v1 sees that wait as two `LDA $C000` or `BIT $C000` instructions fetched from ROM. It does not hardcode an Apple IIe entry point. A ROM that prompts through another register does not reach this stage.

`get_guest_os` and `get_boot_log` return the same stage and milestone names. Milestone `detail` carries the cold/warm and method tokens above.

`os files` lists file-load progress, one line per file, oldest first. A known size prints `BASIC.SYSTEM 6656/10240 (65%)`. An unknown size prints `BASIC.SYSTEM 6656`. Text-mode `statmon` appends `Load:` and that same line while a file is loading. `get_file_activity` returns the same rows: `line` is that text, `refNum` is the ProDOS ref (null for a pre-MLI row, which matches on path), and `current` is the file being loaded. The tracker is off unless the boot log is on, and a cold start or a user reboot clears it.

## Interactive use

```text
> regs
> step 5
> dasm
> bp add $c030
> run-until bp
> exit
```

`help` and `help <command>` list the rest, including disk, trace, and profile commands.
