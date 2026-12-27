// <copyright file="PocketSerialCardLines.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Card DB-25 control-line inputs after cable wiring.
/// </summary>
/// <param name="Cts">Whether card CTS pin 5 is asserted.</param>
/// <param name="Dsr">Whether card DSR pin 6 is asserted.</param>
/// <param name="Dcd">Whether card DCD pin 8 is asserted.</param>
/// <param name="Ri">Whether card RI is asserted.</param>
/// <param name="Scts">Whether card secondary CTS is asserted.</param>
/// <param name="RtsIn">Whether card RTS pin 4 is driven as an input (TERMINAL / far-end RTS).</param>
/// <param name="DtrIn">Whether card DTR pin 20 is driven as an input (TERMINAL / far-end DTR).</param>
internal readonly record struct PocketSerialCardLines(
    bool Cts,
    bool Dsr,
    bool Dcd,
    bool Ri,
    bool Scts,
    bool RtsIn,
    bool DtrIn);