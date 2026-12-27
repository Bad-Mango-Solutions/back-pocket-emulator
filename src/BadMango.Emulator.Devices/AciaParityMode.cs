// <copyright file="AciaParityMode.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Parity mode selected by the 6551 command register.
/// </summary>
public enum AciaParityMode
{
    /// <summary>
    /// Parity disabled. Command bit 5 is clear.
    /// </summary>
    Disabled,

    /// <summary>
    /// Odd parity.
    /// </summary>
    Odd,

    /// <summary>
    /// Even parity.
    /// </summary>
    Even,

    /// <summary>
    /// Mark parity transmitted; parity check disabled.
    /// </summary>
    Mark,

    /// <summary>
    /// Space parity transmitted; parity check disabled.
    /// </summary>
    Space,
}