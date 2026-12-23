// <copyright file="RgbHubOutput.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using Interfaces;

/// <summary>
/// Adapts <see cref="RgbOut"/> to <see cref="IHubOutput"/>.
/// </summary>
internal sealed class RgbHubOutput : IHubOutput
{
    private readonly RgbOut output;

    /// <summary>
    /// Initializes a new instance of the <see cref="RgbHubOutput"/> class.
    /// </summary>
    /// <param name="output">The RGB generator. The hub does not dispose it.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="output"/> is <see langword="null"/>.</exception>
    internal RgbHubOutput(RgbOut output)
    {
        ArgumentNullException.ThrowIfNull(output);
        this.output = output;
    }

    /// <summary>
    /// Gets the output name.
    /// </summary>
    /// <value><c>rgb</c>.</value>
    public string Name { get => "rgb"; }

    /// <summary>
    /// Allocates one <see cref="RgbSignal"/> for the signal pool.
    /// </summary>
    /// <returns>An empty RGB signal.</returns>
    public IVideoSignal CreateSignal() => new RgbSignal();

    /// <summary>
    /// Fills <paramref name="destination"/> from <paramref name="scan"/>.
    /// </summary>
    /// <param name="scan">The scan to read.</param>
    /// <param name="destination">A <see cref="RgbSignal"/> from <see cref="CreateSignal"/>.</param>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="destination"/> is not a <see cref="RgbSignal"/>.
    /// </exception>
    public void Generate(ScanFrame scan, IVideoSignal destination)
    {
        if (destination is not RgbSignal rgb)
        {
            throw new ArgumentException("The RGB output fills a RgbSignal.", nameof(destination));
        }

        output.GenerateSignal(scan, rgb);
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