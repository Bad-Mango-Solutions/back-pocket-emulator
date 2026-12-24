// <copyright file="VideoWindowDisplaySurfaceTests.cs" company="Bad Mango Solutions">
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

/// <summary>
/// Headless window tests for Display Surface selection and dials.
/// </summary>
[TestFixture]
public sealed class VideoWindowDisplaySurfaceTests
{
    /// <summary>
    /// The default window uses the CRT surface and keeps the previous 560×384 presented size.
    /// </summary>
    [AvaloniaTest]
    public void DefaultSurface_IsCrt_AndKeepsPresentedHeight()
    {
        using Pocket2eVideoMachine fixture = Pocket2eVideoMachine.Create();
        Pocket2eVideoMachine.PowerOn(fixture.Machine);
        fixture.Machine.GetComponents<IVideoOutput>().Single().RequestFrame();
        var window = new VideoWindow();
        window.AttachMachine(fixture.Machine);
        window.Show();
        Dispatcher.UIThread.RunJobs();

        Assert.Multiple(() =>
        {
            Assert.That(window.SurfaceKind, Is.EqualTo(DisplaySurfaceKind.Crt));
            Assert.That(window.PresentedWidth, Is.EqualTo(560));
            Assert.That(window.PresentedHeight, Is.EqualTo(384));
            Assert.That(window.IsDisplayBlank, Is.False);
            Assert.That(window.FindControl<ComboBox>("SurfaceCombo"), Is.Not.Null);
            Assert.That(window.FindControl<CheckBox>("ScanlineGapsCheckBox"), Is.Not.Null);
            Assert.That(window.FindControl<Slider>("BrightnessSlider"), Is.Not.Null);
        });

        window.Close();
    }

    /// <summary>
    /// Switching to LCD/LED presents the true-resolution frame and keeps the picture area.
    /// </summary>
    [AvaloniaTest]
    public void LcdSurface_PresentsTrueResolution_WithoutChangingPictureSize()
    {
        using Pocket2eVideoMachine fixture = Pocket2eVideoMachine.Create();
        Pocket2eVideoMachine.PowerOn(fixture.Machine);
        fixture.Machine.GetComponents<IVideoOutput>().Single().RequestFrame();
        var window = new VideoWindow();
        window.AttachMachine(fixture.Machine);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        double pictureHeight = window.PictureHeight;

        window.SetSurfaceKind(DisplaySurfaceKind.LcdLed);
        window.ForceRedraw();
        Dispatcher.UIThread.RunJobs();

        Image? image = window.FindControl<Image>("VideoImage");
        Assert.Multiple(() =>
        {
            Assert.That(window.SurfaceKind, Is.EqualTo(DisplaySurfaceKind.LcdLed));
            Assert.That(window.PresentedWidth, Is.EqualTo(560));
            Assert.That(window.PresentedHeight, Is.EqualTo(192));
            Assert.That(window.PictureHeight, Is.EqualTo(pictureHeight));
            Assert.That(image, Is.Not.Null);
            Assert.That(image!.Stretch, Is.EqualTo(Avalonia.Media.Stretch.Fill));
            Assert.That(window.IsDisplayBlank, Is.False);
        });

        window.SetSurfaceKind(DisplaySurfaceKind.Crt);
        Dispatcher.UIThread.RunJobs();
        Assert.That(window.PresentedHeight, Is.EqualTo(384));
        window.Close();
    }

    /// <summary>
    /// Switching to LCD/LED and back keeps the CRT dials the user already set.
    /// </summary>
    [AvaloniaTest]
    public void SurfaceRoundTrip_PreservesCrtSettings()
    {
        var window = new VideoWindow();
        window.Show();
        Dispatcher.UIThread.RunJobs();

        window.SetSurfaceScanlineGaps(true);
        window.SetSurfacePhosphorSoftening(false);
        window.SetSurfaceBrightness(0.75f);
        window.SetSurfaceKind(DisplaySurfaceKind.LcdLed);
        window.SetSurfaceKind(DisplaySurfaceKind.Crt);
        Dispatcher.UIThread.RunJobs();

        Assert.Multiple(() =>
        {
            Assert.That(window.SurfaceKind, Is.EqualTo(DisplaySurfaceKind.Crt));
            Assert.That(window.SurfaceScanlineGaps, Is.True);
            Assert.That(window.SurfacePhosphorSoftening, Is.False);
            Assert.That(window.SurfaceBrightness, Is.EqualTo(0.75f));
        });

        window.Close();
    }

    /// <summary>
    /// Surface dials update the window state used by the next present.
    /// </summary>
    [AvaloniaTest]
    public void SurfaceDials_UpdateWindowState()
    {
        var window = new VideoWindow();
        window.Show();
        Dispatcher.UIThread.RunJobs();

        window.SetSurfaceScanlineGaps(true);
        window.SetSurfacePhosphorSoftening(false);
        window.SetSurfaceBrightness(0.75f);
        window.SetSurfaceContrast(1.25f);
        Dispatcher.UIThread.RunJobs();

        Assert.Multiple(() =>
        {
            Assert.That(window.SurfaceScanlineGaps, Is.True);
            Assert.That(window.SurfacePhosphorSoftening, Is.False);
            Assert.That(window.SurfaceBrightness, Is.EqualTo(0.75f));
            Assert.That(window.SurfaceContrast, Is.EqualTo(1.25f));
        });

        window.Close();
    }

    /// <summary>
    /// A later frame with the same picture size leaves a manual window resize in place.
    /// </summary>
    [AvaloniaTest]
    public void Present_DoesNotResetManualWindowSize()
    {
        using Pocket2eVideoMachine fixture = Pocket2eVideoMachine.Create();
        Pocket2eVideoMachine.PowerOn(fixture.Machine);
        fixture.Machine.GetComponents<IVideoOutput>().Single().RequestFrame();
        var window = new VideoWindow();
        window.AttachMachine(fixture.Machine);
        window.Show();
        Dispatcher.UIThread.RunJobs();

        window.Width += 40;
        double resizedWidth = window.Width;
        window.ForceRedraw();
        Dispatcher.UIThread.RunJobs();

        Assert.That(window.Width, Is.EqualTo(resizedWidth));
        window.Close();
    }
}