// <copyright file="IRgbCardDevice.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Interfaces;

using BadMango.Emulator.Bus.Interfaces;

/// <summary>
/// Optional RGB motherboard device that owns the 2-bit mode register.
/// </summary>
public interface IRgbCardDevice : IMotherboardDevice
{
    /// <summary>
    /// Gets a value indicating whether F1, the mode-register low bit, is set.
    /// </summary>
    bool Flag1 { get; }

    /// <summary>
    /// Gets a value indicating whether F2, the mode-register high bit, is set.
    /// </summary>
    bool Flag2 { get; }

    /// <summary>
    /// Gets the mode register value: 0 = 140×192 color, 1 = 160×192 color, 2 = mixed,
    /// 3 = 560×192 monochrome.
    /// </summary>
    int ModeRegister { get; }
}