// <copyright file="IDisplaySwitchReceiver.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Bus.Interfaces;

/// <summary>
/// Receives PAGE2 and HIRES changes from the auxiliary memory controller.
/// </summary>
/// <remarks>
/// Core cannot reference the video device. The device that owns the display switches
/// implements this interface, and <see cref="AuxiliaryMemoryController"/> resolves it once
/// when the machine is built.
/// </remarks>
public interface IDisplaySwitchReceiver
{
    /// <summary>
    /// Sets whether page 2 is selected.
    /// </summary>
    /// <param name="selected"><see langword="true"/> to select page 2.</param>
    void SetPage2(bool selected);

    /// <summary>
    /// Sets whether hi-res mode is enabled.
    /// </summary>
    /// <param name="enabled"><see langword="true"/> to select hi-res.</param>
    void SetHiRes(bool enabled);
}