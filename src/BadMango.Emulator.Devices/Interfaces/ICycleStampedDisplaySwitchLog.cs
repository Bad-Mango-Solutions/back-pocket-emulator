// <copyright file="ICycleStampedDisplaySwitchLog.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Interfaces;

using BadMango.Emulator.Devices;

/// <summary>
/// Internal extension of <see cref="IDisplaySwitchLog"/> that allows cycle-stamped recording.
/// </summary>
internal interface ICycleStampedDisplaySwitchLog : IDisplaySwitchLog
{
    /// <summary>
    /// Appends one switch change using an explicit machine cycle.
    /// </summary>
    /// <param name="which">The switch that changed.</param>
    /// <param name="value">The value just written.</param>
    /// <param name="cycle">The absolute machine cycle of the change.</param>
    void RecordAt(DisplaySwitch which, bool value, ulong cycle);
}