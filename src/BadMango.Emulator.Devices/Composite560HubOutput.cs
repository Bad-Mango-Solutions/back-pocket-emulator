// <copyright file="Composite560HubOutput.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using Interfaces;

/// <summary>
/// Adapts <see cref="Composite560Out"/> to <see cref="IHubOutput"/>.
/// </summary>
internal sealed class Composite560HubOutput : IHubOutput
{
    private readonly Composite560Out output;

    /// <summary>
    /// Initializes a new instance of the <see cref="Composite560HubOutput"/> class.
    /// </summary>
    /// <param name="output">The composite generator. The hub does not dispose it.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="output"/> is <see langword="null"/>.</exception>
    internal Composite560HubOutput(Composite560Out output)
    {
        ArgumentNullException.ThrowIfNull(output);
        this.output = output;
    }

    /// <summary>
    /// Gets the output name.
    /// </summary>
    /// <value><c>composite</c>.</value>
    public string Name { get => "composite"; }

    /// <summary>
    /// Allocates one <see cref="Composite560Signal"/> for the signal pool.
    /// </summary>
    /// <returns>An empty composite signal.</returns>
    public IVideoSignal CreateSignal() => new Composite560Signal();

    /// <summary>
    /// Fills <paramref name="destination"/> from <paramref name="scan"/>.
    /// </summary>
    /// <param name="scan">The scan to read.</param>
    /// <param name="destination">A <see cref="Composite560Signal"/> from <see cref="CreateSignal"/>.</param>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="destination"/> is not a <see cref="Composite560Signal"/>.
    /// </exception>
    public void Generate(ScanFrame scan, IVideoSignal destination)
    {
        if (destination is not Composite560Signal composite)
        {
            throw new ArgumentException("The composite output fills a Composite560Signal.", nameof(destination));
        }

        output.GenerateSignal(scan, composite);
    }

    /// <inheritdoc />
    public void DispatchFrameReady(ulong sequence) => output.DispatchFrameReady(sequence);

    /// <inheritdoc />
    public void ReleaseFrameReadyHandlers() => output.ReleaseFrameReadyHandlers();

    /// <summary>
    /// Connects the wrapped output to <paramref name="hub"/> so acquires and requests reach it.
    /// </summary>
    /// <param name="hub">The hub that owns this adapter.</param>
    internal void Attach(VideoPipelineHub<Pocket2CapturedState> hub) => output.Attach(hub, this);
}