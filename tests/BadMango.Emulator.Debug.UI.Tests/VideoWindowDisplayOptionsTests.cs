// <copyright file="VideoWindowDisplayOptionsTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.UI.Tests;

using System.Reflection;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Debug.UI.Views;
using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.Interfaces;
using BadMango.Emulator.Rendering;
using BadMango.Emulator.Rendering.Avalonia;

using Moq;

using EmulatorKeyboardDevice = BadMango.Emulator.Devices.Interfaces.IKeyboardDevice;

/// <summary>
/// Window tests for the Display Options panel and NTSC controls.
/// </summary>
[TestFixture]
public sealed class VideoWindowDisplayOptionsTests
{
    private const ushort TextPage1 = 0x0400;
    private const ushort TextPage1Last = 0x07FF;
    private const ushort GraphicsSwitch = 0xC050;
    private const ushort MixedSwitch = 0xC053;
    private const int CanonicalWidth = 560;
    private const int CanonicalHeight = 384;
    private const int ClosedWidthAt2x = 1140;
    private const int OpenWidthAt2x = 1410;
    private const int WindowHeightAt2x = 846;

    /// <summary>
    /// The panel toggle opens and closes Display Options and widens the window without shrinking the picture.
    /// </summary>
    [AvaloniaTest]
    public void PanelToggle_OpensAndCloses_WithoutShrinkingThePicture()
    {
        using Pocket2eVideoMachine fixture = Pocket2eVideoMachine.Create();
        var window = new VideoWindow();
        window.AttachMachine(fixture.Machine);
        window.Show();
        Dispatcher.UIThread.RunJobs();

        Assert.Multiple(() =>
        {
            Assert.That(window.IsDisplayOptionsOpen, Is.False);
            Assert.That(window.Width, Is.EqualTo(ClosedWidthAt2x));
            Assert.That(window.Height, Is.EqualTo(WindowHeightAt2x));
            Assert.That(window.PictureWidth, Is.EqualTo(CanonicalWidth * 2));
            Assert.That(window.PictureHeight, Is.EqualTo(CanonicalHeight * 2));
        });

        window.SetDisplayOptionsOpen(true);
        Dispatcher.UIThread.RunJobs();
        Assert.Multiple(() =>
        {
            Assert.That(window.IsDisplayOptionsOpen, Is.True);
            Assert.That(window.FindControl<Border>("DisplayOptionsPanel")!.IsVisible, Is.True);
            Assert.That(window.Width, Is.EqualTo(OpenWidthAt2x));
            Assert.That(window.Height, Is.EqualTo(WindowHeightAt2x));
            Assert.That(window.PictureWidth, Is.EqualTo(CanonicalWidth * 2));
            Assert.That(window.PictureHeight, Is.EqualTo(CanonicalHeight * 2));
        });

        window.SetDisplayOptionsOpen(false);
        Dispatcher.UIThread.RunJobs();
        Assert.Multiple(() =>
        {
            Assert.That(window.IsDisplayOptionsOpen, Is.False);
            Assert.That(window.Width, Is.EqualTo(ClosedWidthAt2x));
            Assert.That(window.PictureWidth, Is.EqualTo(CanonicalWidth * 2));
        });

        window.Close();
    }

    /// <summary>
    /// The Scale dropdown updates <see cref="VideoWindow.Scale"/> and window size, and follows <c>video scale</c>.
    /// </summary>
    [AvaloniaTest]
    public void ScaleDropdown_UpdatesScaleAndFollowsVideoScale()
    {
        var window = new VideoWindow();
        window.Show();
        Dispatcher.UIThread.RunJobs();

        ComboBox scaleCombo = window.FindControl<ComboBox>("ScaleCombo")!;
        Assert.That(scaleCombo.Items.Count, Is.EqualTo(4));
        Assert.That(((ComboBoxItem)scaleCombo.Items[1]!).Content, Does.Contain("2×"));
        Assert.That(((ComboBoxItem)scaleCombo.Items[1]!).Content, Does.Contain("1120×768"));

        scaleCombo.SelectedIndex = 2;
        Dispatcher.UIThread.RunJobs();
        Assert.Multiple(() =>
        {
            Assert.That(window.Scale, Is.EqualTo(3));
            Assert.That(window.PictureWidth, Is.EqualTo(CanonicalWidth * 3));
            Assert.That(window.Width, Is.EqualTo((CanonicalWidth * 3) + 20));
        });

        window.Scale = 4;
        Dispatcher.UIThread.RunJobs();
        Assert.That(scaleCombo.SelectedIndex, Is.EqualTo(3));
        window.Close();
    }

    /// <summary>
    /// NTSC shows the NTSC options fold-down; greyscale-family monitors show monochrome options; RGB shows RGB options.
    /// </summary>
    [AvaloniaTest]
    public void MonitorSwitch_ShowsNtscOptionsOnlyForNtsc()
    {
        using Pocket2eVideoMachine fixture = Pocket2eVideoMachine.Create();
        var window = new VideoWindow();
        window.AttachMachine(fixture.Machine);
        window.SetDisplayOptionsOpen(true);

        Expander ntsc = window.FindControl<Expander>("NtscOptionsExpander")!;
        Expander monochrome = window.FindControl<Expander>("MonochromeOptionsExpander")!;
        TextBlock note = window.FindControl<TextBlock>("NoMonitorOptionsNote")!;
        ComboBox decoder = window.FindControl<ComboBox>("NtscDecoderCombo")!;
        ComboBox mode = window.FindControl<ComboBox>("MonochromeModeCombo")!;
        CheckBox crispText = window.FindControl<CheckBox>("CrispTextCheckBox")!;
        CheckBox crispLoRes = window.FindControl<CheckBox>("CrispLoResCheckBox")!;
        CheckBox monochromeCrispText = window.FindControl<CheckBox>("MonochromeCrispTextCheckBox")!;

        Assert.Multiple(() =>
        {
            Assert.That(ntsc.IsVisible, Is.True);
            Assert.That(monochrome.IsVisible, Is.False);
            Assert.That(note.IsVisible, Is.False);
            Assert.That(decoder.Items.Count, Is.EqualTo(2));
            Assert.That(((ComboBoxItem)decoder.Items[0]!).Content, Is.EqualTo("Filtered"));
            Assert.That(((ComboBoxItem)decoder.Items[1]!).Content, Is.EqualTo("4-dot"));
            Assert.That(crispText.IsChecked, Is.True);
            Assert.That(crispLoRes.IsChecked, Is.True);
        });

        window.SelectMonitor("greenscale");
        Assert.Multiple(() =>
        {
            Assert.That(ntsc.IsVisible, Is.False);
            Assert.That(monochrome.IsVisible, Is.True);
            Assert.That(note.IsVisible, Is.False);
            Assert.That(mode.Items.Count, Is.EqualTo(2));
            Assert.That(((ComboBoxItem)mode.Items[0]!).Content, Is.EqualTo("Raw dots"));
            Assert.That(((ComboBoxItem)mode.Items[1]!).Content, Is.EqualTo("Shaded"));
            Assert.That(window.MonochromeMode, Is.EqualTo(MonochromeMode.RawDots));
            Assert.That(monochromeCrispText.IsChecked, Is.True);
            Assert.That(monochromeCrispText.IsEnabled, Is.False);
        });

        window.SelectMonitor("ntsc");
        Assert.Multiple(() =>
        {
            Assert.That(ntsc.IsVisible, Is.True);
            Assert.That(monochrome.IsVisible, Is.False);
            Assert.That(note.IsVisible, Is.False);
        });
    }

    /// <summary>
    /// Fold-down option groups stretch to the Display Options panel width and line up with the dropdowns above them.
    /// </summary>
    [AvaloniaTest]
    public void DisplayOptionsExpanders_StretchAndAlignWithDropdowns()
    {
        using Pocket2eVideoMachine fixture = Pocket2eVideoMachine.Create();
        var window = new VideoWindow();
        window.AttachMachine(fixture.Machine);
        window.Show();
        window.SetDisplayOptionsOpen(true);
        Dispatcher.UIThread.RunJobs();

        ComboBox displayPort = window.FindControl<ComboBox>("DisplayPortCombo")!;
        ComboBox monitor = window.FindControl<ComboBox>("MonitorCombo")!;
        ComboBox scale = window.FindControl<ComboBox>("ScaleCombo")!;
        ComboBox decoder = window.FindControl<ComboBox>("NtscDecoderCombo")!;
        CheckBox crispText = window.FindControl<CheckBox>("CrispTextCheckBox")!;
        CheckBox crispLoRes = window.FindControl<CheckBox>("CrispLoResCheckBox")!;
        Expander ntsc = window.FindControl<Expander>("NtscOptionsExpander")!;
        ScrollViewer scroll = window.FindControl<ScrollViewer>("DisplayOptionsScroll")!;
        StackPanel dropdowns = (StackPanel)displayPort.Parent!.Parent!;
        ToggleButton header = ntsc.GetVisualDescendants().OfType<ToggleButton>().Single(t => t.Name == "ExpanderHeader");
        StackPanel expanderContent = (StackPanel)ntsc.Content!;

        ntsc.IsExpanded = true;
        Dispatcher.UIThread.RunJobs();

        double dropdownLeft = Left(displayPort, window);
        double dropdownRight = Right(displayPort, window);
        Assert.Multiple(() =>
        {
            Assert.That(ntsc.HorizontalAlignment, Is.EqualTo(HorizontalAlignment.Stretch));
            Assert.That(ntsc.Focusable, Is.False);
            Assert.That(header.Focusable, Is.False);
            Assert.That(scroll.Margin.Left, Is.EqualTo(dropdowns.Margin.Left));
            Assert.That(scroll.Margin.Right, Is.EqualTo(dropdowns.Margin.Right));
            Assert.That(Left(monitor, window), Is.EqualTo(dropdownLeft).Within(0.5));
            Assert.That(Left(scale, window), Is.EqualTo(dropdownLeft).Within(0.5));
            Assert.That(Right(monitor, window), Is.EqualTo(dropdownRight).Within(0.5));
            Assert.That(Right(scale, window), Is.EqualTo(dropdownRight).Within(0.5));
            Assert.That(Left(ntsc, window), Is.EqualTo(dropdownLeft).Within(0.5));
            Assert.That(Right(ntsc, window), Is.EqualTo(dropdownRight).Within(0.5));
            Assert.That(ntsc.Bounds.Width, Is.EqualTo(displayPort.Bounds.Width).Within(0.5));
            Assert.That(header.Bounds.Width, Is.EqualTo(ntsc.Bounds.Width).Within(0.5));
            Assert.That(decoder.HorizontalAlignment, Is.EqualTo(HorizontalAlignment.Stretch));
            Assert.That(decoder.Bounds.Width, Is.EqualTo(expanderContent.Bounds.Width).Within(0.5));
            Assert.That(Left(decoder, window), Is.EqualTo(Left(expanderContent, window)).Within(0.5));
            Assert.That(Right(decoder, window), Is.EqualTo(Right(expanderContent, window)).Within(0.5));
            Assert.That(Left(crispText, window), Is.EqualTo(Left(decoder, window)).Within(0.5));
            Assert.That(Left(crispLoRes, window), Is.EqualTo(Left(decoder, window)).Within(0.5));
        });

        window.Height = window.MinHeight;
        Dispatcher.UIThread.RunJobs();
        dropdownLeft = Left(displayPort, window);
        dropdownRight = Right(displayPort, window);
        Assert.Multiple(() =>
        {
            Assert.That(Left(ntsc, window), Is.EqualTo(dropdownLeft).Within(0.5));
            Assert.That(Right(ntsc, window), Is.EqualTo(dropdownRight).Within(0.5));
            Assert.That(ntsc.Bounds.Width, Is.EqualTo(displayPort.Bounds.Width).Within(0.5));
            Assert.That(Right(decoder, window), Is.EqualTo(Right(expanderContent, window)).Within(0.5));
        });

        window.Close();
    }

    /// <summary>
    /// Each NTSC option combination presents the same pixels as an independent provider configured with those options.
    /// </summary>
    /// <param name="fourDot">Whether to use the 4-dot decoder.</param>
    /// <param name="crispText">Whether crisp text is on.</param>
    /// <param name="crispLoRes">Whether crisp lo-res is on.</param>
    [AvaloniaTest]
    [TestCase(false, true, true)]
    [TestCase(false, true, false)]
    [TestCase(false, false, true)]
    [TestCase(false, false, false)]
    [TestCase(true, true, true)]
    [TestCase(true, true, false)]
    [TestCase(true, false, true)]
    [TestCase(true, false, false)]
    public void NtscOptions_PresentPixelsMatchConfiguredProvider(bool fourDot, bool crispText, bool crispLoRes)
    {
        using Pocket2eVideoMachine fixture = Pocket2eVideoMachine.Create();
        IMachine machine = fixture.Machine;
        Pocket2eVideoMachine.PowerOn(machine);
        FillMixedLoRes(machine);

        var window = new VideoWindow();
        window.AttachMachine(machine);
        window.SetNtscDecoder(fourDot ? NtscDecoder.FourDotWindow : NtscDecoder.FilteredYiq);
        window.SetNtscMonochromeTextLines(crispText);
        window.SetNtscCrispLoRes(crispLoRes);

        IVideoOutput output = machine.GetComponents<IVideoOutput>().Single();
        var options = new NtscOptions
        {
            Decoder = fourDot ? NtscDecoder.FourDotWindow : NtscDecoder.FilteredYiq,
            MonochromeTextLines = crispText,
            CrispLoRes = crispLoRes,
        };
        Dispatcher.UIThread.RunJobs();
        RecordingPresenter recorder = RecordingPresenter.Install(window);
        window.ForceRedraw();
        Dispatcher.UIThread.RunJobs();

        uint[] expected = AcquireProviderPixels(output, new NtscFrameProvider().With(options));
        Assert.Multiple(() =>
        {
            Assert.That(recorder.PresentedFrames, Is.GreaterThan(0));
            Assert.That(recorder.LastPixels, Is.EqualTo(expected));
            Assert.That(window.LastPresentedSequence, Is.EqualTo(output.LatestSequence));
        });
    }

    /// <summary>
    /// NTSC settings survive a monitor switch and reattaching another machine.
    /// </summary>
    [AvaloniaTest]
    public void NtscSettings_SurviveMonitorSwitchAndReattach()
    {
        using Pocket2eVideoMachine first = Pocket2eVideoMachine.Create();
        using Pocket2eVideoMachine second = Pocket2eVideoMachine.Create();
        Pocket2eVideoMachine.PowerOn(first.Machine);
        Pocket2eVideoMachine.PowerOn(second.Machine);
        FillMixedLoRes(first.Machine);
        FillMixedLoRes(second.Machine);

        var window = new VideoWindow();
        window.AttachMachine(first.Machine);
        window.SetNtscDecoder(NtscDecoder.FourDotWindow);
        window.SetNtscMonochromeTextLines(false);
        window.SetNtscCrispLoRes(false);
        window.SelectMonitor("amberscale");
        window.SelectMonitor("ntsc");
        window.AttachMachine(second.Machine);
        Dispatcher.UIThread.RunJobs();

        Assert.Multiple(() =>
        {
            Assert.That(window.NtscDecoder, Is.EqualTo(NtscDecoder.FourDotWindow));
            Assert.That(window.NtscMonochromeTextLines, Is.False);
            Assert.That(window.NtscCrispLoRes, Is.False);
            Assert.That(window.SelectedMonitorId, Is.EqualTo("ntsc"));
        });
    }

    /// <summary>
    /// Two windows on one machine can keep different NTSC settings.
    /// </summary>
    [AvaloniaTest]
    public void TwoWindows_KeepIndependentNtscSettings()
    {
        using Pocket2eVideoMachine fixture = Pocket2eVideoMachine.Create();
        IMachine machine = fixture.Machine;
        Pocket2eVideoMachine.PowerOn(machine);
        FillMixedLoRes(machine);

        var first = new VideoWindow();
        var second = new VideoWindow();
        first.AttachMachine(machine);
        second.AttachMachine(machine);
        first.SetNtscDecoder(NtscDecoder.FourDotWindow);
        first.SetNtscMonochromeTextLines(false);
        first.SetNtscCrispLoRes(false);
        Dispatcher.UIThread.RunJobs();

        IVideoOutput output = machine.GetComponents<IVideoOutput>().Single();
        uint[] firstExpected = AcquireNtscPixels(
            output,
            new NtscOptions
            {
                Decoder = NtscDecoder.FourDotWindow,
                MonochromeTextLines = false,
                CrispLoRes = false,
            });
        uint[] secondExpected = AcquireNtscPixels(output, new NtscOptions());
        Assert.Multiple(() =>
        {
            Assert.That(first.NtscDecoder, Is.EqualTo(NtscDecoder.FourDotWindow));
            Assert.That(second.NtscDecoder, Is.EqualTo(NtscDecoder.FilteredYiq));
            Assert.That(firstExpected, Is.Not.EqualTo(secondExpected));
            Assert.That(first.NtscMonochromeTextLines, Is.False);
            Assert.That(first.NtscCrispLoRes, Is.False);
            Assert.That(first.CachedNtscProvider, Is.Not.Null);
            Assert.That(first.CachedNtscProvider!.Options, Is.EqualTo(new NtscOptions
            {
                Decoder = NtscDecoder.FourDotWindow,
                MonochromeTextLines = false,
                CrispLoRes = false,
            }));
            Assert.That(second.CachedNtscProvider, Is.Not.Null);
            Assert.That(second.CachedNtscProvider!.Options, Is.EqualTo(new NtscOptions()));
            Assert.That(AcquireNtscPixels(output, (NtscOptions)first.CachedNtscProvider.Options), Is.EqualTo(firstExpected));
            Assert.That(AcquireNtscPixels(output, (NtscOptions)second.CachedNtscProvider.Options), Is.EqualTo(secondExpected));
            Assert.That(first.LastPresentedSequence, Is.EqualTo(output.LatestSequence));
            Assert.That(second.LastPresentedSequence, Is.EqualTo(output.LatestSequence));
        });
    }

    /// <summary>
    /// Changing an NTSC option re-presents without advancing the machine, and unchanged settings reuse one provider.
    /// </summary>
    [AvaloniaTest]
    public void NtscChange_RepresentsWithoutCapture_AndReusesProvider()
    {
        using Pocket2eVideoMachine fixture = Pocket2eVideoMachine.Create();
        IMachine machine = fixture.Machine;
        Pocket2eVideoMachine.PowerOn(machine);
        FillMixedLoRes(machine);

        var window = new VideoWindow();
        window.AttachMachine(machine);
        IVideoOutput output = machine.GetComponents<IVideoOutput>().Single();
        ulong sequence = output.LatestSequence;
        NtscFrameProvider? first = window.CachedNtscProvider;
        Assert.That(first, Is.Not.Null);

        window.SelectMonitor("ntsc");
        NtscFrameProvider? reused = window.CachedNtscProvider;
        window.SetNtscDecoder(NtscDecoder.FourDotWindow);

        Assert.Multiple(() =>
        {
            Assert.That(reused, Is.SameAs(first));
            Assert.That(window.CachedNtscProvider, Is.Not.SameAs(first));
            Assert.That(output.LatestSequence, Is.EqualTo(sequence));
            Assert.That(window.LastPresentedSequence, Is.EqualTo(sequence));
        });
    }

    /// <summary>
    /// Each monochrome option combination presents the same pixels as an independent provider configured with those options.
    /// </summary>
    /// <param name="shaded">Whether shaded mode is on.</param>
    /// <param name="crispText">Whether crisp text is on.</param>
    [AvaloniaTest]
    [TestCase(false, true)]
    [TestCase(false, false)]
    [TestCase(true, true)]
    [TestCase(true, false)]
    public void MonochromeOptions_PresentPixelsMatchConfiguredProvider(bool shaded, bool crispText)
    {
        using Pocket2eVideoMachine fixture = Pocket2eVideoMachine.Create();
        IMachine machine = fixture.Machine;
        Pocket2eVideoMachine.PowerOn(machine);
        FillMixedLoRes(machine);

        var window = new VideoWindow();
        window.AttachMachine(machine);
        window.SelectMonitor("greyscale");
        window.SetMonochromeMode(shaded ? MonochromeMode.Shaded : MonochromeMode.RawDots);
        window.SetMonochromeTextLines(crispText);

        IVideoOutput output = machine.GetComponents<IVideoOutput>().Single();
        var options = new MonochromeOptions
        {
            Mode = shaded ? MonochromeMode.Shaded : MonochromeMode.RawDots,
            MonochromeTextLines = crispText,
        };
        Dispatcher.UIThread.RunJobs();
        RecordingPresenter recorder = RecordingPresenter.Install(window);
        window.ForceRedraw();
        Dispatcher.UIThread.RunJobs();

        uint[] expected = AcquireMonochromePixels(output, new GreyscaleFrameProvider(options));
        Assert.Multiple(() =>
        {
            Assert.That(recorder.PresentedFrames, Is.GreaterThan(0));
            Assert.That(recorder.LastPixels, Is.EqualTo(expected));
            Assert.That(window.LastPresentedSequence, Is.EqualTo(output.LatestSequence));
        });
    }

    /// <summary>
    /// Panel and control-bar controls are not focusable, and interacting with them leaves a held key down.
    /// </summary>
    [AvaloniaTest]
    public void PanelInteraction_DoesNotStealFocusOrReleaseHeldKeys()
    {
        using Pocket2eVideoMachine fixture = Pocket2eVideoMachine.Create();
        IMachine machine = fixture.Machine;
        Pocket2eVideoMachine.PowerOn(machine);

        var keyboardInput = new Mock<IKeyboardInput>(MockBehavior.Strict);
        keyboardInput.SetupGet(k => k.IsTyping).Returns(false);
        keyboardInput.SetupGet(k => k.Journal).Returns(Mock.Of<IKeyboardInputJournal>());
        keyboardInput.Setup(k => k.KeyDown(It.IsAny<KeyboardKey>(), It.IsAny<KeyboardModifiers>()));
        keyboardInput.Setup(k => k.KeyUp(It.IsAny<KeyboardKey>(), It.IsAny<KeyboardModifiers>()));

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

        Assert.Multiple(() =>
        {
            Assert.That(window.FindControl<Button>("DisplayOptionsToggle")!.Focusable, Is.False);
            Assert.That(window.FindControl<Button>("DisplayOptionsCollapse")!.Focusable, Is.False);
            Assert.That(window.FindControl<ComboBox>("DisplayPortCombo")!.Focusable, Is.False);
            Assert.That(window.FindControl<ComboBox>("MonitorCombo")!.Focusable, Is.False);
            Assert.That(window.FindControl<ComboBox>("ScaleCombo")!.Focusable, Is.False);
            Assert.That(window.FindControl<ComboBox>("NtscDecoderCombo")!.Focusable, Is.False);
            Assert.That(window.FindControl<CheckBox>("CrispTextCheckBox")!.Focusable, Is.False);
            Assert.That(window.FindControl<CheckBox>("CrispLoResCheckBox")!.Focusable, Is.False);
            Assert.That(window.FindControl<Expander>("NtscOptionsExpander")!.Focusable, Is.False);
            Assert.That(window.FindControl<ComboBox>("MonochromeModeCombo")!.Focusable, Is.False);
            Assert.That(window.FindControl<CheckBox>("MonochromeCrispTextCheckBox")!.Focusable, Is.False);
            Assert.That(window.FindControl<Expander>("MonochromeOptionsExpander")!.Focusable, Is.False);
        });

        Assert.That(InvokeHandleHostKeyDown(window, Key.Space, KeyModifiers.None), Is.True);
        window.FindControl<CheckBox>("CrispTextCheckBox")!.IsChecked = false;
        window.FindControl<ComboBox>("NtscDecoderCombo")!.SelectedIndex = 1;
        window.FindControl<ComboBox>("ScaleCombo")!.SelectedIndex = 0;
        Dispatcher.UIThread.RunJobs();

        keyboardInput.Verify(k => k.KeyUp(KeyboardKey.Space, It.IsAny<KeyboardModifiers>()), Times.Never);
        Assert.That(InvokeHandleHostKeyDown(window, Key.Return, KeyModifiers.None), Is.True);
        Assert.That(InvokeHandleHostKeyDown(window, Key.Left, KeyModifiers.None), Is.True);
        keyboardInput.Verify(k => k.KeyDown(KeyboardKey.Return, It.IsAny<KeyboardModifiers>()), Times.Once);
        keyboardInput.Verify(k => k.KeyDown(KeyboardKey.Left, It.IsAny<KeyboardModifiers>()), Times.Once);
        window.Close();
    }

    private static void FillMixedLoRes(IMachine machine)
    {
        for (ushort address = TextPage1; address <= TextPage1Last; address++)
        {
            Write(machine, address, (byte)(0x10 + (address & 0x0F)));
        }

        WriteIo(machine, GraphicsSwitch);
        WriteIo(machine, MixedSwitch);
        machine.GetComponents<IVideoOutput>().Single().RequestFrame();
    }

    private static uint[] AcquireNtscPixels(IVideoOutput output, NtscOptions options) =>
        AcquireProviderPixels(output, new NtscFrameProvider(options));

    private static uint[] AcquireMonochromePixels(IVideoOutput output, GreyscaleFrameProvider provider)
    {
        var composite = (IVideoSignalSource<ICompositeSignal>)output;
        Assert.That(composite.TryAcquireLatestFrame(provider, out VideoFrame frame), Is.True);
        using (frame)
        {
            return PresentDefaultCrt(frame);
        }
    }

    private static uint[] AcquireProviderPixels(IVideoOutput output, NtscFrameProvider provider)
    {
        var composite = (IVideoSignalSource<ICompositeSignal>)output;
        Assert.That(composite.TryAcquireLatestFrame(provider, out VideoFrame frame), Is.True);
        using (frame)
        {
            return PresentDefaultCrt(frame);
        }
    }

    private static uint[] PresentDefaultCrt(VideoFrame frame)
    {
        var geometry = new VideoFrameGeometry(frame.Info.Width, frame.Info.Height, frame.Info.Stride);
        uint[] presented = DisplaySurfaces.Apply(
            new CrtDisplaySurface(),
            frame.Pixels.Span,
            geometry,
            DisplayFrameHints.None,
            out VideoFrameGeometry presentedGeometry);
        var tight = new uint[presentedGeometry.Width * presentedGeometry.Height];
        for (int y = 0; y < presentedGeometry.Height; y++)
        {
            presented.AsSpan(y * presentedGeometry.Stride, presentedGeometry.Width)
                .CopyTo(tight.AsSpan(y * presentedGeometry.Width, presentedGeometry.Width));
        }

        return tight;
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

    private static double Left(Control control, Visual relativeTo) =>
        control.TranslatePoint(new Point(0, 0), relativeTo)!.Value.X;

    private static double Right(Control control, Visual relativeTo) =>
        Left(control, relativeTo) + control.Bounds.Width;

    private static bool InvokeHandleHostKeyDown(VideoWindow window, Key key, KeyModifiers modifiers)
    {
        var method = typeof(VideoWindow).GetMethod(
            "HandleHostKeyDown",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        object[] args = [key, modifiers, false];
        method!.Invoke(window, args);
        return (bool)args[2];
    }

    /// <summary>
    /// Wraps the window's presenter and records the pixels of every frame the window presents.
    /// The headless bitmap does not keep written pixels, so the frames handed to the presenter are recorded instead.
    /// </summary>
    private sealed class RecordingPresenter : IWriteableBitmapPresenter
    {
        private readonly IWriteableBitmapPresenter inner;

        private RecordingPresenter(IWriteableBitmapPresenter inner)
        {
            this.inner = inner;
        }

        public int PresentedFrames { get; private set; }

        public uint[] LastPixels { get; private set; } = [];

        public int Width => inner.Width;

        public int Height => inner.Height;

        public WriteableBitmap Bitmap => inner.Bitmap;

        public static RecordingPresenter Install(VideoWindow window)
        {
            FieldInfo field = typeof(VideoWindow).GetField("presenter", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var recorder = new RecordingPresenter((IWriteableBitmapPresenter)field.GetValue(window)!);
            field.SetValue(window, recorder);
            return recorder;
        }

        public void Present(VideoFrame frame)
        {
            inner.Present(frame);
            Record(frame.Pixels.Span, frame.Info.Width, frame.Info.Height, frame.Info.Stride);
        }

        public void Present(ReadOnlySpan<uint> pixels, int stride)
        {
            inner.Present(pixels, stride);
            Record(pixels, inner.Width, inner.Height, stride);
        }

        public void Clear(uint color)
        {
            inner.Clear(color);
            var pixels = new uint[inner.Width * inner.Height];
            Array.Fill(pixels, color);
            LastPixels = pixels;
        }

        public void Resize(int width, int height) => inner.Resize(width, height);

        public void Dispose() => inner.Dispose();

        private void Record(ReadOnlySpan<uint> source, int width, int height, int stride)
        {
            var pixels = new uint[width * height];
            for (int y = 0; y < height; y++)
            {
                source.Slice(y * stride, width).CopyTo(pixels.AsSpan(y * width, width));
            }

            LastPixels = pixels;
            PresentedFrames++;
        }
    }
}