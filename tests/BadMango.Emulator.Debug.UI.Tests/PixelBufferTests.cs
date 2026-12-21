// <copyright file="PixelBufferTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.UI.Tests;

using Avalonia.Headless.NUnit;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.Interfaces;
using BadMango.Emulator.Rendering;

/// <summary>
/// Unit tests for the <see cref="PixelBuffer"/> class.
/// Tests focus on memory safety, bounds checking, and proper resource disposal.
/// </summary>
[TestFixture]
public class PixelBufferTests
{
    private const int CanonicalWidth = 560;
    private const int CanonicalHeight = 384;
    private const ushort TextPage1 = 0x0400;
    private const ushort TextPage1Last = 0x07FF;
    private const byte ScreenCodeA = 0xC1;

    /// <summary>
    /// Verifies that constructor throws when width is zero.
    /// </summary>
    [AvaloniaTest]
    public void Constructor_ZeroWidth_ThrowsArgumentOutOfRangeException()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => _ = new PixelBuffer(0, 100));
    }

    /// <summary>
    /// Verifies that constructor throws when height is zero.
    /// </summary>
    [AvaloniaTest]
    public void Constructor_ZeroHeight_ThrowsArgumentOutOfRangeException()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => _ = new PixelBuffer(100, 0));
    }

    /// <summary>
    /// Verifies that constructor throws when width is negative.
    /// </summary>
    [AvaloniaTest]
    public void Constructor_NegativeWidth_ThrowsArgumentOutOfRangeException()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => _ = new PixelBuffer(-1, 100));
    }

    /// <summary>
    /// Verifies that constructor throws when height is negative.
    /// </summary>
    [AvaloniaTest]
    public void Constructor_NegativeHeight_ThrowsArgumentOutOfRangeException()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => _ = new PixelBuffer(100, -1));
    }

    /// <summary>
    /// Verifies <see cref="PixelBuffer.CopyFrom"/> writes a leased frame into the buffer.
    /// </summary>
    [AvaloniaTest]
    public void CopyFrom_VideoFrame_WritesPixelsAndCommits()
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
        using (var pixelBuffer = new PixelBuffer(CanonicalWidth, CanonicalHeight))
        {
            pixelBuffer.CopyFrom(frame);
            uint[] copied = pixelBuffer.GetPixels().ToArray();
            Assert.Multiple(() =>
            {
                Assert.That(copied, Has.Length.EqualTo(CanonicalWidth * CanonicalHeight));
                Assert.That(copied.Any(pixel => pixel != DisplayColors.Black), Is.True);
                Assert.That(copied, Is.EqualTo(frame.Pixels.ToArray()));
            });
        }
    }

    /// <summary>
    /// Verifies <see cref="PixelBuffer.CopyFrom"/> rejects a disposed lease.
    /// </summary>
    [AvaloniaTest]
    public void CopyFrom_DisposedFrame_ThrowsObjectDisposedException()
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

        using var pixelBuffer = new PixelBuffer(CanonicalWidth, CanonicalHeight);
        Assert.Throws<ObjectDisposedException>(() => pixelBuffer.CopyFrom(frame));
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