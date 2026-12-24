// <copyright file="TextModeParityTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering.Tests;

using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// Text frames through the phosphor providers compared with the step-1 reference frames.
/// </summary>
/// <remarks>
/// Text40 on both pages and Text80 on page 1 match bit for bit. Text80 page 2 does not: the
/// checked-in signal has PAGE2 set and 80STORE clear, so the scanner reads text page 2, while
/// main's 80-column renderer always reads text page 1.
/// </remarks>
[TestFixture]
public sealed class TextModeParityTests
{
    /// <summary>
    /// Gets the text cells whose signal and the step-1 renderer read the same addresses.
    /// </summary>
    /// <returns>Text40 on both pages, and Text80 on page 1, for each phosphor.</returns>
    public static IEnumerable<TestCaseData> Cells()
    {
        foreach (string path in FrameGoldenHelper.ListSignalGoldenPaths())
        {
            FrameGoldenHelper.ParseSignalName(path, out VideoMode mode, out bool isPage2, out bool useAltCharSet, out bool flashOn);
            if (mode is not (VideoMode.Text40 or VideoMode.Text80) || (mode == VideoMode.Text80 && isPage2))
            {
                continue;
            }

            foreach ((string colorKey, IFrameProvider<ICompositeSignal> provider) in FrameGoldenHelper.Phosphors)
            {
                string page = isPage2 ? "p2" : "p1";
                string alt = useAltCharSet ? "altchar1" : "altchar0";
                string flash = flashOn ? "flash1" : "flash0";
                yield return new TestCaseData(path, provider.Id)
                    .SetName($"{mode}_{page}_{colorKey}_{alt}_{flash}_{provider.Id}");
            }
        }
    }

    /// <summary>
    /// Gets Text80 page 2 for each phosphor.
    /// </summary>
    /// <returns>One case per ALTCHAR, flash, and phosphor combination.</returns>
    public static IEnumerable<TestCaseData> Text80Page2Cells()
    {
        foreach (string path in FrameGoldenHelper.ListSignalGoldenPaths())
        {
            FrameGoldenHelper.ParseSignalName(path, out VideoMode mode, out bool isPage2, out bool useAltCharSet, out bool flashOn);
            if (mode != VideoMode.Text80 || !isPage2)
            {
                continue;
            }

            foreach ((string colorKey, IFrameProvider<ICompositeSignal> provider) in FrameGoldenHelper.Phosphors)
            {
                string alt = useAltCharSet ? "altchar1" : "altchar0";
                string flash = flashOn ? "flash1" : "flash0";
                yield return new TestCaseData(path, provider.Id)
                    .SetName($"Text80_p2_{colorKey}_{alt}_{flash}_{provider.Id}");
            }
        }
    }

    /// <summary>
    /// Verifies one text frame equals the step-1 gzip reference for that phosphor.
    /// </summary>
    /// <param name="signalPath">The step-5b signal golden.</param>
    /// <param name="providerId">The phosphor provider id.</param>
    [TestCaseSource(nameof(Cells))]
    public void TextFrame_MatchesStep1Reference(string signalPath, string providerId)
    {
        FrameGoldenHelper.ParseSignalName(signalPath, out VideoMode mode, out bool isPage2, out bool useAltCharSet, out bool flashOn);
        (string colorKey, IFrameProvider<ICompositeSignal> provider) = FrameGoldenHelper.Phosphors.First(pair => pair.Provider.Id == providerId);
        GoldenCompositeSignal signal = FrameGoldenHelper.LoadSignal(signalPath);
        VideoFrameGeometry geometry = provider.GetOutputGeometry(signal);
        var decoded = new uint[geometry.Stride * geometry.Height];
        provider.Provide(signal, decoded);
        uint[] actual = FrameGoldenHelper.PresentDefaultCrt(decoded, geometry, hints: null, out VideoFrameGeometry presented);
        uint[] expected = ReferenceGoldenHelper.LoadReferenceFrame(mode, isPage2, colorKey, useAltCharSet, flashOn);
        string name = $"{mode}_{(isPage2 ? "p2" : "p1")}_{colorKey}_{(useAltCharSet ? "altchar1" : "altchar0")}_{(flashOn ? "flash1" : "flash0")}_{provider.Id}";
        FrameGoldenHelper.AssertSamePixels(actual, expected, presented.Width, name);
    }

    /// <summary>
    /// Text80 page 2 follows the signal's page-2 dots, which are not main's page-1 picture.
    /// </summary>
    /// <param name="signalPath">The Text80 page 2 signal golden.</param>
    /// <param name="providerId">The phosphor provider id.</param>
    [TestCaseSource(nameof(Text80Page2Cells))]
    public void Text80Page2_FollowsSignalDots_AndDiffersFromStep1Page1Renderer(string signalPath, string providerId)
    {
        FrameGoldenHelper.ParseSignalName(signalPath, out VideoMode mode, out bool isPage2, out bool useAltCharSet, out bool flashOn);
        Assert.That(isPage2, Is.True);
        (string colorKey, IFrameProvider<ICompositeSignal> provider) = FrameGoldenHelper.Phosphors.First(pair => pair.Provider.Id == providerId);
        GoldenCompositeSignal signal = FrameGoldenHelper.LoadSignal(signalPath);
        VideoFrameGeometry geometry = provider.GetOutputGeometry(signal);
        var decoded = new uint[geometry.Stride * geometry.Height];
        provider.Provide(signal, decoded);
        uint[] actual = FrameGoldenHelper.PresentDefaultCrt(decoded, geometry, hints: null, out _);
        uint[] reference = ReferenceGoldenHelper.LoadReferenceFrame(mode, isPage2, colorKey, useAltCharSet, flashOn);
        uint phosphor = provider.Id switch
        {
            "greyscale" => GreyscaleFrameProvider.Phosphor,
            "greenscale" => GreenscaleFrameProvider.Phosphor,
            "amberscale" => AmberscaleFrameProvider.Phosphor,
            _ => throw new InvalidOperationException(provider.Id),
        };
        uint background = GreyscaleFrameProvider.Background;
        int mismatches = 0;
        for (int i = 0; i < actual.Length; i++)
        {
            uint pixel = actual[i];
            if (pixel != phosphor && pixel != background)
            {
                Assert.Fail($"{provider.Id} pixel {i} is 0x{pixel:X8}.");
            }

            if (pixel != reference[i])
            {
                mismatches++;
            }
        }

        Assert.That(mismatches, Is.GreaterThan(0), provider.Id);
    }
}