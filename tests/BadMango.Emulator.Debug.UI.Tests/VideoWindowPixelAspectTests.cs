// <copyright file="VideoWindowPixelAspectTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.UI.Tests;

using Avalonia.Headless.NUnit;
using Avalonia.Threading;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Debug.UI.Views;
using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.Interfaces;
using BadMango.Emulator.Rendering;

using Moq;

using Serilog.Core;

using EmulatorKeyboardDevice = BadMango.Emulator.Devices.Interfaces.IKeyboardDevice;

/// <summary>
/// Headless window sizing from the source pixel aspect ratio (PAR) hint.
/// </summary>
[TestFixture]
public sealed class VideoWindowPixelAspectTests
{
    /// <summary>
    /// Pocket2e CRT and LCD/LED keep the same picture height.
    /// </summary>
    [AvaloniaTest]
    public void Pocket2e_CrtAndLcd_KeepTheSamePictureHeight()
    {
        using Pocket2eVideoMachine fixture = Pocket2eVideoMachine.Create();
        Pocket2eVideoMachine.PowerOn(fixture.Machine);
        fixture.Machine.GetComponents<IVideoOutput>().Single().RequestFrame();
        var window = new VideoWindow();
        window.AttachMachine(fixture.Machine);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        double crtPictureHeight = window.PictureHeight;

        window.SetSurfaceKind(DisplaySurfaceKind.LcdLed);
        window.ForceRedraw();
        Dispatcher.UIThread.RunJobs();

        Assert.Multiple(() =>
        {
            Assert.That(window.PresentedHeight, Is.EqualTo(192));
            Assert.That(window.PictureHeight, Is.EqualTo(crtPictureHeight));
            Assert.That(crtPictureHeight, Is.EqualTo(384 * 2));
        });

        window.Close();
    }

    /// <summary>
    /// A square-pixel source presents without vertical stretch on CRT and LCD/LED.
    /// </summary>
    [AvaloniaTest]
    public void SquarePixelSource_DoesNotStretchVertically()
    {
        using var output = new SquarePixelRgbOutput();
        var machine = new Mock<IMachine>();
        machine.SetupGet(m => m.State).Returns(MachineState.Stopped);
        machine.Setup(m => m.GetComponents<IVideoOutput>()).Returns([output]);
        machine.Setup(m => m.GetComponent<VideoProfileDefaults>())
            .Returns(new VideoProfileDefaults("rgb", "rgb"));
        machine.Setup(m => m.GetComponent<IKeyboardInput>()).Returns((IKeyboardInput?)null);
        machine.Setup(m => m.GetComponent<EmulatorKeyboardDevice>()).Returns((EmulatorKeyboardDevice?)null);

        var window = new VideoWindow();
        window.AttachMachine(machine.Object);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.That(window.IsDisplayBlank, Is.False);

        Assert.Multiple(() =>
        {
            Assert.That(window.SurfaceKind, Is.EqualTo(DisplaySurfaceKind.Crt));
            Assert.That(window.PresentedWidth, Is.EqualTo(4));
            Assert.That(window.PresentedHeight, Is.EqualTo(2));
            Assert.That(window.PictureHeight, Is.EqualTo(2 * 2));
        });

        window.SetSurfaceKind(DisplaySurfaceKind.LcdLed);
        window.ForceRedraw();
        Dispatcher.UIThread.RunJobs();

        Assert.Multiple(() =>
        {
            Assert.That(window.PresentedHeight, Is.EqualTo(2));
            Assert.That(window.PictureHeight, Is.EqualTo(2 * 2));
        });

        window.Close();
    }

    private sealed class SquarePixelRgbOutput : IVideoSignalSource<IRgbSignal>, IDisposable
    {
        private const int Width = 4;
        private const int Height = 2;
        private readonly VideoLeasePool pool;
        private readonly uint[] pixels = new uint[Width * Height];

        internal SquarePixelRgbOutput()
        {
            pool = new VideoLeasePool(3, pixels.Length, Logger.None);
            Array.Fill(pixels, 0xFF336699u);
        }

        public event Action<ulong>? FrameReady
        {
            add
            {
            }

            remove
            {
            }
        }

        public string Name => "rgb";

        public Type SignalType => typeof(IRgbSignal);

        public ulong LatestSequence => 1;

        public void RequestFrame()
        {
        }

        public VideoPipelineStats GetStats() => default;

        public TResult Accept<TResult>(IVideoOutputVisitor<TResult> visitor)
        {
            ArgumentNullException.ThrowIfNull(visitor);
            return visitor.Visit(this);
        }

        public bool TryAcquireLatestSignal(out SignalLease<IRgbSignal> signal)
        {
            signal = default;
            return false;
        }

        public bool TryAcquireLatestFrame(IFrameProvider<IRgbSignal> provider, out VideoFrame frame)
        {
            ArgumentNullException.ThrowIfNull(provider);
            return pool.TryAcquireFrame(1, 1, Width, Height, Width, pixels, out frame, 0xFF000000, 1);
        }

        public void Dispose()
        {
        }
    }
}