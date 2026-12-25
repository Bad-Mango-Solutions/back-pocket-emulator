// <copyright file="VideoWindowContext.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Infrastructure.Commands;

using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Devices;
using BadMango.Emulator.Rendering;

/// <summary>
/// Context data for video window operations.
/// </summary>
public sealed class VideoWindowContext
{
    /// <summary>
    /// Gets or sets the machine to attach to the video window.
    /// </summary>
    public IMachine? Machine { get; set; }

    /// <summary>
    /// Gets or sets the display scale factor (1-4).
    /// </summary>
    public int? Scale { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether to toggle FPS display.
    /// </summary>
    public bool ToggleFps { get; set; }

    /// <summary>
    /// Gets or sets the explicit FPS display state.
    /// </summary>
    public bool? ShowFps { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether to force a display refresh.
    /// </summary>
    public bool ForceRefresh { get; set; }

    /// <summary>
    /// Gets or sets the monitor id to select, such as <c>greenscale</c> or <c>ntsc</c>.
    /// </summary>
    public string? ColorMode { get; set; }

    /// <summary>
    /// Gets or sets the NTSC decoder to apply, or <see langword="null"/> to leave it unchanged.
    /// </summary>
    public NtscDecoder? NtscDecoder { get; set; }

    /// <summary>
    /// Gets or sets whether mixed-mode text lines are drawn crisp, or <see langword="null"/> to leave the setting unchanged.
    /// </summary>
    public bool? NtscMonochromeTextLines { get; set; }

    /// <summary>
    /// Gets or sets whether lo-res cells are drawn crisp, or <see langword="null"/> to leave the setting unchanged.
    /// </summary>
    public bool? NtscCrispLoRes { get; set; }

    /// <summary>
    /// Gets or sets the Video-7 6-color hi-res decode to apply, or <see langword="null"/> to leave it unchanged.
    /// </summary>
    public Video7HiResDecode? RgbHiResDecode { get; set; }

    /// <summary>
    /// Gets or sets the monochrome rendering mode to apply, or <see langword="null"/> to leave it unchanged.
    /// </summary>
    public MonochromeMode? MonochromeMode { get; set; }

    /// <summary>
    /// Gets or sets whether mixed-mode text lines are drawn crisp in shaded mode, or <see langword="null"/> to leave the setting unchanged.
    /// </summary>
    public bool? MonochromeTextLines { get; set; }

    /// <summary>
    /// Gets or sets the display surface kind to apply, or <see langword="null"/> to leave it unchanged.
    /// </summary>
    public DisplaySurfaceKind? SurfaceKind { get; set; }

    /// <summary>
    /// Gets or sets whether CRT scanline gaps are drawn, or <see langword="null"/> to leave the setting unchanged.
    /// </summary>
    public bool? SurfaceScanlineGaps { get; set; }

    /// <summary>
    /// Gets or sets whether CRT phosphor softening is applied, or <see langword="null"/> to leave the setting unchanged.
    /// </summary>
    public bool? SurfacePhosphorSoftening { get; set; }

    /// <summary>
    /// Gets or sets the surface brightness percent in <c>0…100</c>, or <see langword="null"/> to leave it unchanged.
    /// </summary>
    public int? SurfaceBrightnessPercent { get; set; }

    /// <summary>
    /// Gets or sets the surface contrast percent in <c>0…100</c>, or <see langword="null"/> to leave it unchanged.
    /// </summary>
    public int? SurfaceContrastPercent { get; set; }

    /// <summary>
    /// Gets or sets the surface sharpness percent in <c>0…100</c>, or <see langword="null"/> to leave it unchanged.
    /// </summary>
    public int? SurfaceSharpnessPercent { get; set; }

    /// <summary>
    /// Gets or sets the surface saturation percent in <c>0…100</c>, or <see langword="null"/> to leave it unchanged.
    /// </summary>
    public int? SurfaceSaturationPercent { get; set; }

    /// <summary>
    /// Gets or sets the surface tint percent in <c>-100…100</c>, or <see langword="null"/> to leave it unchanged.
    /// </summary>
    public int? SurfaceTintPercent { get; set; }

    /// <summary>
    /// Gets or sets the surface gamma percent in <c>0…100</c>, or <see langword="null"/> to leave it unchanged.
    /// </summary>
    public int? SurfaceGammaPercent { get; set; }

    /// <summary>
    /// Gets or sets the surface color-temperature percent in <c>-100…100</c>, or <see langword="null"/> to leave it unchanged.
    /// </summary>
    public int? SurfaceColorTemperaturePercent { get; set; }

    /// <summary>
    /// Gets or sets the CRT shader preset to apply, or <see langword="null"/> to leave it unchanged.
    /// </summary>
    public CrtShaderPreset? CrtPreset { get; set; }

    /// <summary>
    /// Gets or sets the CRT glow percent in <c>0…100</c>, or <see langword="null"/> to leave it unchanged.
    /// </summary>
    public int? CrtGlowPercent { get; set; }

    /// <summary>
    /// Gets or sets the CRT curvature percent in <c>0…100</c>, or <see langword="null"/> to leave it unchanged.
    /// </summary>
    public int? CrtCurvaturePercent { get; set; }

    /// <summary>
    /// Gets or sets the CRT mask percent in <c>0…100</c>, or <see langword="null"/> to leave it unchanged.
    /// </summary>
    public int? CrtMaskPercent { get; set; }

    /// <summary>
    /// Gets or sets the CRT mask style, or <see langword="null"/> to leave it unchanged.
    /// </summary>
    public CrtMaskStyle? CrtMaskStyle { get; set; }
}