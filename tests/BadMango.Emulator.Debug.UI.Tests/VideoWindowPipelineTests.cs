// <copyright file="VideoWindowPipelineTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.UI.Tests;

using System.Reflection;

using Avalonia.Headless.NUnit;
using Avalonia.Threading;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Debug.UI.Views;
using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.Interfaces;
using BadMango.Emulator.Rendering;

using Moq;

/// <summary>
/// Window tests for the output and monitor present path.
/// </summary>
[TestFixture]
public sealed class VideoWindowPipelineTests
{
    private const ushort TextPage1 = 0x0400;
    private const ushort TextPage1Last = 0x07FF;
    private const ushort HiResPage1 = 0x2000;
    private const int HiResPageBytes = 0x2000;
    private const ushort GraphicsSwitch = 0xC050;
    private const ushort HiResSwitch = 0xC057;
    private const ushort FullScreenSwitch = 0xC052;
    private const byte ScreenCodeA = 0xC1;
    private const byte HiResFill = 0x55;
    private const uint BlankPixel = DisplayColors.Black;

    /// <summary>
    /// Closing a window removes exactly its FrameReady handler.
    /// </summary>
    [AvaloniaTest]
    public void CloseWindow_RemovesExactlyItsFrameReadyHandler()
    {
        using Pocket2eVideoMachine fixture = Pocket2eVideoMachine.Create();
        IMachine machine = fixture.Machine;
        Pocket2eVideoMachine.PowerOn(machine);
        IVideoOutput output = machine.GetComponents<IVideoOutput>().Single();

        var first = new VideoWindow();
        var second = new VideoWindow();
        first.AttachMachine(machine);
        second.AttachMachine(machine);
        Assert.That(CountFrameReadyHandlers(output), Is.EqualTo(2));

        InvokeWindowClosed(first);
        Assert.That(CountFrameReadyHandlers(output), Is.EqualTo(1));

        InvokeWindowClosed(second);
        Assert.That(CountFrameReadyHandlers(output), Is.EqualTo(0));
    }

    /// <summary>
    /// The Output menu lists the machine's outputs and a new window starts on the profile defaults.
    /// </summary>
    [AvaloniaTest]
    public void NewWindow_StartsOnProfileDefaults_AndOutputMenuListsOutputs()
    {
        using Pocket2eVideoMachine fixture = Pocket2eVideoMachine.Create();
        IMachine machine = fixture.Machine;
        var window = new VideoWindow();
        window.AttachMachine(machine);

        Assert.Multiple(() =>
        {
            Assert.That(window.OutputMenuNames, Is.EqualTo(new[] { "composite" }));
            Assert.That(window.SelectedOutputName, Is.EqualTo("composite"));
            Assert.That(window.SelectedMonitorId, Is.EqualTo("ntsc"));
            Assert.That(window.MonitorMenuIds, Is.EqualTo(new[] { "greyscale", "greenscale", "amberscale", "ntsc" }));
            Assert.That(window.MonitorMenuIds, Does.Not.Contain("rgb"));
        });
    }

    /// <summary>
    /// The Monitor menu lists only providers compatible with the selected output.
    /// </summary>
    [AvaloniaTest]
    public void MonitorMenu_ListsOnlyCompatibleProviders()
    {
        var rgbOutput = new StubRgbOutput();
        var machine = new Mock<IMachine>();
        machine.Setup(m => m.State).Returns(MachineState.Stopped);
        machine.Setup(m => m.GetComponents<IVideoOutput>()).Returns([rgbOutput]);
        machine.Setup(m => m.GetComponent<VideoProfileDefaults>())
            .Returns(new VideoProfileDefaults("rgb", "rgb"));
        machine.Setup(m => m.GetComponent<IKeyboardInput>()).Returns((IKeyboardInput?)null);
        machine.Setup(m => m.GetComponent<IKeyboardDevice>()).Returns((IKeyboardDevice?)null);

        var window = new VideoWindow();
        window.AttachMachine(machine.Object);

        Assert.Multiple(() =>
        {
            Assert.That(window.OutputMenuNames, Is.EqualTo(new[] { "rgb" }));
            Assert.That(window.MonitorMenuIds, Is.EqualTo(new[] { "rgb" }));
            Assert.That(window.SelectedMonitorId, Is.EqualTo("rgb"));
        });
    }

    /// <summary>
    /// Two windows on different monitors present different pixels from one sequence.
    /// </summary>
    [AvaloniaTest]
    public void TwoWindows_DifferentMonitors_PresentDifferentPixelsFromOneSequence()
    {
        using Pocket2eVideoMachine fixture = Pocket2eVideoMachine.Create();
        IMachine machine = fixture.Machine;
        Pocket2eVideoMachine.PowerOn(machine);
        EnableHiRes(machine);
        FillHiRes(machine, HiResFill);

        var ntscWindow = new VideoWindow();
        var greenscaleWindow = new VideoWindow();
        ntscWindow.AttachMachine(machine);
        greenscaleWindow.AttachMachine(machine);
        greenscaleWindow.SelectMonitor("greenscale");
        Dispatcher.UIThread.RunJobs();

        uint[] ntscPixels = GetWindowPixels(ntscWindow);
        uint[] greenscalePixels = GetWindowPixels(greenscaleWindow);
        Assert.Multiple(() =>
        {
            Assert.That(ntscWindow.SelectedMonitorId, Is.EqualTo("ntsc"));
            Assert.That(greenscaleWindow.SelectedMonitorId, Is.EqualTo("greenscale"));
            Assert.That(ntscPixels, Is.Not.EqualTo(greenscalePixels));
            Assert.That(ntscPixels.Any(pixel => pixel != BlankPixel), Is.True);
            Assert.That(greenscalePixels.Any(pixel => pixel != BlankPixel), Is.True);
        });
    }

    /// <summary>
    /// Machines with no outputs leave the window blank without throwing.
    /// </summary>
    [AvaloniaTest]
    public void AttachMachine_WithoutOutputs_LeavesWindowBlank()
    {
        using Pocket2eVideoMachine fixture = Pocket2eVideoMachine.Create("simple-65c02.json");
        var window = new VideoWindow();
        Assert.DoesNotThrow(() => window.AttachMachine(fixture.Machine));
        Assert.That(GetWindowPixels(window).All(pixel => pixel == BlankPixel), Is.True);
    }

    /// <summary>
    /// Off blanks the display and ignores frames and ForceRedraw until the machine leaves Off.
    /// </summary>
    [AvaloniaTest]
    public void OffState_BlanksDisplayAndIgnoresFramesAndForceRedraw()
    {
        using Pocket2eVideoMachine fixture = Pocket2eVideoMachine.Create();
        IMachine machine = fixture.Machine;
        var window = new VideoWindow();
        window.AttachMachine(machine);
        Assert.That(GetWindowPixels(window).All(pixel => pixel == BlankPixel), Is.True);

        Pocket2eVideoMachine.PowerOn(machine);
        FillTextPage(machine, ScreenCodeA);
        window.ForceRedraw();
        Dispatcher.UIThread.RunJobs();
        Assume.That(GetWindowPixels(window).Any(pixel => pixel != BlankPixel), Is.True);

        Pocket2eVideoMachine.PowerOff(machine);
        Dispatcher.UIThread.RunJobs();
        Assert.That(GetWindowPixels(window).All(pixel => pixel == BlankPixel), Is.True);

        FillTextPage(machine, ScreenCodeA);
        window.ForceRedraw();
        Dispatcher.UIThread.RunJobs();
        Assert.That(GetWindowPixels(window).All(pixel => pixel == BlankPixel), Is.True);
    }

    /// <summary>
    /// The window presents the frame captured at publication, not later memory writes.
    /// </summary>
    [AvaloniaTest]
    public void VBlankSnapshot_UsesModeCapturedAtVBlank()
    {
        using Pocket2eVideoMachine fixture = Pocket2eVideoMachine.Create();
        IMachine machine = fixture.Machine;
        Pocket2eVideoMachine.PowerOn(machine);
        FillTextPage(machine, ScreenCodeA);

        var window = new VideoWindow();
        window.AttachMachine(machine);
        IVideoOutput output = machine.GetComponents<IVideoOutput>().Single();
        output.RequestFrame();
        Dispatcher.UIThread.RunJobs();
        uint[] captured = GetWindowPixels(window);
        Assume.That(captured.Any(pixel => pixel != BlankPixel), Is.True);

        FillTextPage(machine, 0xA0);
        Dispatcher.UIThread.RunJobs();
        Assert.That(GetWindowPixels(window), Is.EqualTo(captured));
    }

    /// <summary>
    /// Changing the monitor re-presents the latest frame with no machine interaction.
    /// </summary>
    [AvaloniaTest]
    public void SelectMonitor_RepresentsLatestFrameWithoutNewCapture()
    {
        using Pocket2eVideoMachine fixture = Pocket2eVideoMachine.Create();
        IMachine machine = fixture.Machine;
        Pocket2eVideoMachine.PowerOn(machine);
        EnableHiRes(machine);
        FillHiRes(machine, HiResFill);

        var window = new VideoWindow();
        window.AttachMachine(machine);
        IVideoOutput output = machine.GetComponents<IVideoOutput>().Single();
        ulong sequence = output.LatestSequence;
        uint[] ntscPixels = GetWindowPixels(window);

        window.SelectMonitor("greenscale");
        Assert.Multiple(() =>
        {
            Assert.That(output.LatestSequence, Is.EqualTo(sequence));
            Assert.That(GetWindowPixels(window), Is.Not.EqualTo(ntscPixels));
            Assert.That(window.ColorMode, Is.EqualTo(DisplayColorMode.Green));
        });
    }

    /// <summary>
    /// <c>video color</c> keeps working by selecting the matching monitor.
    /// </summary>
    /// <param name="mode">The display color mode.</param>
    /// <param name="monitorId">The expected monitor id.</param>
    [AvaloniaTest]
    [TestCase(DisplayColorMode.Green, "greenscale")]
    [TestCase(DisplayColorMode.Amber, "amberscale")]
    [TestCase(DisplayColorMode.White, "greyscale")]
    [TestCase(DisplayColorMode.Color, "ntsc")]
    public void ColorMode_SelectsMatchingMonitor(DisplayColorMode mode, string monitorId)
    {
        using Pocket2eVideoMachine fixture = Pocket2eVideoMachine.Create();
        IMachine machine = fixture.Machine;
        Pocket2eVideoMachine.PowerOn(machine);
        var window = new VideoWindow();
        window.AttachMachine(machine);
        window.ColorMode = mode;
        Assert.That(window.SelectedMonitorId, Is.EqualTo(monitorId));
    }

    /// <summary>
    /// Rebuild the machine with a window attached: same output and monitor, old components disposed.
    /// </summary>
    [AvaloniaTest]
    public void RebuildMachine_WithWindowAttached_KeepsOutputAndMonitor()
    {
        using Pocket2eVideoMachine first = Pocket2eVideoMachine.Create();
        IMachine oldMachine = first.Machine;
        Pocket2eVideoMachine.PowerOn(oldMachine);
        FillTextPage(oldMachine, ScreenCodeA);

        var window = new VideoWindow();
        window.AttachMachine(oldMachine);
        window.SelectMonitor("greenscale");
        IVideoOutput oldOutput = oldMachine.GetComponents<IVideoOutput>().Single();

        using Pocket2eVideoMachine second = Pocket2eVideoMachine.Create();
        IMachine newMachine = second.Machine;
        Pocket2eVideoMachine.PowerOn(newMachine);
        FillTextPage(newMachine, ScreenCodeA);
        oldMachine.Dispose();
        window.AttachMachine(newMachine);
        Dispatcher.UIThread.RunJobs();

        Assert.Multiple(() =>
        {
            Assert.That(window.SelectedOutputName, Is.EqualTo("composite"));
            Assert.That(window.SelectedMonitorId, Is.EqualTo("greenscale"));
            Assert.That(CountFrameReadyHandlers(oldOutput), Is.EqualTo(0));
            Assert.That(GetWindowPixels(window).Any(pixel => pixel != BlankPixel), Is.True);
            Assert.Throws<ObjectDisposedException>(() => oldMachine.Run());
        });
    }

    private static void EnableHiRes(IMachine machine)
    {
        WriteIo(machine, GraphicsSwitch);
        WriteIo(machine, HiResSwitch);
        WriteIo(machine, FullScreenSwitch);
    }

    private static void FillTextPage(IMachine machine, byte value)
    {
        for (ushort address = TextPage1; address <= TextPage1Last; address++)
        {
            Write(machine, address, value);
        }
    }

    private static void FillHiRes(IMachine machine, byte value)
    {
        for (int offset = 0; offset < HiResPageBytes; offset++)
        {
            Write(machine, (ushort)(HiResPage1 + offset), value);
        }
    }

    private static void WriteIo(IMachine machine, ushort address) => Write(machine, address, 0);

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

    private static int CountFrameReadyHandlers(IVideoOutput output)
    {
        FieldInfo? field = output.GetType().GetField(
            "frameReadyHandlers",
            BindingFlags.Instance | BindingFlags.NonPublic);
        if (field?.GetValue(output) is Array handlers)
        {
            return handlers.Length;
        }

        return 0;
    }

    private static uint[] GetWindowPixels(VideoWindow window)
    {
        FieldInfo field = typeof(VideoWindow).GetField(
            "pixelBuffer",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        var buffer = (PixelBuffer)field.GetValue(window)!;
        return buffer.GetPixels().ToArray();
    }

    private static void InvokeWindowClosed(VideoWindow window)
    {
        MethodInfo closedMethod = typeof(VideoWindow).GetMethod(
            "OnWindowClosed",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        closedMethod.Invoke(window, [null, EventArgs.Empty]);
    }

    private sealed class StubRgbOutput : IVideoSignalSource<IRgbSignal>
    {
        public event Action<ulong>? FrameReady
        {
            add { }
            remove { }
        }

        public string Name => "rgb";

        public Type SignalType => typeof(IRgbSignal);

        public ulong LatestSequence => 0;

        public void RequestFrame()
        {
        }

        public VideoPipelineStats GetStats() => default;

        public TResult Accept<TResult>(IVideoOutputVisitor<TResult> visitor) => visitor.Visit(this);

        public bool TryAcquireLatestSignal(out SignalLease<IRgbSignal> signal)
        {
            signal = default;
            return false;
        }

        public bool TryAcquireLatestFrame(IFrameProvider<IRgbSignal> provider, out VideoFrame frame)
        {
            frame = default;
            return false;
        }

        public void Dispose()
        {
        }
    }
}