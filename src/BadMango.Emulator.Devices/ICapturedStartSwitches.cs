// <copyright file="ICapturedStartSwitches.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Captured state that records the display switches at the frame-window start.
/// </summary>
internal interface ICapturedStartSwitches
{
    /// <summary>
    /// Gets the switch state at the captured frame's start.
    /// </summary>
    DisplaySwitchState StartSwitches { get; }
}