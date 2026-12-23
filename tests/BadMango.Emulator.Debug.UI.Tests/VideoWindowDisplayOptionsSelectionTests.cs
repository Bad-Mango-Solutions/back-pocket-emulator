// <copyright file="VideoWindowDisplayOptionsSelectionTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.UI.Tests;

using System.Reflection;

using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Debug.UI.Views;
using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.Interfaces;
using BadMango.Emulator.Rendering;
using BadMango.Emulator.Rendering.Avalonia;

/// <summary>
/// Headless UI tests that change Display Options ComboBoxes through selection, firing SelectionChanged.
/// </summary>
[TestFixture]
public sealed class VideoWindowDisplayOptionsSelectionTests
{
    private const ushort TextPage1 = 0x0400;
    private const ushort TextPage1Last = 0x07FF;
    private const ushort HiResPage1 = 0x2000;
    private const int HiResPageBytes = 0x2000;
    private const ushort GraphicsSwitch = 0xC050;
    private const ushort HiResSwitch = 0xC057;
    private const ushort FullScreenSwitch = 0xC052;
    private const ushort MixedSwitch = 0xC053;
    private const byte HiResFill = 0x55;

    /// <summary>
    /// Changing MonitorCombo through NTSC, Greenscale, Amberscale, Greyscale, and back to NTSC
    /// updates the monitor, options visibility, and presented frame without throwing or stealing focus.
    /// </summary>
    [AvaloniaTest]
    public void MonitorCombo_SelectionChanges_SwitchMonitorsWithoutThrowing()
    {
        using Pocket2eVideoMachine fixture = Pocket2eVideoMachine.Create();
        IMachine machine = fixture.Machine;
        Pocket2eVideoMachine.PowerOn(machine);
        EnableHiRes(machine);
        FillHiRes(machine, HiResFill);

        var window = ShowWindowWithPanel(machine);
        ComboBox monitorCombo = window.FindControl<ComboBox>("MonitorCombo")!;
        Expander ntsc = window.FindControl<Expander>("NtscOptionsExpander")!;
        Expander monochrome = window.FindControl<Expander>("MonochromeOptionsExpander")!;
        TextBlock note = window.FindControl<TextBlock>("NoMonitorOptionsNote")!;
        RecordingPresenter recorder = RecordingPresenter.Install(window);

        Assert.That(window.SelectedMonitorId, Is.EqualTo("ntsc"));
        Assert.That(monitorCombo.SelectedIndex, Is.EqualTo(IndexOfTag(monitorCombo, "ntsc")));

        uint[] ntscPixels = PresentAndCapture(window, recorder);
        SelectComboByTag(monitorCombo, "greenscale");
        AssertMonitorSwitch(window, monitorCombo, ntsc, monochrome, note, recorder, "greenscale", ntscSelected: false, ntscPixels);

        uint[] greenscalePixels = recorder.LastPixels;
        SelectComboByTag(monitorCombo, "amberscale");
        AssertMonitorSwitch(window, monitorCombo, ntsc, monochrome, note, recorder, "amberscale", ntscSelected: false, greenscalePixels);

        uint[] amberscalePixels = recorder.LastPixels;
        SelectComboByTag(monitorCombo, "greyscale");
        AssertMonitorSwitch(window, monitorCombo, ntsc, monochrome, note, recorder, "greyscale", ntscSelected: false, amberscalePixels);

        uint[] greyscalePixels = recorder.LastPixels;
        SelectComboByTag(monitorCombo, "ntsc");
        AssertMonitorSwitch(window, monitorCombo, ntsc, monochrome, note, recorder, "ntsc", ntscSelected: true, greyscalePixels);

        window.Close();
    }

    /// <summary>
    /// Changing DisplayPortCombo selects the other output, rebuilds compatible monitors, and re-presents without throwing.
    /// </summary>
    [AvaloniaTest]
    public void DisplayPortCombo_SelectionChanges_SwitchOutputsWithoutThrowing()
    {
        using Pocket2eVideoMachine fixture = Pocket2eVideoMachine.Create();
        IMachine machine = fixture.Machine;
        Pocket2eVideoMachine.PowerOn(machine);
        EnableHiRes(machine);
        FillHiRes(machine, HiResFill);

        IVideoOutput composite = machine.GetComponents<IVideoOutput>().Single();
        var auxiliary = new NamedCompositeOutput(composite, "aux");
        var window = new VideoWindow();
        window.AttachMachine(machine, [composite, auxiliary], machine.GetComponent<VideoProfileDefaults>());
        ShowAndOpenPanel(window);
        ComboBox portCombo = window.FindControl<ComboBox>("DisplayPortCombo")!;
        ComboBox monitorCombo = window.FindControl<ComboBox>("MonitorCombo")!;
        RecordingPresenter recorder = RecordingPresenter.Install(window);

        Assert.Multiple(() =>
        {
            Assert.That(window.DisplayPortNames, Is.EqualTo(new[] { "composite", "aux" }));
            Assert.That(window.SelectedOutputName, Is.EqualTo("composite"));
            Assert.That(portCombo.SelectedIndex, Is.EqualTo(0));
        });

        uint[] compositePixels = PresentAndCapture(window, recorder);
        SelectComboByTag(portCombo, "aux");
        Dispatcher.UIThread.RunJobs();

        Assert.Multiple(() =>
        {
            Assert.That(window.SelectedOutputName, Is.EqualTo("aux"));
            Assert.That(portCombo.SelectedIndex, Is.EqualTo(IndexOfTag(portCombo, "aux")));
            Assert.That(window.MonitorDropdownIds, Is.EqualTo(new[] { "greyscale", "greenscale", "amberscale", "ntsc" }));
            Assert.That(monitorCombo.SelectedIndex, Is.EqualTo(IndexOfTag(monitorCombo, window.SelectedMonitorId)));
            Assert.That(window.IsDisplayBlank, Is.False);
            Assert.That(window.LastPresentedSequence, Is.EqualTo(composite.LatestSequence));
            Assert.That(recorder.LastPixels, Is.EqualTo(compositePixels));
            Assert.That(window.FocusManager?.GetFocusedElement(), Is.SameAs(window));
        });

        SelectComboByTag(portCombo, "composite");
        Dispatcher.UIThread.RunJobs();
        Assert.Multiple(() =>
        {
            Assert.That(window.SelectedOutputName, Is.EqualTo("composite"));
            Assert.That(portCombo.SelectedIndex, Is.EqualTo(IndexOfTag(portCombo, "composite")));
            Assert.That(window.LastPresentedSequence, Is.EqualTo(composite.LatestSequence));
            Assert.That(window.FocusManager?.GetFocusedElement(), Is.SameAs(window));
        });

        window.Close();
    }

    /// <summary>
    /// Changing DisplayPortCombo to an RGB output replaces the Monitor dropdown with RGB-only providers.
    /// </summary>
    [AvaloniaTest]
    public void DisplayPortCombo_SelectionChanges_UpdatesCompatibleMonitors()
    {
        using Pocket2eVideoMachine fixture = Pocket2eVideoMachine.Create();
        IMachine machine = fixture.Machine;
        Pocket2eVideoMachine.PowerOn(machine);
        FillTextPage(machine, 0xC1);

        IVideoOutput composite = machine.GetComponents<IVideoOutput>().Single();
        var rgb = new StubRgbOutput();
        var window = new VideoWindow();
        window.AttachMachine(machine, [composite, rgb], new VideoProfileDefaults("composite", "ntsc"));
        ShowAndOpenPanel(window);
        ComboBox portCombo = window.FindControl<ComboBox>("DisplayPortCombo")!;
        ComboBox monitorCombo = window.FindControl<ComboBox>("MonitorCombo")!;
        Expander ntsc = window.FindControl<Expander>("NtscOptionsExpander")!;
        Expander rgbOptions = window.FindControl<Expander>("RgbOptionsExpander")!;
        TextBlock note = window.FindControl<TextBlock>("NoMonitorOptionsNote")!;

        SelectComboByTag(portCombo, "rgb");
        Dispatcher.UIThread.RunJobs();
        Assert.Multiple(() =>
        {
            Assert.That(window.SelectedOutputName, Is.EqualTo("rgb"));
            Assert.That(window.SelectedMonitorId, Is.EqualTo("rgb"));
            Assert.That(window.MonitorDropdownIds, Is.EqualTo(new[] { "rgb" }));
            Assert.That(monitorCombo.SelectedIndex, Is.EqualTo(0));
            Assert.That(ntsc.IsVisible, Is.False);
            Assert.That(rgbOptions.IsVisible, Is.True);
            Assert.That(note.IsVisible, Is.False);
            Assert.That(window.FocusManager?.GetFocusedElement(), Is.SameAs(window));
        });

        SelectComboByTag(portCombo, "composite");
        Dispatcher.UIThread.RunJobs();
        Assert.Multiple(() =>
        {
            Assert.That(window.SelectedOutputName, Is.EqualTo("composite"));
            Assert.That(window.MonitorDropdownIds, Is.EqualTo(new[] { "greyscale", "greenscale", "amberscale", "ntsc" }));
            Assert.That(window.SelectedMonitorId, Is.EqualTo("ntsc"));
            Assert.That(monitorCombo.SelectedIndex, Is.EqualTo(IndexOfTag(monitorCombo, "ntsc")));
            Assert.That(ntsc.IsVisible, Is.True);
            Assert.That(note.IsVisible, Is.False);
            Assert.That(window.IsDisplayBlank, Is.False);
            Assert.That(window.FocusManager?.GetFocusedElement(), Is.SameAs(window));
        });

        window.Close();
    }

    /// <summary>
    /// Changing NtscDecoderCombo between Filtered and 4-dot updates the decoder and presented frame without throwing.
    /// </summary>
    [AvaloniaTest]
    public void NtscDecoderCombo_SelectionChanges_SwitchDecodersWithoutThrowing()
    {
        using Pocket2eVideoMachine fixture = Pocket2eVideoMachine.Create();
        IMachine machine = fixture.Machine;
        Pocket2eVideoMachine.PowerOn(machine);
        EnableHiRes(machine);
        FillHiRes(machine, HiResFill);

        var window = ShowWindowWithPanel(machine);
        ComboBox decoderCombo = window.FindControl<ComboBox>("NtscDecoderCombo")!;
        RecordingPresenter recorder = RecordingPresenter.Install(window);

        Assert.That(window.NtscDecoder, Is.EqualTo(NtscDecoder.FilteredYiq));
        Assert.That(decoderCombo.SelectedIndex, Is.EqualTo(0));
        uint[] filteredPixels = PresentAndCapture(window, recorder);

        Assert.DoesNotThrow(() => decoderCombo.SelectedIndex = 1);
        Dispatcher.UIThread.RunJobs();
        Assert.Multiple(() =>
        {
            Assert.That(window.NtscDecoder, Is.EqualTo(NtscDecoder.FourDotWindow));
            Assert.That(decoderCombo.SelectedIndex, Is.EqualTo(1));
            Assert.That(window.IsDisplayBlank, Is.False);
            Assert.That(window.LastPresentedSequence, Is.GreaterThan(0UL));
            Assert.That(recorder.LastPixels, Is.Not.EqualTo(filteredPixels));
            Assert.That(window.FocusManager?.GetFocusedElement(), Is.SameAs(window));
        });

        uint[] fourDotPixels = recorder.LastPixels;
        Assert.DoesNotThrow(() => decoderCombo.SelectedIndex = 0);
        Dispatcher.UIThread.RunJobs();
        Assert.Multiple(() =>
        {
            Assert.That(window.NtscDecoder, Is.EqualTo(NtscDecoder.FilteredYiq));
            Assert.That(decoderCombo.SelectedIndex, Is.EqualTo(0));
            Assert.That(window.IsDisplayBlank, Is.False);
            Assert.That(recorder.LastPixels, Is.Not.EqualTo(fourDotPixels));
            Assert.That(window.FocusManager?.GetFocusedElement(), Is.SameAs(window));
        });

        window.Close();
    }

    /// <summary>
    /// Toggling the NTSC checkboxes through the UI updates options and the presented frame without throwing.
    /// </summary>
    [AvaloniaTest]
    public void NtscCheckBoxes_Toggle_UpdatesOptionsWithoutThrowing()
    {
        using Pocket2eVideoMachine fixture = Pocket2eVideoMachine.Create();
        IMachine machine = fixture.Machine;
        Pocket2eVideoMachine.PowerOn(machine);
        FillMixedLoRes(machine);

        var window = ShowWindowWithPanel(machine);
        CheckBox crispText = window.FindControl<CheckBox>("CrispTextCheckBox")!;
        CheckBox crispLoRes = window.FindControl<CheckBox>("CrispLoResCheckBox")!;
        RecordingPresenter recorder = RecordingPresenter.Install(window);

        uint[] bothOn = PresentAndCapture(window, recorder);
        crispText.IsChecked = false;
        Dispatcher.UIThread.RunJobs();
        Assert.Multiple(() =>
        {
            Assert.That(window.NtscMonochromeTextLines, Is.False);
            Assert.That(crispText.IsChecked, Is.False);
            Assert.That(recorder.LastPixels, Is.Not.EqualTo(bothOn));
            Assert.That(window.FocusManager?.GetFocusedElement(), Is.SameAs(window));
        });

        uint[] textOff = recorder.LastPixels;
        crispLoRes.IsChecked = false;
        Dispatcher.UIThread.RunJobs();
        Assert.Multiple(() =>
        {
            Assert.That(window.NtscCrispLoRes, Is.False);
            Assert.That(crispLoRes.IsChecked, Is.False);
            Assert.That(recorder.LastPixels, Is.Not.EqualTo(textOff));
            Assert.That(window.FocusManager?.GetFocusedElement(), Is.SameAs(window));
        });

        window.Close();
    }

    /// <summary>
    /// Changing MonochromeModeCombo and the crisp-text checkbox updates options and the presented frame without throwing.
    /// </summary>
    [AvaloniaTest]
    public void MonochromeControls_SwitchModeAndTextWithoutThrowing()
    {
        using Pocket2eVideoMachine fixture = Pocket2eVideoMachine.Create();
        IMachine machine = fixture.Machine;
        Pocket2eVideoMachine.PowerOn(machine);
        EnableHiRes(machine);
        FillHiRes(machine, HiResFill);

        var window = ShowWindowWithPanel(machine);
        ComboBox monitorCombo = window.FindControl<ComboBox>("MonitorCombo")!;
        ComboBox modeCombo = window.FindControl<ComboBox>("MonochromeModeCombo")!;
        CheckBox crispText = window.FindControl<CheckBox>("MonochromeCrispTextCheckBox")!;
        RecordingPresenter recorder = RecordingPresenter.Install(window);

        SelectComboByTag(monitorCombo, "greyscale");
        window.FindControl<Expander>("MonochromeOptionsExpander")!.IsExpanded = true;
        Dispatcher.UIThread.RunJobs();
        Assert.That(window.MonochromeMode, Is.EqualTo(MonochromeMode.RawDots));
        Assert.That(modeCombo.SelectedIndex, Is.EqualTo(0));
        Assert.That(crispText.IsEnabled, Is.False);
        uint[] rawPixels = PresentAndCapture(window, recorder);

        Assert.DoesNotThrow(() => modeCombo.SelectedIndex = 1);
        Dispatcher.UIThread.RunJobs();
        Assert.Multiple(() =>
        {
            Assert.That(window.MonochromeMode, Is.EqualTo(MonochromeMode.Shaded));
            Assert.That(modeCombo.SelectedIndex, Is.EqualTo(1));
            Assert.That(crispText.IsEnabled, Is.True);
            Assert.That(window.IsDisplayBlank, Is.False);
            Assert.That(recorder.LastPixels, Is.Not.EqualTo(rawPixels));
            Assert.That(window.FocusManager?.GetFocusedElement(), Is.SameAs(window));
        });

        uint[] shadedPixels = recorder.LastPixels;
        FillMixedHiRes(machine);
        window.ForceRedraw();
        Dispatcher.UIThread.RunJobs();
        uint[] mixedCrisp = recorder.LastPixels;
        crispText.IsChecked = false;
        Dispatcher.UIThread.RunJobs();
        Assert.Multiple(() =>
        {
            Assert.That(window.MonochromeTextLines, Is.False);
            Assert.That(crispText.IsChecked, Is.False);
            Assert.That(recorder.LastPixels, Is.Not.EqualTo(mixedCrisp));
            Assert.That(window.FocusManager?.GetFocusedElement(), Is.SameAs(window));
        });

        Assert.DoesNotThrow(() => modeCombo.SelectedIndex = 0);
        Dispatcher.UIThread.RunJobs();
        Assert.Multiple(() =>
        {
            Assert.That(window.MonochromeMode, Is.EqualTo(MonochromeMode.RawDots));
            Assert.That(crispText.IsEnabled, Is.False);
            Assert.That(recorder.LastPixels, Is.Not.EqualTo(shadedPixels));
            Assert.That(window.FocusManager?.GetFocusedElement(), Is.SameAs(window));
        });

        window.Close();
    }

    /// <summary>
    /// Programmatic monitor, decoder, and NTSC option changes keep the ComboBox selection and checkbox state in sync.
    /// </summary>
    [AvaloniaTest]
    public void ProgrammaticChanges_KeepPanelControlsInSync()
    {
        using Pocket2eVideoMachine fixture = Pocket2eVideoMachine.Create();
        IMachine machine = fixture.Machine;
        Pocket2eVideoMachine.PowerOn(machine);
        FillMixedLoRes(machine);

        var window = ShowWindowWithPanel(machine);
        ComboBox monitorCombo = window.FindControl<ComboBox>("MonitorCombo")!;
        ComboBox decoderCombo = window.FindControl<ComboBox>("NtscDecoderCombo")!;
        CheckBox crispText = window.FindControl<CheckBox>("CrispTextCheckBox")!;
        CheckBox crispLoRes = window.FindControl<CheckBox>("CrispLoResCheckBox")!;
        Expander ntsc = window.FindControl<Expander>("NtscOptionsExpander")!;
        ComboBoxItem[] originalMonitorItems = [.. monitorCombo.Items.Cast<ComboBoxItem>()];

        window.SelectMonitor("greenscale");
        window.SetNtscDecoder(NtscDecoder.FourDotWindow);
        window.SetNtscMonochromeTextLines(false);
        window.SetNtscCrispLoRes(false);
        window.SetMonochromeMode(MonochromeMode.Shaded);
        window.SetMonochromeTextLines(false);
        Dispatcher.UIThread.RunJobs();

        Assert.Multiple(() =>
        {
            Assert.That(window.SelectedMonitorId, Is.EqualTo("greenscale"));
            Assert.That(monitorCombo.SelectedIndex, Is.EqualTo(IndexOfTag(monitorCombo, "greenscale")));
            Assert.That(monitorCombo.Items.Count, Is.EqualTo(originalMonitorItems.Length));
            for (int index = 0; index < originalMonitorItems.Length; index++)
            {
                Assert.That(monitorCombo.Items[index], Is.SameAs(originalMonitorItems[index]));
            }

            Assert.That(ntsc.IsVisible, Is.False);
            Assert.That(window.FindControl<Expander>("MonochromeOptionsExpander")!.IsVisible, Is.True);
            Assert.That(window.NtscDecoder, Is.EqualTo(NtscDecoder.FourDotWindow));
            Assert.That(decoderCombo.SelectedIndex, Is.EqualTo(1));
            Assert.That(window.NtscMonochromeTextLines, Is.False);
            Assert.That(crispText.IsChecked, Is.False);
            Assert.That(window.NtscCrispLoRes, Is.False);
            Assert.That(crispLoRes.IsChecked, Is.False);
            Assert.That(window.MonochromeMode, Is.EqualTo(MonochromeMode.Shaded));
            Assert.That(window.FindControl<ComboBox>("MonochromeModeCombo")!.SelectedIndex, Is.EqualTo(1));
            Assert.That(window.MonochromeTextLines, Is.False);
            Assert.That(window.FindControl<CheckBox>("MonochromeCrispTextCheckBox")!.IsChecked, Is.False);
            Assert.That(window.FindControl<CheckBox>("MonochromeCrispTextCheckBox")!.IsEnabled, Is.True);
            Assert.That(window.FocusManager?.GetFocusedElement(), Is.SameAs(window));
        });

        window.SelectMonitor("ntsc");
        Dispatcher.UIThread.RunJobs();
        Assert.Multiple(() =>
        {
            Assert.That(monitorCombo.SelectedIndex, Is.EqualTo(IndexOfTag(monitorCombo, "ntsc")));
            Assert.That(ntsc.IsVisible, Is.True);
            Assert.That(decoderCombo.SelectedIndex, Is.EqualTo(1));
            Assert.That(crispText.IsChecked, Is.False);
            Assert.That(crispLoRes.IsChecked, Is.False);
        });

        window.Close();
    }

    private static VideoWindow ShowWindowWithPanel(IMachine machine)
    {
        var window = new VideoWindow();
        window.AttachMachine(machine);
        ShowAndOpenPanel(window);
        return window;
    }

    private static void ShowAndOpenPanel(VideoWindow window)
    {
        window.Show();
        window.Focus();
        window.SetDisplayOptionsOpen(true);
        window.FindControl<Expander>("NtscOptionsExpander")!.IsExpanded = true;
        Dispatcher.UIThread.RunJobs();
    }

    private static void SelectComboByTag(ComboBox combo, string tag)
    {
        int index = IndexOfTag(combo, tag);
        Assert.That(index, Is.GreaterThanOrEqualTo(0), $"ComboBox is missing tag '{tag}'.");
        Assert.DoesNotThrow(() => combo.SelectedIndex = index);
        Dispatcher.UIThread.RunJobs();
    }

    private static int IndexOfTag(ComboBox combo, string? tag)
    {
        for (int index = 0; index < combo.Items.Count; index++)
        {
            if (combo.Items[index] is ComboBoxItem { Tag: string itemTag }
                && string.Equals(itemTag, tag, StringComparison.Ordinal))
            {
                return index;
            }
        }

        return -1;
    }

    private static uint[] PresentAndCapture(VideoWindow window, RecordingPresenter recorder)
    {
        window.ForceRedraw();
        Dispatcher.UIThread.RunJobs();
        Assert.That(recorder.LastPixels, Is.Not.Empty);
        return recorder.LastPixels;
    }

    private static void AssertMonitorSwitch(
        VideoWindow window,
        ComboBox monitorCombo,
        Expander ntsc,
        Expander monochrome,
        TextBlock note,
        RecordingPresenter recorder,
        string monitorId,
        bool ntscSelected,
        uint[] previousPixels)
    {
        bool monochromeSelected = monitorId is "greyscale" or "greenscale" or "amberscale";
        Assert.Multiple(() =>
        {
            Assert.That(window.SelectedMonitorId, Is.EqualTo(monitorId));
            Assert.That(monitorCombo.SelectedIndex, Is.EqualTo(IndexOfTag(monitorCombo, monitorId)));
            Assert.That(window.MonitorDropdownIds, Is.EqualTo(new[] { "greyscale", "greenscale", "amberscale", "ntsc" }));
            Assert.That(ntsc.IsVisible, Is.EqualTo(ntscSelected));
            Assert.That(monochrome.IsVisible, Is.EqualTo(monochromeSelected));
            Assert.That(note.IsVisible, Is.False);
            Assert.That(window.LastPresentedSequence, Is.GreaterThan(0UL));
            Assert.That(window.IsDisplayBlank, Is.False);
            Assert.That(recorder.LastPixels, Is.Not.EqualTo(previousPixels));
            Assert.That(window.FocusManager?.GetFocusedElement(), Is.SameAs(window));
        });
    }

    private static void EnableHiRes(IMachine machine)
    {
        WriteIo(machine, GraphicsSwitch);
        WriteIo(machine, HiResSwitch);
        WriteIo(machine, FullScreenSwitch);
        machine.GetComponents<IVideoOutput>().Single().RequestFrame();
    }

    private static void FillMixedHiRes(IMachine machine)
    {
        WriteIo(machine, MixedSwitch);
        machine.GetComponents<IVideoOutput>().Single().RequestFrame();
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

    private static void FillHiRes(IMachine machine, byte value)
    {
        for (int offset = 0; offset < HiResPageBytes; offset++)
        {
            Write(machine, (ushort)(HiResPage1 + offset), value);
        }
    }

    private static void FillTextPage(IMachine machine, byte value)
    {
        for (ushort address = TextPage1; address <= TextPage1Last; address++)
        {
            Write(machine, address, value);
        }

        machine.GetComponents<IVideoOutput>().Single().RequestFrame();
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

    /// <summary>
    /// Wraps the window's presenter and records the pixels of every frame the window presents.
    /// </summary>
    private sealed class RecordingPresenter : IWriteableBitmapPresenter
    {
        private readonly IWriteableBitmapPresenter inner;

        private RecordingPresenter(IWriteableBitmapPresenter inner)
        {
            this.inner = inner;
        }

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
        }
    }

    private sealed class NamedCompositeOutput : IVideoSignalSource<ICompositeSignal>
    {
        private readonly IVideoSignalSource<ICompositeSignal> inner;
        private readonly string name;

        public NamedCompositeOutput(IVideoOutput inner, string name)
        {
            this.inner = (IVideoSignalSource<ICompositeSignal>)inner;
            this.name = name;
        }

        public event Action<ulong>? FrameReady
        {
            add => inner.FrameReady += value;
            remove => inner.FrameReady -= value;
        }

        public string Name => name;

        public Type SignalType => inner.SignalType;

        public ulong LatestSequence => inner.LatestSequence;

        public void RequestFrame() => inner.RequestFrame();

        public VideoPipelineStats GetStats() => inner.GetStats();

        public TResult Accept<TResult>(IVideoOutputVisitor<TResult> visitor) => visitor.Visit(this);

        public bool TryAcquireLatestSignal(out SignalLease<ICompositeSignal> signal) =>
            inner.TryAcquireLatestSignal(out signal);

        public bool TryAcquireLatestFrame(IFrameProvider<ICompositeSignal> provider, out VideoFrame frame) =>
            inner.TryAcquireLatestFrame(provider, out frame);

        public void Dispose()
        {
        }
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