// <copyright file="FramePresenterTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.UI.Tests;

using System.Runtime.InteropServices;

using Avalonia.Headless.NUnit;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.Interfaces;
using BadMango.Emulator.Rendering;
using BadMango.Emulator.Rendering.Avalonia;

/// <summary>
/// Tests for <see cref="PixelBufferPresenter"/> and <see cref="WriteableBitmapPresenter"/>.
/// </summary>
[TestFixture]
public sealed class FramePresenterTests
{
    private const int CanonicalWidth = 560;
    private const int CanonicalHeight = 192;
    private const int SampleWidth = 4;
    private const int SampleHeight = 2;
    private const int SourceStride = 6;
    private const int DestinationPaddingBytes = 8;
    private const int BytesPerPixel = 4;
    private const ushort TextPage1 = 0x0400;
    private const ushort TextPage1Last = 0x07FF;
    private const byte ScreenCodeA = 0xC1;
    private const uint FirstPixel = 0xFF112233;
    private const uint SecondPixel = 0xFF445566;
    private const uint PaddingPixel = 0xFFABCDEF;
    private const uint FillColor = 0xFF010203;
    private const byte DestinationSentinel = 0xAB;

    /// <summary>
    /// Verifies that constructor throws when width is zero.
    /// </summary>
    [Test]
    public void PixelBufferPresenter_ZeroWidth_ThrowsArgumentOutOfRangeException()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => _ = new PixelBufferPresenter(0, SampleHeight));
    }

    /// <summary>
    /// Verifies that constructor throws when height is zero.
    /// </summary>
    [Test]
    public void PixelBufferPresenter_ZeroHeight_ThrowsArgumentOutOfRangeException()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => _ = new PixelBufferPresenter(SampleWidth, 0));
    }

    /// <summary>
    /// Present copies a tightly packed span into the CPU buffer.
    /// </summary>
    [Test]
    public void PixelBufferPresenter_PresentTightSpan_CopiesPixels()
    {
        using var presenter = new PixelBufferPresenter(SampleWidth, SampleHeight);
        uint[] source = CreateTightSample();
        presenter.Present(source, SampleWidth);

        Assert.That(presenter.GetPixels().ToArray(), Is.EqualTo(source));
    }

    /// <summary>
    /// Present skips padding when the source stride is larger than the width.
    /// </summary>
    [Test]
    public void PixelBufferPresenter_PresentStrideLargerThanWidth_CopiesVisiblePixels()
    {
        using var presenter = new PixelBufferPresenter(SampleWidth, SampleHeight);
        uint[] source = CreateStridedSample();
        presenter.Present(source, SourceStride);

        Assert.That(presenter.GetPixels().ToArray(), Is.EqualTo(CreateTightSample()));
    }

    /// <summary>
    /// Clear and Fill paint every pixel, and SetPixel writes one coordinate.
    /// </summary>
    [Test]
    public void PixelBufferPresenter_ClearFillAndSetPixel_UpdateTheBuffer()
    {
        using var presenter = new PixelBufferPresenter(SampleWidth, SampleHeight);
        presenter.Clear(FillColor);
        Assert.That(presenter.GetPixels().ToArray(), Is.All.EqualTo(FillColor));

        presenter.Fill(FirstPixel);
        presenter.SetPixel(1, 1, SecondPixel);
        Assert.Multiple(() =>
        {
            Assert.That(presenter.GetPixels()[0], Is.EqualTo(FirstPixel));
            Assert.That(presenter.GetPixels()[(1 * SampleWidth) + 1], Is.EqualTo(SecondPixel));
        });
    }

    /// <summary>
    /// Present copies a leased <see cref="VideoFrame"/> into the CPU buffer.
    /// </summary>
    [AvaloniaTest]
    public void PixelBufferPresenter_PresentVideoFrame_WritesPixels()
    {
        using Pocket2eVideoMachine fixture = Pocket2eVideoMachine.Create();
        IMachine machine = fixture.Machine;
        Pocket2eVideoMachine.PowerOn(machine);
        FillTextPage(machine, ScreenCodeA);

        IVideoOutput output = machine.GetComponents<IVideoOutput>().Single();
        output.RequestFrame();
        IFrameProvider<ICompositeSignal> provider = FrameProviders.For<ICompositeSignal>()
            .Single(candidate => candidate.Id == "ntsc");
        var composite = (IVideoSignalSource<ICompositeSignal>)output;
        Assert.That(composite.TryAcquireLatestFrame(provider, out VideoFrame frame), Is.True);

        using (frame)
        using (var presenter = new PixelBufferPresenter(CanonicalWidth, CanonicalHeight))
        {
            presenter.Present(frame);
            uint[] copied = presenter.GetPixels().ToArray();
            Assert.Multiple(() =>
            {
                Assert.That(copied, Has.Length.EqualTo(CanonicalWidth * CanonicalHeight));
                Assert.That(copied.Any(pixel => pixel != DisplayColors.Black), Is.True);
                Assert.That(copied, Is.EqualTo(frame.Pixels.ToArray()));
            });
        }
    }

    /// <summary>
    /// Present rejects a disposed lease.
    /// </summary>
    [AvaloniaTest]
    public void PixelBufferPresenter_PresentDisposedFrame_ThrowsObjectDisposedException()
    {
        using Pocket2eVideoMachine fixture = Pocket2eVideoMachine.Create();
        IMachine machine = fixture.Machine;
        Pocket2eVideoMachine.PowerOn(machine);
        IVideoOutput output = machine.GetComponents<IVideoOutput>().Single();
        output.RequestFrame();
        IFrameProvider<ICompositeSignal> provider = FrameProviders.For<ICompositeSignal>()[0];
        var composite = (IVideoSignalSource<ICompositeSignal>)output;
        Assert.That(composite.TryAcquireLatestFrame(provider, out VideoFrame frame), Is.True);
        frame.Dispose();

        using var presenter = new PixelBufferPresenter(CanonicalWidth, CanonicalHeight);
        Assert.Throws<ObjectDisposedException>(() => presenter.Present(frame));
    }

    /// <summary>
    /// WriteableBitmapPresenter reports the constructed size and recreates the bitmap on resize.
    /// </summary>
    [AvaloniaTest]
    public void WriteableBitmapPresenter_Resize_RecreatesBitmap()
    {
        using var presenter = new WriteableBitmapPresenter(SampleWidth, SampleHeight);
        var original = presenter.Bitmap;
        presenter.Resize(SampleWidth * 2, SampleHeight);

        Assert.Multiple(() =>
        {
            Assert.That(presenter.Width, Is.EqualTo(SampleWidth * 2));
            Assert.That(presenter.Height, Is.EqualTo(SampleHeight));
            Assert.That(presenter.Bitmap, Is.Not.SameAs(original));
            Assert.That(presenter.Bitmap.PixelSize.Width, Is.EqualTo(SampleWidth * 2));
            Assert.That(presenter.Bitmap.PixelSize.Height, Is.EqualTo(SampleHeight));
        });
    }

    /// <summary>
    /// Present copies a span whose stride is larger than the width.
    /// </summary>
    [AvaloniaTest]
    public void WriteableBitmapPresenter_PresentStrideLargerThanWidth_DoesNotThrow()
    {
        using var presenter = new WriteableBitmapPresenter(SampleWidth, SampleHeight);
        Assert.DoesNotThrow(() => presenter.Present(CreateStridedSample(), SourceStride));
        Assert.DoesNotThrow(() => presenter.Clear(FillColor));
    }

    /// <summary>
    /// Present copies a leased <see cref="VideoFrame"/> into the bitmap presenter.
    /// </summary>
    [AvaloniaTest]
    public void WriteableBitmapPresenter_PresentVideoFrame_DoesNotThrow()
    {
        using Pocket2eVideoMachine fixture = Pocket2eVideoMachine.Create();
        IMachine machine = fixture.Machine;
        Pocket2eVideoMachine.PowerOn(machine);
        FillTextPage(machine, ScreenCodeA);

        IVideoOutput output = machine.GetComponents<IVideoOutput>().Single();
        output.RequestFrame();
        IFrameProvider<ICompositeSignal> provider = FrameProviders.For<ICompositeSignal>()
            .Single(candidate => candidate.Id == "ntsc");
        var composite = (IVideoSignalSource<ICompositeSignal>)output;
        Assert.That(composite.TryAcquireLatestFrame(provider, out VideoFrame frame), Is.True);

        using (frame)
        using (var presenter = new WriteableBitmapPresenter(CanonicalWidth, CanonicalHeight))
        {
            Assert.DoesNotThrow(() => presenter.Present(frame));
            Assert.That(presenter.Bitmap.PixelSize.Width, Is.EqualTo(CanonicalWidth));
            Assert.That(presenter.Bitmap.PixelSize.Height, Is.EqualTo(CanonicalHeight));
        }
    }

    /// <summary>
    /// Row copies keep visible pixels aligned when destination RowBytes exceeds width times four.
    /// </summary>
    [Test]
    public void WriteableBitmapPresenter_CopyRows_RespectsPaddedDestinationRowBytes()
    {
        uint[] source = CreateStridedSample();
        int destinationRowBytes = (SampleWidth * BytesPerPixel) + DestinationPaddingBytes;
        int destinationBytes = destinationRowBytes * SampleHeight;
        nint destination = Marshal.AllocHGlobal(destinationBytes);
        try
        {
            FillUnmanaged(destination, destinationBytes, DestinationSentinel);
            WriteableBitmapPresenter.CopyRowsToFramebuffer(
                source,
                SourceStride,
                destination,
                destinationRowBytes,
                SampleWidth,
                SampleHeight);

            byte[] copied = new byte[destinationBytes];
            Marshal.Copy(destination, copied, 0, destinationBytes);
            uint[] firstRow = ReadRow(copied, 0, SampleWidth);
            uint[] secondRow = ReadRow(copied, destinationRowBytes, SampleWidth);
            Assert.Multiple(() =>
            {
                Assert.That(firstRow, Is.EqualTo(new[] { FirstPixel, SecondPixel, FirstPixel, SecondPixel }));
                Assert.That(secondRow, Is.EqualTo(new[] { SecondPixel, FirstPixel, SecondPixel, FirstPixel }));
                Assert.That(copied[SampleWidth * BytesPerPixel], Is.EqualTo(DestinationSentinel));
                Assert.That(copied[destinationRowBytes + (SampleWidth * BytesPerPixel)], Is.EqualTo(DestinationSentinel));
            });
        }
        finally
        {
            Marshal.FreeHGlobal(destination);
        }
    }

    /// <summary>
    /// Dispose releases the bitmap so later access throws.
    /// </summary>
    [AvaloniaTest]
    public void WriteableBitmapPresenter_Dispose_DisposesBitmap()
    {
        var presenter = new WriteableBitmapPresenter(SampleWidth, SampleHeight);
        presenter.Dispose();
        Assert.Throws<ObjectDisposedException>(() => _ = presenter.Bitmap);
    }

    private static uint[] CreateTightSample() =>
    [
        FirstPixel, SecondPixel, FirstPixel, SecondPixel,
        SecondPixel, FirstPixel, SecondPixel, FirstPixel,
    ];

    private static uint[] CreateStridedSample()
    {
        var source = new uint[SourceStride * SampleHeight];
        Array.Fill(source, PaddingPixel);
        source[0] = FirstPixel;
        source[1] = SecondPixel;
        source[2] = FirstPixel;
        source[3] = SecondPixel;
        source[SourceStride] = SecondPixel;
        source[SourceStride + 1] = FirstPixel;
        source[SourceStride + 2] = SecondPixel;
        source[SourceStride + 3] = FirstPixel;
        return source;
    }

    private static uint[] ReadRow(byte[] buffer, int offset, int width)
    {
        var row = new uint[width];
        Buffer.BlockCopy(buffer, offset, row, 0, width * BytesPerPixel);
        return row;
    }

    private static void FillUnmanaged(nint destination, int length, byte value)
    {
        var fill = new byte[length];
        Array.Fill(fill, value);
        Marshal.Copy(fill, 0, destination, length);
    }

    private static void FillTextPage(IMachine machine, byte value)
    {
        for (ushort address = TextPage1; address <= TextPage1Last; address++)
        {
            Write(machine, address, value);
        }
    }

    private static void Write(IMachine machine, ushort address, byte value)
    {
        var access = new BusAccess(
            Address: address,
            Value: 0,
            WidthBits: 8,
            Mode: BusAccessMode.Atomic,
            EmulationFlag: true,
            Intent: AccessIntent.DebugWrite,
            SourceId: 1,
            Cycle: (ulong)machine.Scheduler.Now,
            Flags: AccessFlags.None);
        machine.Bus.Write8(access, value);
    }
}