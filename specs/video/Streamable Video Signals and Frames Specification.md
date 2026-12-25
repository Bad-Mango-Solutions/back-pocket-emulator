# Streamable Video Signals and Frames Specification

| Field | Value |
|---|---|
| Status | Normative design for #738. Implementation is #987. |
| Design issue | [#738](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/738) |
| Implementation story | [#987](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/987) |
| Epic | [#405](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/405) |
| Builds on | [`VIDEO-PIPELINE-PRD.md`](../../VIDEO-PIPELINE-PRD.md) (§6, §7.2–§7.9, §8, §9.1, §11.1–§11.5), Display Surface (#1052), `BorderColor` (#1070), source PAR (#1071), host presentation contracts (#734) |
| Related | #811 (in-process publication), #820 (shared-memory video), #824 (network video), #1054 (GPU CRT shaders), #1048 / #1049 (expansion-slot outputs), #1021 (PocketGS identifier names) |

This document is the normative streaming design. If an implementation issue and this spec disagree, this spec wins. If this spec and `VIDEO-PIPELINE-PRD.md` disagree, the PRD wins. Ask on the issue rather than guess.

This part writes the decision and the shape down. It does not change production code or tests. Part 2 (#987) implements the encode/decode API, the additive `Host.Contracts/Presentation/` extensions listed here, and the tests in §12.

Transport itself (#811, #820, #824) is out of scope. The uncompressed logical layout below is what those transports carry.

---

## 1. Summary

The video pipeline already produces pooled leases: `Composite560Signal`, `RgbSignal`, and true-resolution `VideoFrame`. Those leases are correct for an in-process `VideoWindow`. They are not a host/client stream.

This spec:

1. Places streaming at **true resolution**, after frame-provider decode and **before** subscriber-side Display Surfaces.
2. Decides **hybrid decode**: the host always publishes the raw signal; a client that can run `IFrameProvider` decodes locally; the host may also publish a default true-resolution BGRA frame for thin clients.
3. Defines one uncompressed layout, magic `BPEVSTR1`, for composite signals, RGB signals with side data, and decoded BGRA frames with `DisplayFrameHints`.
4. Keeps `BPEVSIG1` (`VideoSignalFile`) as the debugger dump format at version 1. The live stream is a distinct layout. Carrying the new metadata does **not** bump `BPEVSIG1`.
5. Maps that layout onto `HostPresentationSample`, `HostBgraFrame`, `HostCompositeSignal`, `HostMonitorChoice`, and `IPresentationSubscription`, and lists the additive contract extensions #811, #820, and #824 need.
6. Keeps compile-time pairing across the host/client boundary by checking a submitted `HostMonitorChoice` against the selected output's signal kind.
7. Leaves room for beam-racing write logs, GPU frame providers, and later PocketGS or expansion-slot outputs.

In-process consumers (`VideoWindow`, later `bpui`) keep leasing from `IVideoSignalSource<TSignal>` unchanged. A shared-memory client (#820) attaches to the same layout without blocking the emulator thread.

Motivating later consumers, without adding transport scope here: a headless streaming adapter (OBS, FFmpeg, or a virtual camera) that runs `IDisplaySurface` and `CrtShaderRuntime` offscreen, and a future remote-access host (RDP, VNC, or WebRTC) that presents the same true-resolution stream.

---

## 2. Current state on `main` (ground truth)

These facts are from `main` at the time of this spec. #987 implements against them.

| Item | What the repo does today |
|---|---|
| Composite signal | `Composite560Signal`: 192 lines × 560 dots, `StrideWords = 9`, `Dots` is `ReadOnlyMemory<ulong>` packed LSB-first, `LineFlags` is `ReadOnlyMemory<ScanlineFlags>` (one `byte` per line). Dot `x` is bit `x & 63` of word `x >> 6`. Bits 560–575 stay 0. A byte view requires a little-endian host (`GetDotBytes()`). |
| RGB signal | `RgbSignal`: 560×192 finished BGRA8888, stride 560. Side data on the concrete type: `TextFetches(y)` (40 `bool`s), `SixColorFetches(y)` (40 `bool`s), `HiResBits(y)` (280 bytes, 0 or 1), `HiResPalette(y)` (40 bytes, 0 or 1). `IRgbSignal` exposes `TextFetches` only. |
| Decoded frame | `VideoFrame` leases BGRA8888. `VideoFrameInfo` carries `Sequence`, `Cycle`, `Width`, `Height`, `Stride` (pixels), `BorderColor` (default `0xFF000000`), `PixelAspectX` (default 1), `PixelAspectY` (default 2). Pocket2e composite and RGB report `BorderColor = 0xFF000000` and PAR `1:2`. |
| Display hints | `DisplayFrameHints` in `Rendering` holds optional per-fetch text flags. Composite frames leave it empty. CRT phosphor softening reads those flags. `BorderColor` is not part of the hints. |
| Frame providers | `GreyscaleFrameProvider`, `GreenscaleFrameProvider`, `AmberscaleFrameProvider`, `NtscFrameProvider` accept `ICompositeSignal`. `RgbFrameProvider` accepts `IRgbSignal`, copies true-resolution BGRA, and recolors 6-color hi-res fetches from `HiResBits` / `HiResPalette` / `SixColorFetches` when `RgbOptions.HiResDecode` is not the default `SelectiveFill`. Text softening lives on `CrtDisplaySurface`. |
| Provider options | `NtscOptions` (`Decoder`, `ColorKillerLagLines`, `MonochromeTextLines`, `CrispLoRes`), `MonochromeOptions` (`Mode`, `MonochromeTextLines`), `RgbOptions` (`HiResDecode`). `FrameProviderOptions` is an empty base record. |
| Display Surface | Subscriber-side. `DisplaySurfaceOptions` owns `Kind`, `ScanlineGaps`, `PhosphorSoftening`, and the picture dials (`Brightness`, `Contrast`, `Sharpness`, `Saturation`, `Tint`, `Gamma`, `ColorTemperature`). `CrtShaderOptions` and `CrtShaderRuntime` run after the CRT surface. |
| Debugger dump | `VideoSignalFile` writes `BPEVSIG1` version 1, 48-byte header, kind 1 composite (interleaved line layout) or kind 2 RGB (pixels only, no side data). There is no reader in the repo. Tests pin the 48-byte header. |
| Host contracts | `Host.Contracts` does not reference `Devices`. `HostCompositeSignal.Dots` is `ReadOnlyMemory<byte>`. `HostBgraFrame` and `HostCompositeSignal` carry neither `BorderColor` nor PAR. `HostPresentationSample` has `Frame` and composite `Signal` only. `HostMonitorChoice` carries no provider options. `Subscribe` takes a machine and a window, not an output name. Loopback validation currently requires an RGB sample to be finished BGRA with no raw signal. `HostMachineInfo.OutputKind` is one kind per machine. |
| Presentation publication | `InProcessHostSession.Presentation` is still a not-supported stub. Loopback stores whatever sample the test publishes. |

`HostApi.Version` stays 1: the extensions in §8 are additive optional fields with defaults.

---

## 3. Streaming / Display Surface boundary

```
Scanner → Output → Signal
        → Frame provider / signal decoder     true-resolution BGRA
                                              (560×192 today; 640×200 PocketGS;
                                               later expansion-slot sizes)
        → STREAMING BOUNDARY (#738 / #987)    raw signal and/or true-resolution frame
                                              + BorderColor + PAR + DisplayFrameHints
        → Display Surface (#1052)             subscriber-owned
              CRT:     doubling when source PAR is 1:2, gaps, phosphor softening, dials
                       → GPU CRT shader pass (#1054)     optional, client-side
              LCD/LED: crisp scaling
              Direct:  true-resolution pass-through
        → Consumer present
```

Rules:

- Streaming sits **at true resolution, ahead of subscriber-side Display Surfaces**. A CRT window, an LCD/LED window, a live thumbnail, a screenshot, and a remote client each choose their own surface after they receive the stream.
- The streamed decoded frame is the frame provider's true-resolution output. It is never scanline-doubled, never phosphor-softened, and never picture-dialed.
- `DisplaySurfaceOptions`, including the #1062 sharpness, saturation, tint, gamma, and color-temperature dials, stay subscriber/client-side. They are never written into `BPEVSTR1`.
- `CrtShaderOptions` and the GPU CRT shader pass (#1054) stay subscriber/client-side. The shader samples the presented CRT image, not the stream.
- A headless streaming adapter may run `IDisplaySurface` and `CrtShaderRuntime` offscreen on its own process. That is still subscriber-side presentation of the true-resolution stream.
- In-process `VideoWindow` keeps acquiring `VideoFrame` from the hub and applying its own surface. It does not have to go through `BPEVSTR1`.

`PixelAspectX : PixelAspectY` on the stream is the **source pixel aspect ratio (PAR)** of one source pixel, not the whole visible display aspect ratio (DAR) such as 4:3 or 16:9. CRT doubling and presenter stretch are subscriber decisions that read this pair.

---

## 4. Decode-location decision

### 4.1 Options evaluated

| Option | What it means | Fit against `Host.Contracts/Presentation/` |
|---|---|---|
| Host-side decode | Host runs every subscriber's provider and streams only BGRA. | Breaks the current rule that two windows share one latest sample and keep their own `Monitor`. A monitor or options change would need a host round-trip. A client GPU frame provider (#1054 / PRD Q5) could not decode composite. RGB `HiResDecode` would be a host-side per-window decode. |
| Client-side decode | Host streams only raw signals. Every client must run providers. | Matches per-window monitors. Leaves thin clients (simple viewers, some MCP tools) unable to show a picture. Current RGB comments say RGB publishes finished BGRA. |
| Hybrid | Host always publishes the raw signal. A decoding client applies its own monitor and options. The host may also publish a default true-resolution BGRA frame for thin clients. | Matches the current sample shape (composite signal optional frame; RGB frame) and extends RGB so a decoding client can apply `RgbOptions`. Two windows still share one sample. |

### 4.2 Decision

**Hybrid decode, with client-side decode as the presentation-plane default for interactive windows.**

1. **Canonical payload is the raw signal.** For a composite output the host publishes `Composite560Signal` (dots + `LineFlags` + `BorderColor` + PAR). For an RGB output the host publishes `RgbSignal` (pixels + `TextFetches` + `SixColorFetches` + `HiResBits` + `HiResPalette` + `BorderColor` + PAR).
2. **A decoding client** runs the matching `IFrameProvider` with that window's `HostMonitorChoice` and provider options, then applies its own Display Surface. Changing monitor or options is local. Two windows on one machine decode the same sequence independently.
3. **A thin client** reads the optional default true-resolution `HostBgraFrame`. The host produces that frame with the profile `defaultMonitor` and that provider's default options (`NtscOptions`, `MonochromeOptions`, or `RgbOptions` defaults). The default frame is a convenience, not the per-window picture.
4. **RGB default `HiResDecode` (`SelectiveFill`)** is already applied by `RgbOut` when it writes `RgbSignal.Pixels`. A thin client that ignores side data and shows those pixels, or the default decoded frame, sees the default RGB picture. A decoding client that selects `PairFill` or `IsolatedBit` must have the RGB side data.
5. **CRT phosphor softening** needs `DisplayFrameHints` beside a decoded RGB frame, or `TextFetches` on the raw RGB signal. Composite decoded frames carry empty hints.
6. **Host-side decode still happens** for in-process `VideoWindow` (unchanged hub leases) and when the host elects to publish the default BGRA frame. #811 may decode lazily on the host for a subscription that asked only for BGRA. That does not change the canonical raw-signal publication.

`Host.Contracts` stays free of `Devices` and `Rendering`. A decoding client that lives outside the host process references `Rendering` (or its own `IFrameProvider`) on the client side.

### 4.3 How provider options are carried

Provider options are **per subscription**, not per frame.

- A decoding client stores `HostMonitorChoice` plus `HostProviderOptions` locally and applies them when it decodes the latest raw signal.
- A thin client that wants a non-default host decode sends the same options to the host. The host then publishes a per-subscription decoded frame for that request. The shared latest sample still carries the raw signal and the default frame.
- Options never travel inside `BPEVSTR1` frame slots. They are control-plane state on the subscription (§8).

Defaults when a client omits options:

| Monitor | Options record | Default values |
|---|---|---|
| `Mono` / `Green` / `Amber` | `MonochromeOptions` | `Mode = RawDots`, `MonochromeTextLines = true` |
| `Ntsc` | `NtscOptions` | `Decoder = FilteredYiq`, `ColorKillerLagLines = 0`, `MonochromeTextLines = true`, `CrispLoRes = true` |
| `Rgb` | `RgbOptions` | `HiResDecode = SelectiveFill` |

Unknown option values are rejected the same way provider constructors reject them (`NotSupportedException` / `InvalidOperationException`). They are not silently replaced.

---

## 5. `BPEVSIG1` versus the live stream

**Decision: keep `BPEVSIG1` version 1 unchanged. Define a distinct live-stream layout, magic `BPEVSTR1`.**

Why not reuse or extend `BPEVSIG1`:

- `BPEVSIG1` is a one-shot debugger dump of one signal. It has no machine identity, no output identity, no decoded-frame kind, no RGB side data, no `DisplayFrameHints`, no `BorderColor`, and no PAR.
- Kind 1 interleaves each line's nine `uint64` words with one flag byte. In-memory `Composite560Signal` stores dots and flags as two contiguous arrays. Shared-memory views want those arrays, not the interleaved dump.
- Kind 2 writes RGB pixels only. A decoding client cannot apply `HiResDecode` or CRT text softening from that dump.
- Existing `video signal` tests pin version 1 and the 48-byte header. A version bump would rewrite a debugger format that this issue does not own.

`BPEVSIG1` version bump: **none**. Carrying `BorderColor`, PAR, RGB side data, and hints is the job of `BPEVSTR1`. A later debugger story may add `BPEVSIG2`; that is out of scope here.

Readers of an existing `BPEVSIG1` file apply these defaults for the missing metadata:

| Missing field | Default |
|---|---|
| `BorderColor` | `0xFF000000` |
| `PixelAspectX` | `1` |
| `PixelAspectY` | `2` |
| RGB side data | absent; treat as no 6-color recolor and no text fetches |
| `DisplayFrameHints` | empty |

A `BPEVSTR1` version 1 writer always emits `BorderColor`, `PixelAspectX`, and `PixelAspectY`. A `BPEVSTR1` reader that sees a truncated older packet is not defined: version 1 is the first stream version.

---

## 6. `BPEVSTR1` layout

All multi-byte integers are little-endian. Writers and readers require a little-endian host, matching `VideoSignalFile` and `Composite560Signal.GetDotBytes()`.

One packet is one payload kind. A presentation sample is one or two packets that share `Sequence`, `Cycle`, machine identity, and output identity: the raw signal, plus an optional default decoded frame.

### 6.1 Fixed header (96 bytes)

| Offset | Size | Type | Field |
|---|---|---|---|
| 0 | 8 | bytes | Magic `BPEVSTR1` (ASCII) |
| 8 | 2 | `uint16` | Format version, `1` |
| 10 | 2 | `uint16` | Kind: `1` composite signal, `2` RGB signal, `3` decoded BGRA frame. `4`–`15` reserved (§11). |
| 12 | 4 | `uint32` | Header size in bytes, including identity and padding. Minimum `96`. |
| 16 | 4 | `uint32` | Flags. Bit 0 = identity present (must be 1 in version 1). Bit 1 = RGB side data present (kind 2). Bit 2 = display hints present (kind 3). Bits 3–31 reserved, written 0. |
| 20 | 4 | `uint32` | Reserved, written 0. |
| 24 | 8 | `uint64` | `Sequence`. Published frames start at 1; 0 means none yet. |
| 32 | 8 | `uint64` | `Cycle`. |
| 40 | 4 | `uint32` | Width: `DotsPerLine` (kind 1) or pixel width (kinds 2 and 3). |
| 44 | 4 | `uint32` | Height: `Lines` (kind 1) or pixel height (kinds 2 and 3). |
| 48 | 4 | `uint32` | Stride: `StrideWords` in 64-bit words (kind 1) or row stride in pixels (kinds 2 and 3). |
| 52 | 4 | `uint32` | Payload size in bytes, starting at `HeaderSize`. |
| 56 | 4 | `uint32` | `BorderColor`, BGRA8888, alpha `0xFF`. |
| 60 | 4 | `int32` | `PixelAspectX`. Source PAR horizontal term, not DAR. |
| 64 | 4 | `int32` | `PixelAspectY`. Source PAR vertical term, not DAR. |
| 68 | 2 | `uint16` | `FetchesPerLine` for RGB side data or hints. `0` when unused. |
| 70 | 2 | `uint16` | `HiResColumns` for RGB `HiResBits`. `0` when unused. |
| 72 | 2 | `uint16` | Machine-id UTF-8 byte count. |
| 74 | 2 | `uint16` | Output-name UTF-8 byte count. |
| 76 | 2 | `uint16` | Output index, 0-based among that machine's live outputs. |
| 78 | 2 | `uint16` | Hint `FetchesPerLine` (kind 3). `0` when hints are empty. |
| 80 | 2 | `uint16` | Hint `LineCount` (kind 3). `0` when hints are empty. |
| 82 | 2 | `uint16` | Reserved, written 0. |
| 84 | 4 | `uint32` | Reserved, written 0. |
| 88 | 8 | `uint64` | Reserved, written 0. |

Identity follows the 96-byte prefix:

1. Machine id: `MachineIdByteCount` bytes of UTF-8, the opaque `MachineId.Value`. Length 1 through 256.
2. Output name: `OutputNameByteCount` bytes of UTF-8, the `IVideoOutput.Name` (`composite`, `rgb`, later names). Length 1 through 64.
3. Zero padding until `HeaderSize` is a multiple of 8.

`HeaderSize` is `96 + MachineIdByteCount + OutputNameByteCount`, rounded up to a multiple of 8.

A host may run many machines. A machine may publish many live outputs. The pair `(MachineId, OutputName)` plus `OutputIndex` identifies the stream. Two outputs must not share a name on one machine.

Pocket2e today: output `composite` index 0; when the RGB card is enabled, output `rgb` index 1.

### 6.2 Kind 1: composite signal

Payload is planar, matching the in-memory arrays, not the `BPEVSIG1` interleaved dump.

1. **Dots.** `Height × Stride × 8` bytes. Each 64-bit word is written little-endian. Line `y` starts at byte `y × Stride × 8`. Dot `x` of that line is bit `x & 63` of word `x >> 6`, least-significant bit first. Byte 0 of a word holds dots 0–7; bit 0 of that byte is dot 0. Bits past `Width` in the last word of each line are 0. For Pocket2e: `Width = 560`, `Height = 192`, `Stride = 9`, dots = 13,824 bytes.
2. **Line flags.** `Height` bytes immediately after the dots. Byte `y` is `(byte)LineFlags[y]`. `ScanlineFlags` bits: `ColorBurst = 1`, `Text = 2`, `LoRes = 4`. Unknown high bits are preserved on round-trip and ignored by current providers. For Pocket2e: 192 bytes.

Payload size = `Height × (Stride × 8 + 1)`. Pocket2e: 14,016 bytes.

`FetchesPerLine`, `HiResColumns`, hint fields, and flag bits 1–2 are 0.

**`HostCompositeSignal.Dots` (`byte`) versus `Composite560Signal.Dots` (`ulong`).** The host contract stores the little-endian byte view of the packed words. Length is `Height × StrideWords × 8`. That is exactly `MemoryMarshal.AsBytes` of `Composite560Signal.Dots` on a little-endian host, and exactly the kind 1 dots plane. `HostCompositeSignal.LineFlags` is the same `Height` bytes as kind 1 flags, one `ScanlineFlags` value per line. #987 converts `ulong` ↔ `byte` only at the `Host.Contracts` boundary; the wire never stores a `byte` per dot.

### 6.3 Kind 2: RGB signal

Payload order:

1. **Pixels.** `Height × Stride × 4` bytes. Each pixel is `uint32` BGRA8888 little-endian, alpha `0xFF`. Row `y` starts at byte `y × Stride × 4`. For Pocket2e: `Width = 560`, `Height = 192`, `Stride = 560`, pixels = 430,080 bytes.
2. **Side data**, present when flag bit 1 is set. Pocket2e `RgbSignal` always sets this bit. A future RGB-like signal with no side data clears the bit and omits the planes.

Side-data planes, in this order, when present:

| Plane | Count | Encoding |
|---|---|---|
| `TextFetches` | `Height × FetchesPerLine` bits | Packed LSB-first. Fetch 0 of line 0 is bit 0 of the first byte. A set bit means that fetch is text. Unused high bits in the last byte are 0. |
| `SixColorFetches` | `Height × FetchesPerLine` bits | Same packing. A set bit means that fetch is 6-color hi-res. |
| `HiResBits` | `Height × HiResColumns` bytes | One byte per hi-res column, `0` or `1`. Line `y` starts at `y × HiResColumns`. |
| `HiResPalette` | `Height × FetchesPerLine` bytes | One byte per fetch, `0` or `1`. Line `y` starts at `y × FetchesPerLine`. |

Packed-bit plane size = `ceil((Height × FetchesPerLine) / 8)` bytes.

Pocket2e: `FetchesPerLine = 40`, `HiResColumns = 280`. Side data = 960 + 960 + 53,760 + 7,680 = 63,360 bytes. Kind 2 payload = 493,440 bytes.

`RgbFrameProvider` needs pixels plus `SixColorFetches`, `HiResBits`, and `HiResPalette`. `CrtDisplaySurface` needs `TextFetches` (as `DisplayFrameHints`). All four planes travel with the raw RGB signal so a decoding client can apply any supported `RgbOptions` and then any Display Surface.

In-process `bool` spans pack to these bits only at encode time. Decode unpacks to `bool` when reconstructing an `IRgbSignal`.

### 6.4 Kind 3: true-resolution decoded BGRA frame

Payload order:

1. **Pixels.** `Height × Stride × 4` bytes, BGRA8888 little-endian, same packing as kind 2 pixels. This is the frame-provider output, not a Display Surface output. Pocket2e: 560×192, 430,080 bytes.
2. **Hints**, present when flag bit 2 is set. Packed `TextFetches` bits, `HintLineCount × HintFetchesPerLine` bits, same LSB-first packing as kind 2. `HintFetchesPerLine` and `HintLineCount` in the header describe this plane.

Composite decoded frames write flag bit 2 clear, hint counts 0, and no hint plane. RGB decoded frames copy `DisplayFrameHints.FromRgb` of the matching signal: Pocket2e uses 40 fetches × 192 lines, 960 bytes.

`BorderColor`, `PixelAspectX`, and `PixelAspectY` in the header are the values from `VideoFrameInfo`.

### 6.5 `BorderColor` and PAR placement and mapping

Both fields sit in the fixed header of every `BPEVSTR1` kind, at offsets 56, 60, and 64. They are not payload planes.

| Source | `BorderColor` | `PixelAspectX` | `PixelAspectY` |
|---|---|---|---|
| Pocket2e `Composite560Signal` / `RgbSignal` / decoded `VideoFrameInfo` | `0xFF000000` | `1` | `2` |
| Older `BPEVSIG1` dump | default `0xFF000000` | default `1` | default `2` |
| Future PocketGS VGC | color decoded from the VGC border | signal's own PAR | signal's own PAR |
| Square-pixel progressive | signal's border | `1` | `1` |
| Wide-pixel source | signal's border | `2` | `1` |
| VGA 320×200 / 640×400 | signal's border | `5` | `6` |

Mapping onto host contracts (additive fields, §8):

- `HostCompositeSignal.BorderColor` / `PixelAspectX` / `PixelAspectY` ← kind 1 header.
- `HostRgbSignal` (new) carries the same three fields from the kind 2 header.
- `HostBgraFrame.BorderColor` / `PixelAspectX` / `PixelAspectY` ← kind 3 header, or copied from the source signal when the host builds a default frame.
- Defaults on those records, and on a reader that is given a pre-#738 in-process value: `BorderColor = 0xFF000000`, `PixelAspectX = 1`, `PixelAspectY = 2`.

A client paints window margins from `BorderColor` and chooses CRT doubling and presenter aspect from the PAR pair, without knowing the machine model.

### 6.6 Latest-frame semantics and copies

The emulator thread never scans, encodes, or waits for a client.

| Path | Copy rule |
|---|---|
| In-process (`VideoWindow`, #811) | Zero-copy views of existing pool leases. `HostCompositeSignal.Dots` may wrap the little-endian byte view of the leased `ulong` words. The publisher must not mutate a published buffer. The loopback already hands the same instance back. |
| Shared memory (#820) | The host writes one `BPEVSTR1` packet into the back slot of a mapped latest-frame region per `(MachineId, OutputName)`. Publication is a sequence-counter handshake. Readers detect a torn slot and retry. Writers never wait on readers. The layout is the same bytes as §6; #820 does not invent a second shape. Beam-racing write logs, when they exist, ride a reserved kind on the same channel (§11). |
| Network (#824) | Copy or encode **only at the network boundary**. The uncompressed form is `BPEVSTR1`. A later codec may compress that packet; it must round-trip to the same logical fields. A slow link drops frames. |

A slow or absent client never blocks capture, signal generation, or another client's acquire. Latest-wins: an unread slot is overwritten. Sequence is the video-pipeline sequence. `HostPresentationSample.Sequence` is that value. "Latest" is the last publish, not the greatest sequence, matching the current sample docs.

Shared-memory identity may also appear in the mapping name negotiated by the IPC handshake. The packet still carries identity so a dump or a network message is self-describing.

---

## 7. Signal / provider pairing across the host/client boundary

Compile-time pairing stays: `NtscFrameProvider` cannot attach to `RgbOut`, and `RgbFrameProvider` cannot attach to `Composite560Out`. Host/client code holds outputs as kinds, so the same rule is a runtime check.

When a client calls `Subscribe` or `SetMonitor` with a `HostMonitorChoice`:

1. Resolve the subscription's output. If the client omitted an output name, use the machine profile `defaultOutput` (`composite` when absent).
2. Read that output's signal kind: composite → `HostVideoKind.Composite`; RGB → `HostVideoKind.Rgb`.
3. Accept the choice only when it fits:
   - Composite accepts `Mono`, `Green`, `Amber`, and `Ntsc`. It rejects `Rgb`.
   - RGB accepts only `Rgb`. It rejects `Mono`, `Green`, `Amber`, and `Ntsc`.
4. Reject a mismatch with `InvalidOperationException`, matching the current `SetMonitor` and loopback `MonitorFits` behavior.
5. Reject an unknown output name with `InvalidOperationException`.
6. Reject provider options that do not belong to the accepted monitor (NTSC options on a green monitor, RGB options on composite, and so on) with `InvalidOperationException`.

A client cannot apply an NTSC monitor to an RGB output. A decoding client that ignored the check would still fail when it tried to construct `NtscFrameProvider` against `IRgbSignal`.

`HostVideoState` and `HostMachineInfo` today expose one `OutputKind` per machine. That remains the default output's kind. The additive output list in §8 is how a client discovers a second live output.

---

## 8. Mapping onto `Host.Contracts/Presentation/`

#987 adds the members below. Existing members keep their meaning. `HostApi.Version` stays 1.

### 8.1 `HostVideoKind`

Unchanged values: `Composite`, `Rgb`. Later outputs that emit finished BGRA and pair with `RgbFrameProvider` use `Rgb`. A future signal with new semantics gets a new kind value; version 1 readers that do not know it refuse the sample.

### 8.2 `HostMonitorChoice`

Unchanged values: `Mono`, `Green`, `Amber`, `Ntsc`, `Rgb`. The choice still does not change the machine.

### 8.3 Additive `HostProviderOptions`

```csharp
public sealed record HostProviderOptions(
    HostMonitorChoice Monitor,
    byte Decoder = 1,                 // NtscDecoder: 0 FourDotWindow, 1 FilteredYiq
    int ColorKillerLagLines = 0,
    bool MonochromeTextLines = true,
    bool CrispLoRes = true,
    byte MonochromeMode = 0,          // 0 RawDots, 1 Shaded
    byte HiResDecode = 0);            // Video7HiResDecode: 0 SelectiveFill, 1 PairFill, 2 IsolatedBit
```

`Host.Contracts` cannot name `Devices` enums, so the wire and contract use the same numeric values those enums already have. Unused fields for a given monitor are ignored on apply and must round-trip as the defaults above when omitted.

### 8.4 `HostCompositeSignal`

Keep `Sequence`, `Cycle`, `Width`, `Height`, `Dots` (`ReadOnlyMemory<byte>`), `LineFlags`.

Add, with defaults:

- `int StrideWords = 9`
- `uint BorderColor = 0xFF000000`
- `int PixelAspectX = 1`
- `int PixelAspectY = 2`

`Dots.Length` must equal `Height × StrideWords × 8`. `LineFlags.Length` must be at least `Height`.

### 8.5 New `HostRgbSignal`

```csharp
public sealed record HostRgbSignal(
    ulong Sequence,
    ulong Cycle,
    int Width,
    int Height,
    int Stride,
    ReadOnlyMemory<byte> Bgra,
    int FetchesPerLine,
    int HiResColumns,
    ReadOnlyMemory<byte> TextFetches,
    ReadOnlyMemory<byte> SixColorFetches,
    ReadOnlyMemory<byte> HiResBits,
    ReadOnlyMemory<byte> HiResPalette,
    uint BorderColor = 0xFF000000,
    int PixelAspectX = 1,
    int PixelAspectY = 2);
```

`Bgra` is the little-endian byte view of the `uint` pixels, length at least `Stride × Height × 4`. Packed side-data lengths follow §6.3. Empty side-data memories mean the output published no side data.

### 8.6 `HostBgraFrame`

Keep `Sequence`, `Cycle`, `Width`, `Height`, `StrideBytes`, `Bgra`.

Add, with defaults:

- `uint BorderColor = 0xFF000000`
- `int PixelAspectX = 1`
- `int PixelAspectY = 2`
- `int HintFetchesPerLine = 0`
- `int HintLineCount = 0`
- `ReadOnlyMemory<byte> TextFetches = default` (packed bits, empty when no hints)

`StrideBytes` stays at least `Width × 4`. Mapping from `VideoFrameInfo`: `StrideBytes = Stride × 4` when the frame is tightly packed.

### 8.7 `HostPresentationSample`

Keep `Kind`, `Sequence`, `Cycle`, `Frame`, `Signal`.

Add:

- `string OutputName` (default `"composite"` when omitted on an old publisher)
- `HostRgbSignal? RgbSignal = null`

Publication rules after this spec:

| Kind | Raw signal | Default frame |
|---|---|---|
| Composite | `Signal` required for a decoding client. | `Frame` optional; present when the host published the default decode. |
| RGB | `RgbSignal` required for a decoding client. | `Frame` required for a thin client; the host always has finished BGRA. |

The loopback rule "an RGB sample is a finished BGRA frame and has no raw signal" is replaced by: an RGB sample has `Frame`, and may also have `RgbSignal`. `Signal` (composite) stays null on RGB samples.

At least one of `Frame`, `Signal`, and `RgbSignal` is present. `Kind` matches the output.

### 8.8 `IHostPresentation` and `IPresentationSubscription`

Additive members (existing signatures stay):

- `IHostPresentation.ListOutputs(MachineId machineId)` returns the live outputs: name, index, `HostVideoKind`.
- `Subscribe(machineId, windowId, monitor)` keeps working and binds the default output.
- Additive subscribe: machine, window, output name, monitor, optional `HostProviderOptions`.
- `IPresentationSubscription.OutputName` and `OutputKind`.
- `IPresentationSubscription.ProviderOptions`.
- `SetMonitor(monitor)` keeps the pairing check in §7.
- Additive `SetMonitor(monitor, options)` applies both after the same pairing check.
- `TryReadLatest` stays latest-wins and non-blocking.

`GetVideoState` stays a machine-level soft-switch snapshot. Its `Output` field is the default output's kind.

### 8.9 What #811, #820, and #824 consume

| Issue | Uses from this spec |
|---|---|
| #811 | Publish `HostPresentationSample` by reference. Composite samples carry `HostCompositeSignal` with byte dots, line flags, border, and PAR. RGB samples carry `HostBgraFrame` and `HostRgbSignal`. Decode location follows §4. No pixel copy in process. |
| #820 | Map `BPEVSTR1` packets, latest-frame, sequence-counter handshake, no writer wait. |
| #824 | Encode `BPEVSTR1` at the network boundary only. |

---

## 9. In-process consumers

- `VideoWindow` and later `bpui` keep calling `TryAcquireLatestFrame` / `TryAcquireLatestSignal` on the machine's outputs. They do not have to encode `BPEVSTR1`.
- Opening a host subscription does not change hub pooling, lease tickets, or `VideoWindow` presentation.
- A future shared-memory client attaches to the mapped `BPEVSTR1` slot, reads the latest complete packet, and never takes the emulator thread's path. If the client stalls, the host overwrites the slot.

---

## 10. Encode / decode API shape for #987

#987 implements a transport-agnostic codec, names below. Types that own buffers are `sealed class`es. Header values are records or `readonly record struct`s. No `unsafe` code. No static mutable state.

- `VideoStreamPacket` (or equivalent): encode from `ICompositeSignal`, `IRgbSignal`, or a decoded frame plus `DisplayFrameHints`; decode to the host-contract records or to owned copies a client can wrap as signals.
- Round-trip is bit-exact for composite dots and `LineFlags`, RGB pixels and side data, decoded BGRA, hints, `BorderColor`, and PAR.
- In-process publication may skip the byte packet and fill the host records from the leases.

Exact public names may follow repository conventions. The layout, defaults, pairing rules, and decode decision may not.

---

## 11. Future extensibility

Reserved, not implemented here:

| Reservation | How the layout leaves room |
|---|---|
| Beam-racing write log (PRD §7.2.1) | Kind `4` is reserved for a cycle-stamped write-log packet that shares `Sequence`, `Cycle`, and identity with the frame. Version 1 readers skip unknown kinds. |
| GPU frame providers / shaders (#1054) | A GPU provider still emits a kind 3 true-resolution BGRA frame. Shader options stay on the client. Kind `5` is reserved if a later GPU path needs a distinct payload; until then kind 3 is enough. |
| PocketGS outputs | New output names (for example `gs-composite`, `gs-rgb`) and the same kinds when the signal markers match. Geometry, `BorderColor`, and PAR come from the header, not from a hard-coded 560×192. |
| Expansion-slot outputs (#1048, #1049, Third Eye SVGA) | New output names and, if needed, a new `HostVideoKind` and `BPEVSTR1` kind ≥ 6. Square-pixel PAR `1:1` and other rational pairs already fit the header. |
| Header growth | `HeaderSize` is explicit. Reserved header fields are written 0. A version 1 reader rejects a version other than 1. |

Identity strings are length-prefixed so a later machine id or output name does not need a header rewrite.

---

## 12. Test plan for part 2 (#987)

#987 implements these tests. This spec PR adds none of them.

1. **Composite round-trip.** Encode a Pocket2e `Composite560Signal` (and at least one golden from the existing composite signal goldens) to `BPEVSTR1` kind 1 and decode it. Dots and `LineFlags` stay bit-exact, including `ColorBurst`, `Text`, and `LoRes`.
2. **Dot byte order.** Dot 0 is bit 0 of the first payload byte. Word 1 starts at byte 8. `HostCompositeSignal.Dots` equals the kind 1 dots plane. A `ulong` reconstructed from those bytes matches `Composite560Signal.Dots`.
3. **RGB round-trip.** Encode `RgbSignal` to kind 2. Pixels, `TextFetches`, `SixColorFetches`, `HiResBits`, and `HiResPalette` stay bit-exact.
4. **Decoded BGRA parity.** For the same signal and options, BGRA decoded from a streamed raw signal matches in-process `IFrameProvider.Provide` output. Cover `NtscOptions` (`FilteredYiq` and `FourDotWindow`, crisp flags on and off), `MonochromeOptions` (`RawDots` and `Shaded`), and `RgbOptions` (`SelectiveFill`, `PairFill`, `IsolatedBit`).
5. **Provider options round-trip.** `HostProviderOptions` survives subscribe / `SetMonitor` and produces the same decode as the matching `Devices` options records.
6. **`DisplayFrameHints`.** An RGB decoded kind 3 packet carries packed text-fetch bits that unpack to the same flags as `DisplayFrameHints.FromRgb`. A composite decoded packet carries empty hints.
7. **`BorderColor` and PAR.** Round-trip `0xFF000000` and `1:2` from Pocket2e signals and frames. Round-trip a non-black border and a non-default PAR (`1:1`, `2:1`, `5:6`) from a test signal. Mapping onto `HostBgraFrame`, `HostCompositeSignal`, and `HostRgbSignal` matches the header.
8. **Legacy defaults.** A `BPEVSIG1` version 1 dump, and a host-contract value constructed without the new fields, read as `BorderColor = 0xFF000000` and PAR `1:2`. `BPEVSIG1` files written after #987 stay version 1 with a 48-byte header.
9. **Identity.** Two machines and two outputs on one machine produce distinct `(MachineId, OutputName, OutputIndex)` headers. A reader rejects a packet whose identity does not match the subscription.
10. **Pairing.** `Ntsc` on an RGB output and `Rgb` on a composite output are rejected. The existing §14.3 compile-time pairing test still passes.
11. **Latest-frame / slow consumer.** A consumer that never drains does not block capture or acquire for other consumers. Leases are released.
12. **Zero-copy allocation.** Where this spec promises zero copy (in-process publication of an already-leased signal or frame), the path allocates 0 B over 1,000 iterations after warm-up.
13. **True-resolution boundary.** A streamed decoded frame is 560×192 on Pocket2e, not 560×384. Display Surface options and CRT shader options are absent from the packet.
14. **Build bar.** `dotnet build BackPocketEmulator.slnx -c Release -warnaserror` and `dotnet test BackPocketEmulator.slnx -c Release` stay clean.

---

## 13. Out of scope

- Production code and tests (#987).
- Changing the Display Surface layer (#1052) or implementing GPU CRT shaders (#1054).
- IPC or network transport (#811, #820, #824).
- Bumping or rewriting `BPEVSIG1`.
- Implementing PocketGS, expansion-slot cards, or beam racing.
