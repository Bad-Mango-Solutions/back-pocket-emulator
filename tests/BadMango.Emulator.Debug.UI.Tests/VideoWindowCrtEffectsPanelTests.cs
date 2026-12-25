// <copyright file="VideoWindowCrtEffectsPanelTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.UI.Tests;

using System.Collections.Concurrent;
using System.Reflection;

using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Threading;

using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Debug.Infrastructure;
using BadMango.Emulator.Debug.Infrastructure.Commands;
using BadMango.Emulator.Debug.UI.Services;
using BadMango.Emulator.Debug.UI.Views;
using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.Interfaces;
using BadMango.Emulator.Rendering;

/// <summary>
/// Headless UI tests for the Display Options CRT effects group.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class VideoWindowCrtEffectsPanelTests
{
    /// <summary>
    /// CRT effects are visible on the CRT surface and hidden for LCD/LED.
    /// </summary>
    [AvaloniaTest]
    public void CrtEffectsGroup_IsVisibleOnlyForCrtSurface()
    {
        var window = ShowPanel();
        Expander crtEffects = window.FindControl<Expander>("CrtEffectsExpander")!;
        ComboBox preset = window.FindControl<ComboBox>("CrtPresetCombo")!;
        Slider glow = window.FindControl<Slider>("CrtGlowSlider")!;
        Slider curvature = window.FindControl<Slider>("CrtCurvatureSlider")!;
        Slider mask = window.FindControl<Slider>("CrtMaskSlider")!;
        ComboBox maskStyle = window.FindControl<ComboBox>("CrtMaskStyleCombo")!;
        TextBlock glowValue = window.FindControl<TextBlock>("CrtGlowValueText")!;

        Assert.Multiple(() =>
        {
            Assert.That(crtEffects.IsVisible, Is.True);
            Assert.That(crtEffects.Header, Is.EqualTo("CRT effects"));
            Assert.That(preset.Items.Count, Is.EqualTo(4));
            Assert.That(((ComboBoxItem)preset.Items[0]!).Content, Is.EqualTo("Off"));
            Assert.That(((ComboBoxItem)preset.Items[1]!).Content, Is.EqualTo("Subtle"));
            Assert.That(((ComboBoxItem)preset.Items[2]!).Content, Is.EqualTo("Classic CRT"));
            Assert.That(((ComboBoxItem)preset.Items[3]!).Content, Is.EqualTo("Custom"));
            Assert.That(maskStyle.Items.Count, Is.EqualTo(2));
            Assert.That(((ComboBoxItem)maskStyle.Items[0]!).Content, Is.EqualTo("Aperture grille"));
            Assert.That(((ComboBoxItem)maskStyle.Items[1]!).Content, Is.EqualTo("Shadow mask"));
            Assert.That(glow.Minimum, Is.EqualTo(0));
            Assert.That(glow.Maximum, Is.EqualTo(100));
            Assert.That(curvature.Maximum, Is.EqualTo(100));
            Assert.That(mask.Maximum, Is.EqualTo(100));
            Assert.That(glowValue.Text, Is.EqualTo("0"));
            Assert.That(preset.Focusable, Is.False);
            Assert.That(glow.Focusable, Is.False);
            Assert.That(curvature.Focusable, Is.False);
            Assert.That(mask.Focusable, Is.False);
            Assert.That(maskStyle.Focusable, Is.False);
            Assert.That(crtEffects.Focusable, Is.False);
        });

        window.SetSurfaceKind(DisplaySurfaceKind.LcdLed);
        Dispatcher.UIThread.RunJobs();
        Assert.That(crtEffects.IsVisible, Is.False);

        window.SetSurfaceKind(DisplaySurfaceKind.Crt);
        Dispatcher.UIThread.RunJobs();
        Assert.That(crtEffects.IsVisible, Is.True);
        window.Close();
    }

    /// <summary>
    /// Choosing a named preset writes that preset's integer 0..100 slider values.
    /// </summary>
    [AvaloniaTest]
    public void NamedPreset_UpdatesIntegerSlidersAndReadouts()
    {
        var window = ShowPanel();
        ComboBox preset = window.FindControl<ComboBox>("CrtPresetCombo")!;
        Slider glow = window.FindControl<Slider>("CrtGlowSlider")!;
        Slider curvature = window.FindControl<Slider>("CrtCurvatureSlider")!;
        Slider mask = window.FindControl<Slider>("CrtMaskSlider")!;
        TextBlock glowValue = window.FindControl<TextBlock>("CrtGlowValueText")!;
        TextBlock curvatureValue = window.FindControl<TextBlock>("CrtCurvatureValueText")!;
        TextBlock maskValue = window.FindControl<TextBlock>("CrtMaskValueText")!;

        preset.SelectedIndex = 1;
        Dispatcher.UIThread.RunJobs();
        Assert.Multiple(() =>
        {
            Assert.That(window.ShaderOptions, Is.EqualTo(CrtShaderOptions.Subtle));
            Assert.That(glow.Value, Is.EqualTo(20));
            Assert.That(curvature.Value, Is.EqualTo(8));
            Assert.That(mask.Value, Is.EqualTo(15));
            Assert.That(glowValue.Text, Is.EqualTo("20"));
            Assert.That(curvatureValue.Text, Is.EqualTo("8"));
            Assert.That(maskValue.Text, Is.EqualTo("15"));
            Assert.That(glowValue.Text, Does.Not.Contain("."));
        });

        preset.SelectedIndex = 2;
        Dispatcher.UIThread.RunJobs();
        Assert.Multiple(() =>
        {
            Assert.That(window.ShaderOptions, Is.EqualTo(CrtShaderOptions.Classic));
            Assert.That(glow.Value, Is.EqualTo(45));
            Assert.That(curvature.Value, Is.EqualTo(22));
            Assert.That(mask.Value, Is.EqualTo(35));
            Assert.That(glowValue.Text, Is.EqualTo("45"));
            Assert.That(window.ShaderOptions.GlowStrength, Is.EqualTo(0.45f));
        });

        preset.SelectedIndex = 0;
        Dispatcher.UIThread.RunJobs();
        Assert.Multiple(() =>
        {
            Assert.That(window.ShaderOptions, Is.EqualTo(CrtShaderOptions.Off));
            Assert.That(glow.Value, Is.EqualTo(0));
            Assert.That(glowValue.Text, Is.EqualTo("0"));
        });
        window.Close();
    }

    /// <summary>
    /// Moving a strength slider maps the integer percent onto the backend float and marks Custom.
    /// </summary>
    [AvaloniaTest]
    public void SliderChange_MapsIntegerPercentAndSwitchesToCustom()
    {
        var window = ShowPanel();
        ComboBox preset = window.FindControl<ComboBox>("CrtPresetCombo")!;
        Slider glow = window.FindControl<Slider>("CrtGlowSlider")!;
        TextBlock glowValue = window.FindControl<TextBlock>("CrtGlowValueText")!;
        ComboBox maskStyle = window.FindControl<ComboBox>("CrtMaskStyleCombo")!;

        preset.SelectedIndex = 2;
        Dispatcher.UIThread.RunJobs();
        glow.Value = 10;
        Dispatcher.UIThread.RunJobs();

        Assert.Multiple(() =>
        {
            Assert.That(window.ShaderOptions.Preset, Is.EqualTo(CrtShaderPreset.Custom));
            Assert.That(window.ShaderOptions.GlowStrength, Is.EqualTo(0.10f));
            Assert.That(window.ShaderOptions.CurvatureStrength, Is.EqualTo(0.22f));
            Assert.That(window.ShaderOptions.MaskStrength, Is.EqualTo(0.35f));
            Assert.That(glowValue.Text, Is.EqualTo("10"));
            Assert.That(preset.SelectedIndex, Is.EqualTo(3));
            Assert.That(((ComboBoxItem)preset.SelectedItem!).Content, Is.EqualTo("Custom"));
        });

        maskStyle.SelectedIndex = 1;
        Dispatcher.UIThread.RunJobs();
        Assert.Multiple(() =>
        {
            Assert.That(window.ShaderOptions.MaskStyle, Is.EqualTo(CrtMaskStyle.ShadowMask));
            Assert.That(window.ShaderOptions.Preset, Is.EqualTo(CrtShaderPreset.Custom));
        });
        window.Close();
    }

    /// <summary>
    /// Switching to LCD/LED keeps stored CRT shader options and restores them on return.
    /// </summary>
    [AvaloniaTest]
    public void SurfaceRoundTrip_PreservesCrtShaderOptions()
    {
        var window = ShowPanel();
        window.SetShaderOptions(CrtShaderOptions.Classic);
        window.SetSurfaceKind(DisplaySurfaceKind.LcdLed);
        Dispatcher.UIThread.RunJobs();
        Assert.That(window.FindControl<Expander>("CrtEffectsExpander")!.IsVisible, Is.False);
        Assert.That(window.ShaderOptions, Is.EqualTo(CrtShaderOptions.Classic));

        window.SetSurfaceKind(DisplaySurfaceKind.Crt);
        Dispatcher.UIThread.RunJobs();
        Assert.Multiple(() =>
        {
            Assert.That(window.FindControl<Expander>("CrtEffectsExpander")!.IsVisible, Is.True);
            Assert.That(window.ShaderOptions, Is.EqualTo(CrtShaderOptions.Classic));
            Assert.That(window.FindControl<Slider>("CrtGlowSlider")!.Value, Is.EqualTo(45));
            Assert.That(window.FindControl<ComboBox>("CrtPresetCombo")!.SelectedIndex, Is.EqualTo(2));
        });
        window.Close();
    }

    /// <summary>
    /// Two windows keep independent CRT shader options.
    /// </summary>
    [AvaloniaTest]
    public void TwoWindows_KeepIndependentCrtShaderOptions()
    {
        var first = ShowPanel();
        var second = ShowPanel();
        first.SetShaderPreset(CrtShaderPreset.Classic);
        Dispatcher.UIThread.RunJobs();

        Assert.Multiple(() =>
        {
            Assert.That(first.ShaderOptions, Is.EqualTo(CrtShaderOptions.Classic));
            Assert.That(second.ShaderOptions, Is.EqualTo(CrtShaderOptions.Off));
            Assert.That(first.FindControl<Slider>("CrtGlowSlider")!.Value, Is.EqualTo(45));
            Assert.That(second.FindControl<Slider>("CrtGlowSlider")!.Value, Is.EqualTo(0));
        });

        first.Close();
        second.Close();
    }

    /// <summary>
    /// Turning effects off from the panel restores bit-identical CRT pixels.
    /// </summary>
    [AvaloniaTest]
    public void PanelOff_RestoresPlainCrtIdentity()
    {
        using Pocket2eVideoMachine fixture = Pocket2eVideoMachine.Create();
        Pocket2eVideoMachine.PowerOn(fixture.Machine);
        IVideoOutput output = fixture.Machine.GetComponents<IVideoOutput>().Single();
        output.RequestFrame();
        fixture.Machine.Pause();
        var window = new VideoWindow();
        window.AttachMachine(fixture.Machine);
        window.Show();
        window.SetDisplayOptionsOpen(true);
        Dispatcher.UIThread.RunJobs();

        window.FindControl<ComboBox>("CrtPresetCombo")!.SelectedIndex = 2;
        Dispatcher.UIThread.RunJobs();
        window.FindControl<ComboBox>("CrtPresetCombo")!.SelectedIndex = 0;
        window.ForceRedraw();
        Dispatcher.UIThread.RunJobs();

        uint[] after = window.CopyPresentedPixels();
        uint[] expected = RenderPlainCrt(output);
        Assert.Multiple(() =>
        {
            Assert.That(window.ShaderOptions.IsOff, Is.True);
            Assert.That(window.IsShaderPassVisible, Is.False);
            Assert.That(after, Is.EqualTo(expected));
        });
        window.Close();
    }

    /// <summary>
    /// VideoWindowContext CRT fields apply to the window created by DebugWindowManager.
    /// </summary>
    [AvaloniaTest]
    public void VideoWindowContext_AppliesCrtShaderFields()
    {
        var windowManager = new DebugWindowManager();
        MethodInfo createVideoWindow = typeof(DebugWindowManager).GetMethod(
            "CreateVideoWindow",
            BindingFlags.NonPublic | BindingFlags.Instance)!;
        var context = new VideoWindowContext
        {
            CrtPreset = CrtShaderPreset.Classic,
            CrtGlowPercent = 45,
            CrtMaskStyle = CrtMaskStyle.ShadowMask,
        };
        var window = (VideoWindow)createVideoWindow.Invoke(windowManager, [context])!;
        Dispatcher.UIThread.RunJobs();

        Assert.Multiple(() =>
        {
            Assert.That(window.ShaderOptions.Preset, Is.EqualTo(CrtShaderPreset.Custom));
            Assert.That(window.ShaderOptions.GlowStrength, Is.EqualTo(0.45f));
            Assert.That(window.ShaderOptions.CurvatureStrength, Is.EqualTo(0.22f));
            Assert.That(window.ShaderOptions.MaskStrength, Is.EqualTo(0.35f));
            Assert.That(window.ShaderOptions.MaskStyle, Is.EqualTo(CrtMaskStyle.ShadowMask));
            Assert.That(window.FindControl<TextBlock>("CrtGlowValueText")!.Text, Is.EqualTo("45"));
        });
        window.Close();
        windowManager.Dispose();
    }

    /// <summary>
    /// Consecutive CRT commands with a closed window combine on one window.
    /// </summary>
    [AvaloniaTest]
    public void ConsecutiveCrtCommands_WithClosedWindow_ShareOneWindow()
    {
        using var windowManager = new DebugWindowManager(null, null, null, new AlreadyRunningBootstrapper());
        using Pocket2eVideoMachine fixture = Pocket2eVideoMachine.Create();
        var command = new VideoCommand(windowManager);
        var context = new DebugContext(new CommandDispatcher(), new StringWriter(), new StringWriter());
        context.AttachMachine(fixture.Machine);

        Task work = Task.Run(() =>
        {
            Assert.That(command.Execute(context, ["crt", "preset", "classic"]).Success, Is.True);
            Assert.That(command.Execute(context, ["crt", "glow", "10"]).Success, Is.True);
        });

        VideoWindow? window = null;
        for (int attempt = 0; attempt < 100; attempt++)
        {
            Dispatcher.UIThread.RunJobs();
            window = TryGetOpenVideoWindow(windowManager);
            if (work.IsCompleted
                && window is not null
                && CrtShaderOptions.StrengthToPercent(window.ShaderOptions.GlowStrength) == 10)
            {
                break;
            }

            Thread.Sleep(20);
        }

        Assert.That(work.IsCompletedSuccessfully, Is.True);

        FieldInfo openWindowsField = typeof(DebugWindowManager).GetField(
            "openWindows",
            BindingFlags.NonPublic | BindingFlags.Instance)!;
        var openWindows = (ConcurrentDictionary<string, Window>)openWindowsField.GetValue(windowManager)!;

        Assert.That(window, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(openWindows.Count, Is.EqualTo(1));
            Assert.That(windowManager.IsWindowOpen("Video"), Is.True);
            Assert.That(window!.ShaderOptions.Preset, Is.EqualTo(CrtShaderPreset.Custom));
            Assert.That(window.ShaderOptions.GlowStrength, Is.EqualTo(0.10f));
            Assert.That(window.ShaderOptions.CurvatureStrength, Is.EqualTo(0.22f));
            Assert.That(window.ShaderOptions.MaskStrength, Is.EqualTo(0.35f));
        });

        Task close = windowManager.CloseWindowAsync("Video");
        for (int attempt = 0; attempt < 50 && !close.IsCompleted; attempt++)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(20);
        }

        Assert.That(close.IsCompletedSuccessfully, Is.True);
    }

    /// <summary>
    /// A close issued after queued CRT updates leaves the video window closed.
    /// </summary>
    [AvaloniaTest]
    public void CloseAfterQueuedCrtCommands_LeavesWindowClosed()
    {
        using var windowManager = new DebugWindowManager(null, null, null, new AlreadyRunningBootstrapper());
        using Pocket2eVideoMachine fixture = Pocket2eVideoMachine.Create();
        var command = new VideoCommand(windowManager);
        var context = new DebugContext(new CommandDispatcher(), new StringWriter(), new StringWriter());
        context.AttachMachine(fixture.Machine);

        Task open = windowManager.ShowWindowAsync("Video", new VideoWindowContext { Machine = fixture.Machine });
        PumpUntil(() => open.IsCompleted && windowManager.IsWindowOpen("Video"));
        Assert.That(open.IsCompletedSuccessfully, Is.True);
        Assert.That(windowManager.IsWindowOpen("Video"), Is.True);

        Task work = Task.Run(() =>
        {
            Assert.That(command.Execute(context, ["crt", "preset", "classic"]).Success, Is.True);
            Assert.That(command.Execute(context, ["crt", "glow", "10"]).Success, Is.True);
            Assert.That(command.Execute(context, ["close"]).Success, Is.True);
        });
        PumpUntil(() => work.IsCompleted && !windowManager.IsWindowOpen("Video"));
        PumpUntil(() => true, extraAttempts: 10);

        Assert.That(work.IsCompletedSuccessfully, Is.True);
        Assert.That(windowManager.IsWindowOpen("Video"), Is.False);
        Assert.That(TryGetOpenVideoWindow(windowManager), Is.Null);
    }

    private static void PumpUntil(Func<bool> condition, int extraAttempts = 0)
    {
        for (int attempt = 0; attempt < 100; attempt++)
        {
            Dispatcher.UIThread.RunJobs();
            if (condition())
            {
                for (int extra = 0; extra < extraAttempts; extra++)
                {
                    Dispatcher.UIThread.RunJobs();
                    Thread.Sleep(20);
                }

                return;
            }

            Thread.Sleep(20);
        }
    }

    private static VideoWindow? TryGetOpenVideoWindow(DebugWindowManager windowManager)
    {
        FieldInfo openWindowsField = typeof(DebugWindowManager).GetField(
            "openWindows",
            BindingFlags.NonPublic | BindingFlags.Instance)!;
        var openWindows = (ConcurrentDictionary<string, Window>)openWindowsField.GetValue(windowManager)!;
        return openWindows.TryGetValue("Video", out Window? window) ? window as VideoWindow : null;
    }

    private static VideoWindow ShowPanel()
    {
        var window = new VideoWindow();
        window.Show();
        window.SetDisplayOptionsOpen(true);
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static uint[] RenderPlainCrt(IVideoOutput output)
    {
        var visitor = new AcquireFrameVisitor
        {
            MonitorId = "ntsc",
            NtscProvider = new NtscFrameProvider(),
        };
        Assert.That(output.Accept(visitor), Is.True);
        using VideoFrame frame = visitor.Frame;
        var geometry = new VideoFrameGeometry(frame.Info.Width, frame.Info.Height, frame.Info.Stride);
        return DisplaySurfaces.Apply(
            new CrtDisplaySurface(),
            frame.Pixels.Span,
            geometry,
            visitor.Hints,
            out _);
    }

    private sealed class AcquireFrameVisitor : IVideoOutputVisitor<bool>
    {
        public string? MonitorId { get; set; }

        public NtscFrameProvider? NtscProvider { get; set; }

        public VideoFrame Frame { get; private set; }

        public DisplayFrameHints Hints { get; private set; } = DisplayFrameHints.None;

        public bool Visit<TSignal>(IVideoSignalSource<TSignal> output)
            where TSignal : class, IVideoSignal
        {
            IFrameProvider<TSignal>? provider = FrameProviders.For<TSignal>()
                .FirstOrDefault(candidate => candidate.Id == MonitorId);
            if (provider is null || !output.TryAcquireLatestFrame(provider, out VideoFrame frame))
            {
                Frame = default;
                return false;
            }

            Frame = frame;
            Hints = DisplayFrameHints.None;
            return true;
        }
    }

    private sealed class AlreadyRunningBootstrapper : IAvaloniaBootstrapper
    {
        /// <inheritdoc />
        public bool IsRunning => true;

        /// <inheritdoc />
        public void EnsureInitialized()
        {
        }

        /// <inheritdoc />
        public void Shutdown()
        {
        }

        /// <inheritdoc />
        public void Dispose()
        {
        }
    }
}