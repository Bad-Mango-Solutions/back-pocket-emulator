// <copyright file="BlockTimingOptions.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Holds deterministic cycle costs for block-device operations.
/// </summary>
public sealed record BlockTimingOptions
{
    /// <summary>
    /// Initializes a new instance of the <see cref="BlockTimingOptions"/> class.
    /// </summary>
    /// <param name="mode">The timing mode.</param>
    /// <param name="statusCycles">Fixed cycles for status operations.</param>
    /// <param name="readCycles">Fixed cycles for a read operation.</param>
    /// <param name="writeCycles">Fixed cycles for a write operation.</param>
    /// <param name="formatCycles">Fixed cycles for a format operation.</param>
    /// <param name="controlCycles">Fixed cycles for control operations.</param>
    /// <param name="initCycles">Fixed cycles for initialization operations.</param>
    /// <param name="cyclesPerBlock">Approximate cycles charged per block.</param>
    public BlockTimingOptions(
        BlockTimingMode mode = BlockTimingMode.Instant,
        int statusCycles = 32,
        int readCycles = 64,
        int writeCycles = 64,
        int formatCycles = 128,
        int controlCycles = 32,
        int initCycles = 32,
        int cyclesPerBlock = 4096)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(statusCycles);
        ArgumentOutOfRangeException.ThrowIfNegative(readCycles);
        ArgumentOutOfRangeException.ThrowIfNegative(writeCycles);
        ArgumentOutOfRangeException.ThrowIfNegative(formatCycles);
        ArgumentOutOfRangeException.ThrowIfNegative(controlCycles);
        ArgumentOutOfRangeException.ThrowIfNegative(initCycles);
        ArgumentOutOfRangeException.ThrowIfLessThan(cyclesPerBlock, 1);

        Mode = mode;
        StatusCycles = statusCycles;
        ReadCycles = readCycles;
        WriteCycles = writeCycles;
        FormatCycles = formatCycles;
        ControlCycles = controlCycles;
        InitCycles = initCycles;
        CyclesPerBlock = cyclesPerBlock;
    }

    /// <summary>
    /// Gets the timing mode.
    /// </summary>
    public BlockTimingMode Mode { get; private init; }

    /// <summary>
    /// Gets the fixed status-operation cycle count.
    /// </summary>
    public int StatusCycles { get; private init; }

    /// <summary>
    /// Gets the fixed read-operation cycle count.
    /// </summary>
    public int ReadCycles { get; private init; }

    /// <summary>
    /// Gets the fixed write-operation cycle count.
    /// </summary>
    public int WriteCycles { get; private init; }

    /// <summary>
    /// Gets the fixed format-operation cycle count.
    /// </summary>
    public int FormatCycles { get; private init; }

    /// <summary>
    /// Gets the fixed control-operation cycle count.
    /// </summary>
    public int ControlCycles { get; private init; }

    /// <summary>
    /// Gets the fixed initialization-operation cycle count.
    /// </summary>
    public int InitCycles { get; private init; }

    /// <summary>
    /// Gets the approximate cycle count per block.
    /// </summary>
    public int CyclesPerBlock { get; private init; }
}