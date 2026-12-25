# PRD: Video Pipeline

| Field | Value |
|---|---|
| Status | Approved and implemented for migration steps 1–9 (merged by PR #398, issue #399). Later slices continue under epic #405. |
| Owner | Josh |
| Tracking issue | #325 (decouple frame production from `VideoWindow` presentation; closed as superseded) and epic #405 (video pipeline implementation) |
| Builds on | Historical baseline: `main` as of 2026-11-11, with `VideoDevice` (soft switches, `VBlankOccurred`, `CyclesPerFrame = 17030`), `DisplayMemorySnapshot`, `Pocket2VideoRenderer` (deleted in step 8c), `CharacterDevice`, and `VideoWindow` with the #316–#323 fixes. |
| Related | PR #377 (first attempt at #325; superseded by this spec, see §16), #319 / #320 (stale attachment), #323 (closed window rendering into a disposed buffer), #258 (emulator hot-path performance), #333 / #337 (agent-friendly debugger, headless host), #1021 (planned PocketGS identifier names), #1026 (unified machine window), #1035 (shaded monochrome), #1046 (RGB scanline doubling), #1052 (Display Surface), #738 / #987 (streamable video shape), #1054 (planned GPU CRT display shaders), [`specs/video/GPU CRT Display Shaders Specification.md`](specs/video/GPU%20CRT%20Display%20Shaders%20Specification.md) (design for #1054 / #460), [`specs/video/Streamable Video Signals and Frames Specification.md`](specs/video/Streamable%20Video%20Signals%20and%20Frames%20Specification.md) (design for #738 / #987), `KEYBOARD-SYSTEM-PRD.md` (same layering rules), `specs/video/Apple II Video Display Specification.md` (mode reference) |
| Supersedes | The frame-production parts of `VideoWindow`, the unused `IVideoSession` (`src/BadMango.Emulator.Rendering/IVideoSession.cs`), `IVideoRenderer`, and `DisplayColorMode`. |

---

## 1. Summary

Define one video pipeline that serves every machine the core will host and every consumer of frames. Machines: the Apple II, II+, IIe, enhanced IIe, and IIc family (Pocket2 today), the IIgs (65816), and the speculative 65832 machine later. Consumers: the debug `VideoWindow`, thumbnails, a recorder, screenshots, the planned UI redo, headless capture for tests, and the MCP/agent host.

The pipeline follows the real hardware. Four layers are implemented on `main`:

1. **Video device.** Owns the display soft-switch state and scans the right memory region for the current mode. Scanning memory is a separate step from producing output.
2. **Output connectors** (`IVideoSignalSource<TSignal>`). Each connector turns the scan into the signal that leaves the machine through one jack:
   - `Composite560Out` on every Apple II through the IIc
   - `RgbOut` from an optional IIe RGB card
   - IIgs composite and RGB outputs later
   - conceivably HDMI or DisplayPort outputs

   A machine may have several outputs live at once, like a real IIgs or a IIe with an RGB card.
3. **Frame providers**, the monitors: `GreyscaleFrameProvider`, `GreenscaleFrameProvider`, `AmberscaleFrameProvider`, `NtscFrameProvider`, and `RgbFrameProvider`. Each turns a signal into BGRA pixels, with whatever artifacts that monitor has. Marker interfaces (`ICompositeSignal`, `IRgbSignal`) and generic constraints mean an impossible pairing, such as an NTSC monitor on an RGB output, does not compile.
4. **Consumers.** These take frames and put them in a window, a thumbnail, a recorder, a PNG, or a test assertion. A window picks an output connector, then a frame provider.

Frame providers decode signals to true-resolution BGRA (560×192 for Pocket2 composite and RGB, or whatever native width×height the input signal carries). A **Display Surface** layer (#1052) sits after signal decoding, on the subscriber side. Each subscriber applies a CRT surface (scanline doubling, optional scanline gaps, phosphor softening, brightness and fine-tuning dials), an LCD/LED surface (crisp true-resolution pixels), or a direct surface (headless pass-through, for example downscaled thumbnails). Optional GPU CRT display shaders (phosphor glow, curvature, shadow mask, presets) are #1054 and plug into the same `IDisplaySurface` boundary; the design is [`specs/video/GPU CRT Display Shaders Specification.md`](specs/video/GPU%20CRT%20Display%20Shaders%20Specification.md). Streaming (#738 / #987) sits at that true-resolution boundary so a CRT window, an LCD window, and a live thumbnail can each choose their own surface presentation. The decode-location decision and the `BPEVSTR1` layout are [`specs/video/Streamable Video Signals and Frames Specification.md`](specs/video/Streamable%20Video%20Signals%20and%20Frames%20Specification.md).

**None of these layers runs on the emulator thread.** The hot thread does two cheap things:

- It appends each display soft-switch change, stamped with its cycle, to a per-frame switch log.
- At VBlank, it snapshots video memory (about 1 µs) into a lock-free triple buffer together with that log.

Scanning, signal generation, and frame providing all happen lazily, off-thread, by replaying the snapshot and the switch log. That replay places a mid-frame mode change at the exact video fetch it affected, so split screens and other mid-frame switch tricks are reproduced.

Each machine owns its video components. The machine builder creates them and the machine disposes them. There is no static registry and no global state, so any number of machines can run in one process.

## 2. Problem

Today `VideoWindow` owns the whole pipeline: the VBlank subscription, the snapshot, the renderer call, the flash counter, character-ROM tracking, and the pixel buffer. PR #377 moved that into a headless producer, but its design repeats or adds problems. Measured on the box (Release, `Pocket2VideoRenderer`, see §13):

- **Rendering on the emulator thread, always.** #377 renders every frame inside the VBlank scheduler callback: 452 µs per HiRes frame, about 2.7% of the emulator thread at 1×, more when unthrottled. It keeps rendering with no consumer attached, because nothing ever detaches the producer.
- **A static service locator.** `MachineVideoFrameSourceRegistry` (a static `ConditionalWeakTable`) hard-codes the Pocket2 producer and renderer, so other machines can't plug in their own. It attaches once and never re-attaches or disposes.
- **A lock instead of a pipeline.** Render, buffer swap, and the consumer's copy all share one lock, so the emulator and UI threads block each other. The data is copied three times per frame on the way to the bitmap.
- **One monolithic step.** Scanning, character generation, signal shaping, and monitor coloring are a single `RenderFrame` call that takes a `DisplayColorMode`. The machine paints final colors, so monitors can't be swapped, outputs can't be added, and #377's `ColorMode` setter on the shared producer let the last window decide what every consumer saw.
- **Wrong monitor behavior.** Monochrome "modes" fake lo-res and hi-res as solid tinted shades instead of the dot patterns a real green-screen shows. Color mode always draws text white, even in mixed mode, where a real color monitor shows fringes. There is no `ntsc` mode at all: every Pocket2 profile sets `colorMode: "ntsc"`, and nothing reads it.
- **Frame-granular state.** Mode and page are read once per frame, so mid-frame switch changes (split screens, VBL-synced tricks) are lost.
- **A constant floating bus.** Reads of unassigned I/O return a fixed `FloatingBusValue`. A real IIe returns the byte the video circuit is fetching at that moment, and some software depends on it.
- **Off-thread reads.** `ForceRender()` reads live RAM and soft switches from the UI or REPL thread while the CPU runs.
- **Silent failures.** An empty `catch` swallows production errors, which repeats the "FPS 0 with an empty log" problem from #316–#318. One throwing `FrameReady` subscriber stops the others.
- **Per-byte delegates.** `IVideoRenderer.RenderFrame` reads memory through `Func<ushort, byte>`. That costs a delegate call per display byte and two delegate allocations (128 B) per frame.
- **Glyph RAM is ignored.** The renderer only reads `GetCharacterRomData()`. Custom glyph banks (`ALTGLYPH1`/`ALTGLYPH2`, glyph RAM at `$C042`–`$C04D`) never reach the screen.
- **The headless assembly isn't headless.** `BadMango.Emulator.Rendering` referenced Avalonia because of `PixelBuffer`.

## 3. Goals

| # | Goal | Acceptance |
|---|---|---|
| G1 | Consumers can't break emulation. | Opening, closing, replacing, or crashing a consumer never changes machine state, never throws into the scheduler, and never stops capture. A test closes a window mid-frame and the machine keeps producing frames. |
| G2 | No video layer on the hot thread. | The emulator thread only logs switch changes (≤ 5 ns each, no allocation) and captures at VBlank (≤ 2 µs, no allocation, no lock). Scanning, signal generation, and frame providing never run on it (§13). |
| G3 | No consumers means no work. | With no consumer acquiring frames, the scan, signal, and frame counts stay 0 while the machine runs. |
| G4 | The layers match the hardware. | Video device (switches + scanning), output connector (signal), frame provider (monitor), consumer. Each can be replaced without touching the others. |
| G5 | Impossible pairings don't compile. | `NtscFrameProvider` with `RgbOut`, or `RgbFrameProvider` with `Composite560Out`, is a compile error, verified by a test (§14). |
| G6 | Multiple live outputs. | A machine exposes every output it has at once (IIgs composite and RGB; IIe composite and an RGB card). One scan per frame feeds them all. |
| G7 | Mid-frame accuracy. | Display switch changes take effect at the exact video fetch they precede, from the cycle-stamped log. Burst is decided per scanline. |
| G8 | Many consumers, shared work. | One scan per sequence, one signal per (sequence, output), one frame per (sequence, output, provider), however many consumers ask. |
| G9 | Tear-free frames. | Everything in one frame comes from one snapshot and one switch log. The off-thread layers never read live machine state. |
| G10 | Multi-machine safe. | Two machines in one process produce independent frames. No static mutable state exists anywhere in the video path. |
| G11 | Headless. | Everything below the consumer layer is Avalonia-free. A test or the MCP host can boot a profile and assert on pixels without Avalonia. |
| G12 | Observable failures. | Every capture, scan, signal, provider, or subscriber failure is logged (rate-limited) and counted. No empty `catch` blocks. |
| G13 | Zero per-frame allocations. | Logging, capture, `FrameReady` dispatch, scan, signal generation, frame providing, and acquire/release allocate nothing in steady state, enforced by tests (§14). |

## 4. Non-goals (for v1)

- Implementing the IIgs, IIc, or 65832 video, or a specific RGB card. This spec fixes their shape (§8) so the Pocket2 work doesn't block them.
- Intra-frame memory changes (racing the beam, writing a line after it was drawn). v1 snapshots memory at VBlank. The extension point is reserved in the contracts now: a cycle-stamped write log for the video pages, carried by `CapturedFrame` and replayed by the scanner (§7.2, decided Q1). Beam-racing games are a wanted, not urgent, follow-up.
- Analog monitor effects: color-killer lag, phosphor persistence, bloom, scanline gaps. Phosphor and RGB defaults stay exact. NTSC defaults to `NtscDecoder.FilteredYiq` with crisp text (`MonochromeTextLines = true`) and crisp lo-res (`CrispLoRes = true`). The extension point is reserved: a `FrameProviderOptions` record on every provider, or additional providers (§7.5, decided Q8). #1052 moved scanline gaps and other surface cosmetics (phosphor softening, brightness and fine-tuning dials) from those provider options onto Display Surface options. Later CRT effects (phosphor glow, aperture grille / shadow mask, curvature, presets) are the scope of the GPU CRT display shaders story #1054 and live on the Display Surface. The design is [`specs/video/GPU CRT Display Shaders Specification.md`](specs/video/GPU%20CRT%20Display%20Shaders%20Specification.md).
- GPU frame providers. Allowed in the UI redo as `IFrameProvider<ICompositeSignal>` implementations, with the CPU providers and their goldens as the reference (decided Q5).
- An every-frame queue in the main API. The main API stays latest-frame only; recording uses a separate recorder (§11.6, decided Q4).
- Treating `VideoWindow` as a throwaway debug-only display. It is the unified machine window: the running machine's main UI and control surface (§11.1, #1026).

## 5. Users and scenarios

| Persona | Scenario |
|---|---|
| Player | Runs a game in the video window at a steady 60 fps, switching between a greenscale and an NTSC monitor from the Display Options panel. Closing and reopening the window, or opening a second one on a different monitor, has no effect on the game. |
| Demo coder | Runs a program that flips TEXT and HIRES mid-frame on a cycle-counted loop. The split appears on exactly the right line and column. |
| IIe owner with an RGB card | Enables the RGB card in the profile. Opens one window on `Composite560Out` with `NtscFrameProvider` and another on `RgbOut` with `RgbFrameProvider`, both live. |
| Developer at the REPL | Pauses the machine, pokes `$0400`, types `video refresh`, and the window shows the change immediately. |
| Agent (MCP, #337) | Runs a headless machine until idle, acquires the latest composite frame through `GreenscaleFrameProvider`, and saves a PNG. No Avalonia is loaded. Repeating the run gives the same pixels. |
| Emulator developer | Writes a test that boots `pocket2e-a2`, runs a program, and compares the scan, the dot stream, and the decoded frames with checked-in goldens. |
| Future IIgs work | Adds a IIgs scanner plus composite and RGB outputs. The window, the UI redo, and the MCP host are unchanged. |

## 6. Architecture

```mermaid
flowchart LR
  subgraph Hot["Emulator thread (hot): logging and capture only"]
    CPU["CPU / bus"]
    VD["VideoDevice<br/>display soft switches"]
    CD["CharacterDevice<br/>ALTCHAR / NOFLASH / ALTGLYPH"]
    RGBC["RGB card (optional<br/>motherboard device)"]
    LOG[["Per-frame switch log<br/>(cycle, switch, value)"]]
    CAP["VBlank capture<br/>~1 µs: video memory snapshot<br/>+ glyphs + log + start state"]
    TB[["Triple buffer<br/>of captured frames"]]
    FB["Floating bus read<br/>ScannerAddress(cycle) → RAM"]
  end

  subgraph Off["Off the hot thread (lazy, on the first consumer's thread)"]
    SCAN["Layer 1b: IVideoScanner<br/>replays snapshot + log<br/>→ ScanFrame (once per sequence)"]
    subgraph Outputs["Layer 2: output connectors (IVideoSignalSource)"]
      C560["Composite560Out<br/>→ ICompositeSignal"]
      RGBO["RgbOut<br/>→ IRgbSignal"]
    end
    subgraph Providers["Layer 3: frame providers (monitors)"]
      GREY["Greyscale / Greenscale /<br/>Amberscale FrameProvider"]
      NTSC["NtscFrameProvider"]
      RGBP["RgbFrameProvider"]
    end
    SURF["Display Surface (#1052)<br/>CRT / LCD-LED / direct<br/>true-resolution stream (#738)"]
  end

  subgraph Consumers["Layer 4: consumers"]
    VW["VideoWindow"]
    TH["Thumbnails"]
    REC["Recorder"]
    SS["Screenshot / headless / MCP"]
  end

  CPU -- "switch writes" --> VD
  CPU --> CD
  CPU --> RGBC
  VD -- "append" --> LOG
  CD -- "append" --> LOG
  RGBC -- "append" --> LOG
  VD -- "VBlank" --> CAP
  LOG --> CAP
  CAP --> TB
  CPU -- "unassigned read" --> FB
  TB -- "latest" --> SCAN
  SCAN --> C560
  SCAN --> RGBO
  C560 --> GREY
  C560 --> NTSC
  RGBO --> RGBP
  GREY --> SURF
  NTSC --> SURF
  RGBP --> SURF
  SURF --> VW
  SURF --> TH
  SURF --> REC
  SURF --> SS
```

The Display Surface node is implemented (#1052). Frame providers hand true-resolution BGRA to subscribers, and each subscriber applies its own surface.

The layers have these responsibilities:

| Layer | Runs on | Owns | Must not |
|---|---|---|---|
| 1a. Video device, hot side (`VideoDevice`, plus switch-owning devices such as `CharacterDevice` and the RGB card) | Emulator thread | Display soft-switch state. Appending each change to the switch log. At VBlank, snapshotting video memory and publishing the captured frame. Raising `FrameReady`. Answering floating-bus reads arithmetically. | Scan, generate signals, allocate, take a lock, or call consumer code other than `FrameReady` handlers. |
| 1b. Video device, scanner (`IVideoScanner`, one per machine family) | Consumer side | Replaying the captured snapshot and switch log to work out, fetch by fetch, which bytes the video circuit read and in which mode, after character generation. | Read live RAM or live switches. It only sees the captured frame. |
| 2. Output connector (`IVideoSignalSource<TSignal>`) | Consumer side | Turning the scan into the signal on one jack: composite dots and burst, or RGB pixels. | Know about monitors, phosphors, or color decoding. |
| 3. Frame provider (`IFrameProvider<TSignal>`) | Consumer side | Turning a signal into true-resolution BGRA. Stateless and shared. | Know about machines, modes, text, or soft switches. It only sees the signal. Scanline doubling and surface cosmetics stay off this layer. |
| Display Surface (#1052) | Subscriber side | Presenting a true-resolution decoded frame on a CRT surface (scanline doubling when source pixel aspect ratio is 1:2, optional scanline gaps, phosphor softening, brightness and fine-tuning dials), an LCD/LED surface (crisp true-resolution pixels, stretched by the source pixel aspect ratio pair), or a direct surface (headless). Optional GPU CRT shaders (#1054) plug into `IDisplaySurface`, after the CRT surface cosmetics; see [`specs/video/GPU CRT Display Shaders Specification.md`](specs/video/GPU%20CRT%20Display%20Shaders%20Specification.md). | Decode the machine signal, or bake one subscriber's surface choice into the shared decoded frame. |
| 4. Consumer | Its own thread | Choosing an output, a frame provider, and a Display Surface, presenting pixels, disposing leases promptly, marshaling to its own thread. | Hold a lease across frames, cache machine internals, or block inside `FrameReady`. |

**Why the hot thread can stay out of it.** The Apple IIe video circuit was *not* independent of the CPU. It shared RAM and the bus with the 6502, fetching a display byte on the alternate clock phase of every CPU cycle. That shared fetch is exactly why floating-bus reads return video data. The IIgs VGC is more independent but is still clock-locked to the system. We can move the work off the hot thread because the output is fully determined by two things: memory contents and the cycle-stamped switch history. The emulator records those cheaply, and everything else is a pure function of the record. The one hardware interaction that must happen on the hot thread, the floating bus, is computed arithmetically from the cycle count (§8.1.6), with no scanner running there.

## 7. Contracts

Machine-side types (layers 1 and 2, the signal marker interfaces, and the frame lease) live in `BadMango.Emulator.Devices`, with interfaces in `BadMango.Emulator.Devices.Interfaces`, the same convention the keyboard spec uses. The `IFrameProvider<TSignal>` contract sits beside the signal markers in Devices; the frame provider implementations (layer 3) live in `BadMango.Emulator.Rendering`, which drops its Avalonia reference (§12). Nothing below the consumer layer references Avalonia.

### 7.1 Names at a glance

| Layer | Contract | Pocket2 / IIe implementation | Later |
|---|---|---|---|
| 1a | `IVideoDevice` (refactored), `IDisplaySwitchLog`, `CapturedFrame<TState>` | `VideoDevice`, `Pocket2CapturedState` | IIgs VGC device |
| 1b | `IVideoScanner<TState>`, `ScanFrame` | `Pocket2VideoScanner` | `PocketGsVideoScanner` |
| 2 | `IVideoOutput`, `IVideoSignalSource<TSignal>` | `Composite560Out`; `RgbOut` (from the RGB card) | `PocketGsCompositeOut`, `PocketGsRgbOut`, conceivably `HdmiOut` / `DisplayPortOut` |
| Signals | `IVideoSignal`, `ICompositeSignal`, `IRgbSignal` | `Composite560Signal`, `RgbSignal` | New markers only if a signal has new semantics |
| 3 | `IFrameProvider<TSignal>` | `GreyscaleFrameProvider`, `GreenscaleFrameProvider`, `AmberscaleFrameProvider`, `NtscFrameProvider`, `RgbFrameProvider` | Fidelity via `FrameProviderOptions` or extra providers (§7.5) |
| 4 | `VideoFrame` lease | `VideoWindow`, PNG writer, headless host | UI redo, thumbnails, recorder |

Naming rules:

- Outputs are `<Kind>Out`, with a machine prefix only when the machine's output differs (`PocketGsCompositeOut`).
- Frame providers are `<Look>FrameProvider`.
- Scanners are `<Machine>VideoScanner`.
- "Machine" alone is never a prefix for something machine-specific.

### 7.2 Hot side: switch log and capture

```csharp
public enum DisplaySwitch : byte
{
    Text, Mixed, Page2, HiRes, Col80, Store80, DoubleHiRes /* AN3 */,
    AltCharSet, NoFlash1, NoFlash2, AltGlyph1, AltGlyph2,
    // RGB card and IIgs switches are appended by those devices' specs.
}

public readonly record struct DisplaySwitchEvent(uint CycleInFrame, DisplaySwitch Switch, bool Value);

public interface IDisplaySwitchLog
{
    /// Emulator thread only. Appends a change; no allocation, no lock.
    void Record(DisplaySwitch which, bool value);
}
```

- **Who logs.** Every device that owns a display-affecting switch records changes through the machine's `IDisplaySwitchLog`: `VideoDevice` for TEXT, MIXED, PAGE2, HIRES, and AN3/DHIRES; `Extended80ColumnDevice` for 80COL and 80STORE; `CharacterDevice` for ALTCHAR, NOFLASH1/NOFLASH2, and ALTGLYPH1/ALTGLYPH2; the RGB card for its own mode switches.
- **When.** Only actual changes are recorded; writing the same value again is not logged. `CycleInFrame` is `scheduler.Now − frameStartCycle`.
- **Cost.** One bounds check and one 8-byte store into the back slot's preallocated array. The budget is ≤ 5 ns per change, with no allocation (§13).
- **Capacity.** Each slot holds 4,096 events (32 KB). On overflow, further events in that frame are dropped, the slot is flagged `LogOverflowed`, and `SwitchLogOverflows` is counted and logged. The scanner then replays what was logged and applies the frame's end state from the first dropped event onward. Software that toggles more than 4,096 times in a frame is not a v1 target.
- **The frame window.** Frame *N*'s log covers the cycles from the previous VBlank start to this VBlank start. That is the 70 blanking lines, then the 192 visible lines (`CyclesPerFrame = 17030` = 262 lines × 65 cycles on NTSC machines). The slot also stores the switch state at the window's start, so a frame can be replayed on its own.
- **Capture at VBlank start.** On the emulator thread, inside `VideoDevice.OnVBlankStart`, after VBlank end has been scheduled (the existing #316 ordering), the device:
  1. copies the video memory regions into the back slot;
  2. copies the glyph table if `GlyphVersion` changed (§8.1.1);
  3. stamps `Sequence` and `Cycle`;
  4. stores the current switch state as the next frame's start state;
  5. publishes the slot with one `Interlocked.Exchange` of the slot index;
  6. raises `FrameReady`.

  This is a single-producer triple buffer: the emulator never waits, and an unconsumed ready slot is overwritten by the next VBlank (latest wins). The switch log is written straight into the back slot, so publishing it copies nothing.

```csharp
public sealed class CapturedFrame<TState> where TState : class
{
    public ulong Sequence { get; }            // 0 means none yet; published frames start at 1
    public ulong Cycle { get; }               // VBlank start (or RequestFrame)
    public ulong FrameStartCycle { get; }
    public TState State { get; }              // machine-specific: memory snapshot, glyphs, start switches
    public ReadOnlySpan<DisplaySwitchEvent> SwitchLog { get; }
    public bool LogOverflowed { get; }
    public ReadOnlySpan<VideoWriteEvent> WriteLog { get; }   // reserved (§7.2.1); always empty in v1
    public bool WriteLogOverflowed { get; }
}
```

- **Sequence is a `ulong`, like `Cycle`.** A sequence is never negative. `LatestSequence` is 0 until the first frame is published; published frames start at 1. `Interlocked.Exchange`, `CompareExchange`, and `Read` have `ulong` overloads since .NET 5, so the published sequence and `LatestSequence` need no signed packing. Acquire tickets stay `long` (0 is a free holder-table slot, §7.6).

- **Backing and validity.** `SwitchLog` and `WriteLog` are computed on each call from preallocated per-slot arrays plus a count (`events.AsSpan(0, count)`). No span is ever stored. Slots, and the `CapturedFrame` objects in them, are reused by the triple buffer, so a `CapturedFrame` and anything read from it are valid only while the caller holds the slot: inside `IVideoScanner.Scan`, or while holding a `CapturedFrameLease` (§11.6). Keeping a reference after that means reading a later frame.

- **Memory is snapshotted once per frame.** The off-thread layers never read live RAM: doing so would tear, because the CPU keeps writing while they work. A program that rewrites a line after it has been drawn (racing the beam) shows the end-of-frame contents in v1.

#### 7.2.1 Reserved extension point: the video-page write log (beam racing)

Josh wants beam-racing games supported eventually; it isn't a v1 priority. The contracts reserve the hook now so adding it later changes no public signature:

```csharp
public readonly record struct VideoWriteEvent(uint CycleInFrame, uint Address, byte Value, VideoMemoryBank Bank);

public enum VideoMemoryBank : byte { Main, Aux /* IIgs: E0, E1 appended by that spec */ }

public interface IVideoWriteLog
{
    /// Emulator thread only. Appends a write that landed in a captured video region.
    /// No allocation, no lock. Not installed in v1.
    void Record(uint address, byte value, VideoMemoryBank bank);
}
```

- `CapturedFrame<TState>` already carries `WriteLog` and `WriteLogOverflowed` (below). In v1 no `IVideoWriteLog` is installed, so `WriteLog` is always empty and capture cost is unchanged.
- **Snapshot semantics with the write log on.** The scanner needs memory as it was at the *start* of the frame window, so the capture keeps the previous VBlank's snapshot as this frame's base (the slots already hold it) and the log records every video-region write since then. The scanner starts from the start-of-window memory and applies each write whose `CycleInFrame` is at or before the fetch, exactly as it applies switch events. The scanner still never reads live RAM.
- **Hot-thread cost when enabled.** One range check on video-region writes plus one 12-byte append into the back slot (budget ≤ 5 ns, like the switch log). A bus write hook in the physical RAM write path calls `Record` only when the address is in a captured region. The capacity and overflow rules mirror the switch log (overflow falls back to end-of-frame contents for the rest of the frame).
- The scanner contract (§7.3) already takes the whole `CapturedFrame`, so turning this on is an implementation change in the capture and scanner, plus a profile or debugger toggle.

### 7.3 Layer 1b: the scanner

```csharp
public interface IVideoScanner<TState> where TState : class
{
    /// Consumer side. Replays the captured frame into a ScanFrame. No allocation.
    void Scan(CapturedFrame<TState> frame, ScanFrame destination);
}
```

- The scanner walks the visible lines fetch by fetch. On the IIe that is one fetch per CPU cycle, during the 40 cycles of each 65-cycle line that carry picture. It applies every log event whose `CycleInFrame` is at or before the fetch's cycle. A switch change therefore takes effect at the exact column it precedes, on the exact line.
- For each fetch it records the bits that leave the character generator or the graphics shifter: 7 video bits (glyph row after inverse, flash, ALTCHAR, and ALTGLYPH for text; memory bits for graphics), bit 7 (for the hi-res delay), the aux bits when 80-column or double-width modes are active, and the mode in effect. For each line it records whether the color burst gate was open, which comes from TEXT at the burst point in horizontal blanking (§8.1.5).
- It uses `ScannerAddress` (§8.1.6), the same pure address function the floating bus uses, so the scan and the floating bus always agree.
- It never touches the machine. Its only input is the captured frame, and that is enforced by its signature.
- **`ScanFrame`** is a sealed class preallocated once per hub and reused for every scan. It is backed by fixed arrays: a `ScanFetch[]` of 192 × 40 fetch records (`readonly record struct ScanFetch(byte MainBits, byte AuxBits, bool Bit7, ScanMode Mode)`) and a `ScanlineFlags[]` of 192 per-line flags (burst gate, text, and lo-res). It exposes them as `ReadOnlySpan<ScanFetch> Line(int y)` and `ReadOnlySpan<ScanlineFlags> LineFlags` for the outputs, which read it synchronously under the hub lock. It is never handed to consumers.
- It merges `SwitchLog` and `WriteLog` by `CycleInFrame` during replay. In v1 the write log is empty, so this is a no-op branch, but the merge is implemented and tested from the start (§14.27) so the beam-racing upgrade (§7.2.1) needs no scanner rework.

### 7.4 Layer 2: output connectors and signals

```csharp
// Signals: marker interfaces carry the compatibility rules.
public interface IVideoSignal
{
    ulong Sequence { get; }
    ulong Cycle { get; }
    uint BorderColor { get; }                 // BGRA8888, opaque; Pocket2e reports 0xFF000000
    int PixelAspectX { get; }                 // source PAR horizontal term; Pocket2e reports 1; not DAR
    int PixelAspectY { get; }                 // source PAR vertical term; 1:2 Pocket2e, 1:1 square, 2:1 wide, 5:6 VGA; not DAR
}

public interface ICompositeSignal : IVideoSignal
{
    int DotsPerLine { get; }                  // 560
    int Lines { get; }                        // 192
    int StrideWords { get; }                  // 9
    ReadOnlyMemory<ulong> Dots { get; }       // packed LSB-first, see below
    ReadOnlyMemory<ScanlineFlags> LineFlags { get; }   // one per line
}

public interface IRgbSignal : IVideoSignal
{
    int Width { get; }
    int Height { get; }
    int Stride { get; }                       // pixels per row
    ReadOnlyMemory<uint> Pixels { get; }      // finished Bgra8888, alpha 0xFF; palette already applied by the output
}

[Flags]
public enum ScanlineFlags : byte { None = 0, ColorBurst = 1, Text = 2, LoRes = 4 }

// Outputs.
public interface IVideoOutput : IDisposable
{
    string Name { get; }                      // "composite", "rgb"
    Type SignalType { get; }                  // typeof(ICompositeSignal) or typeof(IRgbSignal)

    /// Raised on the emulator thread right after a frame is published. The argument
    /// is the sequence number. Handlers must not block and must not call back into
    /// the machine; marshal to your own thread.
    event Action<ulong>? FrameReady;

    ulong LatestSequence { get; }

    /// If the machine is running, a no-op (the next VBlank is at most one frame away).
    /// Otherwise captures through IMachineDispatcher.Post (inline when quiescent).
    void RequestFrame();

    VideoPipelineStats GetStats();

    /// Typed dispatch for UI code that holds an output as IVideoOutput.
    TResult Accept<TResult>(IVideoOutputVisitor<TResult> visitor);
}

public interface IVideoSignalSource<TSignal> : IVideoOutput
    where TSignal : class, IVideoSignal
{
    bool TryAcquireLatestSignal(out SignalLease<TSignal> signal);

    /// Shared per (sequence, this output, provider Id, provider Options). The
    /// constraint makes an incompatible provider a compile error.
    bool TryAcquireLatestFrame(IFrameProvider<TSignal> provider, out VideoFrame frame);
}

public interface IVideoOutputVisitor<TResult>
{
    TResult Visit<TSignal>(IVideoSignalSource<TSignal> output)
        where TSignal : class, IVideoSignal;
}
```

- **Concrete outputs:** `Composite560Out : IVideoSignalSource<ICompositeSignal>`, producing pooled `Composite560Signal` objects, and `RgbOut : IVideoSignalSource<IRgbSignal>`, producing pooled `RgbSignal` objects.
- **Who maps colors (rule, Josh 2026-11-11).** RGB and newer outputs (`RgbOut`, `PocketGsRgbOut`, a future `HdmiOut`/`DisplayPortOut`) emit *finished* BGRA8888. Mapping hardware color numbers to RGB is the output's job, because on real hardware the card or chip did it: the Video-7 drives a fixed 16-color RGBI table (it physically output digital RGBI, and the RGBI-to-BGRA mapping is that table), and the IIgs VGC looks colors up in its 12-bit palette. Composite outputs, by contrast, emit dots, and the monitor (frame provider) decodes color. `RgbFrameProvider` is therefore a pass-through plus optional cosmetic options (§7.5, §9.1).
- **Multiple outputs are normal.** Each output is a machine component (`machine.GetComponents<IVideoOutput>()`). All outputs on a machine share one captured frame and one scan per sequence. Each generates its own signal at most once per sequence.
- **The composite dot layout (`Composite560Signal`).** 192 lines × 560 dots, one dot per 14.318 MHz dot-clock period of the active line. Each line is 9 64-bit words (576 bits). Dot *x* is bit `x & 63` of word `x >> 6`, LSB-first, matching the order the Apple II shifts video bytes out. Bits 560–575 are zero. A frame is 13,824 bytes of dots plus 192 bytes of line flags. The dot order is defined on word bits and so doesn't depend on byte order. A byte view of the words (`MemoryMarshal.AsBytes(Dots.Span)`, for example for a GPU texture upload) assumes little-endian; code that takes one asserts `BitConverter.IsLittleEndian`.
- **Why packed bits rather than a byte per dot (107,520 bytes, 7.8× more):**
  - The dot stream is cached and read by every frame provider, so small wins: 13.8 KB stays in L2.
  - Generation is bit-oriented: a hi-res byte becomes 14 dots, a 40-column glyph row 14 dots, an 80-column or DHR byte 7 dots, each through a small table and a shift into a 64-bit accumulator, with no per-dot branch.
  - The NTSC provider's 4-dot window is a shift and a mask. The greyscale-family providers expand 8 dots to 8 pixels through a 256-entry table.

### 7.5 Layer 3: frame providers and compile-time pairing

```csharp
public interface IFrameProvider<in TSignal> where TSignal : class, IVideoSignal
{
    string Id { get; }                        // "greyscale", "greenscale", "amberscale", "ntsc", "rgb"
    string DisplayName { get; }

    /// Immutable. Phosphor and RGB defaults are exact. NTSC defaults are the filtered picture
    /// with crisp text and crisp lo-res. Goldens pin each option set they name.
    FrameProviderOptions Options { get; }

    VideoFrameGeometry GetOutputGeometry(TSignal signal);

    /// Consumer side. Allocates nothing. Writes GetOutputGeometry(signal).Height rows of
    /// Width pixels at Stride; throws ArgumentException if
    /// bgraOutput.Length < Stride * Height.
    void Provide(TSignal signal, Span<uint> bgraOutput);
}

public readonly record struct VideoFrameGeometry(int Width, int Height, int Stride);   // Stride in pixels

/// Reserved extension point for monitor fidelity (decided Q8). Value equality (records)
/// lets the hub share frames between consumers with equal options.
/// Phosphor and RGB defaults are exact. NTSC defaults to NtscDecoder.FilteredYiq
/// with crisp text (MonochromeTextLines = true) and crisp lo-res (CrispLoRes = true).
public abstract record FrameProviderOptions
{
}

public sealed record MonochromeOptions : FrameProviderOptions
{
    public MonochromeMode Mode { get; init; } = MonochromeMode.RawDots;
    public bool MonochromeTextLines { get; init; } = true;
}

public enum MonochromeMode : byte { RawDots, Shaded }

public sealed record NtscOptions : FrameProviderOptions
{
    public NtscDecoder Decoder { get; init; } = NtscDecoder.FilteredYiq;
    public int ColorKillerLagLines { get; init; }                             // 0 = no lag
    public bool MonochromeTextLines { get; init; } = true;
    public bool CrispLoRes { get; init; } = true;
}

public sealed record RgbOptions : FrameProviderOptions
{
    public Video7HiResDecode HiResDecode { get; init; } = Video7HiResDecode.SelectiveFill;
}

public sealed record DisplaySurfaceOptions
{
    public DisplaySurfaceKind Kind { get; init; } = DisplaySurfaceKind.Crt;
    public bool ScanlineGaps { get; init; }                                   // CRT cosmetic; false = exact
    public bool PhosphorSoftening { get; init; } = true;                      // CRT RGB text softening
    public float Brightness { get; init; } = 1.0f;                            // 1.0 = exact pass-through; UI/CLI 0…100, 50 neutral
    public float Contrast { get; init; } = 1.0f;                              // 1.0 = exact pass-through; UI/CLI 0…100, 50 neutral
    public float Sharpness { get; init; } = 1.0f;                             // 1.0 = exact pass-through; UI/CLI 0…100, 50 neutral
    public float Saturation { get; init; } = 1.0f;                            // 1.0 = exact pass-through; UI/CLI 0…100, 50 neutral
    public float Tint { get; init; }                                          // 0.0 = exact pass-through; UI/CLI -100…100, 0 neutral
    public float Gamma { get; init; } = 1.0f;                                 // 1.0 = exact pass-through; UI/CLI 0…100, 50 neutral
    public float ColorTemperature { get; init; }                              // 0.0 = exact pass-through; UI/CLI -100…100, 0 neutral
}

public enum Video7HiResDecode : byte { SelectiveFill, PairFill, IsolatedBit }

public enum NtscDecoder : byte { FourDotWindow, FilteredYiq }

public sealed class GreyscaleFrameProvider : IFrameProvider<ICompositeSignal> { /* ... */ }
public sealed class GreenscaleFrameProvider : IFrameProvider<ICompositeSignal> { /* ... */ }
public sealed class AmberscaleFrameProvider : IFrameProvider<ICompositeSignal> { /* ... */ }
public sealed class NtscFrameProvider : IFrameProvider<ICompositeSignal> { /* ... */ }
public sealed class RgbFrameProvider : IFrameProvider<IRgbSignal> { /* ... */ }

public static class FrameProviders
{
    /// Immutable catalog: every provider compatible with TSignal, for panel dropdowns.
    public static IReadOnlyList<IFrameProvider<TSignal>> For<TSignal>() where TSignal : class, IVideoSignal;
    public static bool TryGet<TSignal>(string id, out IFrameProvider<TSignal> provider) where TSignal : class, IVideoSignal;
}
```

- **Typed code can't pair things wrong.** `composite.TryAcquireLatestFrame(new RgbFrameProvider(), out _)` fails to compile (CS1503), because `RgbFrameProvider` is not an `IFrameProvider<ICompositeSignal>`. The same goes for `NtscFrameProvider` on `RgbOut`.
- **UI code that holds an `IVideoOutput` reaches the typed world through `Accept(visitor)`.** Inside `Visit<TSignal>`, it offers `FrameProviders.For<TSignal>()`. The catalog is the only place with a runtime type switch, and it only lists compatible providers.
- **Providers are physical.** The greyscale family and NTSC accept composite only; RGB accepts RGB only. A future HDMI or DisplayPort output implements `IRgbSignal` if it is a plain digital RGB frame, or a new marker if its semantics differ.
- `IFrameProvider<in TSignal>` is contravariant, so a hypothetical provider written against `IVideoSignal` would accept any signal. None is planned. The `class` constraint matches `IVideoSignalSource<TSignal>` and keeps variance meaningful (variance applies only to reference type arguments). Signals are never ref structs: they are pooled, cached, and shared across threads, so `allows ref struct` is deliberately not used anywhere in these contracts.
- Providers are stateless, immutable, and shared by every output and machine in the process.
- **Options (reserved for fidelity work, decided Q8).** Each provider takes its options record in its constructor (`new NtscFrameProvider(new NtscOptions { ColorKillerLagLines = 3 })`), defaulting to that provider's default options, and exposes `With(options)` returning a new instance. `FrameProviders.For<TSignal>()` returns the default instances. The hub's frame cache key is (sequence, output, provider `Id`, `Options`), so two windows with equal options share one frame. Unimplemented values are accepted by the type system but rejected with `NotSupportedException` at construction. Fidelity work then either adds option values (when the effect is a variant of the same monitor) or adds a provider (when it is a different monitor). Temporal effects that need earlier frames (phosphor persistence) don't fit a stateless shared provider; they are a consumer-side post-pass or a later stateful-provider contract, not part of v1.
- **NTSC defaults and row decode.** `NtscOptions` defaults to `FilteredYiq` with `MonochromeTextLines` and `CrispLoRes` both on. Turning both crisp options off gives the plain composite picture. `FourDotWindow` stays available. `FilteredYiq` picks a decode per row: burst off, or `Text` with `MonochromeTextLines` on, is white monochrome; `Text` otherwise is the current filtered decode; `LoRes` is exactly what `FourDotWindow` draws with the same options, including crisp lo-res; anything else (hi-res and double hi-res) keeps the filtered white and recolors dots away from white. When `CrispLoRes` is on, a burst-on `LoRes` row is drawn from the 4-dot output of the same row, with each dot's color taken from inside its own 7-dot cell. Cells start at dot 0. For dot `x` with `r = x % 7`, the color is the 4-dot color at `x` when `r >= 3`, and the 4-dot color at `x - r + 3` when `r < 3`. That rule covers lo-res and double lo-res with either decoder.

### 7.6 `VideoFrame` and `SignalLease<TSignal>` (the leases)

```csharp
public readonly struct VideoFrame : IDisposable
{
    private readonly FrameSlot? slot;         // pooled, owned by the hub
    private readonly long ticket;             // unique per acquire

    public VideoFrameInfo Info { get; }       // Sequence, Cycle, Width, Height, Stride, BorderColor, PixelAspectX, PixelAspectY; always Bgra8888

    /// Throws ObjectDisposedException if this lease was released (or is default).
    public ReadOnlyMemory<uint> Pixels =>
        slot is not null && slot.IsHeld(ticket) ? slot.Pixels : throw new ObjectDisposedException(nameof(VideoFrame));

    /// Releases this lease's ticket. Idempotent: a second call, a call on a copy, or a
    /// call on default(VideoFrame) does nothing.
    public void Dispose() => slot?.Release(ticket);
}

public readonly struct SignalLease<TSignal> : IDisposable where TSignal : class, IVideoSignal
{
    // Same slot + ticket scheme; Signal throws ObjectDisposedException once released.
    public TSignal Signal { get; }
    public void Dispose();
}

public readonly record struct VideoFrameInfo(ulong Sequence, ulong Cycle, int Width, int Height, int Stride, uint BorderColor = 0xFF000000, int PixelAspectX = 1, int PixelAspectY = 2);
```

- **Border color.** Every `IVideoSignal` and `VideoFrameInfo` carries `BorderColor` as opaque BGRA8888. `VideoPipelineHub` copies it from the signal when it publishes a signal and when it publishes a decoded frame, so a consumer can read `frame.Info.BorderColor` without leasing the signal. The value is a scalar on the pooled signal and the info struct: no per-frame allocation, no new lock, and no change to pooling or lease lifetimes. Pocket2e `Composite560Signal` and `RgbSignal` report opaque black `0xFF000000`. `$C034` is not bound on Pocket2e for the border; `CharacterDevice` already uses `$C034` as `RDGLYPHRD`. A future PocketGS VGC output can supply the color decoded from `$C034` bits 0–3. `VideoWindow` paints the container behind the screen `Image` with this color and keeps that container black when the display is blank or the machine is off. `BorderColor` is not part of `DisplayFrameHints`.

- **Source pixel aspect ratio (`PixelAspectX` : `PixelAspectY`).** Every `IVideoSignal` and `VideoFrameInfo` carries the **pixel aspect ratio (PAR)** hint as a rational pair: the horizontal-to-vertical shape of a single source pixel. `1:2` means 1:2 non-square dots that are twice as tall as they are wide. `1:1` means square pixels. `2:1` means wide pixels, as on an interlaced 320×400 source. `5:6` is a fractional pair such as VGA 320×200 / 640×400. This is **not** the whole visible display aspect ratio (DAR), such as 4:3 or 16:9. `VideoPipelineHub` and `VideoLeasePool` copy both terms from the signal when they publish a signal and when they publish a decoded frame, so a consumer can read `frame.Info.PixelAspectX` and `frame.Info.PixelAspectY` without leasing the signal. The values are scalars: no per-frame allocation, no new lock, and no change to pooling or lease lifetimes. Pocket2e `Composite560Signal` and `RgbSignal` report `1:2`. A future square-pixel progressive signal reports `1:1`. The defaults on `VideoFrameInfo` are `1` and `2`. Display Surfaces take this pair when they choose presented geometry and the presented pixel-aspect pair (§9.1).

- **Why a `readonly struct`.** Acquiring allocates nothing. A class lease would allocate per acquire, or, if pooled, a stale reference would point at a recycled lease. A `ref struct` can't cross an `await` or a dispatcher callback. Being `readonly` means no defensive copies under `using var`, `in`, or readonly fields.
- **Ticket-based release.** A frame buffer is shared: one cached frame can be leased to several consumers at once, so a per-slot generation alone can't tell a second dispose of a copy from a different consumer's release. Instead:
  - Each acquire takes a unique ticket (`Interlocked.Increment` on a per-hub `long` counter) and records it in the slot's **fixed holder table** (`long[16]`, preallocated; a free entry is 0) with a compare-and-swap.
  - `Dispose` does a compare-and-swap of its ticket back to 0. If the ticket isn't found, nothing happens, so double dispose, disposing a copy, and `default` are all harmless and can never release someone else's hold.
  - A buffer returns to its pool only when its holder table is empty and it is no longer the cache entry for the latest sequence.
  - If a buffer already has 16 holders, or every buffer in a pool (3 growing to 8) is held, the acquire returns false and `PoolExhausted` is counted and logged (§10).
  - `SignalLease<TSignal>` uses the same slot, ticket, and holder-table scheme.
- **`ReadOnlyMemory<T>`, not `Span<T>`.** A lease may be held across an `await` or handed to a dispatcher callback, which a span (a `ref struct`) can't do. Consumers take `.Span` once inside the method that does the copy, upload, or decode, never per pixel (`.Span` costs a type check and slice per call).
- **Validity of lease memory (rule).** Memory taken from a lease (`Pixels`, the signal's `Dots`, `LineFlags`, or `Pixels`, or the `Signal` object itself) is valid only until that lease is disposed. Consumers never store it beyond the lease. The ticket check guards each access through the lease, but not a `ReadOnlyMemory<T>` already copied out, so this is a rule, backed by the Debug fill below and test §14.31.
- **No writes (rule).** Lease buffers are shared between consumers. Never write through them, including through `MemoryMarshal.TryGetArray` or `MemoryMarshal.AsMemory` on the returned `ReadOnlyMemory<T>`.
- **Debug poisoning.** In Debug builds a pool fills a buffer with `0xDEADBEEF` (dots, flags, and pixels alike, as their element type allows) when it is freed, so a use after dispose shows up as an obvious pattern in tests (§14.12 and §14.31 run in Debug).
- **Ownership and pools (rule).** All pixel, dot, flag, captured-memory, and event buffers are plain arrays (`uint[]`, `ulong[]`, `ScanlineFlags[]`, `byte[]`, `DisplaySwitchEvent[]`, `VideoWriteEvent[]`) of exactly the needed length, owned by that machine's hub or its slot pools. Not `ArrayPool<T>.Shared`: it returns oversized arrays (breaking length and stride arithmetic), shares buffers across machines, and can't track holders. Not `IMemoryOwner<T>`: it adds a disposable reference object per rent. Pooled memory leaves the hub only through a lease.
- A buffer is never reused while any lease on it is outstanding. Consumers dispose within one present (`using var frame = ...`).

### 7.7 Threading

1. **Emulator thread:** switch logging, VBlank capture and publication, `FrameReady`, and floating-bus reads. Nothing else, and no locks.
2. **Consumer side:** each machine has one `VideoPipelineHub` component that holds the consumer side of the triple buffer, the scan cache, and every output's signal and frame caches. All of it is serialized by one `System.Threading.Lock`, which the emulator thread never takes. The first consumer that needs a scan, signal, or frame for a sequence does the work on its own thread under that lock. Later requests for the same key are cache hits. A second consumer that arrives mid-work waits for it, bounded by one scan, one signal, and one provide, rather than duplicating it.
3. **`FrameReady`** subscribers are stored in an immutable array replaced on subscribe or unsubscribe (custom event accessors), so dispatch allocates nothing (no `GetInvocationList()`). Each handler runs in its own `try`/`catch` (§10).
4. **`RequestFrame()`** checks `IMachine.State`. When `Running`, it does nothing. Otherwise it calls `IMachineDispatcher.Post(CaptureAndPublish)`, which runs inline when the machine is quiescent, so capture always happens on the machine thread.
5. **Locks** use `System.Threading.Lock` (`private readonly Lock gate = new();`), never `object`. This is the repository style rule for all new code. A few older types still lock on `object` fields, and #402 migrates them.

### 7.8 Ownership, lifecycle, and multi-machine

- **The machine builder registers the video components.** `MachineBuilder` gains `AddComponentFactory<T>(Func<IMachine, T> factory)`, which runs after device initialization and adds the result as a component.
  - `builder.WithVideoPipeline(profile)` registers the `VideoPipelineHub`, the machine family's scanner, and one output per connector.
  - Every Pocket2 machine gets `Composite560Out`. `RgbOut` is added only when the profile enables the RGB card (§8.2).
  - Consumers enumerate `machine.GetComponents<IVideoOutput>()` or have outputs injected. Views never resolve anything through a static.
- **The machine disposes them.** `IMachine` gains `IDisposable`. `Machine.Dispose()` stops the run loop, then disposes every `IDisposable` component in reverse registration order. Disposing the hub unsubscribes from VBlank, releases `FrameReady` handlers, and returns pooled buffers once outstanding leases are disposed.
- **Profile reload means a new machine and new outputs.** Consumers reattach to the new machine's outputs. The old ones are disposed with the old machine, which removes the #319/#320 stale-attachment failure mode by construction.
- **No static mutable state.** `MachineVideoFrameSourceRegistry` is not adopted. Static, immutable tables (dot-expansion tables, palettes, the `FrameProviders` catalog, the `ScannerAddress` tables) are fine. `DefaultCharacterRom` exposes `public static ReadOnlySpan<byte> RomData { get; }` over a private static readonly array, replacing `GetRomData()`. `CharacterDevice` copies it into its own array (`RomData.CopyTo(rom)`), so two machines never share a mutable array. A span is used rather than `ReadOnlyMemory<byte>` because `MemoryMarshal.TryGetArray` on a `ReadOnlyMemory<byte>` would hand back the shared writable array, and a span returned from a static property can't be stored.

### 7.9 Type shapes

- **Type shapes (rule).** Types that own pooled memory or leases (`CapturedFrame<TState>`, the `VideoFrame` and `SignalLease<TSignal>` slot holders, and the pools) are `sealed class`es, not records: a `with` expression would copy buffer ownership, and value equality would compare those array references, which looks meaningful but isn't. Immutable values with no ownership (`VideoFrameGeometry`, `ScanFetch`, the provider `Options` records, profile and config shapes) are records or `readonly record struct`s. C# 15 `closed` is only for hierarchies that will never grow. Signal formats stay open through the marker interfaces so IIgs and HDMI outputs can be added later.

## 8. Per-machine video

### 8.1 Pocket2 (II through IIc family)

#### 8.1.1 Captured state and the character set

**`Pocket2CapturedState`:**

```csharp
public sealed class Pocket2CapturedState
{
    private readonly byte[] main = new byte[0x5C00];     // $0400-$5FFF
    private readonly byte[] aux = new byte[0x5C00];
    private readonly byte[] glyphs = new byte[0x1000];

    public ReadOnlySpan<byte> Main => main;
    public ReadOnlySpan<byte> Aux => HasAux ? aux : default;
    public ReadOnlySpan<byte> Glyphs => glyphs;
    public bool HasAux { get; }
    public DisplaySwitchState StartSwitches { get; }      // value type: one bit per DisplaySwitch
    public bool FlashOn { get; }
}
```

The arrays are owned by the slot. Capture writes into them with `CopyTo` from the physical RAM span (internal writer, emulator thread only). The scanner reads them synchronously through the `ReadOnlySpan<byte>` properties, which is why spans, not `ReadOnlyMemory<byte>`, are right here; slot ownership is what keeps them tear-free.

| Field | Size | Source at capture |
|---|---|---|
| `Main` | `$0400`–`$5FFF` (23,552 B) | Physical main RAM (`IMainMemoryProvider.MainRam`). Falls back to side-effect-free DMA bus reads only when physical RAM isn't exposed. Never read through the MMU. |
| `Aux` | `$0400`–`$5FFF` (23,552 B) | `IExtended80ColumnDevice.AuxiliaryRam`, when present. `HasAux` is false otherwise. |
| `Glyphs` | 4,096 B | `ICharacterDevice.CopyEffectiveGlyphs`, copied only when `GlyphVersion` changed. |
| `StartSwitches` | — | Every `DisplaySwitch` value at the frame window's start. |
| `FlashOn` | — | Toggled every 16 VBlanks (~1.9 Hz), advanced only by VBlank captures, not `RequestFrame`. |

Per slot: about 51 KB of state plus 32 KB of switch log, so about 250 KB per machine. The snapshot copies (main plus aux) measured 1.0 µs.

**Character set and custom glyph banks:**

- **The character device is the only owner of glyphs.** The video path never loads, caches, or falls back to a character ROM itself.
- The built-in charset `pocket2-charset.rom` (`DefaultCharacterRom`) is Josh's own C#-generated, hand-edited Pocket2 character set, including MouseText. It is not an Apple ROM image; it is the project's legitimate default. When a profile names no character ROM, `CharacterDevice` loads it at build time.
- `ICharacterDevice` gains:

  ```csharp
  /// Incremented whenever the effective glyph table changes: LoadCharacterRom,
  /// any glyph RAM write (WriteGlyphRam, or HotLoadGlyphData/HotLoadCharacter with
  /// target GlyphRam), a glyph ROM hot load (HotLoadGlyphData/HotLoadCharacter with
  /// target GlyphRom), an ALTGLYPH1/ALTGLYPH2 toggle, or Reset() clearing an enabled
  /// ALTGLYPH overlay.
  long GlyphVersion { get; }

  /// Copies the 4 KB effective glyph table: bank 1 ($000-$7FF) from glyph RAM when
  /// ALTGLYPH1 is on, otherwise from the character ROM; bank 2 ($800-$FFF) likewise
  /// for ALTGLYPH2. An unloaded ROM bank is copied as zeros. Throws ArgumentException
  /// if destination.Length < 4096. Allocates nothing.
  void CopyEffectiveGlyphs(Span<byte> destination);
  ```

- Custom glyph banks therefore flow to the screen automatically. Today they don't (§2). ALTGLYPH toggles mid-frame are also in the switch log, so the scanner applies them at the right fetch. A mid-frame glyph *RAM* write falls under the write-log upgrade path (§7.2).
- The video path no longer uses `CharacterRomChanged` or `ICharacterDevice.OnVBlank`. They stay for other consumers (`CharacterPreviewWindow`, the glyph editor) until those move to `GlyphVersion`.

#### 8.1.2 Scanner: `Pocket2VideoScanner`

- It replaces the scanning half of `Pocket2VideoRenderer`. It reads `ReadOnlySpan<byte>` views over the captured `Main`, `Aux`, and `Glyphs`, indexed as `address − 0x0400`. There are no `Func<ushort, byte>` delegates.
- It applies inverse, flash, NOFLASH, ALTCHAR, and ALTGLYPH, because the real character generator does that before the signal leaves the machine.
- Its output is the preallocated `ScanFrame` (§7.3): per line, 40 `ScanFetch` records (main bits, aux bits, bit 7, mode), plus the burst-gate flag.
- The 11-parameter `IVideoRenderer.RenderFrame` and the `IVideoRenderer` interface are deleted.

#### 8.1.3 `Composite560Out`: dots per mode

| Mode (per fetch, after replay) | Dots |
|---|---|
| 40-column text | Each glyph row is 7 dots, each doubled, so 14 dots per character. |
| 80-column text | 7 dots from aux, then 7 dots from main, per column pair. |
| Lo-res | Each block is 14 dots. The block's 4-bit color is repeated as a dot pattern phase-locked to the absolute dot position (*x* mod 4), so a color monitor recovers the 16 lo-res colors exactly and a monochrome monitor shows the pattern, as on real hardware. |
| Double lo-res | 7 dots each from aux and main, with the aux nibble rotated by one bit, per the IIe hardware. |
| Hi-res | Bits 0–6 of each byte become 7 pixels of 2 dots each (14 dots). When bit 7 is set the byte's dots are delayed by one dot, and the vacated first dot repeats the previous byte's last dot [Sather ch. 8]. |
| Double hi-res | 7 dots each from aux and main, bits 0–6, LSB first. Bit 7 is ignored. |
| Mixed | Graphics fetches for lines 0–159, text fetches for lines 160–191. |

Because the mode is per fetch, a mid-line switch change produces a mid-line mode change in the dots.

#### 8.1.4 Generation without allocation

`Composite560Out` writes 9 words per line through small lookup tables and a 64-bit accumulator. It allocates nothing and keeps no state between frames other than its pools.

#### 8.1.5 Color burst

On a real IIe, the color burst is a 14-cycle sample of the color reference. The IOU gates it on after horizontal sync, during horizontal blanking, once per scanline. The gate (CLRGATE') never opens while the TEXT soft switch is set [Sather ch. 8, p. 8-16].

- **TEXT set (all-text display):** no burst on that line. A color monitor's color killer turns color decoding off, so text appears as clean white dots with no color fringing.
- **TEXT clear (graphics, including mixed mode):** burst on that line, *including* the four text rows at the bottom of a mixed display. A color monitor therefore shows those text rows with green and violet fringes (and white where dots run together). This is real IIe behavior, not a bug [Sather ch. 8].
- The scanner evaluates TEXT from the replayed log at each line's burst point, so a program that flips TEXT mid-frame gets burst on exactly the right lines. `Composite560Out` copies the result into `ScanlineFlags.ColorBurst`. The same burst-sample switches set `ScanlineFlags.Text` on a full text line or a mixed text row, and `ScanlineFlags.LoRes` on a graphics row with `HIRES` off. The flag describes the whole row.

#### 8.1.6 Floating bus

- A read that the bus resolves to "floating" (today `FloatingBusValue` in `CompositeIOTarget` and `MainBus`) returns the byte the video circuit is fetching during that cycle, as on a real IIe.
- It is computed on the hot thread, without a scanner:
  1. Take `cycleInFrame = scheduler.Now − frameStartCycle`, and derive the vertical count (`cycleInFrame / 65`, mod 262) and horizontal count (`cycleInFrame % 65`).
  2. Call `ScannerAddress.Compute(vertical, horizontal, liveSwitches)`, a pure, table-driven function that implements the IIe video address summation [Sather ch. 5], including the horizontal-blanking addresses.
  3. Read physical RAM (main, or aux where applicable) at that address directly.
- The live state is correct here because the hot thread *is* "now".
- `ScannerAddress` is shared with `Pocket2VideoScanner`, so the floating bus and the picture always agree.
- The budget is ≤ 20 ns per floating-bus read, with no allocation.

### 8.2 IIe RGB card (optional motherboard device)

- **Modeled as an optional motherboard device**, not a slot card: `[DeviceType("rgb-card")]`, added and configured by the profile. This is an approved simplification. Real cards sat in the auxiliary slot or tapped the video signal, and nothing software-visible depends on the slot.
- It contributes `RgbOut : IVideoSignalSource<IRgbSignal>`, which colors the shared scan the way the card does and emits finished BGRA (§7.4). `Composite560Out` stays live alongside it.
- **First model: Video-7 RGB-SL7 (decided Q10).** Apple's Extended 80-Column Text/AppleColor card is the same design sold under license. AppleWin treats the two as one card (`Apple` is an alias of `Video7_SL7`). The facts below are the record 9b, 9c, and 9d implement and golden-test from. AppleWin was used only as a behavioral reference; none of its code is reproduced here.
- **Built to extend:** the protocol decoder and mode register are shared code; later cards (Le Chat Mauve Eve/Féline, etc.) add their modes and color tables incrementally on the same `RgbOut` shape.

#### 8.2.1 Card variant and which modes belong to the first model

The modeled card is the Video-7 RGB-SL7 / AppleColor card. Its RGB-only modes are part of the card, including the foreground/background modes that Apple's manual omits and the Video-7 manual documents.

| Mode | How it is selected | What it shows | Slice |
|---|---|---|---|
| 40-column text, switch color | TEXT on, 80COL off, AN3 on (AN3 = 1) | Glyph bits 0–6, bit 6 leftmost, matching `ScanFetch` and `Composite560Out`. A set bit is the text-switch color; a clear bit is black. Inverse and flash cells (character bit 7 clear, after the character generator) are black on white. | 9c |
| 80-column text | TEXT on, 80COL on | Same coloring and the same glyph bit order, 7 pixels per character, aux character then main character. Inverse is black on white. F/B color does not apply in 80-column text. | 9c |
| F/B 40-column text | TEXT on, 80COL off, AN3 off | Main text page `$0400`–`$07FF` holds characters. Glyph bit 6 is the leftmost dot. Aux at the same address holds colors: high nibble foreground, low nibble background. A set glyph bit is foreground; a clear bit is background. | 9c |
| Lo-res | TEXT off, HIRES off, 80COL off, AN3 on | 40×48 blocks, low nibble on the top four lines of the cell and high nibble on the bottom four, each block a flat color from §8.2.6. | 9c |
| Lo-res mixed with F/B text | TEXT off, HIRES off, MIXED on, 80COL off, AN3 off | Lines 0–159 are lo-res. Lines 160–191 are F/B 40-column text. | 9c |
| Double lo-res (MERES) | TEXT off, HIRES off, 80COL on, AN3 off (DHIRES; AN3 off) | 80×48 blocks. Aux nibble is the even column, main nibble the odd column. Low nibble is the top half of the cell, high nibble the bottom half. Apply the same aux-nibble rotate as §8.1.3. | 9c |
| 6-color hi-res | TEXT off, HIRES on, AN3 on, and not (80COL on and AN3 off) | 280×192. Bit 7 selects the palette pair and does **not** delay the byte. See §8.2.5. | 9c |
| F/B hi-res | TEXT off, HIRES on, 80COL off, AN3 off | Main hi-res bits are the picture, bit 7 ignored, no half-dot delay. Aux at the same address: high nibble foreground, low nibble background. A set bit is foreground; a clear bit is background. | 9c |
| DHGR 560×192 mono | DHGR fetch, mode register 3 | §8.2.5 | 9d |
| DHGR 140×192 color | DHGR fetch, mode register 0 | §8.2.5 | 9d |
| DHGR 160×192 color | DHGR fetch, mode register 1 | §8.2.5 | 9d |
| DHGR mixed | DHGR fetch, mode register 2 | §8.2.5 | 9d |

A DHGR fetch is TEXT off, HIRES on, 80COL on, and AN3 off. The four DHGR interpretations apply only then. The mode register itself can be programmed at any time (§8.2.2).

Mixed graphics (MIXED on, TEXT off) use graphics on lines 0–159 and text on lines 160–191, with the text rule taken from 80COL and AN3 at those fetches: 80-column switch-color text when 80COL is on; F/B 40-column text when 80COL is off and AN3 is off; switch-color 40-column text when 80COL is off and AN3 is on. DHGR mixed-with-text uses 80-column switch-color text, because DHGR requires 80COL on.

**Text color switches.** Two switches on the card select the normal-text color: both on = green (color 12), switch 1 on and switch 2 off = blue (color 6), switch 1 off and switch 2 on = amber (color 9), both off = white (color 15). The first model uses white. Inverse text is always black on white, independent of the switches. Source: Video-7 RGB-SL7 manual §1.1.4 and p. 3; AppleColor manual ch. 1 and the SW1/SW2 chart.

**What 9c must not treat as "clean hi-res" alone.** Q10's phrase "clean hi-res, lo-res, and text" is the AN3-on picture. With AN3 off and 80COL off, the same card shows F/B text and F/B hi-res. Those modes are part of this card, and 9c implements them.

**Aux color bytes are not in the current scan.** `ScanFetch.AuxBits` is zero for 40-column modes: `Pocket2VideoScanner` fills aux bits only when 80COL is on and the fetch is text or double hi-res. F/B 40-column text and F/B hi-res both run with 80COL off, so the current scan does not carry their aux color byte. `Pocket2CapturedState` does capture aux when the extended 80-column device is present. 9c has to carry that raw aux byte, both nibbles, on those fetches. The hi-res scan also drops bit 7 of an aux byte, and F/B colors use the whole byte.

#### 8.2.2 Mode-register protocol

The card has a 2-bit shift register. Call the bits F1 and F2. The register value used below is `mode = (F2 << 1) | F1`, so F1 is the low bit and F2 is the high bit.

- **Clock edge.** AN3 changing from clear to set clocks the register. On the IIe that is an access to `$C05E` (AN3 off) followed later by an access to `$C05F` (AN3 on). The clock samples 80COL as it stands at the `$C05F` access. A `$C05F` that does not follow a `$C05E`, and a repeated access that does not change AN3, do not clock. A `$C05E` alone does not clock.
- **Bit clocked in.** The bit shifted in is the inverse of 80COL: 1 when 80COL is off, 0 when 80COL is on. The auxiliary-slot signal the card sees is `~80COL`.
- **Shift direction.** The new bit enters F1, and the previous F1 moves to F2. After two clocks the first bit clocked is in F2 and the second is in F1.
- **Width.** Two bits. No other switch is an input to the register. TEXT, MIXED, HIRES, PAGE2, and 80STORE do not gate the clock. DHIRES does not gate the clock: DHIRES *is* AN3 off, and the manuals' driver sequences toggle AN3 while programming the register, so requiring DHIRES to be set would make the documented sequences impossible.
- **Other switches.** 80COL (`$C00C` off, `$C00D` on) is the data input. AN3 (`$C05E` off, `$C05F` on) is the clock. Reads and writes both operate AN3; 80COL is write-only.
- **Logging.** The card watches 80COL and AN3 on the emulator thread. When the register changes, it records `RgbMode0` (F1) and `RgbMode1` (F2) through `IDisplaySwitchLog`. `RgbMode0` is the low bit. A sequence that leaves the register unchanged logs nothing. `RgbOut` replays those events per fetch.

Mode mapping, after the clocks:

| F2 | F1 | `mode` | DHGR interpretation | AppleColor name |
|---|---|---|---|---|
| 0 | 0 | 0 | 140×192, 16 colors | Mode 2 |
| 0 | 1 | 1 | 160×192, 16 colors | (undocumented in Apple's manual; present on the hardware) |
| 1 | 0 | 2 | Mixed 560 and 140 | Mode 3 |
| 1 | 1 | 3 | 560×192 monochrome | Mode 1 |

Canonical sequences. Each "clock" is `$C05E` then `$C05F`. The final `$C05E` enables DHGR and does not clock. `$C00D` is 80COL on; `$C00C` is 80COL off.

| Mode | Sequence | Register after the clocks |
|---|---|---|
| 140×192 | `$C00D`, clock, clock, `$C05E` | 0 (two 0 bits) |
| 160×192 | `$C00D`, clock, `$C00C`, clock, `$C05E` | 1 |
| Mixed | `$C00C`, clock, `$C00D`, clock, `$C05E` | 2 |
| 560×192 | `$C00C`, clock, clock, `$C00D`, `$C05E` | 3 |

The manuals also set HIRES, clear MIXED, and set 80STORE before these sequences. Those steps put the machine in full-screen hi-res so the new DHGR picture is visible. They are not conditions of the clock. AppleWin clocks on the `$C05E`→`$C05F` transition and shifts in `!80COL`, with no DHIRES precondition. That matches the patent and the Video-7 sequences. Follow that.

**Sources.** US patent 4,631,692, "Detailed Description" and claims 5–6 (AN3 clocks, `~80COL` is the data, Table I sequences, F2/F1 map). Video-7 RGB-SL7 manual §6.4, §7.6.1–§7.6.3, and Appendix A (reset-then-set AN3; Flg1/Flg2; Appendix A bit columns). AppleColor manual ch. 6 (Mode 1, Mode 2, and Mode 3 sequences). AppleWin `RGB_SetVideoMode` behavior: clock only on `$C05E` then `$C05F`, shift in the inverse of 80COL, mode 0/1/2/3 = 140/160/mixed/560.

**Disagreements.**

- The earlier text of this section said the clock happens "with DHIRES set" and on "toggling AN3". The patent, the Video-7 sequences, and AppleWin clock on the AN3 clear-to-set edge, and they do not require DHIRES. This section follows the patent.
- A 1986 AAL article says the register is clocked by lowering AN3. The patent, both card manuals' "reset and then set AN3" wording, and AppleWin clock on the following rise. This section follows the patent.
- Video-7 RGB-SL7 manual §7.6.4 prints the mixed-mode sequence as two clocks with 80COL off, and says that sequence sets both flags to 1. That is the 560×192 sequence. The same manual's Appendix A lists mixed as F2=1, F1=0, and the patent and the AppleColor manual give the mixed sequence as 80COL off, clock, 80COL on, clock. This section follows Appendix A, the patent, and the AppleColor manual.
- The patent's prose address list swaps some `$C05E`/`$C05F`/`$C00C` meanings. The IIe soft-switch addresses in the card manuals are the ones to implement: `$C05E` AN3 off, `$C05F` AN3 on, `$C00C` 80COL off, `$C00D` 80COL on.
- AppleWin issue 850 records erratic clocking on one Le Chat Mauve IIc adapter. That adapter is out of scope. The IIe card follows the patent.

#### 8.2.3 Power-on and reset

- **Power-on.** F1 and F2 come up set, so the mode register is 3 (560×192 monochrome). Patent 4,631,692: the shift-register set inputs are tied to a power-on RC circuit, and the hardware powers on in 560×192. Video-7 RGB-SL7 manual §7.6.1: 560×192 is the default double hi-res mode at power-up. A program that enables DHGR without the AN3 clock sequence therefore shows monochrome DHGR. That is the hardware result reported for Neuromancer and the Wings of Fury title screen on an AppleColor card (AppleWin issue 1435 and the Reddit report it cites).
- **Machine reset.** Reset does not change F1 or F2. The patent's set circuit is a power-on RC network, and the IIe RESET line is not the auxiliary-slot power-on event. AN3 itself comes up set (AN3 on) at power-up and at reset (Video-7 manual §6.4), which turns DHGR off, but the register keeps its value. The next DHGR enable shows whatever mode was last clocked in, or 560×192 if nothing has been clocked since power-on.
- **AppleWin disagrees.** AppleWin initializes the mode to 0 (140×192) and `RGB_ResetState` sets it back to 0, including on machine reset. Issue 1435 is open against that default. This record follows the patent and the Video-7 manual, not AppleWin's default. 9b's power-on and reset tests use register value 3, and a reset leaves the register unchanged.

#### 8.2.4 Output geometry

Every mode emits one `RgbSignal` of **560×192**, stride 560, finished BGRA8888, alpha `0xFF`. The card's pixel clock is the IIe 14.318 MHz dot clock, and 560 is the active-line width already used by `Composite560Out`. Narrower modes are expanded onto that grid so every mode shares one frame size. The signal stays the card's own scanlines. `RgbFrameProvider` copies that true-resolution frame. Pocket2e RGB reports source pixel aspect ratio (PAR) `1:2`: each pixel is twice as tall as it is wide. That PAR is the shape of one pixel, not the whole visible display aspect ratio (DAR). The default CRT Display Surface doubles each scanline when the source PAR is `1:2`, so a 560×192 decoded frame becomes a 560×384 presented picture. A later progressive 15 kHz RGB signal whose source PAR is still `1:2`, including a 200-line PocketGS Super Hi-Res signal, is doubled the same way on the CRT surface: presented height is twice the source height. A later square-pixel progressive signal with source PAR `1:1`, a wide-pixel source such as `2:1`, or a fractional pair such as `5:6` is not doubled: CRT presented height equals the source height, and CRT cosmetics still apply to the undoubled lines. LCD/LED and direct surfaces keep the decoded height.

| Mode | Native layout | Expansion onto 560×192 |
|---|---|---|
| 40-column text, F/B text, lo-res, hi-res, F/B hi-res | 40 cells | 14 pixels per cell |
| 80-column text, double lo-res | 80 cells | 7 pixels per cell |
| DHGR 560 mono | 560 one-dot pixels | 1 pixel per dot |
| DHGR 140 color | 140 color pixels | 4 pixels per color |
| DHGR mixed | 560 dots, color runs in 4-dot groups | 1 pixel per dot |
| DHGR 160 color | 160 color pixels, two per byte | Each byte occupies 7 pixels: low nibble 4 pixels, high nibble 3 pixels |

The 160-mode 4+3 split is an emulation mapping. The patent says the card emits two 4-bit codes during each 7-dot byte time and allows either code to be first. It does not say how a digital framebuffer should divide 7 dots. 4+3 keeps the low nibble first, matching the memory order in §8.2.5, and fills the shared 560-wide line. AppleWin's RGB path instead NTSC-decodes 160-mode bytes and squashes or clips them into 560 pixels. That path is not a model of the card's chunky mode. Follow the chunky mapping above.

#### 8.2.5 What each fetch shows

Bit order inside a graphics or DHGR byte is LSB first: bit 0 is the leftmost dot. Text uses the glyph row after inverse, flash, ALTCHAR, and ALTGLYPH, and that row is stored the other way: bit 6 is the leftmost dot. `ScanFetch` and `Composite560Out` already use that text order. 9c reads text glyph bits the same way, so the glyphs are not mirrored. Color numbers index §8.2.6.

**Text black and white on the RGB monitor.** `RgbOut` and `RgbSignal` keep the §8.2.6 table: text black is `0xFF000000` and text white is `0xFFFFFFFF`. `RgbFrameProvider` softens those two values on text fetches to the composite text colors, black `0xFF101010` (`DisplayColors.Black`) and white `0xFFF0F0F0` (`DisplayColors.WhitePhosphor`), for readability and to reduce eyestrain. This applies to 40-column text, 80-column text, foreground/background 40-column text, and the text rows of mixed mode, including inverse text. In foreground/background text, only a foreground or background that is black (color 0) or white (color 15) is softened; the other 14 colors stay the §8.2.6 values. Lo-res, double lo-res, 6-color hi-res, foreground/background hi-res, and double hi-res keep the pure Video-7 black and white. `IRgbSignal` records, per fetch, whether that fetch is text, so a mid-line switch between text and graphics softens only the text fetches. A later RGB output that shares `RgbFrameProvider`, including the IIgs RGB output, marks its own text fetches the same way. Mixed double hi-res with text uses 80-column text on the text rows, and those rows stay marked as text. Both copies of a doubled text line keep this softening.

**Lo-res.** One fetch is one cell, 14×4 pixels of one flat color. The low nibble colors scanlines `y` where `(y & 4) == 0`; the high nibble colors the other four lines of the cell. Same nibble rule as the IIe lo-res display.

**Double lo-res.** Aux then main, 7 pixels each. Rotate each aux nibble left by one bit before using it as a color, as §8.1.3 requires for the IIe. The Video-7 manual §7.4 describes even columns from aux and odd columns from main, and does not mention the rotate. The rotate is IIe video timing, and AppleWin applies it on the RGB double lo-res path. Follow the IIe rule.

**6-color hi-res (AN3 on).** Bits 0–6 are seven pixels, each drawn 2 pixels wide. There is no half-dot delay and no carry from the previous byte. Bit 7 selects the palette and does not shift the byte. On an even 280-pixel column the bit-7-clear color is violet (color 3) and the bit-7-set color is blue (color 6). On an odd column those colors are green (color 12) and orange (color 9). Video-7 RGB decoding offers three 6-color hi-res choices on `RgbOptions.HiResDecode`. The default is selective fill. Text, lo-res, double lo-res, and foreground/background hi-res do not use this decode.

- **Selective fill (default).** A set bit with a set neighbor is white. An isolated set bit is colored from its aligned 2-bit pair and the byte's palette bit. A clear bit takes that pair's color only when both of its neighbors are isolated set bits, the five-bit pattern `0 1 0 1 0`. A clear bit stays black when either neighbor is part of a white run, for example `1 1 0 1 1`, so white detail keeps its black gaps.
- **Pair fill.** A pixel is colored when it forms a `1 0 1` or `0 1 0` pattern with its two neighbors, using the color of its aligned 2-bit pair. Otherwise a set bit is white and a clear bit is black. This is the AppleWin RGB hi-res rule. It fills color gaps, and it also colors the one-bit gaps inside white detail.
- **Isolated-bit decode.** A set bit with a set neighbor is white, an isolated set bit is colored, and every clear bit is black.

AppleWin's RGB hi-res path uses bit 7 as the palette select, colors a pixel from its neighbors, and does not apply the composite half-dot delay. The Video-7 IIc manual lists both 6-color hi-res and 2-color hi-res; on the SL7, AN3 off with 80COL off selects F/B hi-res rather than a plain monochrome hi-res.

**F/B hi-res and F/B text.** Defined in §8.2.1. Text glyph bit 6 is the leftmost dot. F/B hi-res uses graphics bit order, bit 0 leftmost, and ignores bit 7. The aux color byte is the raw byte from the captured aux bank; it is not in `ScanFetch.AuxBits` today (§8.2.1). Video-7 manual §7.2 and §7.5; AAL August 1986 worked example (aux `$12`, main `$55` draws magenta, dark blue, magenta, …).

**DHGR 560×192.** Aux bits 0–6, then main bits 0–6, LSB first. A set bit is white (color 15); a clear bit is black (color 0). Bit 7 is ignored. Video-7 manual §7.6.1; patent, "The 560×192 video mode".

**DHGR 140×192.** Concatenate aux bits 0–6 and main bits 0–6 across the line, LSB first, bit 7 ignored. Color pixel *n* uses bits `4n` through `4n+3`. The 4-bit value has the earliest bit as its least-significant bit. The color number is that value rotated right by one bit. Each color pixel is 4 output pixels wide. Video-7 manual §7.6.2 Table 1 and the rotate-right sentence; patent, "The 140×192 video mode" (groups of four serial bits). AppleWin's comment says the DHGR color is rotated right one bit; the expression beside that comment rotates left. Follow the Video-7 manual.

**DHGR 160×192.** Each byte is two pixels. The low nibble is the left pixel and the high nibble is the right pixel. The nibble value is the color number, with no rotate. Aux byte first, then main byte. Video-7 manual §7.6.3; AAL August 1986 (aux `$21`, main `$43` draws magenta, dark blue, purple, dark green). Expansion onto 560 pixels is §8.2.4.

**DHGR mixed.** Bit 7 of each byte selects the interpretation of that byte's bits 0–6. Bit 7 clear: seven monochrome dots, white for 1 and black for 0. Bit 7 set: those seven bits are color bits in the 140-mode stream. Video-7 manual §7.6.4; patent, "The mix mode". AppleWin uses the same polarity (bit 7 set means color).

Color cells are 4 bits wide and can cross a byte boundary. The patent does not specify the crossing. AppleWin PR 837 records the rule observed on a Video-7-licensed adapter, and 9d follows that rule so mixed pictures match the hardware:

- While the current byte is a color byte, emit 140-mode color pixels from the continuous bit stream, 4 dots each, including a pixel that started in the previous byte.
- When a color pixel runs into a monochrome byte, stop the color pixel at the byte boundary. The monochrome byte's dots are 1 pixel wide.
- When a monochrome run enters a color byte, repeat the last monochrome dot until the next color pixel starts, then resume 4-dot color pixels.

9d implements the four DHGR modes from the per-fetch mode register. Power-on remains 560×192 monochrome, as §8.2.3.

#### 8.2.6 Color table

The card emits a 4-bit color number. The RGB monitor turns that number into light. AppleColor 100 does that with its own decoder, so a photographed monitor is not a single set of RGB bytes. `RgbOut` still has to emit concrete pixels. The table below is Apple IIgs Technical Note #63, "Master Color Values" (the 16 IIe color numbers, each 12-bit master value expanded by repeating each nibble). Those are Apple's published RGB values for these color numbers, black is `0xFF000000`, white is `0xFFFFFFFF`, and gray 1 differs from gray 2.

Pixel values are `uint` `0xAARRGGBB`, the same convention as `DisplayColors` constants (magenta `0xFFDD0033` is RGB 221, 0, 51). On little-endian the bytes in memory are B, G, R, A.

| Number | Name | R | G | B | BGRA8888 |
|---|---|---|---|---|---|
| 0 | Black | 0 | 0 | 0 | `0xFF000000` |
| 1 | Magenta / deep red | 221 | 0 | 51 | `0xFFDD0033` |
| 2 | Dark blue | 0 | 0 | 153 | `0xFF000099` |
| 3 | Purple | 221 | 34 | 221 | `0xFFDD22DD` |
| 4 | Dark green | 0 | 119 | 34 | `0xFF007722` |
| 5 | Gray 1 | 85 | 85 | 85 | `0xFF555555` |
| 6 | Medium blue | 34 | 34 | 255 | `0xFF2222FF` |
| 7 | Light blue | 102 | 170 | 255 | `0xFF66AAFF` |
| 8 | Brown | 136 | 85 | 0 | `0xFF885500` |
| 9 | Orange / amber | 255 | 102 | 0 | `0xFFFF6600` |
| 10 | Gray 2 | 170 | 170 | 170 | `0xFFAAAAAA` |
| 11 | Pink | 255 | 153 | 136 | `0xFFFF9988` |
| 12 | Green | 17 | 221 | 0 | `0xFF11DD00` |
| 13 | Yellow | 255 | 255 | 0 | `0xFFFFFF00` |
| 14 | Aquamarine | 68 | 255 | 153 | `0xFF44FF99` |
| 15 | White | 255 | 255 | 255 | `0xFFFFFFFF` |

Color names match the Video-7 manual §4.4.2 and the AppleColor manual Table 5-3 (Video-7 says Magenta, Grey 1, Med. Blue, Green; Apple says Magenta, Gray 1, Medium Blue, Light Green). Neither manual publishes RGB bytes.

**Disagreements.** AppleWin's RGB-card path uses its NTSC-derived palette, not this table, and Le Chat Mauve Féline uses a third palette sampled from a capture. This repo's `DisplayColors` lo-res constants are the composite path: black is `0xFF101010`, white is `0xFFF0F0F0`, and both grays are `0xFF808080`. `RgbOut` and the graphics goldens use the table in this section, not `DisplayColors` and not AppleWin's palette. The one exception is the RGB monitor: `RgbFrameProvider` softens text black and text white to those composite values (§8.2.5). The `text` and `fb_text` goldens, which go through `RgbFrameProvider`, use the softened values.

#### 8.2.7 Sources checked

- US patent 4,631,692, Video-7, "RGB interface": power-on 560×192, AN3 clock, inverted 80COL data, F2/F1 mode map, 140/160/560/mix implementations, mix bit-7 rule. <https://www.freepatentsonline.com/4631692.html>
- Video-7, *64K RGB Interface Manual* for the Apple IIe (RGB-SL7): text switches, F/B text, F/B hi-res, MERES, DHGR modes, AN3 sequences, Appendix A. <https://mirrors.apple2.org.za/ftp.apple.asimov.net/documentation/hardware/video/Video-7%20RGB-SL7.pdf>
- Video-7, *RGB Interface Manual* for the Apple IIc: color names, inverse text always black on white, 560/140/mix driver modes. The IIc adapter has no 160×192 mode; it is not the modeled card. <https://www.mirrors.apple2.org.za/ftp.apple.asimov.net/documentation/hardware/video/Video7%20for%20Apple%20IIc%20Manual.pdf>
- Apple, *Extended 80-Column Text/AppleColor Card Manual*: Mode 1/2/3 sequences, text switches, color names. <https://mirrors.apple2.org.za/Apple%20II%20Documentation%20Project/Interface%20Cards/Apple%20IIe/Apple%20IIe%20Extended%2080%20Column%20RGB%20Card/Manuals/Apple%20Ext80ColumnAppleColorCardHR%20Manual.pdf>
- David C. Johnson, "Convert Lo-Res Pictures to Double Hi-Res", AAL, August 1986: 160-mode nibble order and F/B hi-res example. <http://www.txbobsc.com/aal/1986/aal8608.html>
- Apple IIgs Technical Note #63, "Master Color Values": the BGRA table. <https://apple2.gs/technotes/tn/iigs/TN.IIGS.063.txt>
- AppleWin, behavioral reference only: `RGBMonitor.cpp` mode clock, mode numbers, mixed-mode boundary behavior, F/B selection, hi-res without half-dot delay, double lo-res aux rotate, reset-to-140; `NTSC.cpp` SL7 F/B mode selection; `Video.cpp` reset calling the RGB reset. Issues 819, 850, 851, 1435 and PRs 826 and 837. <https://github.com/AppleWin/AppleWin/blob/master/source/RGBMonitor.cpp>

### 8.3 Apple IIgs (placeholder)

- A IIgs scanner captures and replays the IIe-compatible state plus Super Hi-Res: `$E1/2000`–`$E1/9FFF` (pixels, SCBs, palettes), `NEWVIDEO` (`$C029`), `MONOCOLOR` (`$C021`), and the border and text colors (`$C034`, `$C022`). The SCB and palette contents need the video-page write log to change mid-frame (§7.2.1).
- `PocketGsCompositeOut` (`ICompositeSignal`) and `PocketGsRgbOut` (`IRgbSignal`) are both live at once, as on the real IIgs. `PocketGsRgbOut` applies the VGC's 12-bit palette (and the fixed IIe-mode colors) and emits finished BGRA (§7.4).
- In Classic (IIe-compatible) modes, the composite output owns the border. How it reads the Classic Control Panel settings (border and text colors from battery RAM) is future work. Border geometry on each output is deferred (Q3, §17).
- IIgs floating-bus and VGC timing is deferred (Q9, §17).

### 8.4 65832 machine (placeholder)

The 65832's video hardware isn't defined yet. It plugs in with its own captured state, scanner, and outputs, using existing signal markers where they fit. Nothing in the contracts assumes a 6502-family memory map.

## 9. Frame providers (monitors)

### 9.1 The v1 providers

| Provider | Accepts | Behavior |
|---|---|---|
| `GreyscaleFrameProvider` (white phosphor), `GreenscaleFrameProvider`, `AmberscaleFrameProvider` | `ICompositeSignal` | Default `MonochromeMode.RawDots`: each dot on → phosphor color, off → black. Burst is ignored, as on a real monochrome monitor. Lo-res and hi-res show as their dot patterns ("greenscale"), not as flat shades. Optional `MonochromeMode.Shaded` takes Rec. 601 luminance from the default NTSC picture on color-burst rows (crisp lo-res, hi-res correction, filtered YIQ otherwise) and interpolates between background and phosphor. Burst-off rows stay raw dots. Crisp text (`MonochromeTextLines`, default on) keeps mixed-mode text rows as raw dots in shaded mode. |
| `NtscFrameProvider` | `ICompositeSignal` | Default decoder is `NtscDecoder.FilteredYiq`. `NtscDecoder.FourDotWindow` stays available as an optional fast/legacy mode. Decode is per row, using the per-scanline mode signals `ScanlineFlags.Text` and `ScanlineFlags.LoRes`. Crisp text (`MonochromeTextLines`) and crisp lo-res (`CrispLoRes`) are both ON by default and can be turned OFF for a purist picture. Lines without burst: white monochrome, because the monitor's color killer disables chroma. |
| `RgbFrameProvider` | `IRgbSignal` | Copies the output's finished BGRA at true resolution. `HiResDecode` defaults to selective fill and can recolor 6-color hi-res fetches. Text softening, scanline doubling, brightness, and scanline gaps live on the Display Surface. Graphics fetches keep the output's pixels. It never maps the 16-color table. |

**`NtscFrameProvider` v1 algorithm:**

- The default decoder is `NtscDecoder.FilteredYiq`. `NtscDecoder.FourDotWindow` stays available as an optional fast/legacy mode.
- Decode is per row, using the per-scanline mode signals `ScanlineFlags.Text` and `ScanlineFlags.LoRes` (§7.5).
- Crisp text (`MonochromeTextLines`) and crisp lo-res (`CrispLoRes`) are both ON by default. Turning either OFF gives the purist picture for those rows.
- `FourDotWindow`: for each dot *x*, take the 4-dot window ending at *x*, rotate it by *x* mod 4 to normalize the color phase, and look up one of the 16 Apple II colors (the lo-res/DHR palette). This reproduces lo-res, double lo-res, and DHR colors exactly; hi-res yields its 6 colors, with white where adjacent dots are on. Edges get the natural one- to three-dot color fringes of a composite display.
- Palette and phosphor values move from `DisplayColors` into the providers.
- Color-killer lag is still reserved.

**Output geometry:** composite and RGB providers write true-resolution frames (560×192 for Pocket2). Presented geometry and the presented pixel-aspect pair come from the Display Surface **and** the source `PixelAspectX : PixelAspectY` hint. That hint is the pixel aspect ratio (PAR) of one source pixel, not the whole visible display aspect ratio (DAR). When source PAR is `1:2` (Pocket2e dots): the default CRT Display Surface doubles each scanline to 560×384, the same picture the window showed before #1052, and the presented pixel aspect is `1:1`; LCD/LED presents the true-resolution frame and stretches it by presented pixel aspect `1:2` to the same picture area; Direct consumes the decoded frame as-is with presented pixel aspect `1:1`. When source PAR is `1:1` (square pixels), `2:1` (wide pixels), or `5:6` (fractional): CRT does not double scanlines, presented height equals source height, and presented pixel aspect is the source pair, or `1:1` when the two terms are equal; LCD/LED keeps native height and presents the source pair; Direct keeps native height with presented pixel aspect `1:1`. `VideoWindow` sizes the picture from the presented geometry and the surface's presented `PixelAspectX : PixelAspectY` pair for the frame by normalizing to the smaller PAR term: the shorter-scaled axis stays at native pixels and the other axis stretches by the ratio, so `320×200` at `5:6` sizes to `320×240` and `320×400` at `2:1` sizes to `640×400`. `video screenshot` doubles CRT output only when the source PAR is `1:2`. Text softening applies on the CRT surface for RGB text fetches, on both copies of a doubled text line and on the single undoubled line when the source is not doubled. Brightness, contrast, sharpness, saturation, tint, gamma, color temperature, and scanline gaps are Display Surface options. Neutral picture dials are a bit-for-bit pass-through. When any dial is off neutral, CRT and LCD/LED apply them in this order: sharpness on the true-resolution neighborhood, then gamma, color temperature, saturation, tint, brightness, and contrast. The Direct surface ignores those dials. The GPU CRT shader pass (#1054) samples the presented CRT image and does not assume a doubled height.

### 9.2 Behavior changes from `main`

These are intentional, follow from modeling the monitor and the switch log, and update the goldens (§14):

1. Greyscale, greenscale, and amberscale show lo-res and hi-res as dot patterns, where today they show solid tinted shades.
2. NTSC mixed-mode text is crisp white by default via `MonochromeTextLines`. All-text screens stay white. Turning `MonochromeTextLines` off restores color fringes on those rows.
3. NTSC colors come from the filtered YIQ decode by default. The 4-dot window decode stays optional. Edge pixels can differ from today's per-mode color tables. Solid lo-res and DHR areas match.
4. Mid-frame switch changes now appear where they happen, instead of the whole frame using the VBlank-time mode.
5. The floating bus returns video data instead of a constant.

Text modes through `GreyscaleFrameProvider`, `GreenscaleFrameProvider`, and `AmberscaleFrameProvider` must match `main`'s `White`, `Green`, and `Amber` output bit for bit.

## 10. Diagnostics and error handling

- **Inject a logger.** The hub, scanner, and outputs take a Serilog `ILogger` from the machine builder (`MachineBuilder.WithLogger`). There is no `Logger.None` default inside the core.
- **No empty `catch` blocks.** Each failure path logs and counts:
  - **Capture failure** (emulator thread): caught so it can't unwind `OnVBlankStart`. It is logged and counted (`CaptureErrors`), the previous ready slot stays published, and `FrameReady` is not raised.
  - **Scan, signal, or provide failure** (consumer side): logged and counted (`ScanErrors`, `SignalErrors`, `ProvideErrors`). The acquire returns false for that call, and the cache entry is not poisoned (the next request retries).
  - **Subscriber failure:** each `FrameReady` handler runs in its own `try`/`catch`. A throwing handler is logged and counted (`SubscriberErrors`) and does not stop later handlers.
  - Critical exceptions (`OutOfMemoryException`, `AccessViolationException`, `InvalidProgramException`, `BadImageFormatException`) are never caught.
- **Rate limiting.** The first occurrence of each error kind is logged with its stack trace. Repeats are summarized at most once every 5 seconds with a count.
- **Counters.** `VideoPipelineStats` is a `readonly record struct` with `FramesCaptured`, `SwitchEvents`, `SwitchLogOverflows`, `Scans`, `SignalsGenerated`, `FramesProvided`, `CacheHits`, `CaptureErrors`, `ScanErrors`, `SignalErrors`, `ProvideErrors`, `SubscriberErrors`, `LeasesOutstanding`, `PoolExhausted`, `RecorderDroppedFrames` (only when the recorder is on, §11.6), and `LatestSequence`. `LatestSequence` is a `ulong`, matching `CapturedFrame.Sequence`. The other counters stay `long`. Counters use `Interlocked` (`Exchange`/`CompareExchange`/`Read` have `ulong` overloads since .NET 5). The status monitor and a new REPL `video stats` show them. FPS in the window is computed from presented sequences, not VBlank callbacks.
- **Lease pools.** Each signal pool and each frame pool starts at 3 buffers and grows to at most 8. If all 8 are held, or one buffer already has 16 holders (§7.6), the acquire returns false and `PoolExhausted` is incremented and logged (it indicates a consumer leaking leases).

## 11. Integration

### 11.1 Machine window (`VideoWindow`)

- **Role.** This is the unified machine window — the running machine's main UI and control surface, not a throwaway debug-only window. It is the keyboard link to the machine (and the mouse link later) and will later hold power/restart/drive controls and status indicators. When opened from the debugger, debugger-specific buttons can be added to the control bars; when opened from `bpui`, debugger controls stay off.
- `DebugWindowManager` passes the machine's outputs to the window. The window keeps no references to the video device, character device, RAM, or char ROM.
- **No menu bar.**
- **Main column.** A 38 px top control bar scoped to the main column, with the monitor-icon toggle (vector `PathIcon`) at its right end; the display canvas; and room for the planned bottom control bar (drive and machine controls).
- **Display Options panel.** Full height on the right, 270 px wide, collapsed by default. Opening it widens the window (for example `1140×842` → `1410×842` at 2×) so the picture keeps its size. At the top, in order: **Display port** dropdown (the machine's `IVideoOutput`s, starting on `defaultOutput`), **Monitor** dropdown (compatible providers through `Accept(visitor)` and `FrameProviders.For<TSignal>()`, starting on `defaultMonitor`), and **Scale** dropdown (1×–4×, default 2×). Below is a scrollable area with a slim 8 px scrollbar (no arrow buttons) holding fold-down option groups. With `ntsc` selected, an **NTSC options** group holds the **Decoder** dropdown (Filtered / 4-dot) and **Crisp text** and **Crisp lo-res** checkboxes. With `rgb` selected, an **RGB options** group holds the **Hi-res decode** dropdown (Selective fill / Pair fill / Isolated bit), matching `RgbOptions.HiResDecode` and `Video7HiResDecode`. With `greyscale`, `greenscale`, or `amberscale` selected, a **Monochrome options** group holds the **Mode** dropdown (Raw dots / Shaded) and **Crisp text**, which is disabled in Raw dots mode, matching `MonochromeOptions` and `MonochromeMode.RawDots` / `MonochromeMode.Shaded`.
- Changing the display port, monitor, scale, or any of those option groups re-presents the latest frame with no machine interaction. Two windows on one machine may use different outputs, monitors, and monitor settings.
- **Keyboard focus.** Panel and control-bar controls are non-focusable so the emulated machine keeps keyboard input.
- **Surface options.** The **Surface options** group holds CRT-only Scanline gaps and Phosphor softening, plus integer picture sliders that stay enabled for both CRT and LCD/LED: Brightness, Contrast, Sharpness, Saturation / Color, and Gamma on **0…100** with **50** neutral, and Tint and Color Temperature on **-100…100** with **0** neutral. Readouts are integers with no decimals. Switching surfaces keeps the dial values. **Reset surface dials** restores the neutral defaults without taking keyboard focus from the machine.
- **CRT effects.** When the CRT surface is selected, a **CRT effects** group holds the preset dropdown (Off / Subtle / Classic CRT / Custom), integer **0…100** Glow, Curvature, and Mask sliders, and the Mask style dropdown (Aperture grille / Shadow mask). The group is hidden for LCD/LED. See [`specs/video/GPU CRT Display Shaders Specification.md`](specs/video/GPU%20CRT%20Display%20Shaders%20Specification.md).
- **Planned later.** A Preset footer at the bottom of the panel that saves all settings above it, and detaching the panel into its own floating window and re-docking it.
- **Present path:** in `FrameReady`, the handler coalesces with the existing `vblankPending` flag (renamed `presentPending`) and posts to the UI thread at the existing `VBlankUiPriority` (Normal; the #316 decision). On the UI thread it calls `TryAcquireLatestFrame(provider)` on the typed output, copies `frame.Pixels.Span` straight into the `WriteableBitmap` framebuffer (one copy), and disposes the lease.
- **`ForceRedraw()`** calls `RequestFrame()`, then presents the latest frame.
- **Close** unsubscribes `FrameReady` and nothing else.
- **Frame presenters.** `IFramePresenter` lives in `Rendering` with no Avalonia dependency: `Width`, `Height`, `Present(VideoFrame)`, `Present(ReadOnlySpan<uint>, stride)`, `Clear`, and `Resize`. Strides are in pixels. The caller keeps ownership of a `VideoFrame` and disposes it. `PixelBufferPresenter` is the old `PixelBuffer` without a `WriteableBitmap`: a pooled BGRA buffer with `GetPixels()`, `Fill`, and `SetPixel`. `IWriteableBitmapPresenter` and `WriteableBitmapPresenter` live in `Rendering.Avalonia`. The bitmap presenter owns and disposes the `WriteableBitmap`, copies once row by row into the locked framebuffer (honoring source stride and `RowBytes`), and keeps no CPU-side canvas. `VideoWindow` holds an `IWriteableBitmapPresenter`, presents with `Present(frame)`, blanks with `Clear`, and reassigns `Image.Source` when the bitmap is recreated. `CharacterPreviewWindow` draws into a `PixelBufferPresenter` and presents it with a `WriteableBitmapPresenter`. Glyph export saves through the PNG writer.

### 11.2 Debugger REPL

- `video refresh` calls `RequestFrame()`.
- New: `video stats` prints `VideoPipelineStats`.
- New: `video screenshot <path.png> [output] [monitor] [decoder=<4dot|filtered>] [text=<color|crisp>] [lores=<plain|crisp>] [hires=<selective|pair|isolated>] [mode=<raw|shaded>] [monotext=<crisp|dots>]` acquires the latest frame and writes a PNG. It defaults to the profile's `defaultOutput` and `defaultMonitor`. The NTSC, RGB, and monochrome options follow the positional arguments; omitted options use the defaults; using an option with a monitor that does not own it is an error and writes no file. The PNG encoder lives in a non-Avalonia assembly (`System.IO.Compression` plus a minimal encoder, no new dependency).
- New: `video signal <path> [output]` dumps the raw signal (dots plus line flags, or pixels).
- New: `video switches` prints the last captured frame's switch log with line and column for each event.
- `video scale <1-4>` sets the window's integer scale. The default is 2×.
- `video ntsc decoder <4dot|filtered>`, `video ntsc text <color|crisp>`, and `video ntsc lores <plain|crisp>` set the open window's NTSC options.
- `video rgb hires <selective|pair|isolated>` sets the open window's RGB hi-res decode.
- `video mono mode <raw|shaded>` and `video mono text <crisp|dots>` set the open window's monochrome options.
- `video surface brightness|contrast|sharpness|saturation|gamma <0-100>` and `video surface tint|temperature <-100-100>` set the open window's picture dials using integer monitor scales. Bare `video` reports the open window's surface kind and integer dials.
- `video crt preset <off|subtle|classic|custom>`, `video crt glow <0-100>`, `video crt curvature <0-100>`, `video crt mask <0-100>`, and `video crt maskstyle <grille|shadow>` set the open window's CRT shader options using integer percents. See [`specs/video/GPU CRT Display Shaders Specification.md`](specs/video/GPU%20CRT%20Display%20Shaders%20Specification.md).

Decisions for the REPL commands (Josh, 2026-12-21):

- **`video refresh`.** It calls `RequestFrame()` on the machine's outputs directly, so it works with the window closed and headless. While the machine is `Off`, `RequestFrame()` still captures, because the hub skips the request only while the machine is `Running` (§7.7). So `video refresh` while `Off` captures and succeeds; an open window stays blank while `Off`.
- **`video stats`.** One `Name: value` line per `VideoPipelineStats` counter, in declaration order.
- **Defaults.** Paths go through the debugger's path resolver (relative to the working directory), and an existing file is overwritten. Arguments are positional in the order shown, so a single extra argument to `video screenshot` is the output. If the profile's `defaultOutput` is not on the machine, the first output is used; if the defaulted `defaultMonitor` is not compatible with the chosen output, that output's natural default is used (`ntsc` for composite, `rgb` for RGB). `video screenshot`, `video signal` and `video switches` read the latest published frame and do not call `RequestFrame()` first. With no frame published yet, or no video outputs, the command prints an error and writes no file.
- **`video switches` reads the log through a debug-only surface.** `IVideoDebugSwitchLog` (in `Devices`) is registered as a machine component alongside the pipeline, and debuggers find it with `machine.GetComponent<IVideoDebugSwitchLog>()`. `IVideoOutput` and `IVideoSignalSource<TSignal>` do not expose it, so normal consumers do not see it; like the memory bus's debug reads and writes, it lets debug tools look at internals the normal path should not. `TryCopyLatestSwitchLog(out VideoDebugSwitchLog switchLog)` copies, under the hub lock, the latest captured frame's sequence, cycle, start switches, events, overflow flag, end switches and first dropped cycle into a `sealed class` the caller owns. It returns false when nothing has been published or the pipeline is disposed, and it does not scan, generate a signal or provide a frame.
- **`video switches` line and column** use scanner coordinates. `CycleInFrame` counts from the VBlank start: `line = CycleInFrame / 65 − 70` (−70…−1 is vertical blanking, 0…191 visible) and `column = CycleInFrame % 65` (0…24 is horizontal blanking, 25…64 fetches 0…39). Each event prints its raw `CycleInFrame`, line, column, switch and new value. The output starts with the sequence and event count, then the switches on at the window start, and ends with the overflow details when the log overflowed. The log belongs to the captured frame all outputs share, so the command takes no output argument.
- **`video signal` file format, version 1.** Uncompressed binary, little-endian multi-byte integers:

| Offset | Size | Type | Field |
|---|---|---|---|
| 0 | 8 | bytes | Magic `BPEVSIG1` (ASCII) |
| 8 | 2 | `uint16` | Format version, 1 |
| 10 | 2 | `uint16` | Signal kind: 1 = composite dots and line flags, 2 = RGB BGRA pixels |
| 12 | 4 | `uint32` | Header size in bytes, 48 |
| 16 | 8 | `uint64` | `Sequence` |
| 24 | 8 | `uint64` | `Cycle` |
| 32 | 4 | `uint32` | Width: `DotsPerLine` (composite) or `Width` (RGB) |
| 36 | 4 | `uint32` | Height: `Lines` (composite) or `Height` (RGB) |
| 40 | 4 | `uint32` | Stride: `StrideWords` in 64-bit words (composite) or `Stride` in pixels (RGB) |
| 44 | 4 | `uint32` | Payload size in bytes |

  The payload starts at offset 48. Kind 1: `Height` lines, each `Stride` `uint64` dot words followed by one `ScanlineFlags` byte, the same line layout as the composite signal goldens; payload size `Height × (Stride × 8 + 1)`. Kind 2: `Height` rows of `Stride` `uint32` BGRA8888 pixels; payload size `Height × Stride × 4`.
- **`video color <green|amber|white|color>`** stays and selects a monitor by id: `green` → `greenscale`, `amber` → `amberscale`, `white` → `greyscale`, `color` → `ntsc`. Step 8b moved it, `VideoWindowContext.ColorMode`, and `VideoWindow.ColorMode` off `DisplayColorMode`, and step 8c deleted `DisplayColorMode`.
- **`video scale <1-4>`** sets the open window's integer scale. The default is 2×. Headless, it returns the same error as the other window commands.
- **`video ntsc decoder <4dot|filtered>`**, **`video ntsc text <color|crisp>`**, and **`video ntsc lores <plain|crisp>`** set the open window's NTSC options. Changing one leaves the others alone. With another monitor selected, the setting is stored and applies when NTSC is next selected. With no window open, they open one with that setting; headless, they return the same error as `video color`.
- **`video screenshot` NTSC options.** `decoder=<4dot|filtered>`, `text=<color|crisp>`, and `lores=<plain|crisp>` follow the positional arguments, in any order. A screenshot does not read the window's settings; omitted options use the defaults. Using any of them with a monitor other than `ntsc` is an error, as is an unknown, repeated, or malformed option, and no file is written.
- **`video rgb hires <selective|pair|isolated>`** sets the open window's RGB hi-res decode (`RgbOptions.HiResDecode`). With another monitor selected, the setting is stored and applies when RGB is next selected. With no window open, it opens one with that setting; headless, it returns the same error as `video color`.
- **`video screenshot` RGB options.** `hires=<selective|pair|isolated>` follows the positional arguments. Using it with a monitor other than `rgb` is an error and writes no file.
- **`video mono mode <raw|shaded>`** and **`video mono text <crisp|dots>`** set the open window's monochrome options. Changing one leaves the other alone. With another monitor selected, the setting is stored and applies when a greyscale-family monitor is next selected. With no window open, they open one with that setting; headless, they return the same error as `video color`.
- **`video screenshot` monochrome options.** `mode=<raw|shaded>` and `monotext=<crisp|dots>` follow the positional arguments. Using either with a monitor other than `greyscale`, `greenscale`, or `amberscale` is an error and writes no file.

### 11.3 MCP / agent host (#333, #337)

The headless host uses the same outputs, providers, and PNG writer as `video screenshot`. No Avalonia is loaded.

Host presentation contracts already exist in `src/BadMango.Emulator.Host.Contracts/Presentation/`: `HostBgraFrame`, `HostCompositeSignal`, `HostMonitorChoice`, `IHostPresentation`, and `IPresentationSubscription`, plus the related sample and state types. Their XML docs defer decode location and wire layout to #738. The streaming spec is [`specs/video/Streamable Video Signals and Frames Specification.md`](specs/video/Streamable%20Video%20Signals%20and%20Frames%20Specification.md): hybrid decode (raw signal always published; client-side decode is the interactive default; optional host default BGRA for thin clients), `BPEVSTR1` layout, and additive host-contract extensions. #987 implements that shape. Streaming sits at true resolution, ahead of the Display Surface (#1052), so each subscriber (a CRT window, an LCD/LED window, or a live thumbnail) chooses its own surface presentation.

### 11.4 Profile

- The video device config key `colorMode` is renamed `defaultMonitor`. Nothing in the code reads `colorMode` today, so the rename is not a behavior change.
- `defaultMonitor` takes a provider `Id`: `greyscale`, `greenscale`, `amberscale`, `ntsc`, or `rgb`. The existing value `"ntsc"` stays valid, so the four profiles that set it (`pocket2e.json`, `pocket2e-a2.json`, `pocket2e-a2-enh.json`, `pocket2e-devices.json`) only change the key name.
- New key `defaultOutput` takes an output `Name` (`composite`, `rgb`). It defaults to `composite`.
- A `defaultMonitor` that isn't compatible with `defaultOutput` is a profile validation error. When `defaultMonitor` is absent, it is `ntsc` for composite outputs and `rgb` for RGB outputs.
- The RGB card is a motherboard device entry (`"type": "rgb-card"`) with its own config.
- The profile JSON schema gains these keys.

### 11.5 The planned UI redo

The new UI is just another consumer. It enumerates outputs, picks an output and a provider (starting from the profile defaults), and uploads `VideoFrame.Pixels`. Nothing in the core changes for the redo. `VideoWindow` in §11.1 *is* the machine window for both the debugger and `bpui`. When opened from the debugger, debugger-specific buttons can be added to the control bars; when opened from `bpui`, debugger controls stay off. As the machine host evolves, the CLI debugger and main UI may eventually converge.

The redo may implement GPU frame providers (decided Q5), for example decoding `Composite560Signal` in a shader. They are still `IFrameProvider<ICompositeSignal>` implementations, so pairing rules apply unchanged, and the CPU providers and their goldens remain the reference a GPU provider must match (within a stated tolerance) in its tests.

### 11.6 Every-frame consumers: the recorder

Video recording and frame-exact agent traces need every frame. The main API stays latest-frame only (decided Q4). A separate `VideoRecorder` component subscribes to `FrameReady` and acquires synchronously inside the handler, so no frame can be overwritten before it is taken:

- The synchronous acquire is `internal bool VideoPipelineHub.TryPinLatestCapture(ulong expectedSequence, out CapturedFrameLease lease)`, called with the sequence `FrameReady` delivered. It takes the just-published captured slot out of the triple-buffer rotation by swapping in a spare slot from a small bounded pool. That is an index swap, no copy and no allocation, so the emulator thread still does no scanning or rendering.
- **Race with consumers.** Consumer threads also swap the ready-slot index, so the pin swaps it with `Interlocked.Exchange` and then checks `slot.Sequence == expectedSequence`. On a mismatch (a consumer took that slot first), it swaps the slot back with `Interlocked.Exchange` and counts the frame in `RecorderDroppedFrames`, so the recorder never records a stale or duplicate frame.
- `CapturedFrameLease` is an `internal readonly struct : IDisposable` holding the slot and its generation. It has a single owner, so a generation token is enough. Dispose is idempotent, and the `CapturedFrame` is valid only while it is held (§7.2).
- The recorder's own thread scans, generates signals, and provides frames from the pinned captures (through the same scanner, outputs, and providers), encodes, writes, and disposes the leases, which returns the slots to the pool.
- If the spare pool is empty (the recorder fell behind), the pin fails, the frame is dropped and counted (`RecorderDroppedFrames`), and the emulator never waits.
- The recorder is opt-in and off by default. Pinning is internal to the hub and the recorder; the public consumer API stays latest-frame only.

### 11.7 Streamable signals and frames (#738 / #987)

The host/client presentation stream uses the true-resolution boundary in §6. The normative design is [`specs/video/Streamable Video Signals and Frames Specification.md`](specs/video/Streamable%20Video%20Signals%20and%20Frames%20Specification.md). In short:

- Hybrid decode: the host always publishes the raw composite or RGB signal; an interactive client decodes with its own monitor and provider options; the host may also publish a default true-resolution BGRA frame for thin clients.
- The live layout is `BPEVSTR1`. `BPEVSIG1` stays the version 1 debugger dump and does not bump.
- `DisplaySurfaceOptions`, `CrtShaderOptions`, and the GPU CRT shader pass stay on the subscriber. They are never baked into the stream.
- `VideoWindow` and later `bpui` keep leasing from the hub unchanged. A shared-memory client attaches without blocking the emulator thread.
- #987 implements the codec, the additive `Host.Contracts/Presentation/` extensions, and the round-trip tests. This PRD does not repeat the byte layout.

## 12. Layering and assemblies

| Assembly | Contains after this spec | References |
|---|---|---|
| `BadMango.Emulator.Devices` | Layer 1 and 2: refactored `VideoDevice`, `IDisplaySwitchLog` and its implementation, `CapturedFrame<TState>`, `Pocket2CapturedState`, `IVideoScanner<TState>`, `Pocket2VideoScanner`, `ScanFrame`, `ScannerAddress`, `IVideoOutput`, `IVideoSignalSource<TSignal>`, the signal markers and `Composite560Signal`/`RgbSignal`, `Composite560Out`, the RGB card and `RgbOut`, `VideoPipelineHub`, `VideoFrame`, `SignalLease<TSignal>`, `VideoPipelineStats`, the `IFrameProvider<TSignal>` contract and `FrameProviderOptions` records, `VideoWriteEvent`/`IVideoWriteLog` (reserved), `VideoRecorder` (opt-in); `ICharacterDevice.GlyphVersion`/`CopyEffectiveGlyphs` | Bus (unchanged) |
| `BadMango.Emulator.Rendering` | Layer 3: `FrameProviders`, the five providers, `WithVideoPipeline` builder extension, PNG writer, `IFramePresenter`, `PixelBufferPresenter` | Devices, Bus. **No Avalonia.** |
| `BadMango.Emulator.Rendering.Avalonia` | Layer 4: `IWriteableBitmapPresenter`, `WriteableBitmapPresenter` | Rendering, Avalonia |
| `BadMango.Emulator.Debug.UI` | Layer 4: `VideoWindow` (control bar and Display Options panel), `CharacterPreviewWindow` | Rendering, Rendering.Avalonia, Avalonia |

- `IFrameProvider<TSignal>` itself is declared in `Devices` (next to the signal markers) so that `IVideoSignalSource<TSignal>.TryAcquireLatestFrame` can name it; the implementations live in `Rendering`.
- Deleted: `IVideoRenderer`, `Pocket2VideoRenderer`, `IVideoSession`, `DisplayColorMode`, `DisplayMemorySnapshot` (folded into `Pocket2CapturedState`), and from #377 `MachineVideoFrameSourceRegistry` and `MachineVideoFrameProducer`. `DisplayColors`, `CharacterRenderer`, and `ScaledPixelWriter` stay in `Rendering` as drawing helpers for `CharacterPreviewWindow` and the glyph editor.
- `BadMango.Emulator.Rendering.csproj` drops `<PackageReference Include="Avalonia" />` in 8a. The architecture test that fails if Avalonia comes back is added in 8c.

## 13. Performance budgets

Measured 2026-11-11 on the box (Release, `Pocket2VideoRenderer` as on `main`, random RAM, 2,000 iterations):

| Operation | Measured today | Budget | Thread |
|---|---|---|---|
| Switch-log append | — (new) | ≤ 5 ns per change, 0 B | Emulator |
| Video-write-log append (reserved, §7.2.1; not installed in v1) | — | ≤ 5 ns per video-region write when enabled, 0 B; 0 when disabled | Emulator |
| Snapshot capture, main + aux | 1.0 µs | ≤ 2 µs total capture, including glyph check, start state, and publish | Emulator |
| Glyph table copy (4 KB) | — | Only on `GlyphVersion` change | Emulator |
| `FrameReady` dispatch | — | 0 B | Emulator |
| Floating-bus read | constant today | ≤ 20 ns, 0 B | Emulator |
| Emulator-thread render, scan, or generation cost | ~2.7% at 1× (#377 renders there) | 0 | Emulator |
| Scan with switch replay (`Pocket2VideoScanner`) | — (new) | ≤ 40 µs (target, measured in step 5) | Consumer, once per sequence |
| `Composite560Out` signal | — (new) | ≤ 40 µs | Consumer, once per (sequence, output) |
| Greyscale/greenscale/amberscale provide (560×192) | — (new) | ≤ 120 µs | Consumer, once per (sequence, output, provider) |
| NTSC provide (560×192), four-dot | — (new) | ≤ 400 µs | Consumer |
| NTSC provide (560×192), filtered | — (new) | ≤ 1350 µs; many lone pieces ≤ 1250 µs | Consumer |
| End to end (scan + signal + provide), Text40 | 182 µs (render) | ≤ 182 µs | Consumer |
| End to end, Text80 | 243 µs | ≤ 243 µs | Consumer |
| End to end, HiRes | 452 µs | ≤ 900 µs | Consumer |
| End to end, Double Hi-Res | 129 µs (render) | ≤ 950 µs (filtered NTSC does the hi-res recolor) | Consumer |
| Allocations per frame | 128 B (two delegates) | 0 B | All |
| Copies from frame to bitmap | 2 full-frame copies (#377) | 1 (lease → framebuffer, ~25 µs) | Consumer |
| Work with no consumers | 1 render per VBlank (#377) | 0 scans, 0 signals, 0 provides | — |
| Memory per machine | — | ~250 KB captured slots; 3–8 × 14 KB composite signals; 3–8 × 860 KB frames per (output, provider) in use | — |

The hot-thread and allocation budgets are hard limits enforced by tests (§14). The end-to-end budgets are "no regression from `main`" (except the DHR line, which is deliberately looser). The new-stage targets are checked by an explicit `[Category("Perf")]` test that is run before merge, not gated in CI.

## 14. Testing strategy

All tests run without Avalonia except the `VideoWindow` ones. Each test runs on a fake scheduler or a real profile, as noted.

1. **Reference goldens from `main` (first, before any refactor).** Using `main`'s renderer, capture frames for fixed RAM contents in every mode, with page 1 and 2, ALTCHAR on and off, flash on and off, and each `DisplayColorMode`. These are the baseline for §9.2.
2. **Goldens at three levels.**
   - **Scan goldens** (`ScanFrame` records, binary).
   - **Signal goldens:** `Composite560Signal` dots and line flags, binary, bit-exact, monitor-independent.
   - **Frame goldens:** each signal through every compatible provider, as PNG.
   - Text modes through the greyscale-family providers must equal the `main` reference bit for bit. Every other frame golden is new, reviewed visually by Josh before check-in, and the PR lists the §9.2 differences.
3. **Compile-time pairing.** A test compiles snippets with Roslyn (`CSharpCompilation` against the built assemblies):
   - `composite.TryAcquireLatestFrame(new RgbFrameProvider(), out _)` and `rgbOut.TryAcquireLatestFrame(new NtscFrameProvider(), out _)` must fail with CS1503.
   - Every valid pairing must compile.
   - `FrameProviders.For<ICompositeSignal>()` lists exactly the four composite providers, and `For<IRgbSignal>()` lists exactly `RgbFrameProvider`.
4. **Switch-log recording.** Each display switch records exactly one event per actual change, none for repeated writes, with the correct `CycleInFrame`. The log allocates nothing. On overflow, the flag is set, the counter increments, and the error is logged once.
5. **Switch-log replay.** On a fake scheduler, with known memory:
   - TEXT → graphics at line 100 splits the frame at line 100.
   - A HIRES toggle at column 20 of line 50 changes mode at that column.
   - A PAGE2 flip mid-frame shows page 1 above it and page 2 below.
   - 80STORE suppresses the page 2 display.
   - An ALTCHAR change mid-frame affects only later fetches.
   - An overflowed log replays the logged events and then the end state.
   - Replaying the same captured frame twice gives identical scans.
6. **Color burst.** A line with TEXT set at its burst point has no `ColorBurst`; a graphics or mixed line has it, including the mixed text rows. TEXT flipped mid-frame gives burst on exactly the lines after the flip. `NtscFrameProvider` decodes a burst-off line as pure white/black and a burst-on line with fringes.
7. **Dot-level correctness.** Per mode: hi-res bit 7 delay and last-dot carry; lo-res phase locking; DHR and double lo-res aux/main interleave (including the aux nibble rotation); 80-column interleave; inverse, flash, NOFLASH, ALTCHAR, and ALTGLYPH in the dots.
8. **Floating-bus address math.** `ScannerAddress.Compute` matches a table of known (vertical, horizontal, mode) → address values from Sather ch. 5 for text, lo-res, hi-res, mixed, and both pages, including horizontal-blanking addresses. A floating-bus read on a fake scheduler at a chosen cycle returns the RAM byte at that address. A 6502 program that syncs to the display by polling the floating bus locks to the expected line on the `pocket2e-a2-enh` profile.
9. **Frame providers.** Each provider against hand-built signals: solid lo-res colors through `NtscFrameProvider` match the 16-color palette exactly; the greyscale family ignores burst; `RgbFrameProvider` copies pixels unchanged onto both doubled rows when the signal marks no text fetches.
10. **Scanner isolation.** The scanner is given only a `CapturedFrame`. A test mutates live RAM and switches after capture and asserts the scan is unchanged (no live reads, so no tearing).
11. **Multiple live outputs.** A profile with the RGB card enabled exposes `Composite560Out` and `RgbOut`. One sequence acquired on both performs one scan and two signal generations. Disabling the card removes `RgbOut` and leaves composite unchanged. The RGB card is created as a motherboard device from the profile.
12. **Concurrency.** One thread raises VBlanks and switch changes at maximum rate while 4 consumer threads acquire (mixing outputs, providers, and raw signals), read everything, and dispose, for 10,000 frames. Assert no torn frame, no exception, `LeasesOutstanding == 0` at the end, and the emulator thread never blocked.
13. **Shared work.** Two consumers on the same output, provider, and sequence: one scan, one signal, one provide, one cache hit. Two providers on one output: one scan, one signal, two provides.
14. **No consumers.** Run a real `pocket2e-a2` machine for 120 VBlanks with no acquire: `FramesCaptured == 120`, and `Scans`, `SignalsGenerated`, and `FramesProvided` all 0.
15. **Device swap and reattach.** Rebuild the machine (profile reload) with a window attached. The window shows the new machine's frames on the same output and monitor, the old components are disposed, and the old video device has no subscribers.
16. **Charset changes.** Load a different character ROM; enable `ALTGLYPH1` with modified glyph RAM; write glyph RAM while the overlay is on. Each change appears in the next frame's dots. No change means no glyph copy (assert via a copy counter).
17. **80-column / aux.** Text80 and Double HiRes come from aux RAM in physical memory even with RAMRD/80STORE set. A machine without `IExtended80ColumnDevice` generates Text80 as 40-column, as today.
18. **Throwing subscriber.** Three handlers; the second throws. The first and third still run, `SubscriberErrors == 1`, one error is logged, and the next VBlank is scheduled normally.
19. **Failures.** A fault-injected capture, scan, signal, or provide logs, counts, and leaves the previous frame available. No empty catches (a Roslyn check or code review).
20. **Two machines.** Two `pocket2e-a2` machines in one process with different RAM produce different frames and independent sequences, logs, and counters, while sharing provider instances. Disposing one leaves the other running.
21. **Lifecycle.** `Machine.Dispose()` disposes the hub and outputs. After disposal, acquires return false, `RequestFrame` does nothing, and a lease taken before disposal is still readable until disposed.
22. **`RequestFrame`.** While paused, it captures inline and raises `FrameReady` once. While running, it doesn't capture off-thread.
23. **Zero allocations.** Using `GC.GetAllocatedBytesForCurrentThread()` around 1,000 iterations after warm-up, these all allocate 0 B:
    - switch logging
    - capture, publish, and dispatch
    - a floating-bus read
    - scan
    - signal acquire plus generation
    - frame acquire plus provide plus dispose, for every provider
24. **Window.** Closing the `VideoWindow` removes exactly its `FrameReady` handler. The Display port dropdown in the Display Options panel lists the machine's outputs, the Monitor dropdown lists only compatible providers, a new window starts on the profile defaults, and two windows on different outputs or monitors present different pixels from one sequence. (This replaces #377's renamed-but-inverted `CloseWindow_DetachesVBlankHandler…` assertion.)
25. **Profile.** `defaultMonitor` and `defaultOutput` parse, default, and validate compatibility. The four updated profiles load with `ntsc`. An `rgb-card` entry adds `RgbOut`.
26. **Layering.** An architecture test asserts that `BadMango.Emulator.Rendering` and `BadMango.Emulator.Devices` don't reference any `Avalonia*` assembly.
27. **Write-log hook (reserved).** In v1, `CapturedFrame.WriteLog` is always empty and capture cost is unchanged. A test hands the scanner a captured frame with a synthetic write log (a line rewritten mid-frame) and asserts the lines above the write show the old bytes and the lines below show the new ones, so the merge in §7.3 works before any capture records writes.
28. **Provider options.** Each phosphor and RGB provider's default `Options` equals its exact options. The default NTSC options are filtered YIQ with crisp text and crisp lo-res. Frame goldens are pinned to the option set they name. Two consumers with equal options share one provided frame; different options get separate cache entries. Constructing a provider with a not-yet-implemented option throws `NotSupportedException`.
29. **RGB outputs emit finished BGRA.** `RgbOut` maps each Video-7 color number through the table in §8.2.6 (golden per mode). `RgbSignal` stays 560×192. `RgbFrameProvider` copies that true-resolution frame. The default CRT Display Surface doubles each scanline and returns graphics pixels bit-for-bit on both copies. On text fetches it softens black to `0xFF101010` and white to `0xFFF0F0F0` on both copies. The `RgbSignal` pixels themselves stay the §8.2.6 table.
30. **Recorder.** With the recorder on and a deliberately slow drain, every published sequence is either recorded or counted in `RecorderDroppedFrames`, none twice, and the emulator thread never blocks or allocates. With it off, no slot is ever pinned.
31. **Lease safety.**
    - Two consumers hold the same cached frame; one disposes its lease twice and also disposes a copy. The other's `Pixels` stays valid and the buffer isn't freed until it disposes.
    - `default(VideoFrame).Dispose()` does nothing; `Pixels` on a disposed or default lease throws `ObjectDisposedException`; the same for `SignalLease<TSignal>.Signal`.
    - A 17th holder on one buffer, or a pool with all 8 buffers held, makes the acquire return false and increments `PoolExhausted`.
    - In Debug, a `ReadOnlyMemory<uint>` kept past dispose reads `0xDEADBEEF` once the buffer is freed.
32. **Recorder pin race.** A consumer thread hammers `TryAcquireLatestFrame` while the recorder pins on every `FrameReady`. Every pinned lease's `Sequence` equals the `FrameReady` sequence (both `ulong`); mismatches are swapped back and counted, never recorded.
33. **Length rules.** `Provide` with a destination shorter than `Stride × Height` and `CopyEffectiveGlyphs` with fewer than 4,096 bytes throw `ArgumentException`. `DefaultCharacterRom.RomData` copies into two machines' character devices independently (writing one doesn't change the other).
34. **REPL video commands.** `video refresh` calls `RequestFrame()` with the window closed and headless, and while `Off` captures and succeeds. `video stats` prints every `VideoPipelineStats` counter. `video scale <1-4>` sets the window scale (default 2×). `video ntsc decoder`, `video ntsc text`, and `video ntsc lores` set the open window's NTSC options. `video rgb hires <selective|pair|isolated>` sets the open window's RGB hi-res decode. `video mono mode` and `video mono text` set the open window's monochrome options. `video screenshot` writes a valid PNG matching the frame golden for the same RAM, using the profile defaults when output and monitor are omitted, and honors the NTSC screenshot options (`decoder=`, `text=`, `lores=`), the RGB screenshot option (`hires=`), and the monochrome screenshot options (`mode=`, `monotext=`) after the positional arguments; omitted options use the defaults, and those options with a monitor that does not own them print an error and write no file. `video signal` writes the version 1 format of §11.2 field by field, and its composite payload equals the signal golden for the same RAM. `video switches` prints each event's raw cycle, scanner line and column, including blanking, and the overflow details for an overflowed log. `IVideoDebugSwitchLog.TryCopyLatestSwitchLog` copies under the hub lock, stays valid after later captures, returns false before the first frame, and leaves `Scans`, `SignalsGenerated` and `FramesProvided` unchanged. `video color` selects the matching monitor, and `Debug.Infrastructure` and `Debug.UI` no longer use `DisplayColorMode`. Unknown output or monitor names, an incompatible output/monitor pair, no frame yet and no video outputs print a clear message and write no file. The status monitor shows the stats.

## 15. Migration plan

Each step builds and tests green on its own (`dotnet build BackPocketEmulator.slnx -c Release -warnaserror` and `dotnet test`). Steps 1–9, including RGB slices 9a–9d, the unified machine window (#1026), RGB scanline doubling (#1046), and shaded monochrome (#1035), are implemented on `main`.

1. **Done. Reference goldens.** Add the `main` reference frames (§14.1). No production change.
2. **Done. Contracts and lifecycle.** Add the layer contracts (§7): the signal markers, `IVideoOutput`, `IVideoSignalSource<TSignal>`, `IFrameProvider<TSignal>`, `FrameProviderOptions` and the per-provider options records (exact defaults only), the leases, `CapturedFrame<TState>` (including the reserved, always-empty `WriteLog`), `VideoWriteEvent`/`IVideoWriteLog` (declared, not installed), and `IVideoScanner<TState>`. Make `IMachine : IDisposable` with component disposal in `Machine`. Add `MachineBuilder.AddComponentFactory<T>` and replace `DefaultCharacterRom.GetRomData()` with `RomData` (§7.8). Add lease tests §14.31 and §14.33 against stub pools. Add the compile-time pairing test (§14.3) with stub providers.
3. **Done. Glyph API.** Add `GlyphVersion` and `CopyEffectiveGlyphs` to `ICharacterDevice` and `CharacterDevice`, with tests for every version bump trigger.
4. **Done. Hot side of the video device.** Refactor `VideoDevice`:
   - Add `IDisplaySwitchLog` and record changes from `VideoDevice` and `CharacterDevice`.
   - Capture at VBlank into the triple buffer with the start state and log.
   - Add `ScannerAddress` and route floating-bus reads through it.
   - Tests §14.4, §14.8, and the hot-side parts of §14.23. Rendering still goes through the old path; the window is unchanged.
5. **Done. Scanner and composite output.** Add `Pocket2VideoScanner`, `ScanFrame`, `Composite560Out`, and `Composite560Signal`. Add the scan and signal goldens and tests §14.5–§14.7, §14.10, §14.17, and §14.27.
6. **Done. Frame providers.** Add the five providers and `FrameProviders`, moving palette and phosphor values out of `DisplayColors`. Add the frame goldens, the text-mode parity check against `main`, §14.9, and §14.28.
7. **Done. Hub and registration.**
   - Add `VideoPipelineHub`: the consumer side of the triple buffer, caches under one `System.Threading.Lock`, lease pools, the immutable subscriber array, `RequestFrame`, stats, and logging.
   - Add `WithVideoPipeline(profile)` and register it in `MachineFactory` and the headless host.
   - Rename `colorMode` to `defaultMonitor` and add `defaultOutput` in the profiles and schema.
   - Tests §14.12–§14.16 and §14.18–§14.22, plus §14.25 without the RGB card and §14.31 against the real hub.
8. **Done. Window, REPL, and layering.**
   - Switch `VideoWindow` and `DebugWindowManager` to outputs plus providers, with the machine-window layout: a main-column top control bar and a full-height collapsible right Display Options panel (§11.1, #1026).
   - Split `PixelBuffer` into `IFramePresenter` / `PixelBufferPresenter` in `Rendering` and `IWriteableBitmapPresenter` / `WriteableBitmapPresenter` in `Rendering.Avalonia`, delete `PixelBuffer`, and drop Avalonia from `Rendering`.
   - Add `video stats`, `video screenshot`, `video signal`, and `video switches`.
   - Delete `Pocket2VideoRenderer`, `IVideoRenderer`, `IVideoSession`, `DisplayColorMode`, and `DisplayMemorySnapshot`.
   - Tests §14.24 and §14.26. **This step completed the work #325 originally tracked.**
9. **Done. RGB card: Video-7 RGB first.** Add the `rgb-card` motherboard device with the shared 80COL/AN3 mode-protocol decoder, its mode-register switch logging, and `RgbOut` with the Video-7 color table, covering the four DHGR modes plus hi-res, lo-res, text, and the card's foreground/background modes (§8.2). Slices 9a–9d (#415, #984, #985, #986) landed the verified protocol, `RgbOut`/`RgbSignal`, text softening, and the DHGR modes. #1046 doubled RGB monitor scanlines to 560×384. The protocol, modes, and table are recorded in §8.2. Tests §14.11, §14.29, and the rest of §14.25. `RgbFrameProvider` already exists from step 6.

Shaded monochrome (#1035) is also on `main`: `MonochromeOptions.Mode` defaults to `MonochromeMode.RawDots`, shaded mode is opt-in, and burst-off rows stay raw dots.

The Display Surface (#1052) is implemented: providers decode at true resolution, and CRT, LCD/LED, and direct surfaces present that frame. Later, independent of the steps above: the beam-racing write log (§7.2.1), the every-frame recorder (§11.6), streamable signals and frames (#738 / #987), and GPU CRT display shaders (#1054; design in [`specs/video/GPU CRT Display Shaders Specification.md`](specs/video/GPU%20CRT%20Display%20Shaders%20Specification.md)).

**Reuse from PR #377's branch (`copilot/decouple-frame-production`):**

- The capture logic in `MachineVideoFrameProducer.CaptureDisplaySnapshot` (physical RAM first, side-effect-free DMA reads as fallback, aux handling), adapted into the VBlank capture.
- The tests `VBlank_CapturesModeAndPageAtProductionTime`, `FrameReady_NotifiesAllSubscribers`, `VBlank_WithPhysicalMainRam_UsesPhysicalRamInsteadOfBus`, and the window test `VBlankSnapshot_UsesModeCapturedAtVBlank`, rewritten against the new API. The mode-capture test becomes a switch-log test.
- The `VideoWindow` deletions (snapshot, char ROM, flash, and render code), which carry over as-is.

**Not reused:** `MachineVideoFrameSourceRegistry`, the `IVideoFrameSource` shape, `VideoFrameMetadata`, the `ColorMode` setter, `ForceRender`, rendering on the emulator thread, the single `object` lock, the empty `catch`, and the default-ROM fallbacks inside the producer.

## 16. Relationship to #325, PR #377, and the UI redo

- This document is the design that #325 originally tracked. Implementation of §15 steps 1–9 landed under epic #405 after this PRD was approved (PR #398, issue #399). Step 8 completed the work #325 described. Step 9 (RGB card) landed as slices 9a–9d under the same epic.
- PR #377 is superseded. What it gets right (machine-scoped production, state captured at VBlank, the window as a pure consumer) is kept here.
- #323 was the stopgap for the closed-window bug until step 8 landed. Step 8 is implemented, and a closed `VideoWindow` now unsubscribes from `FrameReady` only.
- The UI redo consumes outputs and frame providers as specified in §11.5 and needs no core changes.

## 17. Open, deferred, and decided questions

### Open

None. Every question raised by this PRD so far is decided or deferred.

### Deferred to the IIgs milestone

| # | Question | Notes |
|---|---|---|
| Q3 | **IIgs border.** Border geometry on each IIgs output (composite owns it in Classic mode, §8.3), and how the composite output reads the Classic Control Panel border and text colors from battery RAM. | Affects only the IIgs outputs' geometry and state, not the contracts. Deferred by Josh, 2026-11-11. |
| Q9 | **IIgs floating bus and VGC timing.** The IIgs VGC is more independent of the CPU than the IIe's video circuit (but still clock-locked). What does a floating-bus read return on a IIgs, and does `ScannerAddress` need a IIgs variant? | Deferred by Josh, 2026-11-11. |

### Decided (Josh, 2026-11-11)

| # | Decision | Notes |
|---|---|---|
| Q6 | **Color and monitor type are not a video-device concern.** The machine emits signal-level output; the consumer picks the monitor. Decoded frames are shared per (sequence, output, provider). Each `VideoWindow` selects its own monitor; headless capture, screenshots, and the debugger use the same providers. The profile's `colorMode` (read by nothing today) becomes `defaultMonitor`, the initial monitor for new windows. | Josh's rationale: a real Apple IIe had one video output, the composite jack. The video hardware didn't decide whether you saw green, amber, black-and-white, or color; the monitor you plugged in did. A green-screen gave green and black ("greenscale"); an NTSC color monitor gave the hi-res colors. Originally specified with `MonitorType`/`IMonitorDecoder`; the names are superseded by the Pairing decision below. See §7.4, §7.5, §9, §11.4. |
| Layers | **Four layers:** (1) the video device owns soft-switch state and scans memory, with scanning separate from producing output; (2) output connectors (`Composite560Out`, `RgbOut`, later the IIgs outputs, conceivably `HdmiOut`/`DisplayPortOut`) are `IVideoSignalSource<TSignal>`; (3) frame providers are the monitors (`GreyscaleFrameProvider`, `GreenscaleFrameProvider`, `AmberscaleFrameProvider`, `NtscFrameProvider`, `RgbFrameProvider`); (4) consumers pick an output connector, then a frame provider. | See §6, §7, §11.1. |
| Pairing | **Output/monitor compatibility is enforced at compile time** with signal marker interfaces (`ICompositeSignal`, `IRgbSignal`) and `IFrameProvider<TSignal>` constraints. Plugging an RGB monitor into composite, or a mono monitor into RGB, does not compile. This replaces `IMonitorDecoder` and `MonitorType`. | Runtime panel dropdowns bridge to the typed pairing through `IVideoOutputVisitor<TResult>` and `FrameProviders.For<TSignal>()` (§7.4, §7.5). Tested by §14.3. |
| Q2 | **Multiple outputs can be live at once.** A machine exposes one `IVideoOutput` per output connector (IIe composite plus an RGB card; IIgs composite plus RGB), all fed from one shared scan per frame. | Resolves Q2. See §7.4, §8.2, §8.3, §14.11. |
| RGB card | **The IIe RGB card is an optional motherboard device** (`"type": "rgb-card"`) added by the profile, not a slot card. | An approved simplification. See §8.2, §11.4. |
| Hot thread | **None of the four layers runs on the emulator (hot) thread.** The hot thread only logs cycle-stamped display switch changes into a per-frame log (no allocation) and, at VBlank, snapshots video memory (~1 µs) into the triple buffer with that log. Scanning, signal generation, and frame providing replay lazily off-thread. The floating bus computes the scanner address arithmetically from the cycle count and reads RAM directly. The off-thread scanner never reads live RAM. | Rationale (correction): the IIe video circuit shared RAM and the bus with the CPU, reading on the alternate clock phase, and the IIgs VGC is more independent but still clock-locked. That lock-step is about *when* memory is read, which the cycle-stamped log and the floating-bus arithmetic reproduce exactly; nothing needs the scan itself to run on the CPU's thread. See §6, §7.2, §7.7, §8.1.6. |
| Locks | **Locks use `System.Threading.Lock`, never `object`.** | Repository style rule. It applies to the hub and every new type in this spec (§7.7). Existing `object` locks are being migrated in #402. |
| Q1 | **Intra-frame changes: switches now, memory reserved.** Display switch changes are replayed per fetch in v1. Intra-frame *memory* changes (beam racing) are not in v1, but the extension point is reserved in the contracts: `CapturedFrame.WriteLog`/`IVideoWriteLog` and the scanner's log merge exist from step 2 and 5, empty and tested. | Josh would like to support beam-racing games; not a priority. See §7.2.1, §7.3, §14.27. |
| Q4 | **Every-frame consumers use a separate recorder** that subscribes to `FrameReady` and acquires synchronously (pinning the captured slot). The main API stays latest-frame only. | See §11.6, §14.30. |
| Q5 | **GPU frame providers are allowed in the UI redo.** They are still `IFrameProvider<ICompositeSignal>`; the CPU providers and their goldens remain the reference. | See §11.5. |
| Q7 | **No idealized, fringe-free composite provider.** Providers stay physical; the RGB card is the real path to clean color. | See §7.5, §8.2. |
| Q8 | **Monitor fidelity: phosphor and RGB stay exact; NTSC defaults to the filtered picture, with room reserved.** Every provider carries an immutable `FrameProviderOptions` record. Phosphor and RGB defaults are exact. NTSC defaults to `NtscDecoder.FilteredYiq` with crisp text and crisp lo-res. Goldens are pinned to the option set they name. Later fidelity work adds option values or additional providers. | See §7.5, §9.1, §14.28. |
| Q10 | **Video-7 RGB is modeled first**: its four DHGR modes (16-color 140×192, 160×192 color, 560×192 mono, mixed) plus hi-res, lo-res, and text color, selected through the 80COL/AN3 protocol shared with Le Chat Mauve and similar cards, so later cards add modes incrementally. The modeled card also has the foreground/background text and hi-res modes (§8.2.1). | Verified in §8.2 against the Video-7 manuals, the AppleColor manual, patent 4,631,692, and AppleWin's behavior. See §8.2, §15 step 9. |
| RGB pixels | **RGB and newer outputs emit finished BGRA8888; palette mapping is the output's job.** `RgbOut` applies the Video-7's fixed 16-color RGBI table (the card physically output digital RGBI); `PocketGsRgbOut` applies the VGC's 12-bit palette; future HDMI/DisplayPort outputs likewise. `RgbFrameProvider` is a pass-through plus optional cosmetic options. Composite outputs emit dots and the monitor decodes color. | Mirrors the hardware: the card or chip did the color lookup, and an RGB monitor just displays it. See §7.4, §8.2, §8.3, §9.1. |

### Decided (Josh, 2026-12-22)

| # | Decision | Notes |
|---|---|---|
| NTSC default | **Filtered NTSC is the default; 4-dot stays available.** `NtscDecoder.FilteredYiq` is the default decoder. `NtscDecoder.FourDotWindow` remains an optional fast/legacy mode. | See §7.5, §9.1. |
| Crisp options | **Crisp text and crisp lo-res are ON by default, OFF for purists.** `NtscOptions.MonochromeTextLines` and `NtscOptions.CrispLoRes` both default to true. | See §7.5, §9.1. |
| Scanline flags | **Per-scanline mode signals** `ScanlineFlags.Text` and `ScanlineFlags.LoRes` drive the per-row NTSC decode. | See §7.5, §9.1. |
| Display Options | **NTSC options live in a Display Options panel** shown when NTSC is selected: Decoder (Filtered / 4-dot), Crisp text, and Crisp lo-res. | See §11.1, #1026. |
| Machine window | **One unified machine window (`VideoWindow`)** is the running machine's main UI and control surface. It uses a main-column top control bar and a full-height collapsible right Display Options panel instead of a menu bar. The debugger can add debugger-specific buttons to the control bars; `bpui` keeps debugger controls off. | See §11.1, §11.5, #1026. |

### Decided (Josh, 2026-12-23)

| # | Decision | Notes |
|---|---|---|
| RGB scanlines | **The RGB decoder stays 560×192.** The default CRT Display Surface doubles each scanline to 560×384. Text softening from #985 applies on that CRT surface, on both copies of a text line. | #1046 doubled in the provider; #1052 moved doubling to the Display Surface. See §8.2.4, §9.1. |
| Shaded monochrome | **Shaded monochrome is opt-in.** Raw dots stay the default (`MonochromeMode.RawDots`). Burst-off rows stay raw dots even in shaded mode. Crisp text applies only in shaded mode. | Implemented by #1035 / PR #1051. See §7.5, §9.1, §11.1, §11.2. |
| Display Surface | **#1052** implements a subscriber-side Display Surface after true-resolution decode: CRT (scanline doubling, optional scanline gaps, phosphor softening, brightness and fine-tuning dials), LCD/LED (crisp true-resolution pixels), or direct/headless. | See §1, §4, §6. |

### Planned (not yet implemented)

| # | Item | Notes |
|---|---|---|
| Streaming | **#738** specifies the streamable true-resolution shape and hybrid decode location. **#987** implements that shape. Host contracts already exist in `Host.Contracts/Presentation/`. | Design: [`specs/video/Streamable Video Signals and Frames Specification.md`](specs/video/Streamable%20Video%20Signals%20and%20Frames%20Specification.md). See §11.3. |
| GPU CRT shaders | **#1054** plans optional GPU CRT display shaders (phosphor glow, curvature, shadow mask, presets) on the CRT Display Surface. | Design: [`specs/video/GPU CRT Display Shaders Specification.md`](specs/video/GPU%20CRT%20Display%20Shaders%20Specification.md) (#460). See §4. |

## 18. Sources

- **[Sather]** Jim Sather, *Understanding the Apple IIe* (Quality Software, 1985):
  - ch. 5 "The Video Display": video address summation (vertical and horizontal counters to RAM address), the video scanner's alternate-phase RAM access, and the floating bus.
  - ch. 8 "Video Generation": the color reference burst (14 cycles, gated by CLRGATE' from the IOU after horizontal sync); no burst while TEXT is set; burst not inhibited during the text rows of MIXED mode, so those rows show color (p. 8-16); hi-res delay.
  - Scan: <https://dmcmillan.co.uk/blog/apple-iie-without-a-keyboard/Understanding_the_Apple_IIe.pdf>
- David Empson, "Color burst" (comp.sys.apple2): the Apple II does generate color burst for the text lines in mixed mode; the IIgs on an RGB monitor can show the text lines in fixed color. <https://www.mirrors.apple2.org.za/ground.icaen.uiowa.edu/MiscInfo/Empson/color.burst>
- AppleWin issue #763, "PAL Color Monitor support": discussion of mixed-mode text fringing on NTSC versus PAL output, quoting Sather p. 8-16. <https://github.com/AppleWin/AppleWin/issues/763>
- `specs/video/Apple II Video Display Specification.md` in this repository: mode memory layouts and timing.
- `specs/video/GPU CRT Display Shaders Specification.md` in this repository: design for #1054 (GPU CRT glow, curvature, mask, and presets on the CRT Display Surface).
- `specs/video/Streamable Video Signals and Frames Specification.md` in this repository: design for #738 / #987 (true-resolution stream layout, hybrid decode location, and host-contract mapping).
- US patent 4,631,692, Video-7 RGB interface: mode-register clock, power-on state, and the four DHGR interpretations. <https://www.freepatentsonline.com/4631692.html>
- Video-7 RGB-SL7 manual and Apple Extended 80-Column Text/AppleColor Card manual: mode sequences, F/B modes, text switches, and color names. See §8.2.7.
- Apple IIgs Technical Note #63, Master Color Values: the RGB values used for the Video-7 color numbers in §8.2.6. <https://apple2.gs/technotes/tn/iigs/TN.IIGS.063.txt>
