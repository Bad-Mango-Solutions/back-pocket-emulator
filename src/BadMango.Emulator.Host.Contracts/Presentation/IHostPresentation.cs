// <copyright file="IHostPresentation.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host.Contracts;

/// <summary>
/// The presentation plane. A client subscribes to frames or a raw signal, and to PCM.
/// </summary>
/// <remarks>
/// The client does not reference <c>VideoDevice</c> or call <c>IAudioOutput.Play</c>.
/// Publish happens at the machine edge (a frame tap or an audio-block tap), outside the CPU loop.
/// </remarks>
public interface IHostPresentation
{
    /// <summary>
    /// Subscribes one window to a machine's default output.
    /// </summary>
    /// <param name="machineId">The machine.</param>
    /// <param name="windowId">The window. Unique per machine among live subscriptions.</param>
    /// <param name="monitor">
    /// The initial choice. <see langword="null"/> uses NTSC for composite and RGB for an RGB output.
    /// </param>
    /// <returns>The subscription.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="windowId"/> is empty or already subscribed.</exception>
    /// <exception cref="InvalidOperationException">Thrown when the machine is unknown or the monitor does not match the output.</exception>
    IPresentationSubscription Subscribe(MachineId machineId, string windowId, HostMonitorChoice? monitor = null);

    /// <summary>
    /// Subscribes one window to a named output, with optional provider options.
    /// </summary>
    /// <param name="machineId">The machine.</param>
    /// <param name="windowId">The window. Unique per machine among live subscriptions.</param>
    /// <param name="outputName">The output name. Unknown names are rejected.</param>
    /// <param name="monitor">
    /// The initial choice. <see langword="null"/> uses the default for that output's kind.
    /// </param>
    /// <param name="options">Provider options for this window, or <see langword="null"/> for the defaults.</param>
    /// <returns>The subscription.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="windowId"/> is empty or already subscribed.</exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the machine is unknown, the output name is unknown, the monitor does not match
    /// the output, or the options do not belong to the accepted monitor.
    /// </exception>
    /// <exception cref="NotSupportedException">Thrown when an option value is unknown or unimplemented.</exception>
    IPresentationSubscription Subscribe(
        MachineId machineId,
        string windowId,
        string outputName,
        HostMonitorChoice? monitor = null,
        HostProviderOptions? options = null);

    /// <summary>
    /// Lists the live outputs on <paramref name="machineId"/>.
    /// </summary>
    /// <param name="machineId">The machine.</param>
    /// <returns>Name, index, and kind of each live output.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the machine is unknown.</exception>
    IReadOnlyList<HostVideoOutputInfo> ListOutputs(MachineId machineId);

    /// <summary>
    /// Gets the text-screen snapshot.
    /// </summary>
    /// <param name="machineId">The machine.</param>
    /// <returns>The snapshot.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the machine is unknown.</exception>
    HostScreenText GetScreenText(MachineId machineId);

    /// <summary>
    /// Gets the video soft-switch snapshot.
    /// </summary>
    /// <param name="machineId">The machine.</param>
    /// <returns>The snapshot.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the machine is unknown.</exception>
    HostVideoState GetVideoState(MachineId machineId);
}