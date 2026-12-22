// <copyright file="IVideoDebugSwitchLog.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Interfaces;

using BadMango.Emulator.Devices;

/// <summary>
/// Debug-only read of the latest captured frame's switch log.
/// </summary>
/// <remarks>
/// <para>
/// This surface is for debuggers and diagnostic tools only. Normal video consumers use
/// <see cref="IVideoOutput"/> and <see cref="IVideoSignalSource{TSignal}"/>, which do not
/// expose the switch log. Like the memory bus's debug reads and writes, this lets a
/// debugger look at internals the normal path should not see.
/// </para>
/// <para>
/// The machine registers one implementation when it registers the video pipeline, and only
/// on machines that have a video device. Callers find it with
/// <c>machine.GetComponent&lt;IVideoDebugSwitchLog&gt;()</c>.
/// </para>
/// </remarks>
public interface IVideoDebugSwitchLog
{
    /// <summary>
    /// Copies the latest captured frame's switch log. Debug-only.
    /// </summary>
    /// <param name="switchLog">
    /// When this method returns <see langword="true"/>, a copy the caller owns.
    /// When this method returns <see langword="false"/>, <see langword="null"/>.
    /// </param>
    /// <returns>
    /// <see langword="false"/> when nothing has been published or the pipeline is disposed.
    /// </returns>
    /// <remarks>
    /// The copy is taken under the hub lock from the same captured frame the outputs'
    /// acquires use. It stays valid after later captures reuse the slot. This method does
    /// not scan, generate a signal, or provide a frame.
    /// </remarks>
    bool TryCopyLatestSwitchLog(out VideoDebugSwitchLog switchLog);
}