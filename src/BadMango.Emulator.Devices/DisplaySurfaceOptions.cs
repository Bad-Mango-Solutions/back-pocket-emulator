// <copyright file="DisplaySurfaceOptions.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Subscriber-owned presentation options for a Display Surface.
/// </summary>
/// <remarks>
/// Each window or subscriber keeps its own record. Decoder options stay on
/// <see cref="FrameProviderOptions"/>. Future GPU CRT shaders (#1054) extend this
/// record or add a derived CRT options type without changing the decoder boundary.
/// </remarks>
public sealed record DisplaySurfaceOptions
{
    /// <summary>
    /// Gets the default CRT options that keep the previous window appearance.
    /// </summary>
    public static DisplaySurfaceOptions DefaultCrt { get; } = new();

    /// <summary>
    /// Gets the default LCD/LED options: crisp pixels, no CRT softening or gaps.
    /// </summary>
    public static DisplaySurfaceOptions DefaultLcdLed { get; } = new()
    {
        Kind = DisplaySurfaceKind.LcdLed,
        PhosphorSoftening = false,
    };

    /// <summary>
    /// Gets the default direct options used by headless true-resolution subscribers.
    /// </summary>
    public static DisplaySurfaceOptions DefaultDirect { get; } = new()
    {
        Kind = DisplaySurfaceKind.Direct,
        PhosphorSoftening = false,
    };

    /// <summary>
    /// Gets the surface technology.
    /// </summary>
    /// <value><see cref="DisplaySurfaceKind.Crt"/> is the default window appearance.</value>
    public DisplaySurfaceKind Kind { get; init; } = DisplaySurfaceKind.Crt;

    /// <summary>
    /// Gets a value indicating whether CRT scanline gaps darken the second copy of each line.
    /// </summary>
    /// <value><see langword="false"/> is the default, matching the previous doubled picture.</value>
    public bool ScanlineGaps { get; init; }

    /// <summary>
    /// Gets a value indicating whether CRT phosphor softening remaps pure RGB text black and white.
    /// </summary>
    /// <value>
    /// <see langword="true"/> by default. Text fetches then map <c>0xFF000000</c> to
    /// <c>0xFF101010</c> and <c>0xFFFFFFFF</c> to <c>0xFFF0F0F0</c>. Graphics pixels stay crisp.
    /// </value>
    public bool PhosphorSoftening { get; init; } = true;

    /// <summary>
    /// Gets the brightness scale applied after surface geometry.
    /// </summary>
    /// <value><c>1.0</c> is an exact pass-through.</value>
    public float Brightness { get; init; } = 1.0f;

    /// <summary>
    /// Gets the contrast scale applied around mid-gray after brightness.
    /// </summary>
    /// <value><c>1.0</c> is an exact pass-through.</value>
    public float Contrast { get; init; } = 1.0f;
}