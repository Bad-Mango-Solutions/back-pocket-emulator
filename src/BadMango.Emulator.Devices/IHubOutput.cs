// <copyright file="IHubOutput.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using Interfaces;

/// <summary>
/// One output the hub can turn a scan into a pooled signal for.
/// </summary>
/// <remarks>
/// <see cref="Composite560Out"/> stays a plain class until step 7b completes
/// <see cref="IVideoSignalSource{TSignal}"/>. The hub talks to this adapter instead.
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
}