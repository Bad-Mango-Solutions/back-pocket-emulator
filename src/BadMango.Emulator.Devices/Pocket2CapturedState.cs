// <copyright file="Pocket2CapturedState.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Captured Pocket2 video state for one published frame slot.
/// </summary>
public sealed class Pocket2CapturedState : ICapturedStartSwitches
{
    /// <summary>
    /// First captured display-memory address.
    /// </summary>
    internal const int BaseAddress = 0x0400;

    /// <summary>
    /// Address one past the last captured display-memory address.
    /// </summary>
    internal const int EndAddress = 0x6000;

    /// <summary>
    /// Number of bytes captured for each memory bank.
    /// </summary>
    internal const int MemorySize = EndAddress - BaseAddress;
    private const int GlyphSize = 0x1000;

    private readonly DisplaySwitchLogSlot slot;
    private readonly byte[] main = new byte[MemorySize];
    private readonly byte[] aux = new byte[MemorySize];
    private readonly byte[] glyphs = new byte[GlyphSize];

    /// <summary>
    /// Initializes a new instance of the <see cref="Pocket2CapturedState"/> class.
    /// </summary>
    /// <param name="slot">The owning frame slot.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="slot"/> is <see langword="null"/>.</exception>
    internal Pocket2CapturedState(DisplaySwitchLogSlot slot)
    {
        ArgumentNullException.ThrowIfNull(slot);
        this.slot = slot;
    }

    /// <summary>
    /// Gets the captured main-memory display window ($0400-$5FFF).
    /// </summary>
    public ReadOnlySpan<byte> Main => main;

    /// <summary>
    /// Gets the captured auxiliary-memory display window ($0400-$5FFF), if present.
    /// </summary>
    public ReadOnlySpan<byte> Aux => HasAux ? aux : default;

    /// <summary>
    /// Gets the captured effective glyph table.
    /// </summary>
    public ReadOnlySpan<byte> Glyphs => glyphs;

    /// <summary>
    /// Gets a value indicating whether auxiliary RAM was captured.
    /// </summary>
    public bool HasAux { get; internal set; }

    /// <summary>
    /// Gets the switch state at the captured frame's start.
    /// </summary>
    public DisplaySwitchState StartSwitches => slot.StartSwitches;

    /// <summary>
    /// Gets a value indicating whether flashing characters are shown for this capture.
    /// </summary>
    public bool FlashOn { get; internal set; }

    /// <summary>
    /// Gets the writable main-memory capture buffer for emulator-thread capture.
    /// </summary>
    internal Span<byte> MainBuffer => main;

    /// <summary>
    /// Gets the writable auxiliary-memory capture buffer for emulator-thread capture.
    /// </summary>
    internal Span<byte> AuxBuffer => aux;

    /// <summary>
    /// Gets the writable glyph capture buffer for emulator-thread capture.
    /// </summary>
    internal Span<byte> GlyphBuffer => glyphs;
}