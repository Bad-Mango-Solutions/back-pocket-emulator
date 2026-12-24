// <copyright file="CrtShaderView.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering.Avalonia;

using BadMango.Emulator.Rendering;

using global::Avalonia;
using global::Avalonia.Controls;
using global::Avalonia.Media;
using global::Avalonia.Media.Imaging;

using Serilog;

using SkiaSharp;

/// <summary>
/// Picture control that issues one CRT shader custom draw operation.
/// </summary>
/// <remarks>
/// Effects-off presentation does not use this control. When a Skia lease is missing or
/// compilation fails, <see cref="FallbackRequested"/> asks the host to restore the plain
/// <c>Image</c> path.
/// </remarks>
public sealed class CrtShaderView : Control
{
    /// <summary>
    /// Defines the <see cref="Source"/> property.
    /// </summary>
    public static readonly StyledProperty<WriteableBitmap?> SourceProperty =
        AvaloniaProperty.Register<CrtShaderView, WriteableBitmap?>(nameof(Source));

    /// <summary>
    /// Defines the <see cref="Options"/> property.
    /// </summary>
    public static readonly StyledProperty<CrtShaderOptions> OptionsProperty =
        AvaloniaProperty.Register<CrtShaderView, CrtShaderOptions>(nameof(Options), CrtShaderOptions.Off);

    /// <summary>
    /// Defines the <see cref="Monochrome"/> property.
    /// </summary>
    public static readonly StyledProperty<bool> MonochromeProperty =
        AvaloniaProperty.Register<CrtShaderView, bool>(nameof(Monochrome));

    private readonly ILogger logger;
    private CrtShaderRuntime? runtime;
    private bool ownsRuntime;
    private bool missingLeaseLogged;

    /// <summary>
    /// Initializes a new instance of the <see cref="CrtShaderView"/> class.
    /// </summary>
    public CrtShaderView()
        : this(Serilog.Core.Logger.None)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="CrtShaderView"/> class.
    /// </summary>
    /// <param name="logger">The logger that receives compile and fallback messages.</param>
    public CrtShaderView(ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        this.logger = logger.ForContext<CrtShaderView>();
        ClipToBounds = true;
    }

    /// <summary>
    /// Raised when the shader cannot run and the host should present the plain CRT surface.
    /// </summary>
    public event EventHandler<CrtShaderDrawStatus>? FallbackRequested;

    /// <summary>
    /// Gets or sets the CRT surface bitmap.
    /// </summary>
    public WriteableBitmap? Source
    {
        get => GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    /// <summary>
    /// Gets or sets the shader options for this subscriber.
    /// </summary>
    public CrtShaderOptions Options
    {
        get => GetValue(OptionsProperty);
        set => SetValue(OptionsProperty, value);
    }

    /// <summary>
    /// Gets or sets a value indicating whether the source uses a monochrome phosphor.
    /// </summary>
    public bool Monochrome
    {
        get => GetValue(MonochromeProperty);
        set => SetValue(MonochromeProperty, value);
    }

    /// <summary>
    /// Gets the last draw status reported by the custom draw operation.
    /// </summary>
    public CrtShaderDrawStatus LastStatus { get; private set; } = CrtShaderDrawStatus.DrawFailed;

    /// <summary>
    /// Attaches a subscriber-owned runtime. The view does not dispose an attached runtime.
    /// </summary>
    /// <param name="shaderRuntime">The runtime owned by the window or subscriber.</param>
    public void AttachRuntime(CrtShaderRuntime shaderRuntime)
    {
        ArgumentNullException.ThrowIfNull(shaderRuntime);
        if (ownsRuntime)
        {
            runtime?.Dispose();
        }

        runtime = shaderRuntime;
        ownsRuntime = false;
    }

    /// <inheritdoc />
    public override void Render(DrawingContext context)
    {
        WriteableBitmap? source = Source;
        CrtShaderOptions options = Options ?? CrtShaderOptions.Off;
        if (source is null || options.IsOff || Bounds.Width <= 0 || Bounds.Height <= 0)
        {
            return;
        }

        CrtShaderRuntime shaderRuntime = EnsureRuntime();
        SKBitmap snapshot;
        try
        {
            snapshot = shaderRuntime.CaptureSource(source);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or ObjectDisposedException)
        {
            OnDrawCompleted(CrtShaderDrawStatus.DrawFailed);
            return;
        }

        double scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
        var operation = new CrtShaderDrawOperation(
            new Rect(Bounds.Size),
            shaderRuntime,
            snapshot,
            options,
            scaling,
            Monochrome,
            OnDrawCompleted);
        context.Custom(operation);
    }

    /// <inheritdoc />
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (ownsRuntime)
        {
            runtime?.Dispose();
            runtime = null;
            ownsRuntime = false;
        }

        base.OnDetachedFromVisualTree(e);
    }

    /// <inheritdoc />
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SourceProperty
            || change.Property == OptionsProperty
            || change.Property == MonochromeProperty
            || change.Property == BoundsProperty)
        {
            InvalidateVisual();
        }
    }

    private CrtShaderRuntime EnsureRuntime()
    {
        if (runtime is not null)
        {
            return runtime;
        }

        runtime = new CrtShaderRuntime(logger);
        ownsRuntime = true;
        return runtime;
    }

    private void OnDrawCompleted(CrtShaderDrawStatus status)
    {
        LastStatus = status;
        if (status is CrtShaderDrawStatus.DrawnGpu or CrtShaderDrawStatus.DrawnRaster)
        {
            return;
        }

        if (status == CrtShaderDrawStatus.MissingLease && !missingLeaseLogged)
        {
            missingLeaseLogged = true;
            logger.Information("CRT shader pass skipped because no Skia lease is available; presenting the plain CRT surface.");
        }

        FallbackRequested?.Invoke(this, status);
    }
}