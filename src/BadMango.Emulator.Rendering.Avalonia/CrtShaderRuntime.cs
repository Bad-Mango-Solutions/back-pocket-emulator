// <copyright file="CrtShaderRuntime.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering.Avalonia;

using BadMango.Emulator.Rendering;

using global::Avalonia;
using global::Avalonia.Media.Imaging;
using global::Avalonia.Platform;

using Serilog;

using SkiaSharp;

/// <summary>
/// Instance-owned SkSL compile cache and draw resources for one CRT shader subscriber.
/// </summary>
/// <remarks>
/// The compiled <see cref="SKRuntimeEffect"/> is created on the first effects-on present
/// and reused until <see cref="Dispose"/>. No static mutable state is held.
/// </remarks>
public sealed class CrtShaderRuntime : IDisposable
{
    private readonly ILogger logger;
    private readonly Lock lifetimeLock = new();
    private SKRuntimeEffect? effect;
    private SKRuntimeEffectUniforms? uniforms;
    private SKRuntimeEffectChildren? children;
    private SKBitmap? sourceBitmap;
    private SKImage? sourceImage;
    private SKSurface? rasterSurface;
    private int rasterWidth;
    private int rasterHeight;
    private SKSurface? gpuSurface;
    private GRContext? gpuSurfaceContext;
    private int gpuWidth;
    private int gpuHeight;
    private string? compileError;
    private bool compileAttempted;
    private bool disposed;
    private bool disposeRequested;
    private int drawLeases;

    /// <summary>
    /// Initializes a new instance of the <see cref="CrtShaderRuntime"/> class.
    /// </summary>
    /// <param name="logger">The logger that receives compile and fallback messages.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="logger"/> is <see langword="null"/>.</exception>
    public CrtShaderRuntime(ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        this.logger = logger.ForContext<CrtShaderRuntime>();
    }

    /// <summary>
    /// Gets a value indicating whether the last compile attempt failed.
    /// </summary>
    public bool CompilationFailed => compileAttempted && effect is null;

    /// <summary>
    /// Gets the Skia compiler error from the last failed compile, or <see langword="null"/>.
    /// </summary>
    public string? CompileError => compileError;

    /// <summary>
    /// Compiles the SkSL effect once. Subsequent calls reuse the cached result.
    /// </summary>
    /// <returns><see langword="true"/> when a compiled effect is available.</returns>
    public bool TryCompile()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (effect is not null)
        {
            return true;
        }

        if (compileAttempted)
        {
            return false;
        }

        compileAttempted = true;
        SKRuntimeEffect? compiled = SKRuntimeEffect.CreateShader(CrtShaderSksl.Source, out string errors);
        if (compiled is null)
        {
            compileError = string.IsNullOrWhiteSpace(errors) ? "SKRuntimeEffect.CreateShader returned null." : errors;
            logger.Error("CRT shader compilation failed: {Error}", compileError);
            return false;
        }

        effect = compiled;
        uniforms = new SKRuntimeEffectUniforms(compiled);
        children = new SKRuntimeEffectChildren(compiled);
        compileError = null;
        return true;
    }

    /// <summary>
    /// Copies <paramref name="source"/> into a caller-owned Skia bitmap.
    /// </summary>
    /// <param name="source">The CRT surface bitmap.</param>
    /// <returns>A snapshot that remains valid after the Avalonia bitmap is resized or disposed.</returns>
    public SKBitmap CaptureSource(WriteableBitmap source)
    {
        ObjectDisposedException.ThrowIf(disposed || disposeRequested, this);
        ArgumentNullException.ThrowIfNull(source);
        PixelSize size = source.PixelSize;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size.Width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size.Height);
        var snapshot = new SKBitmap(new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        using ILockedFramebuffer framebuffer = source.Lock();
        CopyFramebuffer(framebuffer, snapshot);
        snapshot.NotifyPixelsChanged();
        return snapshot;
    }

    /// <summary>
    /// Holds the runtime open until a queued custom draw finishes.
    /// </summary>
    public void AddDrawLease()
    {
        lock (lifetimeLock)
        {
            ObjectDisposedException.ThrowIf(disposed || disposeRequested, this);
            drawLeases++;
        }
    }

    /// <summary>
    /// Releases a queued custom draw lease and completes a deferred dispose when idle.
    /// </summary>
    public void ReleaseDrawLease()
    {
        lock (lifetimeLock)
        {
            drawLeases--;
            if (drawLeases == 0 && disposeRequested)
            {
                DisposeCore();
            }
        }
    }

    /// <summary>
    /// Draws the CRT shader into <paramref name="canvas"/>.
    /// </summary>
    /// <param name="canvas">The destination canvas.</param>
    /// <param name="source">A snapshot of the CRT surface pixels.</param>
    /// <param name="logicalBounds">The logical destination rectangle in device-independent pixels.</param>
    /// <param name="renderScaling">The window render scaling. <c>1.0</c> is 96 DPI.</param>
    /// <param name="options">The subscriber shader options.</param>
    /// <param name="monochrome">
    /// <see langword="true"/> when the window is showing a greenscale, amberscale, or greyscale phosphor.
    /// </param>
    /// <param name="grContext">The GPU context, or <see langword="null"/> for software Skia.</param>
    /// <returns><see langword="true"/> when the shader was drawn.</returns>
    public bool TryDraw(
        SKCanvas canvas,
        SKBitmap source,
        Rect logicalBounds,
        double renderScaling,
        CrtShaderOptions options,
        bool monochrome,
        GRContext? grContext)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(options);
        options.EnsureConsistent();
        if (options.IsOff || !TryCompile() || !TryUpload(source))
        {
            return false;
        }

        float scaling = renderScaling > 0.0 ? (float)renderScaling : 1.0f;
        int physicalWidth = Math.Max(1, (int)Math.Round(logicalBounds.Width * scaling));
        int physicalHeight = Math.Max(1, (int)Math.Round(logicalBounds.Height * scaling));
        var logicalRect = SKRect.Create(
            (float)logicalBounds.X,
            (float)logicalBounds.Y,
            (float)logicalBounds.Width,
            (float)logicalBounds.Height);

        if (grContext is null)
        {
            using SKShader? rasterShader = CreateBoundShader(options, monochrome, physicalWidth, physicalHeight, scaling);
            if (rasterShader is null)
            {
                return false;
            }

            using var rasterPaint = new SKPaint
            {
                Shader = rasterShader,
                IsAntialias = false,
            };
            return DrawRaster(canvas, rasterPaint, logicalRect, physicalWidth, physicalHeight);
        }

        // Avalonia custom-draw canvases evaluate the runtime shader in logical DIP coordinates.
        int logicalWidth = Math.Max(1, (int)Math.Round(logicalBounds.Width));
        int logicalHeight = Math.Max(1, (int)Math.Round(logicalBounds.Height));
        using SKShader? gpuShader = CreateBoundShader(options, monochrome, logicalWidth, logicalHeight, 1f);
        if (gpuShader is null)
        {
            return false;
        }

        using var gpuPaint = new SKPaint
        {
            Shader = gpuShader,
            IsAntialias = false,
        };
        canvas.DrawRect(logicalRect, gpuPaint);
        return true;
    }

    /// <summary>
    /// Renders the shader into a packed BGRA buffer using Skia raster. Used by tests and software fallbacks.
    /// </summary>
    /// <param name="sourcePixels">The CRT surface pixels.</param>
    /// <param name="sourceWidth">The CRT surface width.</param>
    /// <param name="sourceHeight">
    /// The presented CRT surface height. This is the doubled height when the source pixel
    /// aspect ratio is 2, and the native decoded height when the source pixel aspect ratio is 1.
    /// </param>
    /// <param name="sourceStride">The CRT surface stride in pixels.</param>
    /// <param name="physicalWidth">The physical destination width.</param>
    /// <param name="physicalHeight">The physical destination height.</param>
    /// <param name="renderScaling">The render scaling used for mask coordinates.</param>
    /// <param name="options">The shader options.</param>
    /// <param name="monochrome">Whether the source uses a monochrome phosphor.</param>
    /// <returns>The physical destination pixels, tightly packed.</returns>
    public uint[] RenderRaster(
        ReadOnlySpan<uint> sourcePixels,
        int sourceWidth,
        int sourceHeight,
        int sourceStride,
        int physicalWidth,
        int physicalHeight,
        float renderScaling,
        CrtShaderOptions options,
        bool monochrome)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(options);
        options.EnsureConsistent();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sourceWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sourceHeight);
        ArgumentOutOfRangeException.ThrowIfLessThan(sourceStride, sourceWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(physicalWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(physicalHeight);
        if (!TryCompile())
        {
            throw new InvalidOperationException(compileError ?? "CRT shader compilation failed.");
        }

        UploadPixels(sourcePixels, sourceWidth, sourceHeight, sourceStride);
        float scaling = renderScaling > 0f ? renderScaling : 1f;
        using SKShader shader = CreateBoundShader(options, monochrome, physicalWidth, physicalHeight, scaling)
            ?? throw new InvalidOperationException("CRT shader binding failed.");
        using var paint = new SKPaint { Shader = shader, IsAntialias = false };
        SKSurface surface = EnsureRasterSurface(physicalWidth, physicalHeight);
        surface.Canvas.Clear(SKColors.Black);
        surface.Canvas.DrawRect(SKRect.Create(physicalWidth, physicalHeight), paint);
        return ReadSurface(surface, physicalWidth, physicalHeight);
    }

    /// <summary>
    /// Draws the shader onto a GPU-backed surface without reading pixels back.
    /// </summary>
    /// <param name="sourcePixels">The CRT surface pixels.</param>
    /// <param name="sourceWidth">The CRT surface width.</param>
    /// <param name="sourceHeight">
    /// The presented CRT surface height. This is the doubled height when the source pixel
    /// aspect ratio is 2, and the native decoded height when the source pixel aspect ratio is 1.
    /// </param>
    /// <param name="sourceStride">The CRT surface stride in pixels.</param>
    /// <param name="physicalWidth">The physical destination width.</param>
    /// <param name="physicalHeight">The physical destination height.</param>
    /// <param name="renderScaling">The render scaling used for mask coordinates.</param>
    /// <param name="options">The shader options.</param>
    /// <param name="monochrome">Whether the source uses a monochrome phosphor.</param>
    /// <param name="grContext">The GPU context that owns the destination surface.</param>
    /// <remarks>
    /// The timer for the §8 budget covers this draw and a synchronous GPU wait.
    /// Pixel readback is excluded so the measurement stays on the shader pass.
    /// </remarks>
    public void DrawGpu(
        ReadOnlySpan<uint> sourcePixels,
        int sourceWidth,
        int sourceHeight,
        int sourceStride,
        int physicalWidth,
        int physicalHeight,
        float renderScaling,
        CrtShaderOptions options,
        bool monochrome,
        GRContext grContext)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(grContext);
        options.EnsureConsistent();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sourceWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sourceHeight);
        ArgumentOutOfRangeException.ThrowIfLessThan(sourceStride, sourceWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(physicalWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(physicalHeight);
        if (!TryCompile())
        {
            throw new InvalidOperationException(compileError ?? "CRT shader compilation failed.");
        }

        UploadPixels(sourcePixels, sourceWidth, sourceHeight, sourceStride);
        float scaling = renderScaling > 0f ? renderScaling : 1f;
        using SKShader shader = CreateBoundShader(options, monochrome, physicalWidth, physicalHeight, scaling)
            ?? throw new InvalidOperationException("CRT shader binding failed.");
        using var paint = new SKPaint { Shader = shader, IsAntialias = false };
        SKSurface surface = EnsureGpuSurface(grContext, physicalWidth, physicalHeight);
        surface.Canvas.Clear(SKColors.Black);
        surface.Canvas.DrawRect(SKRect.Create(physicalWidth, physicalHeight), paint);
        surface.Flush(true, true);
        grContext.Flush(true, true);
    }

    /// <summary>
    /// Renders the shader into a packed BGRA buffer using a GPU <see cref="GRContext"/>.
    /// </summary>
    /// <param name="sourcePixels">The CRT surface pixels.</param>
    /// <param name="sourceWidth">The CRT surface width.</param>
    /// <param name="sourceHeight">
    /// The presented CRT surface height. This is the doubled height when the source pixel
    /// aspect ratio is 2, and the native decoded height when the source pixel aspect ratio is 1.
    /// </param>
    /// <param name="sourceStride">The CRT surface stride in pixels.</param>
    /// <param name="physicalWidth">The physical destination width.</param>
    /// <param name="physicalHeight">The physical destination height.</param>
    /// <param name="renderScaling">The render scaling used for mask coordinates.</param>
    /// <param name="options">The shader options.</param>
    /// <param name="monochrome">Whether the source uses a monochrome phosphor.</param>
    /// <param name="grContext">The GPU context that owns the destination surface.</param>
    /// <returns>The physical destination pixels, tightly packed.</returns>
    public uint[] RenderGpu(
        ReadOnlySpan<uint> sourcePixels,
        int sourceWidth,
        int sourceHeight,
        int sourceStride,
        int physicalWidth,
        int physicalHeight,
        float renderScaling,
        CrtShaderOptions options,
        bool monochrome,
        GRContext grContext)
    {
        DrawGpu(
            sourcePixels,
            sourceWidth,
            sourceHeight,
            sourceStride,
            physicalWidth,
            physicalHeight,
            renderScaling,
            options,
            monochrome,
            grContext);
        SKSurface surface = gpuSurface
            ?? throw new InvalidOperationException("The GPU CRT shader surface was not created.");
        return ReadGpuSurface(surface, physicalWidth, physicalHeight);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (lifetimeLock)
        {
            disposeRequested = true;
            if (drawLeases == 0)
            {
                DisposeCore();
            }
        }
    }

    private void DisposeCore()
    {
        if (disposed)
        {
            return;
        }

        rasterSurface?.Dispose();
        rasterSurface = null;
        rasterWidth = 0;
        rasterHeight = 0;
        gpuSurface?.Dispose();
        gpuSurface = null;
        gpuSurfaceContext = null;
        gpuWidth = 0;
        gpuHeight = 0;
        sourceImage?.Dispose();
        sourceImage = null;
        sourceBitmap?.Dispose();
        sourceBitmap = null;
        children?.Dispose();
        children = null;
        uniforms?.Dispose();
        uniforms = null;
        effect?.Dispose();
        effect = null;
        disposed = true;
    }

    private bool TryUpload(SKBitmap source)
    {
        if (source.Width <= 0 || source.Height <= 0)
        {
            return false;
        }

        EnsureSourceBitmap(source.Width, source.Height);
        if (!source.CopyTo(sourceBitmap))
        {
            return false;
        }

        sourceBitmap!.NotifyPixelsChanged();
        sourceImage?.Dispose();
        sourceImage = SKImage.FromBitmap(sourceBitmap);
        return sourceImage is not null;
    }

    private void UploadPixels(ReadOnlySpan<uint> pixels, int width, int height, int stride)
    {
        EnsureSourceBitmap(width, height);
        unsafe
        {
            uint* destination = (uint*)sourceBitmap!.GetPixels();
            int destStride = sourceBitmap.RowBytes / sizeof(uint);
            for (int y = 0; y < height; y++)
            {
                ReadOnlySpan<uint> row = pixels.Slice(y * stride, width);
                var destRow = new Span<uint>(destination + (y * destStride), width);
                row.CopyTo(destRow);
            }
        }

        sourceBitmap!.NotifyPixelsChanged();
        sourceImage?.Dispose();
        sourceImage = SKImage.FromBitmap(sourceBitmap);
    }

    private SKShader? CreateBoundShader(
        CrtShaderOptions options,
        bool monochrome,
        int physicalWidth,
        int physicalHeight,
        float renderScaling)
    {
        if (effect is null || uniforms is null || children is null || sourceImage is null || sourceBitmap is null)
        {
            return null;
        }

        using SKShader screen = sourceImage.ToShader(
            SKShaderTileMode.Clamp,
            SKShaderTileMode.Clamp,
            new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
        uniforms.Reset();
        uniforms["uSrcSize"] = new SKPoint(sourceBitmap.Width, sourceBitmap.Height);
        uniforms["uDstSize"] = new SKPoint(physicalWidth, physicalHeight);
        uniforms["uRenderScaling"] = renderScaling;
        uniforms["uGlow"] = options.GlowStrength;
        uniforms["uCurvature"] = options.CurvatureStrength;
        uniforms["uMask"] = options.MaskStrength;
        uniforms["uMaskStyle"] = options.MaskStyle == CrtMaskStyle.ShadowMask ? 1f : 0f;
        uniforms["uMonochrome"] = monochrome ? 1f : 0f;
        children.Reset();
        children["uScreen"] = screen;
        return effect.ToShader(uniforms, children);
    }

    private bool DrawRaster(SKCanvas canvas, SKPaint paint, SKRect logicalRect, int physicalWidth, int physicalHeight)
    {
        SKSurface surface = EnsureRasterSurface(physicalWidth, physicalHeight);
        surface.Canvas.Clear(SKColors.Black);
        surface.Canvas.DrawRect(SKRect.Create(physicalWidth, physicalHeight), paint);
        using SKImage snapshot = surface.Snapshot();
        canvas.DrawImage(
            snapshot,
            logicalRect,
            new SKSamplingOptions(SKFilterMode.Nearest, SKMipmapMode.None));
        return true;
    }

    private SKSurface EnsureRasterSurface(int width, int height)
    {
        if (rasterSurface is not null && rasterWidth == width && rasterHeight == height)
        {
            return rasterSurface;
        }

        rasterSurface?.Dispose();
        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        rasterSurface = SKSurface.Create(info)
            ?? throw new InvalidOperationException($"Unable to create a {width}x{height} raster CRT shader surface.");
        rasterWidth = width;
        rasterHeight = height;
        return rasterSurface;
    }

    private SKSurface EnsureGpuSurface(GRContext grContext, int width, int height)
    {
        if (gpuSurface is not null
            && ReferenceEquals(gpuSurfaceContext, grContext)
            && gpuWidth == width
            && gpuHeight == height)
        {
            return gpuSurface;
        }

        gpuSurface?.Dispose();
        gpuSurface = null;
        gpuSurfaceContext = null;
        gpuWidth = 0;
        gpuHeight = 0;
        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        gpuSurface = SKSurface.Create(grContext, false, info)
            ?? throw new InvalidOperationException($"Unable to create a {width}x{height} GPU CRT shader surface.");
        gpuSurfaceContext = grContext;
        gpuWidth = width;
        gpuHeight = height;
        return gpuSurface;
    }

    private void EnsureSourceBitmap(int width, int height)
    {
        if (sourceBitmap is not null && sourceBitmap.Width == width && sourceBitmap.Height == height)
        {
            return;
        }

        sourceBitmap?.Dispose();
        sourceBitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
    }

    private void CopyFramebuffer(ILockedFramebuffer framebuffer, SKBitmap destination)
    {
        int width = destination.Width;
        int height = destination.Height;
        int destRowBytes = destination.RowBytes;
        unsafe
        {
            byte* sourceBase = (byte*)framebuffer.Address;
            byte* destBase = (byte*)destination.GetPixels();
            int rowBytes = width * sizeof(uint);
            for (int y = 0; y < height; y++)
            {
                var sourceRow = new ReadOnlySpan<byte>(sourceBase + (y * framebuffer.RowBytes), rowBytes);
                var destRow = new Span<byte>(destBase + (y * destRowBytes), rowBytes);
                sourceRow.CopyTo(destRow);
            }
        }
    }

    private uint[] ReadSurface(SKSurface surface, int width, int height)
    {
        var pixels = new uint[checked(width * height)];
        using SKPixmap pixmap = surface.PeekPixels()
            ?? throw new InvalidOperationException("The raster CRT shader surface has no pixels.");
        unsafe
        {
            uint* source = (uint*)pixmap.GetPixels();
            int stride = pixmap.RowBytes / sizeof(uint);
            for (int y = 0; y < height; y++)
            {
                var sourceRow = new ReadOnlySpan<uint>(source + (y * stride), width);
                sourceRow.CopyTo(pixels.AsSpan(y * width, width));
            }
        }

        return pixels;
    }

    private uint[] ReadGpuSurface(SKSurface surface, int width, int height)
    {
        var pixels = new uint[checked(width * height)];
        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        unsafe
        {
            fixed (uint* destination = pixels)
            {
                if (!surface.ReadPixels(info, (nint)destination, width * sizeof(uint), 0, 0))
                {
                    throw new InvalidOperationException("The GPU CRT shader surface could not be read.");
                }
            }
        }

        return pixels;
    }
}