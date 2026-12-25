// <copyright file="VideoWindowCrtShaderTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.UI.Tests;

using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Threading;

using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Debug.UI.Views;
using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.Interfaces;
using BadMango.Emulator.Rendering;

/// <summary>
/// Headless window tests for CRT shader options, effects-off identity, and fallbacks.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class VideoWindowCrtShaderTests
{
    /// <summary>
    /// A new window starts with CRT shader effects off.
    /// </summary>
    [AvaloniaTest]
    public void DefaultShaderOptions_AreOff()
    {
        var window = new VideoWindow();
        window.Show();
        Dispatcher.UIThread.RunJobs();

        Assert.Multiple(() =>
        {
            Assert.That(window.ShaderOptions, Is.EqualTo(CrtShaderOptions.Off));
            Assert.That(window.ShaderOptions.IsOff, Is.True);
            Assert.That(window.IsShaderPassVisible, Is.False);
        });

        window.Close();
    }

    /// <summary>
    /// Effects-off presentation matches an independent CRT surface pass bit for bit.
    /// </summary>
    [AvaloniaTest]
    public void EffectsOff_MatchesPlainCrtSurfaceBitForBit()
    {
        using Pocket2eVideoMachine fixture = Pocket2eVideoMachine.Create();
        Pocket2eVideoMachine.PowerOn(fixture.Machine);
        IVideoOutput output = fixture.Machine.GetComponents<IVideoOutput>().Single();
        output.RequestFrame();
        fixture.Machine.Pause();
        var window = new VideoWindow();
        window.AttachMachine(fixture.Machine);
        window.Show();
        window.ForceRedraw();
        Dispatcher.UIThread.RunJobs();

        uint[] presented = window.CopyPresentedPixels();
        uint[] expected = RenderPlainCrt(output);

        Assert.That(window.IsDisplayBlank, Is.False);
        Assert.That(
            presented,
            Is.EqualTo(expected),
            $"blank={window.IsDisplayBlank} seq={window.LastPresentedSequence} monitor={window.SelectedMonitorId}");
        window.Close();
    }

    /// <summary>
    /// Switching from Classic CRT back to Off restores bit-identical CRT pixels.
    /// Headless drawing has no Skia lease, so Classic falls back to the plain surface.
    /// </summary>
    [AvaloniaTest]
    public void ClassicThenOff_RestoresPlainCrtIdentity()
    {
        using Pocket2eVideoMachine fixture = Pocket2eVideoMachine.Create();
        Pocket2eVideoMachine.PowerOn(fixture.Machine);
        IVideoOutput output = fixture.Machine.GetComponents<IVideoOutput>().Single();
        output.RequestFrame();
        fixture.Machine.Pause();
        var window = new VideoWindow();
        window.AttachMachine(fixture.Machine);
        window.Show();
        Dispatcher.UIThread.RunJobs();

        window.SetShaderOptions(CrtShaderOptions.Classic);
        Dispatcher.UIThread.RunJobs();
        window.SetShaderOptions(CrtShaderOptions.Off);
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
    /// LCD/LED presentation ignores CRT shader option changes.
    /// </summary>
    [AvaloniaTest]
    public void LcdSurface_IgnoresShaderOptions()
    {
        using Pocket2eVideoMachine fixture = Pocket2eVideoMachine.Create();
        Pocket2eVideoMachine.PowerOn(fixture.Machine);
        fixture.Machine.GetComponents<IVideoOutput>().Single().RequestFrame();
        fixture.Machine.Pause();
        var window = new VideoWindow();
        window.AttachMachine(fixture.Machine);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.SetSurfaceKind(DisplaySurfaceKind.LcdLed);
        Dispatcher.UIThread.RunJobs();
        uint[] before = window.CopyPresentedPixels();

        window.SetShaderOptions(CrtShaderOptions.Classic);
        Dispatcher.UIThread.RunJobs();
        uint[] after = window.CopyPresentedPixels();

        Assert.Multiple(() =>
        {
            Assert.That(window.SurfaceKind, Is.EqualTo(DisplaySurfaceKind.LcdLed));
            Assert.That(window.ShaderOptions, Is.EqualTo(CrtShaderOptions.Classic));
            Assert.That(window.IsShaderPassVisible, Is.False);
            Assert.That(window.PresentedHeight, Is.EqualTo(192));
            Assert.That(after.Length, Is.EqualTo(before.Length));
        });

        window.Close();
    }

    /// <summary>
    /// Headless drawing has no Skia lease, so Classic falls back to the Image path.
    /// </summary>
    [AvaloniaTest]
    public void MissingLease_FallsBackToPlainCrtSurface()
    {
        using Pocket2eVideoMachine fixture = Pocket2eVideoMachine.Create();
        Pocket2eVideoMachine.PowerOn(fixture.Machine);
        IVideoOutput output = fixture.Machine.GetComponents<IVideoOutput>().Single();
        output.RequestFrame();
        fixture.Machine.Pause();
        var window = new VideoWindow();
        window.AttachMachine(fixture.Machine);
        window.Show();
        Dispatcher.UIThread.RunJobs();

        window.SetShaderOptions(CrtShaderOptions.Classic);
        window.ForceRedraw();
        Dispatcher.UIThread.RunJobs();
        uint[] after = window.CopyPresentedPixels();
        uint[] expected = RenderPlainCrt(output);
        Image? image = window.FindControl<Image>("VideoImage");

        Assert.Multiple(() =>
        {
            Assert.That(image, Is.Not.Null);
            Assert.That(image!.IsVisible, Is.True);
            Assert.That(after, Is.EqualTo(expected));
        });

        window.Close();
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
}