// <copyright file="IHubOutput.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using Interfaces;

/// <summary>
/// One output the hub can turn a scan into a pooled signal for.
/// </summary>
/// <remarks>
/// The hub talks to this adapter for generation and for <c>FrameReady</c> dispatch.
/// Each output keeps its own handler list, so a subscriber on one output never
/// receives another output's events.
/// </remarks>
internal interface IHubOutput
{
    /// <summary>
    /// Gets the output name, such as <c>composite</c>.
    /// </summary>
    /// <value>The name used in diagnostics.</value>
    string Name { get; }

    /// <summary>
    /// Allocates one signal buffer owned by the output's pool.
    /// </summary>
    /// <returns>A signal the pool fills on later generations. Implements <see cref="ISignalPublication"/>.</returns>
    IVideoSignal CreateSignal();

    /// <summary>
    /// Writes <paramref name="scan"/> into <paramref name="destination"/>. Allocates nothing.
    /// </summary>
    /// <param name="scan">The scan to read. It is not retained.</param>
    /// <param name="destination">The pooled signal to fill. The same instance <see cref="CreateSignal"/> returned.</param>
    void Generate(ScanFrame scan, IVideoSignal destination);

    /// <summary>
    /// Raises this output's <c>FrameReady</c> handlers for <paramref name="sequence"/>.
    /// </summary>
    /// <param name="sequence">The sequence that was just published.</param>
    /// <remarks>
    /// Each handler runs in its own try/catch. A non-critical failure is reported to the hub
    /// and later handlers still run. Dispatch allocates nothing.
    /// </remarks>
    void DispatchFrameReady(ulong sequence);

    /// <summary>
    /// Drops every <c>FrameReady</c> handler owned by this output.
    /// </summary>
    void ReleaseFrameReadyHandlers();
}