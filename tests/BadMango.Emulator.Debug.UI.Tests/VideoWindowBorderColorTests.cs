// <copyright file="VideoWindowBorderColorTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.UI.Tests;

using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Media;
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
/// Headless checks that the screen container follows the presented border color.
/// </summary>
[TestFixture]
public sealed class VideoWindowBorderColorTests
{
    private const uint OpaqueBlack = 0xFF000000;
    private const uint ProbeBorder = 0xFF3366CC;
    private const ushort TextPage1 = 0x0400;
    private const ushort TextPage1Last = 0x07FF;
    private const byte ScreenCodeA = 0xC1;

    /// <summary>
    /// A new window keeps the screen container black before any machine is attached.
    /// </summary>
    [AvaloniaTest]
    public void NewWindow_ScreenContainer_IsBlack()
    {
        var window = new VideoWindow();
        Assert.That(ReadScreenContainerColor(window), Is.EqualTo(Colors.Black));
    }

    /// <summary>
    /// Pocket2e presents keep the screen container black.
    /// </summary>
    [AvaloniaTest]
    public void Pocket2ePresent_ScreenContainer_StaysBlack()
    {
        using Pocket2eVideoMachine fixture = Pocket2eVideoMachine.Create();
        IMachine machine = fixture.Machine;
        Pocket2eVideoMachine.PowerOn(machine);
        FillTextPage(machine, ScreenCodeA);

        var window = new VideoWindow();
        window.AttachMachine(machine);
        Dispatcher.UIThread.RunJobs();

        Assert.Multiple(() =>
        {
            Assert.That(window.IsDisplayBlank, Is.False);
            Assert.That(ReadScreenContainerColor(window), Is.EqualTo(Colors.Black));
        });
    }

    /// <summary>
    /// A non-black border color paints the screen container, and blank or powered-off
    /// returns it to black. The top bar and Display Options panel stay unchanged.
    /// </summary>
    [AvaloniaTest]
    public void NonBlackBorder_PaintsScreenContainer_AndBlankOrOffStayBlack()
    {
        using var output = new BorderRgbOutput(ProbeBorder);
        var machine = new Mock<IMachine>();
        machine.SetupGet(m => m.State).Returns(MachineState.Stopped);
        machine.Setup(m => m.GetComponents<IVideoOutput>()).Returns([output]);
        machine.Setup(m => m.GetComponent<VideoProfileDefaults>())
            .Returns(new VideoProfileDefaults("rgb", "rgb"));
        machine.Setup(m => m.GetComponent<IKeyboardInput>()).Returns((IKeyboardInput?)null);
        machine.Setup(m => m.GetComponent<EmulatorKeyboardDevice>()).Returns((EmulatorKeyboardDevice?)null);

        var window = new VideoWindow();
        window.AttachMachine(machine.Object);
        Dispatcher.UIThread.RunJobs();
        Assume.That(window.IsDisplayBlank, Is.False);

        Color expected = Color.FromRgb(0xCC, 0x66, 0x33);
        Border topBar = window.FindControl<Border>("TopControlBar")!;
        Border options = window.FindControl<Border>("DisplayOptionsPanel")!;
        Assert.Multiple(() =>
        {
            Assert.That(ReadScreenContainerColor(window), Is.EqualTo(expected));
            Assert.That(((ISolidColorBrush)topBar.Background!).Color, Is.EqualTo(Color.Parse("#202020")));
            Assert.That(((ISolidColorBrush)options.Background!).Color, Is.EqualTo(Color.Parse("#1A1A1A")));
        });

        machine.SetupGet(m => m.State).Returns(MachineState.Off);
        machine.Raise(m => m.StateChanged += null, MachineState.Off);
        Dispatcher.UIThread.RunJobs();
        Assert.Multiple(() =>
        {
            Assert.That(window.IsDisplayBlank, Is.True);
            Assert.That(ReadScreenContainerColor(window), Is.EqualTo(Colors.Black));
        });
    }

    /// <summary>
    /// Powering a Pocket2e machine off blanks the display and keeps the screen container black.
    /// </summary>
    [AvaloniaTest]
    public void Pocket2ePowerOff_ScreenContainer_StaysBlack()
    {
        using Pocket2eVideoMachine fixture = Pocket2eVideoMachine.Create();
        IMachine machine = fixture.Machine;
        Pocket2eVideoMachine.PowerOn(machine);
        FillTextPage(machine, ScreenCodeA);

        var window = new VideoWindow();
        window.AttachMachine(machine);
        Dispatcher.UIThread.RunJobs();
        Assume.That(window.IsDisplayBlank, Is.False);

        Pocket2eVideoMachine.PowerOff(machine);
        Dispatcher.UIThread.RunJobs();
        Assert.Multiple(() =>
        {
            Assert.That(window.IsDisplayBlank, Is.True);
            Assert.That(ReadScreenContainerColor(window), Is.EqualTo(Colors.Black));
        });
    }

    private static Color ReadScreenContainerColor(VideoWindow window)
    {
        Grid container = window.FindControl<Grid>("ScreenContainer")!;
        Assert.That(container.Background, Is.InstanceOf<ISolidColorBrush>());
        return ((ISolidColorBrush)container.Background!).Color;
    }

    private static void FillTextPage(IMachine machine, byte value)
    {
        for (ushort address = TextPage1; address <= TextPage1Last; address++)
        {
            Write(machine, address, value);
        }

        machine.GetComponents<IVideoOutput>().Single().RequestFrame();
    }

    private static void Write(IMachine machine, ushort address, byte value)
    {
        var access = new BusAccess(
            Address: address,
            Value: value,
            WidthBits: 8,
            Mode: BusAccessMode.Atomic,
            EmulationFlag: true,
            Intent: AccessIntent.DebugWrite,
            SourceId: 1,
            Cycle: (ulong)machine.Scheduler.Now,
            Flags: AccessFlags.None);
        machine.Bus.Write8(access, value);
    }

    private sealed class BorderRgbOutput : IVideoSignalSource<IRgbSignal>, IDisposable
    {
        private const int Width = 4;
        private const int Height = 2;
        private readonly VideoLeasePool pool;
        private readonly uint[] pixels = new uint[Width * Height];
        private readonly uint borderColor;

        internal BorderRgbOutput(uint borderColor)
        {
            this.borderColor = borderColor;
            pool = new VideoLeasePool(3, pixels.Length, Logger.None);
            Array.Fill(pixels, OpaqueBlack);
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
            return pool.TryAcquireFrame(1, 1, Width, Height, Width, pixels, out frame, borderColor);
        }

        public void Dispose()
        {
        }
    }
}