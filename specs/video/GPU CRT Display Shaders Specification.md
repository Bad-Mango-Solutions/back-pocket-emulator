# GPU CRT Display Shaders Specification

| Field | Value |
|---|---|
| Status | Design for #1054 / #1060. Slice 1 (#1054) and Slice 2 (#1060) expose the GPU pass and the window / `video crt` controls. |
| Design issue | [#460](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/460) |
| Implementation story | [#1054](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/1054) |
| Epic | [#405](https://github.com/Bad-Mango-Solutions/back-pocket-emulator/issues/405) |
| Builds on | Display Surface (#1052), [`VIDEO-PIPELINE-PRD.md`](../../VIDEO-PIPELINE-PRD.md) |
| Related | #1048 / #1049 (future expansion-slot outputs), #1021 (PocketGS identifier names), #738 / #987 (true-resolution streaming) |

This document is the normative design for optional GPU CRT post-processing. If an implementation issue and this spec disagree, this spec wins. Ask on the issue rather than guess.

NTSC artifact color and monochrome monitor modes are already implemented under #405 (including shaded monochrome, #1035) and are out of scope here. Scanline doubling, optional scanline gaps, phosphor black/white softening, and brightness / fine-tuning dials belong to the Display Surface (#1052). GPU signal decoding as a frame provider (PRD §11.5, decided Q5) is a different shader use and is also out of scope.

---

## 1. Summary

After #1052, a subscriber that wants a CRT picture takes a true-resolution decoded frame (`560×192` for Pocket2 composite and RGB, and later arbitrary sizes from PocketGS and expansion-slot outputs) and runs a **CRT Display Surface**. That surface owns scanline doubling and the CPU-side CRT cosmetics. This spec adds one optional **GPU CRT shader pass** on that CRT surface only.

The pass adds three adjustable effects:

1. **Phosphor glow / bloom** — a soft glow around lit pixels and scanlines.
2. **Screen curvature** — barrel distortion toward the tube edges.
3. **Aperture grille / shadow mask** — a subtle phosphor-stripe or dot-mask pattern.

Presets bundle those settings: **Off**, **Subtle**, **Classic CRT**, and **Custom**. `VideoWindow`'s collapsible Display Options panel and the `video` debug command expose the presets and the per-effect controls, following the existing option groups.

The default picture stays the #1052 CRT surface. With effects off, the presented pixels match that plain CRT surface **bit for bit**. LCD/LED surfaces and direct/headless subscribers (thumbnails, screenshots, MCP capture, the recorder) never run the pass.

The shader technology is the one this repository already ships: Avalonia 12.2.2 on Skia, SkiaSharp 3.119.4, SkSL compiled with `SKRuntimeEffect`, drawn through `ICustomDrawOperation` and `ISkiaSharpApiLeaseFeature`.

---

## 2. Current rendering setup (ground truth)

These facts are from `main` at the time of this spec. #1054 implements against them, plus whatever #1052 actually lands.

| Item | What the repo does today |
|---|---|
| Target framework | `net11.0` (`Directory.Build.props`). |
| UI toolkit | Avalonia **12.2.2** (`Directory.Packages.props`): `Avalonia`, `Avalonia.Desktop`, `Avalonia.Skia`, `Avalonia.Headless.NUnit`. |
| Rendering backend | Avalonia 12 dropped Direct2D. Skia is the backend. `Avalonia.Skia` 12.2.2 depends on **SkiaSharp 3.119.4**, which exposes `SKRuntimeEffect`. |
| Host startup | `bpui` (`src/BadMango.Emulator.UI/Program.cs`) and the debugger (`AvaloniaBootstrapper`) both call `AppBuilder.UsePlatformDetect()`. `bpui` references `Avalonia.Skia` directly. `Debug.UI` reaches Skia through `Avalonia.Desktop`. |
| Present path | `VideoWindow` holds `IWriteableBitmapPresenter`. On the UI thread it copies `VideoFrame` pixels into a `WriteableBitmap` (`PixelFormat.Bgra8888`, `AlphaFormat.Premul`) and assigns that bitmap to `Image` `VideoImage`. Interpolation is `RenderOptions.BitmapInterpolationMode="None"`. Stretch is `Uniform`. |
| Scale | Integer 1×–4×, default 2×. The picture control is sized to `CanonicalWidth * scale` by `CanonicalHeight * scale` (`560×384` today, because providers still double scanlines). |
| Layering | `BadMango.Emulator.Rendering` and `Devices` reference no Avalonia assembly (`LayeringTests`). Presenters that need Avalonia live in `BadMango.Emulator.Rendering.Avalonia`. `VideoWindow` lives in `Debug.UI`. |
| Headless UI tests | `Debug.UI.Tests` builds Avalonia with `UseHeadlessDrawing = true`. That path does not lease a Skia canvas. |
| Headless hosts | `emudbg --headless` and `emudbg-mcp` must not load Avalonia. `video screenshot` writes the provider frame as PNG and does not read the window. |
| `bpui` settings | `DisplaySettings.ScanlineEffect` and the Display Settings checkbox are host-shell placeholders. `bpui` does not host `VideoWindow` yet. CRT shader controls belong on the machine window, not on that unused settings page. |

`WriteableBitmapPresenter` copies rows into a locked framebuffer and keeps no CPU-side canvas. Effects-off presentation must keep that path.

---

## 3. Pipeline placement

### 3.1 Where the pass sits

```
Scanner → Output → Signal
        → Frame provider / signal decoder     true-resolution BGRA
                                              (560×192 today; 640×200 PocketGS;
                                               640×480 VGA and VDP sizes later)
        → Display Surface (#1052)             subscriber-owned
              CRT:     doubling, gaps, phosphor softening, dials
                       → GPU CRT shader pass (#1054)     optional
              LCD/LED: crisp scaling                     no shader pass
              none:    true-resolution frame             no shader pass
        → Consumer present
```

The shader pass runs **after** the CRT surface has produced its presented BGRA image, and **before** the window shows that image. It never sees the machine signal. It never runs inside a frame provider. It never writes back into the hub cache.

Input geometry is the CRT surface output, not the decoder output:

| Source | Decoder frame | CRT surface output (shader input) |
|---|---|---|
| Pocket2 composite / RGB | `560×192` | `560×384` (each scanline doubled) |
| PocketGS Super Hi-Res (later) | `640×200` | `640×400` |
| Expansion VGA (#1048, later) | card mode, for example `640×480` | CRT surface decides doubling; the shader takes whatever size the surface emitted |
| VDP / sprite board (#1049, later) | board native size | same rule |

The pass is resolution-agnostic. Width and height are uniforms (`uSrcSize`, `uDstSize`). No shader constant hard-codes `560`, `192`, or `384`.

### 3.2 What the CRT surface still owns

The GPU pass does **not** re-implement #1052 work:

- Scanline doubling
- Optional scanline gaps
- Phosphor black/white softening (the `0xFF101010` / `0xFFF0F0F0` text softening already on RGB)
- Brightness, contrast, and the other fine-tuning dials

Glow is a spatial bloom on top of that finished CRT image. It is not a second copy of phosphor softening.

### 3.3 Per-window / per-subscriber ownership

Each `VideoWindow` (and any later CRT subscriber) owns its own `CrtShaderOptions` and its own compiled effect instance. Two windows on one machine may run different presets. Changing one window never changes another window, a thumbnail, or a screenshot.

The hub still shares one decoded frame per `(sequence, output, provider, decoder options)`. Shader options are **not** part of that cache key. They live on the subscriber, the same way #1052 surface options do.

### 3.4 Surfaces and subscribers that never run the pass

| Subscriber | Shader pass |
|---|---|
| CRT `VideoWindow` with preset Off (the default) | Not invoked. Present path stays `WriteableBitmap` + `Image`. |
| CRT `VideoWindow` with Subtle, Classic CRT, or Custom | Invoked for that window only. |
| LCD/LED surface | Never invoked. The LCD/LED picture stays crisp. |
| Direct / headless: `video screenshot`, MCP capture, recorder, live thumbnail | Never invoked. Those subscribers consume true-resolution frames, or a #1052 surface if they asked for one, with no CRT shader. |
| `emudbg --headless`, `emudbg-mcp` | Avalonia is not loaded, so the pass cannot run. |

`video screenshot` keeps its current contract: it does not read the window's settings. A later optional `surface=` / `crt=` screenshot flag is a follow-up, not part of #1054.

### 3.5 Effects-off identity

When the effective shader options are Off (`GlowStrength = 0`, `CurvatureStrength = 0`, `MaskStrength = 0`):

- The window uses the same `WriteableBitmapPresenter` + `Image` path as the plain CRT surface.
- The shader is not compiled, not uploaded, and not drawn.
- The bitmap bytes equal the plain CRT surface output **bit for bit**, including alpha `0xFF`.

Switching from Classic CRT back to Off restores that identity on the next present. No residual glow, warp, or mask remains.

A fallback that cannot run the shader (see §7.5) also presents the plain CRT surface, bit for bit.

---

## 4. Effects

All strengths are `float` in `[0, 1]`. `0` disables that effect. Values outside the range are rejected at options construction with `ArgumentOutOfRangeException`.

Integer UI and REPL values are `0…100` and map as `strength = value / 100`.

### 4.1 Phosphor glow / bloom

**Look.** Lit pixels and scanlines pick up a soft halo. Dark areas stay dark. The halo is stronger on Classic CRT than on Subtle.

**Algorithm (normative enough to match goldens).** One fragment pass:

1. Sample the CRT surface at the (possibly curved) source coordinate.
2. Accumulate a small glow kernel around that coordinate in **source** pixels: a 9-tap tent (center plus the 8 neighbors at radius `1 + 2 * GlowStrength` source pixels), weights summing to 1.
3. `glow = max(kernel - source, 0)` so the halo is added light, not a blur of the whole picture.
4. `color = source + glow * GlowStrength * GlowGain`, with `GlowGain = 0.65`.
5. Clamp each channel to `[0, 1]`.

`GlowStrength = 0` skips the kernel and returns the source sample.

Glow radius is in source pixels so a 1× and a 4× window show the same halo relative to the emulated pixels. The destination scale does not change the glow shape.

### 4.2 Screen curvature

**Look.** The picture bows outward like a tube face. Corners pull in. The area outside the curved picture is opaque black (`0xFF000000`), the window's existing background.

**Coordinate space.** Work in destination UV `uv ∈ [0, 1]²` with origin at the top-left, matching Skia and Avalonia. Centered coordinates:

```
c = uv * 2 - 1
r2 = dot(c, c)
c' = c * (1 + k * r2)
uv' = c' * 0.5 + 0.5
```

`k = CurvatureStrength * 0.18`. Strength `0` is identity (`k = 0`).

**Aspect ratio.** The warp is applied in the destination rectangle the window already uses: CRT surface width × integer scale by CRT surface height × integer scale. Pocket2 `560×384` stays the current non-square-pixel layout (the window sizes the `Image` to `560 * scale` by `384 * scale`). The shader does not letterbox to 4:3 and does not change `VideoWindow.UpdateWindowSize`. Later surfaces keep whatever aspect the CRT surface and the window already chose.

**Edges.**

- If `uv'` is outside `[0, 1]²`, the fragment is opaque black. No clamp-to-edge smear.
- Source sampling uses clamp-to-edge only for taps that stay inside the source after the glow kernel.
- No overscan crop. The full CRT surface remains visible at the center; curvature only moves the edges.

**Sampling.** Curvature uses linear filtering of the CRT surface. Effects-off does not use this path, so nearest-neighbor `Image` presentation stays the default.

### 4.3 Aperture grille / shadow mask

**Look.** A subtle repeating phosphor pattern. Strength `0` draws no pattern. Strength `1` is still a monitor mask, not a costume overlay: peak darkening is 35% (`MaskStrength * 0.35`).

**Mask style** is warranted. Color tubes used either vertical aperture-grille stripes or a staggered shadow-mask dot triad. Both are cheap in one fragment shader, and the two looks are distinct enough that a style enum is clearer than a second strength.

| `CrtMaskStyle` | Pattern | Period in **logical destination** pixels |
|---|---|---|
| `ApertureGrille` (default) | Vertical RGB stripes | 3 logical destination pixels |
| `ShadowMask` | Staggered RGB triad dots | 3 logical destination pixels horizontally, 2 vertically; odd rows shift by 1.5 logical pixels |

Logical destination pixels are the same units `VideoWindow` already uses for integer scale: CRT surface size times scale. Display DPI is handled in §7.4. The mask is evaluated in those logical coordinates so the grille stays a fine pattern at 2×–4× instead of becoming fat source-pixel bars. At 1× the pattern is coarse; that is accepted.

**Reference algorithm.** Let `gap = MaskStrength * 0.35`. For aperture grille, `stripe = floor(logicalX) mod 3` with `0 = R`, `1 = G`, `2 = B`. For shadow mask, shift `logicalX` by `1.5` on odd `floor(logicalY)`, then take the same `mod 3`; also darken the vertical gap when `fract(logicalY / 2) > 0.75`.

Per-channel gain on a color monitor (NTSC or RGB):

```
gain.r = (stripe == 0) ? 1 : (1 - gap)
gain.g = (stripe == 1) ? 1 : (1 - gap)
gain.b = (stripe == 2) ? 1 : (1 - gap)
color.rgb *= gain
```

On a shadow-mask vertical gap, multiply `color.rgb` by `(1 - gap)` as well.

Monochrome phosphor windows (greenscale, amberscale, greyscale) still run the mask when the CRT surface is selected. They keep the source phosphor hue and only borrow a little stripe tint, then apply the same gap darkening:

```
stripeRgb = (stripe == 0) ? (1, 0, 0) : (stripe == 1) ? (0, 1, 0) : (0, 0, 1)
tinted = lerp(color.rgb, color.rgb * stripeRgb, 0.35)
color.rgb = tinted * gain
```

`MaskStrength = 0` skips the mask and leaves `color` unchanged.

### 4.4 Evaluation order

One fragment shader, in this order:

1. Curvature warp of destination UV → source UV
2. Outside-tube black
3. Source sample + glow
4. Mask multiply
5. Write BGRA, alpha `1`

No temporal phosphor persistence. That needs the previous frame and stays a later consumer-side effect (PRD §7.5).

---

## 5. Options, presets, and records

### 5.1 Separation from decoder options

Signal-decoder choices stay on `NtscOptions`, `MonochromeOptions`, and `RgbOptions`. CRT shader choices never appear on those records.

#1052 is expected to introduce a subscriber-side CRT surface options record (scanline gaps, phosphor softening, brightness, dials). This spec does not freeze #1052's type names. Whatever record #1052 lands for CRT surface options gains one nested property:

```csharp
public CrtShaderOptions Shaders { get; init; } = CrtShaderOptions.Off;
```

If #1052 lands a different CRT options type name, #1054 adds `Shaders` to that type. LCD/LED surface options do not gain this property.

`CrtShaderOptions` and its enums live in `BadMango.Emulator.Rendering`. That assembly stays Avalonia-free, so `VideoCommand` in `Debug.Infrastructure` can name the options without loading the UI. The GPU pass itself lives in `Rendering.Avalonia`.

### 5.2 Proposed types

Proposed C# identifiers avoid Apple trademark names. Apple machine names belong only in prose.

```csharp
namespace BadMango.Emulator.Rendering;

/// <summary>
/// Named CRT shader preset. Custom means the strengths no longer match a named preset.
/// </summary>
public enum CrtShaderPreset
{
    Off,
    Subtle,
    Classic,
    Custom,
}

/// <summary>
/// Phosphor mask pattern used when <see cref="CrtShaderOptions.MaskStrength"/> is greater than zero.
/// </summary>
public enum CrtMaskStyle
{
    ApertureGrille,
    ShadowMask,
}

/// <summary>
/// CRT shader strengths for one subscriber. Defaults are Off.
/// </summary>
public sealed record CrtShaderOptions
{
    public static CrtShaderOptions Off { get; } = new();

    public static CrtShaderOptions Subtle { get; } = new()
    {
        Preset = CrtShaderPreset.Subtle,
        GlowStrength = 0.20f,
        CurvatureStrength = 0.08f,
        MaskStrength = 0.15f,
        MaskStyle = CrtMaskStyle.ApertureGrille,
    };

    public static CrtShaderOptions Classic { get; } = new()
    {
        Preset = CrtShaderPreset.Classic,
        GlowStrength = 0.45f,
        CurvatureStrength = 0.22f,
        MaskStrength = 0.35f,
        MaskStyle = CrtMaskStyle.ApertureGrille,
    };

    public CrtShaderPreset Preset { get; init; } = CrtShaderPreset.Off;

    public float GlowStrength { get; init; }

    public float CurvatureStrength { get; init; }

    public float MaskStrength { get; init; }

    public CrtMaskStyle MaskStyle { get; init; } = CrtMaskStyle.ApertureGrille;

    public bool IsOff =>
        GlowStrength == 0f && CurvatureStrength == 0f && MaskStrength == 0f;
}
```

Construction validates ranges and enum values. A named preset whose strengths do not match the table in §5.3 is rejected; callers that edit one strength set `Preset = Custom`.

`IsOff` is the effects-off gate. Preset `Off` always has all strengths at `0`. Custom with all strengths at `0` is also Off for presentation: the shader is skipped.

These types are immutable records. They fit `net11.0`. Any lock added around a window's current options uses `System.Threading.Lock`. Paths use `Path.Join`. `.cs` files end with no trailing newline. No `static` mutable state: the `static` preset instances above are immutable.

### 5.3 Preset table

| Preset | Glow | Curvature | Mask | Mask style |
|---|---|---|---|---|
| Off (default) | 0.00 | 0.00 | 0.00 | Aperture grille (unused) |
| Subtle | 0.20 | 0.08 | 0.15 | Aperture grille |
| Classic CRT | 0.45 | 0.22 | 0.35 | Aperture grille |
| Custom | whatever the user last set | same | same | same |

Selecting a named preset overwrites all four effect fields. Moving a slider or changing mask style sets the preset to Custom and leaves the other fields alone.

### 5.4 Defaults

A new `VideoWindow` starts on CRT surface (once #1052 makes that the default surface, matching today's doubled picture) and `CrtShaderOptions.Off`. The first paint after #1054 therefore matches the #1052 CRT surface bit for bit.

---

## 6. Window and command controls

### 6.1 Display Options panel

`VideoWindow`'s Display Options panel stays the 270 px collapsible right panel. After #1052 it already has a Display Surface group (CRT vs LCD/LED and the surface dials). #1054 adds one fold-down group in the same scroll host as **NTSC options**, **RGB options**, and **Monochrome options**:

**CRT effects** — visible only when the selected Display Surface is CRT. Hidden for LCD/LED.

Controls, top to bottom, all non-focusable like the rest of the panel:

| Control | Values |
|---|---|
| Preset dropdown | Off, Subtle, Classic CRT, Custom |
| Glow slider | 0–100, default 0 |
| Curvature slider | 0–100, default 0 |
| Mask slider | 0–100, default 0 |
| Mask style dropdown | Aperture grille, Shadow mask |

Changing any of these re-presents the latest frame with no machine interaction, matching the existing option groups.

When the surface is LCD/LED, the CRT effects group is hidden and the stored CRT shader options are kept. Switching back to CRT restores them.

The unused `bpui` Display Settings scanline checkbox is not wired by #1054.

### 6.2 `video` debug command

Window commands, same rules as `video ntsc` / `video rgb` / `video mono`:

- They set the open window.
- With another surface selected, the setting is stored and applies when CRT is next selected.
- With no window open, they open one with that setting.
- Headless, they return `Video window not available in headless mode.`

| Command | Effect |
|---|---|
| `video crt preset <off\|subtle\|classic\|custom>` | Select a preset. `custom` keeps the current strengths and marks the preset Custom. |
| `video crt glow <0-100>` | Set glow; preset becomes Custom unless the result matches a named preset exactly. |
| `video crt curvature <0-100>` | Set curvature; same Custom rule. |
| `video crt mask <0-100>` | Set mask strength; same Custom rule. |
| `video crt maskstyle <grille\|shadow>` | Set mask style; preset becomes Custom unless the result matches a named preset. |

`video` with no arguments reports the CRT preset and the four effect values when a window is open.

`VideoWindowContext` gains nullable CRT fields, matching the existing NTSC/RGB/mono fields. `DebugWindowManager.ApplyVideoWindowContext` applies them.

`video screenshot` does not grow CRT arguments in #1054.

---

## 7. Shader technology

### 7.1 Chosen hook

**`ICustomDrawOperation` + `ISkiaSharpApiLeaseFeature` + `SKRuntimeEffect` (SkSL).**

Avalonia 12.2.2 still exposes `ICustomDrawOperation` in `Avalonia.Rendering.SceneGraph`. `Avalonia.Skia` 12.2.2 contains `ISkiaSharpApiLeaseFeature` / `ISkiaSharpApiLease` with `SkCanvas` and `GrContext`. SkiaSharp 3.119.4 provides `SKRuntimeEffect.Create`, `SKRuntimeEffectUniforms`, `SKRuntimeEffectChildren`, and `ToShader`.

Present path when effects are on:

1. `VideoWindow` still copies the CRT surface frame into a `WriteableBitmap` (the plain CRT image).
2. The picture control is a small `CrtShaderView` (or the existing `Image` is swapped for that view) whose `Render` issues one `ICustomDrawOperation`.
3. The operation leases the Skia canvas, uploads or wraps the CRT bitmap as a child shader, binds uniforms, and draws one rectangle covering the logical picture (`surfaceWidth * scale` by `surfaceHeight * scale` DIPs). The shader itself runs at the physical pixel size of that rectangle (§7.4).
4. `VideoWindow` calls `InvalidateVisual` after each present, as it does today.

Effects-off keeps `VideoImage` and does not construct the custom draw operation.

`Rendering.Avalonia` adds a `PackageReference` to `Avalonia.Skia` (version from central package management). SkiaSharp comes transitively at 3.119.4. `Rendering` still references no Avalonia and no SkiaSharp. `LayeringTests` stays valid; add a check that `Rendering` also references no `SkiaSharp` assembly.

### 7.2 Alternatives considered

| Approach | Why it is not the #1054 hook |
|---|---|
| Keep drawing only through `Image` + `WriteableBitmap` | No SkSL pass. Cannot curve, bloom, or mask on the GPU. |
| `CompositionCustomVisualHandler` | Right for free-running animation. This pass is driven by `FrameReady` presents, not a 60 Hz shader clock. Extra compositor lifetime for no gain. |
| OpenGL / Vulkan interop (`OpenGlControlBase`, imported GPU images) | Heavier than Skia, platform-specific, and unnecessary while Avalonia already composites with Skia. |
| CPU post-process in `Rendering` | Breaks the GPU requirement in #1054 and spends the 60 fps budget on the UI thread. A Skia **raster** execution of the same SkSL is the software fallback, not a second CPU algorithm. |
| GPU frame provider (PRD Q5) | Decodes the machine signal. Different layer, different goldens. |

### 7.3 Compilation and caching

Each CRT shader subscriber owns one `CrtShaderRuntime` instance (name may vary; it is an instance, not a static cache):

- SkSL source is an immutable string or an embedded resource. `static readonly` source text is allowed.
- `SKRuntimeEffect.Create` runs once, on the first effects-on present, on the thread that draws.
- Compile failure logs the Skia error text with the injected `Serilog.ILogger` and falls back to the plain CRT surface.
- Uniforms and the source child shader are rebuilt when the frame, scale, or options change. The compiled effect is reused.
- `Dispose` of the window disposes the effect, any GPU surface, and the draw resources.

No `static` mutable field holds a compiled effect, a GRContext, or a bitmap. Two windows compile independently. That satisfies the no-static-mutable-state rule and G10 (multi-machine safe).

`SKRuntimeEffectUniforms` / children objects may be instance fields and reused.

### 7.4 Uniforms

| Uniform | Meaning |
|---|---|
| `uSrcSize` | `float2` CRT surface width and height, in source pixels |
| `uDstSize` | `float2` physical destination width and height, in device pixels |
| `uRenderScaling` | `float` Avalonia `RenderScaling` of the window (`1.0` at 96 DPI) |
| `uGlow` | `GlowStrength` |
| `uCurvature` | `CurvatureStrength` |
| `uMask` | `MaskStrength` |
| `uMaskStyle` | `0` aperture grille, `1` shadow mask |
| child `uScreen` | CRT surface bitmap shader, clamp tile mode |

Logical picture size is `uSrcSize * integerScale` DIPs, matching `VideoWindow.UpdateWindowSize` today. Physical size is logical size times `uRenderScaling`. `fragCoord` is in physical pixels. Curvature UV uses `fragCoord / uDstSize`. Mask coordinates use logical pixels: `logical = fragCoord / uRenderScaling`. Integer window scale is not a separate uniform.

### 7.5 Fallback and headless behavior

| Condition | Behavior |
|---|---|
| Effects off | Plain CRT `WriteableBitmap` + `Image`. Bit-identical. |
| Skia lease succeeds and `GrContext` is non-null | GPU SkSL pass. |
| Skia lease succeeds and `GrContext` is null (software Skia) | Same SkSL on a raster `SKSurface`, then blit. Same look, slower. Must still meet the §8 budget at 1× and 2×; 3× and 4× may miss the GPU budget and then fall back to plain CRT if a frame would exceed 16.67 ms. |
| `TryGetFeature<ISkiaSharpApiLeaseFeature>()` is null (`UseHeadlessDrawing = true`, or a non-Skia backend) | Plain CRT surface. Log once per window. |
| Effect compile fails | Plain CRT surface. Log the compiler error. |

Headless `emudbg` never loads this code.

Existing `Debug.UI.Tests` keep `UseHeadlessDrawing = true`. Those tests cover panel wiring and effects-off identity. Shader image tests use a **separate** headless builder with `UseHeadlessDrawing = false` so Skia is present, or an offscreen Skia raster helper that compiles the same `SKRuntimeEffect` without a window.

`RenderTargetBitmap` is software and is not the golden path for GPU output.

### 7.6 Cross-platform notes

`UsePlatformDetect()` already selects the GPU path Avalonia supports on each desktop OS (ANGLE/D3D11 on Windows, GL on Linux, Metal on macOS) and falls back to software. The shader pass uses only Skia APIs, so it rides that choice.

- Windows, Linux, macOS desktop: supported.
- Remote desktop / VM without a GPU: software Skia path in §7.5.
- Browser (`bpui` later, #737): same SkSL if the Skia lease exists; otherwise plain CRT.
- Do not add a Direct2D or platform-native shader path.

`SkiaOptions.MaxGpuResourceSizeBytes` may be raised at host startup if 4× CRT textures thrash the default ~28 MB cache. That is an implementation measurement, not a default change in this spec.

---

## 8. Performance budget

The machine window must sustain a steady **60 fps** (16.67 ms per presented frame). Decode and the #1052 CRT surface already consume part of that. The shader pass budget below is GPU time for the pass alone, measured after warm-up, Classic CRT preset, Pocket2 `560×384` CRT surface input, at **render scaling 1.0** (96 DPI). Destination sizes in the table are logical pixels, which equal physical pixels at that scaling.

| Scale | Logical destination | Physical destination at 1.0 scaling | Shader-pass budget |
|---|---|---|---|
| 1× | `560×384` | `560×384` | ≤ 1.0 ms |
| 2× (default) | `1120×768` | `1120×768` | ≤ 1.5 ms |
| 3× | `1680×1152` | `1680×1152` | ≤ 2.5 ms |
| 4× | `2240×1536` | `2240×1536` | ≤ 4.0 ms |

The rest of the 16.67 ms stays available for decode, the CRT surface, UI composition, and vsync.

The budget follows **physical** destination pixels, not logical window scale. At render scaling `S`, physical size is logical size times `S`. Use the table row whose physical destination matches, or the next larger row if the size falls between rows. Example: 2× window scale at 200% scaling (`S = 2`) draws `2240×1536` physical pixels, the same physical size as 4× at scaling 1.0, so the budget is ≤ 4.0 ms. The whole frame still stays inside 16.67 ms.

Larger future surfaces (PocketGS `640×400`, VGA `640×480` and above) use the same 4× budget ceiling when the physical destination is at most 4 megapixels. Above 4 megapixels the pass must still finish in time for 60 fps; if a measurement misses, that surface falls back to plain CRT rather than hitching.

**How to verify**

1. Offscreen or windowed draw of the Classic CRT preset at each scale, 30 warm-up frames, then 120 measured frames. The §8 table runs at render scaling 1.0. One extra `[Explicit]` case runs 2× window scale at render scaling 2.0.
2. Record median and p95 GPU (or raster) time for the pass only.
3. Pass when p95 is within the table on a GPU-backed Skia context.
4. CI runs the same loop on Skia raster and asserts correctness; the GPU frame-time budget test is marked NUnit `[Explicit]` so CI does not run it without a GPU, and reports a missing `GRContext` precondition via `Assume.That` or `Assert.Inconclusive` (not `Assert.Ignore`).
5. Effects-off presents are excluded from the shader timer; they must not pay upload or compile cost.

The 9-tap glow, single-pass curvature, and destination-space mask are chosen so 4× stays inside 4 ms on a typical desktop GPU. A multi-pass bloom pyramid is out of scope unless a measurement shows the 9-tap cannot meet the budget.

---

## 9. Testing strategy

NUnit, matching the rest of the repo. Goldens live next to the shader tests, with an update environment variable in the same style as `BPE_UPDATE_FRAME_GOLDENS`.

### 9.1 Effects-off identity

For a fixed Pocket2 hi-res NTSC frame (and one RGB frame, one greenscale frame):

1. Render the plain CRT surface from #1052.
2. Present through the #1054 path with `CrtShaderOptions.Off`.
3. Assert the presented BGRA bytes are equal, bit for bit.

Repeat after Classic CRT → Off. Repeat with LCD/LED selected and assert the LCD/LED bytes never change when CRT shader options change.

### 9.2 Preset image tests

Input: one frozen CRT-surface frame (hi-res color, mixed text, and a mostly-black border so curvature corners are visible).

| Case | Check |
|---|---|
| Off | Bit-for-bit vs plain CRT (§9.1). |
| Subtle, 1× and 2× | Golden PNG from Skia **raster** of the same SkSL. Exact match on raster. |
| Classic CRT, 1× and 2× | Same. |
| Classic CRT, 4× | Same raster golden, plus the §8 budget when a GPU is present. |
| Custom (glow only, curvature only, each mask style) | Raster golden or a tight property check (corners black when curvature > 0; mask period visible; glow raises neighbor luminance). |
| GPU vs raster | When `GrContext` exists, GPU output vs the raster golden: max per-channel delta ≤ 2, mean delta ≤ 0.5. |
| High-DPI mask | Classic CRT at 2× window scale and render scaling 2.0: the grille period stays 3 logical pixels (6 physical pixels), and the physical frame is `2240×1536`. |

Raster goldens are the CI reference because GPU vendors differ by a level or two. GPU tests use the tolerance above. Goldens are captured at render scaling 1.0 unless the case names another scaling.

### 9.3 Isolation tests

- LCD/LED window: changing CRT shader options does not change pixels.
- `video screenshot` PNG equals the decoder/surface frame with no shader, regardless of the open window's preset.
- Two windows: Classic on one, Off on the other; each matches its own path.
- Headless `video crt preset classic` returns the headless window error.
- `Rendering` still references no Avalonia and no SkiaSharp.

### 9.4 UI and command tests

- Display Options shows **CRT effects** only for the CRT surface.
- Preset dropdown writes the §5.3 strengths.
- Moving Glow sets Custom.
- `video crt preset subtle` updates the open window; `video crt glow 45` stores Custom.
- Headless UI tests with `UseHeadlessDrawing = true` assert control state and effects-off identity. They do not assert shader pixels.

### 9.5 Layering and rules

Implementation PRs keep:

- `dotnet build BackPocketEmulator.slnx -c Release -warnaserror`
- `dotnet test BackPocketEmulator.slnx -c Release`
- `System.Threading.Lock`, `Path.Join`, no trailing newline on `.cs` files
- no `static` mutable state
- no Apple trademark names in C# identifiers

---

## 10. Implementation scope

The implementation is tracked as three flat stories directly under epic #405 (no sub-epic), keeping each slice to one Size S/M pull request:

1. **#1054 — CRT shader options and GPU pass** (blocked by #1052): `CrtShaderOptions`, presets, `SKRuntimeEffect` runtime, effects-on draw path, effects-off identity, software/headless fallback. No panel work beyond consuming options.
2. **#1060 — Window and `video` controls** (blocked by #1054): Display Options **CRT effects** group, `VideoWindowContext`, `video crt …` subcommands, headless UI tests for the panel.
3. **#1061 — Preset goldens and frame-time check** (blocked by #1054 and #1060): Raster goldens, GPU tolerance compares, isolation tests, and `[Explicit]` §8 budget measurement.

No further design issue is required unless #1052 lands a Display Surface shape that contradicts §3 or §5; in that case update this spec before starting #1054.

Out of scope for all three slices: bezels, temporal persistence, GPU frame providers, screenshot shader flags, wiring `bpui` Display Settings, and LCD/LED shaders.

---

## 11. Acceptance checklist for #1054

- [ ] Shader pass runs only on a CRT Display Surface, after true-resolution decode and the #1052 CRT cosmetics.
- [ ] Input size is the CRT surface output; the shader is not hard-coded to `560×192`.
- [ ] Each window owns its options; LCD/LED, thumbnails, screenshots, and headless hosts are unchanged.
- [ ] Effects-off output matches the plain CRT surface bit for bit.
- [ ] Glow, curvature, and mask have the names, ranges, and defaults in §4 and §5.
- [ ] Presets Off / Subtle / Classic CRT / Custom match §5.3.
- [ ] Display Options and `video crt` expose presets and per-effect controls.
- [ ] Implementation uses `ICustomDrawOperation`, `ISkiaSharpApiLeaseFeature`, and `SKRuntimeEffect`, with instance-owned compile cache and the §7.5 fallbacks.
- [ ] Classic CRT meets the §8 budget at 1×–4× on a GPU context at render scaling 1.0, and the 2× / 200% scaling case meets the 4× physical-pixel budget of ≤ 4.0 ms.
- [ ] Tests in §9 pass.

---

## 12. Sources

- [`VIDEO-PIPELINE-PRD.md`](../../VIDEO-PIPELINE-PRD.md) §1, §4, §6, §11.1, §11.2, §17.
- Issues #460, #1052, #1054, #405, #1048, #1049.
- `Directory.Packages.props`: Avalonia 12.2.2.
- `src/BadMango.Emulator.Debug.UI/Views/VideoWindow.axaml` and `.axaml.cs`: `Image` present path, scale 1–4, Display Options groups.
- `src/BadMango.Emulator.Rendering.Avalonia/WriteableBitmapPresenter.cs`.
- `src/BadMango.Emulator.UI/Program.cs` and `AvaloniaBootstrapper`: `UsePlatformDetect()`.
- `tests/BadMango.Emulator.Debug.UI.Tests/TestAppBuilder.cs`: `UseHeadlessDrawing = true`.
- Avalonia 12.2.2 `Avalonia.Skia` package: SkiaSharp 3.119.4 dependency; `ISkiaSharpApiLeaseFeature` in `Avalonia.Skia.dll`.
- SkiaSharp 3.119.4: `SKRuntimeEffect.Create`, `ToShader`.
- [Avalonia custom rendering](https://docs.avaloniaui.net/docs/graphics-animation/custom-rendering): `ICustomDrawOperation` and the Skia lease.
- [Avalonia 12 breaking changes](https://docs.avaloniaui.net/docs/avalonia12-breaking-changes): Direct2D removed; Skia is the backend.
