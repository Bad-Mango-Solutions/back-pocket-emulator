// <copyright file="CrtShaderDrawOperation.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering.Avalonia;

using BadMango.Emulator.Rendering;

using global::Avalonia;
using global::Avalonia.Media;
using global::Avalonia.Rendering.SceneGraph;
using global::Avalonia.Skia;

using SkiaSharp;

/// <summary>
/// One custom draw that leases the Skia canvas and runs the CRT shader pass.
/// </summary>
internal sealed class CrtShaderDrawOperation : ICustomDrawOperation
{
    private readonly CrtShaderRuntime runtime;
    private readonly SKBitmap source;
    private readonly CrtShaderOptions options;
    private readonly double renderScaling;
    private readonly bool monochrome;
    private readonly Action<CrtShaderDrawStatus> onCompleted;
    private bool disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="CrtShaderDrawOperation"/> class.
    /// </summary>
    /// <param name="bounds">The logical destination bounds.</param>
    /// <param name="runtime">The subscriber-owned shader runtime.</param>
    /// <param name="source">A snapshot of the CRT surface bitmap.</param>
    /// <param name="options">The shader options.</param>
    /// <param name="renderScaling">The window render scaling.</param>
    /// <param name="monochrome">Whether the source uses a monochrome phosphor.</param>
    /// <param name="onCompleted">Receives the draw outcome so the window can fall back.</param>
    public CrtShaderDrawOperation(
        Rect bounds,
        CrtShaderRuntime runtime,
        SKBitmap source,
        CrtShaderOptions options,
        double renderScaling,
        bool monochrome,
        Action<CrtShaderDrawStatus> onCompleted)
    {
        Bounds = bounds;
        this.runtime = runtime;
        this.source = source;
        this.options = options;
        this.renderScaling = renderScaling;
        this.monochrome = monochrome;
        this.onCompleted = onCompleted;
        runtime.AddDrawLease();
    }

    /// <inheritdoc />
    public Rect Bounds { get; }

    /// <inheritdoc />
    public bool HitTest(Point p) => Bounds.Contains(p);

    /// <inheritdoc />
    public IntersectionResult HitTest(Geometry geometry) =>
        geometry.Bounds.Intersects(Bounds) ? IntersectionResult.Intersects : IntersectionResult.Empty;

    /// <inheritdoc />
    public void Render(ImmediateDrawingContext context)
    {
        if (context.TryGetFeature(typeof(ISkiaSharpApiLeaseFeature)) is not ISkiaSharpApiLeaseFeature leaseFeature)
        {
            onCompleted(CrtShaderDrawStatus.MissingLease);
            return;
        }

        using ISkiaSharpApiLease lease = leaseFeature.Lease();
        SKCanvas canvas = lease.SkCanvas;
        bool drawn = runtime.TryDraw(
            canvas,
            source,
            new Rect(Bounds.Size),
            renderScaling,
            options,
            monochrome,
            lease.GrContext);
        onCompleted(
            drawn
                ? (lease.GrContext is null ? CrtShaderDrawStatus.DrawnRaster : CrtShaderDrawStatus.DrawnGpu)
                : (runtime.CompilationFailed ? CrtShaderDrawStatus.CompileFailed : CrtShaderDrawStatus.DrawFailed));
    }

    /// <inheritdoc />
    public bool Equals(ICustomDrawOperation? other) => false;

    /// <inheritdoc />
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        source.Dispose();
        runtime.ReleaseDrawLease();
        disposed = true;
    }
}