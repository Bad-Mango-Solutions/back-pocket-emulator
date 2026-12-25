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
        window.SetSurfaceBrightnessPercent(38);
        window.SetSurfaceSharpnessPercent(70);
        window.SetSurfaceTintPercent(-12);
        window.SetSurfaceKind(DisplaySurfaceKind.LcdLed);
        window.SetSurfaceKind(DisplaySurfaceKind.Crt);
        Dispatcher.UIThread.RunJobs();

        Assert.Multiple(() =>
        {
            Assert.That(window.SurfaceKind, Is.EqualTo(DisplaySurfaceKind.Crt));
            Assert.That(window.SurfaceScanlineGaps, Is.True);
            Assert.That(window.SurfacePhosphorSoftening, Is.False);
            Assert.That(window.SurfaceBrightness, Is.EqualTo(DisplaySurfaceOptions.PercentToScale(38)));
            Assert.That(window.SurfaceSharpness, Is.EqualTo(DisplaySurfaceOptions.PercentToScale(70)));
            Assert.That(window.SurfaceTint, Is.EqualTo(DisplaySurfaceOptions.SignedPercentToUnit(-12)));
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
        window.SetSurfaceBrightnessPercent(38);
        window.SetSurfaceContrastPercent(62);
        window.SetSurfaceSaturationPercent(20);
        window.SetSurfaceGammaPercent(40);
        window.SetSurfaceColorTemperaturePercent(25);
        Dispatcher.UIThread.RunJobs();

        Assert.Multiple(() =>
        {
            Assert.That(window.SurfaceScanlineGaps, Is.True);
            Assert.That(window.SurfacePhosphorSoftening, Is.False);
            Assert.That(window.SurfaceBrightness, Is.EqualTo(DisplaySurfaceOptions.PercentToScale(38)));
            Assert.That(window.SurfaceContrast, Is.EqualTo(DisplaySurfaceOptions.PercentToScale(62)));
            Assert.That(window.SurfaceSaturation, Is.EqualTo(DisplaySurfaceOptions.PercentToScale(20)));
            Assert.That(window.SurfaceGamma, Is.EqualTo(DisplaySurfaceOptions.PercentToGamma(40)));
            Assert.That(window.SurfaceColorTemperature, Is.EqualTo(DisplaySurfaceOptions.SignedPercentToUnit(25)));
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

    /// <summary>
    /// Surface picture sliders use integer monitor scales with no decimal readouts.
    /// </summary>
    [AvaloniaTest]
    public void SurfaceSliders_UseIntegerScalesWithoutDecimals()
    {
        var window = new VideoWindow();
        window.Show();
        window.SetDisplayOptionsOpen(true);
        Dispatcher.UIThread.RunJobs();

        Slider brightness = window.FindControl<Slider>("BrightnessSlider")!;
        Slider contrast = window.FindControl<Slider>("ContrastSlider")!;
        Slider sharpness = window.FindControl<Slider>("SharpnessSlider")!;
        Slider saturation = window.FindControl<Slider>("SaturationSlider")!;
        Slider tint = window.FindControl<Slider>("TintSlider")!;
        Slider gamma = window.FindControl<Slider>("GammaSlider")!;
        Slider temperature = window.FindControl<Slider>("ColorTemperatureSlider")!;
        TextBlock brightnessValue = window.FindControl<TextBlock>("BrightnessValueText")!;
        TextBlock tintValue = window.FindControl<TextBlock>("TintValueText")!;

        Assert.Multiple(() =>
        {
            Assert.That(brightness.Minimum, Is.EqualTo(0));
            Assert.That(brightness.Maximum, Is.EqualTo(100));
            Assert.That(contrast.Maximum, Is.EqualTo(100));
            Assert.That(sharpness.Value, Is.EqualTo(50));
            Assert.That(saturation.TickFrequency, Is.EqualTo(1));
            Assert.That(gamma.IsSnapToTickEnabled, Is.True);
            Assert.That(tint.Minimum, Is.EqualTo(-100));
            Assert.That(tint.Maximum, Is.EqualTo(100));
            Assert.That(temperature.Minimum, Is.EqualTo(-100));
            Assert.That(brightnessValue.Text, Is.EqualTo("50"));
            Assert.That(tintValue.Text, Is.EqualTo("0"));
            Assert.That(brightnessValue.Text, Does.Not.Contain("."));
            Assert.That(brightness.Focusable, Is.False);
            Assert.That(window.FindControl<Button>("ResetSurfaceDialsButton")!.Focusable, Is.False);
        });

        window.Close();
    }

    /// <summary>
    /// Picture sliders stay enabled on LCD/LED, keep values across surface switches, and reset to neutral.
    /// </summary>
    [AvaloniaTest]
    public void SurfaceSliders_StayEnabledOnLcd_AndResetToNeutral()
    {
        var window = new VideoWindow();
        window.Show();
        window.SetDisplayOptionsOpen(true);
        Dispatcher.UIThread.RunJobs();

        window.SetSurfaceBrightnessPercent(20);
        window.SetSurfaceSharpnessPercent(80);
        window.SetSurfaceTintPercent(15);
        window.SetSurfaceKind(DisplaySurfaceKind.LcdLed);
        Dispatcher.UIThread.RunJobs();

        Slider brightness = window.FindControl<Slider>("BrightnessSlider")!;
        Slider sharpness = window.FindControl<Slider>("SharpnessSlider")!;
        Slider tint = window.FindControl<Slider>("TintSlider")!;
        Assert.Multiple(() =>
        {
            Assert.That(brightness.IsEnabled, Is.True);
            Assert.That(sharpness.IsEnabled, Is.True);
            Assert.That(tint.IsEnabled, Is.True);
            Assert.That(brightness.Value, Is.EqualTo(20));
            Assert.That(sharpness.Value, Is.EqualTo(80));
            Assert.That(tint.Value, Is.EqualTo(15));
            Assert.That(window.FindControl<TextBlock>("BrightnessValueText")!.Text, Is.EqualTo("20"));
        });

        window.ResetSurfaceDials();
        Dispatcher.UIThread.RunJobs();
        Assert.Multiple(() =>
        {
            Assert.That(window.SurfaceBrightness, Is.EqualTo(1.0f));
            Assert.That(window.SurfaceSharpness, Is.EqualTo(1.0f));
            Assert.That(window.SurfaceTint, Is.EqualTo(0.0f));
            Assert.That(brightness.Value, Is.EqualTo(50));
            Assert.That(tint.Value, Is.EqualTo(0));
        });

        window.Close();
    }
}