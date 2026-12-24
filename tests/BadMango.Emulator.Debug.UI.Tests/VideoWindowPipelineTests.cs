// <copyright file="VideoWindowPipelineTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.UI.Tests;

using System.Reflection;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;

using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Debug.UI.Views;
using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.Interfaces;
using BadMango.Emulator.Rendering;

using Moq;

using EmulatorKeyboardDevice = BadMango.Emulator.Devices.Interfaces.IKeyboardDevice;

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
    private const int CanonicalWidth = 560;
    private const int CanonicalHeight = 384;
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
    /// A closed window stays subscribed to <see cref="IMachine.StateChanged"/> until it is detached,
    /// and state changes after close neither throw nor present through the disposed presenter.
    /// </summary>
    [AvaloniaTest]
    public void CloseWindow_ThenMachineStateChanges_DoesNotThrowOrPresent()
    {
        using Pocket2eVideoMachine fixture = Pocket2eVideoMachine.Create();
        IMachine machine = fixture.Machine;
        Pocket2eVideoMachine.PowerOn(machine);
        FillTextPage(machine, ScreenCodeA);

        var window = new VideoWindow();
        window.AttachMachine(machine);
        Dispatcher.UIThread.RunJobs();
        Assume.That(window.IsDisplayBlank, Is.False);
        ulong presentedBeforeClose = window.LastPresentedSequence;

        InvokeWindowClosed(window);
        Assert.That(CountStateChangedHandlers(machine), Is.EqualTo(1));

        Assert.DoesNotThrow(() =>
        {
            Pocket2eVideoMachine.PowerOff(machine);
            Dispatcher.UIThread.RunJobs();
            Pocket2eVideoMachine.PowerOn(machine);
            FillTextPage(machine, ScreenCodeA);
            window.ForceRedraw();
            Dispatcher.UIThread.RunJobs();
        });
        Assert.That(window.LastPresentedSequence, Is.EqualTo(presentedBeforeClose));

        window.DetachMachine();
        Assert.That(CountStateChangedHandlers(machine), Is.EqualTo(0));
    }

    /// <summary>
    /// The Display port dropdown lists the machine's outputs and a new window starts on the profile defaults.
    /// </summary>
    [AvaloniaTest]
    public void NewWindow_StartsOnProfileDefaults_AndDisplayPortDropdownListsOutputs()
    {
        using Pocket2eVideoMachine fixture = Pocket2eVideoMachine.Create();
        IMachine machine = fixture.Machine;
        var window = new VideoWindow();
        window.AttachMachine(machine);

        Assert.Multiple(() =>
        {
            Assert.That(window.DisplayPortNames, Is.EqualTo(new[] { "composite" }));
            Assert.That(window.SelectedOutputName, Is.EqualTo("composite"));
            Assert.That(window.SelectedMonitorId, Is.EqualTo("ntsc"));
            Assert.That(window.MonitorDropdownIds, Is.EqualTo(new[] { "greyscale", "greenscale", "amberscale", "ntsc" }));
            Assert.That(window.MonitorDropdownIds, Does.Not.Contain("rgb"));
        });
    }

    /// <summary>
    /// The Monitor dropdown lists only providers compatible with the selected output.
    /// </summary>
    [AvaloniaTest]
    public void MonitorDropdown_ListsOnlyCompatibleProviders()
    {
        var rgbOutput = new StubRgbOutput();
        var machine = new Mock<IMachine>();
        machine.Setup(m => m.State).Returns(MachineState.Stopped);
        machine.Setup(m => m.GetComponents<IVideoOutput>()).Returns([rgbOutput]);
        machine.Setup(m => m.GetComponent<VideoProfileDefaults>())
            .Returns(new VideoProfileDefaults("rgb", "rgb"));
        machine.Setup(m => m.GetComponent<IKeyboardInput>()).Returns((IKeyboardInput?)null);
        machine.Setup(m => m.GetComponent<EmulatorKeyboardDevice>()).Returns((EmulatorKeyboardDevice?)null);

        var window = new VideoWindow();
        window.AttachMachine(machine.Object);

        Assert.Multiple(() =>
        {
            Assert.That(window.DisplayPortNames, Is.EqualTo(new[] { "rgb" }));
            Assert.That(window.MonitorDropdownIds, Is.EqualTo(new[] { "rgb" }));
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

        IVideoOutput output = machine.GetComponents<IVideoOutput>().Single();
        uint[] ntscPixels = GetMonitorPixels(output, ntscWindow.SelectedMonitorId);
        uint[] greenscalePixels = GetMonitorPixels(output, greenscaleWindow.SelectedMonitorId);
        Assert.Multiple(() =>
        {
            Assert.That(ntscWindow.SelectedMonitorId, Is.EqualTo("ntsc"));
            Assert.That(greenscaleWindow.SelectedMonitorId, Is.EqualTo("greenscale"));
            Assert.That(ntscPixels, Is.Not.EqualTo(greenscalePixels));
            Assert.That(ntscPixels.Any(pixel => pixel != BlankPixel), Is.True);
            Assert.That(greenscalePixels.Any(pixel => pixel != BlankPixel), Is.True);
            AssertPresented(ntscWindow, output);
            AssertPresented(greenscaleWindow, output);
        });
    }

    /// <summary>
    /// The RGB monitor presents a doubled 560×384 frame that fills the window picture area.
    /// </summary>
    [AvaloniaTest]
    public void RgbMonitor_PresentsDoubled560By384Frame()
    {
        using Pocket2eVideoMachine fixture = Pocket2eVideoMachine.CreateWithRgbCard();
        IMachine machine = fixture.Machine;
        Pocket2eVideoMachine.PowerOn(machine);
        FillTextPage(machine, ScreenCodeA);

        var window = new VideoWindow();
        window.AttachMachine(machine);
        window.SelectOutput("rgb");
        Dispatcher.UIThread.RunJobs();
        IVideoOutput output = machine.GetComponents<IVideoOutput>().Single(candidate => candidate.Name == "rgb");
        output.RequestFrame();
        window.ForceRedraw();
        Dispatcher.UIThread.RunJobs();

        Assert.Multiple(() =>
        {
            Assert.That(window.SelectedOutputName, Is.EqualTo("rgb"));
            Assert.That(window.SelectedMonitorId, Is.EqualTo("rgb"));
            Assert.That(window.PresentedWidth, Is.EqualTo(CanonicalWidth));
            Assert.That(window.PresentedHeight, Is.EqualTo(CanonicalHeight));
            Assert.That(window.IsDisplayBlank, Is.False);
            Assert.That(window.LastPresentedSequence, Is.EqualTo(output.LatestSequence));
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
        Assert.That(window.IsDisplayBlank, Is.True);
        Assert.That(window.PresentedWidth, Is.EqualTo(CanonicalWidth));
        Assert.That(window.PresentedHeight, Is.EqualTo(CanonicalHeight));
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
        Assert.That(window.IsDisplayBlank, Is.True);

        Pocket2eVideoMachine.PowerOn(machine);
        FillTextPage(machine, ScreenCodeA);
        window.ForceRedraw();
        Dispatcher.UIThread.RunJobs();
        IVideoOutput output = machine.GetComponents<IVideoOutput>().Single();
        Assume.That(window.IsDisplayBlank, Is.False);
        Assume.That(window.LastPresentedSequence, Is.EqualTo(output.LatestSequence));

        Pocket2eVideoMachine.PowerOff(machine);
        Dispatcher.UIThread.RunJobs();
        Assert.That(window.IsDisplayBlank, Is.True);

        FillTextPage(machine, ScreenCodeA);
        window.ForceRedraw();
        Dispatcher.UIThread.RunJobs();
        Assert.That(window.IsDisplayBlank, Is.True);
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
        ulong captured = window.LastPresentedSequence;
        Assume.That(window.IsDisplayBlank, Is.False);
        Assume.That(captured, Is.EqualTo(output.LatestSequence));

        FillTextPage(machine, 0xA0);
        Dispatcher.UIThread.RunJobs();
        Assert.Multiple(() =>
        {
            Assert.That(window.LastPresentedSequence, Is.EqualTo(captured));
            Assert.That(output.LatestSequence, Is.EqualTo(captured));
            Assert.That(window.PresentedWidth, Is.EqualTo(CanonicalWidth));
            Assert.That(window.PresentedHeight, Is.EqualTo(CanonicalHeight));
        });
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

        window.SelectMonitor("greenscale");
        Assert.Multiple(() =>
        {
            Assert.That(output.LatestSequence, Is.EqualTo(sequence));
            Assert.That(window.LastPresentedSequence, Is.EqualTo(sequence));
            Assert.That(window.SelectedMonitorId, Is.EqualTo("greenscale"));
            Assert.That(window.ColorMode, Is.EqualTo("greenscale"));
            Assert.That(window.IsDisplayBlank, Is.False);
        });
    }

    /// <summary>
    /// <c>video color</c> keeps working by selecting the matching monitor.
    /// </summary>
    /// <param name="monitorId">The monitor id to select.</param>
    [AvaloniaTest]
    [TestCase("greenscale")]
    [TestCase("amberscale")]
    [TestCase("greyscale")]
    [TestCase("ntsc")]
    public void ColorMode_SelectsMatchingMonitor(string monitorId)
    {
        using Pocket2eVideoMachine fixture = Pocket2eVideoMachine.Create();
        IMachine machine = fixture.Machine;
        Pocket2eVideoMachine.PowerOn(machine);
        var window = new VideoWindow();
        window.AttachMachine(machine);
        window.ColorMode = monitorId;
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
            AssertPresented(window, newMachine.GetComponents<IVideoOutput>().Single());
            Assert.Throws<ObjectDisposedException>(() => oldMachine.Run());
        });
    }

    /// <summary>
    /// Real mouse clicks on the Display Options panel and top bar leave keyboard focus on the window,
    /// keep a held Space down, and let the next Space press reach the emulated machine.
    /// </summary>
    [AvaloniaTest]
    public void PanelClicks_KeepFocusOnWindow_AndDoNotReleaseOrSwallowSpace()
    {
        using Pocket2eVideoMachine fixture = Pocket2eVideoMachine.Create();
        IMachine machine = fixture.Machine;
        Pocket2eVideoMachine.PowerOn(machine);

        var keyboardInput = new Mock<IKeyboardInput>();
        keyboardInput.SetupGet(k => k.IsTyping).Returns(false);
        keyboardInput.SetupGet(k => k.Journal).Returns(Mock.Of<IKeyboardInputJournal>());
        var machineMock = new Mock<IMachine>();
        machineMock.SetupGet(m => m.State).Returns(machine.State);
        machineMock.Setup(m => m.GetComponents<IVideoOutput>()).Returns(machine.GetComponents<IVideoOutput>());
        machineMock.Setup(m => m.GetComponent<VideoProfileDefaults>()).Returns(machine.GetComponent<VideoProfileDefaults>());
        machineMock.Setup(m => m.GetComponent<IKeyboardInput>()).Returns(keyboardInput.Object);
        machineMock.Setup(m => m.GetComponent<EmulatorKeyboardDevice>()).Returns(machine.GetComponent<EmulatorKeyboardDevice>());

        var window = new VideoWindow();
        window.AttachMachine(machineMock.Object);
        window.Show();
        window.Focus();
        window.SetDisplayOptionsOpen(true);
        Dispatcher.UIThread.RunJobs();

        var expander = window.FindControl<Expander>("NtscOptionsExpander")!;
        ToggleButton header = expander.GetVisualDescendants().OfType<ToggleButton>().Single(t => t.Name == "ExpanderHeader");
        (string Name, Control Target)[] targets =
        [
            ("NTSC options header", header),
            ("Display port", window.FindControl<ComboBox>("DisplayPortCombo")!),
            ("Monitor", window.FindControl<ComboBox>("MonitorCombo")!),
            ("Scale", window.FindControl<ComboBox>("ScaleCombo")!),
            ("Decoder", window.FindControl<ComboBox>("NtscDecoderCombo")!),
            ("Crisp text", window.FindControl<CheckBox>("CrispTextCheckBox")!),
            ("Crisp lo-res", window.FindControl<CheckBox>("CrispLoResCheckBox")!),
            ("Display Options toggle", window.FindControl<Button>("DisplayOptionsToggle")!),
        ];

        Assert.Multiple(() =>
        {
            foreach ((string name, Control target) in targets)
            {
                window.SetDisplayOptionsOpen(true);
                expander.IsExpanded = true;
                window.Focus();
                Dispatcher.UIThread.RunJobs();

                window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
                Dispatcher.UIThread.RunJobs();
                int downsBefore = CountKeyboardCalls(keyboardInput, "KeyDown");
                int upsBefore = CountKeyboardCalls(keyboardInput, "KeyUp");

                ClickCenter(window, target);
                foreach (ComboBox combo in window.GetVisualDescendants().OfType<ComboBox>().Where(c => c.IsDropDownOpen))
                {
                    combo.IsDropDownOpen = false;
                }

                Dispatcher.UIThread.RunJobs();
                IInputElement? focusedAfterClick = window.FocusManager?.GetFocusedElement();
                int upsAfterClick = CountKeyboardCalls(keyboardInput, "KeyUp");
                bool expandedAfterClick = expander.IsExpanded;

                window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
                Dispatcher.UIThread.RunJobs();
                window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
                window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
                Dispatcher.UIThread.RunJobs();
                int downsAfterPress = CountKeyboardCalls(keyboardInput, "KeyDown");

                Assert.That(focusedAfterClick, Is.SameAs(window), $"{name}: focus after click");
                Assert.That(upsAfterClick, Is.EqualTo(upsBefore), $"{name}: held Space released by click");
                Assert.That(downsAfterPress, Is.EqualTo(downsBefore + 1), $"{name}: next Space reaches the machine");
                Assert.That(expander.IsExpanded, Is.EqualTo(expandedAfterClick), $"{name}: next Space toggled the fold-down");
            }
        });

        window.Close();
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

    /// <summary>
    /// Copies the latest frame of the given composite monitor into a CPU presenter and returns its pixels.
    /// The headless bitmap does not keep written pixels, so the pixels each window's selected monitor produces are checked instead.
    /// </summary>
    private static uint[] GetMonitorPixels(IVideoOutput output, string? monitorId)
    {
        Assert.That(monitorId, Is.Not.Null);
        IFrameProvider<ICompositeSignal> provider = FrameProviders.For<ICompositeSignal>()
            .Single(candidate => candidate.Id == monitorId);
        var composite = (IVideoSignalSource<ICompositeSignal>)output;
        Assert.That(composite.TryAcquireLatestFrame(provider, out VideoFrame frame), Is.True);
        using (frame)
        {
            var geometry = new VideoFrameGeometry(frame.Info.Width, frame.Info.Height, frame.Info.Stride);
            uint[] presented = DisplaySurfaces.Apply(
                new CrtDisplaySurface(),
                frame.Pixels.Span,
                geometry,
                DisplayFrameHints.None,
                out VideoFrameGeometry presentedGeometry);
            using var presenter = new PixelBufferPresenter(presentedGeometry.Width, presentedGeometry.Height);
            presenter.Present(presented, presentedGeometry.Stride);
            return presenter.GetPixels().ToArray();
        }
    }

    private static int CountStateChangedHandlers(IMachine machine)
    {
        FieldInfo? field = machine.GetType().GetField(
            "StateChanged",
            BindingFlags.Instance | BindingFlags.NonPublic);
        return field?.GetValue(machine) is Delegate handlers ? handlers.GetInvocationList().Length : 0;
    }

    private static int CountKeyboardCalls(Mock<IKeyboardInput> keyboardInput, string methodName) =>
        keyboardInput.Invocations.Count(invocation =>
            invocation.Method.Name == methodName && Equals(invocation.Arguments[0], KeyboardKey.Space));

    private static void ClickCenter(Window window, Control target)
    {
        Point? center = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), window);
        Assert.That(center, Is.Not.Null);
        window.MouseDown(center!.Value, MouseButton.Left);
        window.MouseUp(center!.Value, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    private static void AssertPresented(VideoWindow window, IVideoOutput output)
    {
        Assert.That(window.PresentedWidth, Is.EqualTo(CanonicalWidth));
        Assert.That(window.PresentedHeight, Is.EqualTo(CanonicalHeight));
        Assert.That(window.IsDisplayBlank, Is.False);
        Assert.That(window.LastPresentedSequence, Is.EqualTo(output.LatestSequence));
        Assert.That(window.LastPresentedSequence, Is.GreaterThan(0UL));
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