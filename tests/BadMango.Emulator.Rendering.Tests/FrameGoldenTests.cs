// <copyright file="FrameGoldenTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering.Tests;

using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// Pins every step-5b signal golden through the phosphor providers,
/// <see cref="NtscFrameProvider"/>, and <see cref="NtscDecoder.FilteredYiq"/>,
/// and the hand-built RGB signals through <see cref="RgbFrameProvider"/>, to checked-in PNGs.
/// </summary>
[TestFixture]
public sealed class FrameGoldenTests
{
    /// <summary>
    /// Rewrites the frame goldens when <see cref="FrameGoldenHelper.UpdateGoldenEnvironmentVariable"/> is 1.
    /// </summary>
    [OneTimeSetUp]
    public static void WriteGoldensWhenRequested()
    {
        if (!FrameGoldenHelper.UpdateRequested)
        {
            return;
        }

        FrameGoldenHelper.WriteAll();
    }

    /// <summary>
    /// Gets every signal golden through every phosphor provider.
    /// </summary>
    /// <returns>One case per signal file and provider.</returns>
    public static IEnumerable<TestCaseData> CompositeCells()
    {
        foreach (string path in FrameGoldenHelper.ListSignalGoldenPaths())
        {
            string stem = FrameGoldenHelper.SignalStem(path);
            foreach ((string _, IFrameProvider<ICompositeSignal> provider) in FrameGoldenHelper.Phosphors)
            {
                yield return new TestCaseData(path, provider.Id).SetName($"{stem}_{provider.Id}");
            }
        }
    }

    /// <summary>
    /// Gets every signal golden through <see cref="NtscFrameProvider"/>.
    /// </summary>
    /// <returns>One case per signal file.</returns>
    public static IEnumerable<TestCaseData> NtscCells()
    {
        foreach (string path in FrameGoldenHelper.ListSignalGoldenPaths())
        {
            yield return new TestCaseData(path).SetName($"{FrameGoldenHelper.SignalStem(path)}_ntsc");
        }
    }

    /// <summary>
    /// Gets every signal golden through <see cref="NtscDecoder.FilteredYiq"/>.
    /// </summary>
    /// <returns>One case per signal file.</returns>
    public static IEnumerable<TestCaseData> NtscYiqCells()
    {
        foreach (string path in FrameGoldenHelper.ListSignalGoldenPaths())
        {
            yield return new TestCaseData(path).SetName($"{FrameGoldenHelper.SignalStem(path)}_ntsc_yiq");
        }
    }

    /// <summary>
    /// Gets every mixed-mode signal golden through four-dot NTSC with crisp text lines.
    /// </summary>
    /// <returns>One case per mixed-mode signal file.</returns>
    public static IEnumerable<TestCaseData> NtscMonoTextCells()
    {
        foreach (string path in MixedSignalPaths())
        {
            yield return new TestCaseData(path).SetName($"{FrameGoldenHelper.SignalStem(path)}_ntsc_monotext");
        }
    }

    /// <summary>
    /// Gets every mixed-mode signal golden through filtered YIQ with crisp text lines.
    /// </summary>
    /// <returns>One case per mixed-mode signal file.</returns>
    public static IEnumerable<TestCaseData> NtscYiqMonoTextCells()
    {
        foreach (string path in MixedSignalPaths())
        {
            yield return new TestCaseData(path).SetName($"{FrameGoldenHelper.SignalStem(path)}_ntsc_yiq_monotext");
        }
    }

    /// <summary>
    /// Gets every signal golden through the default NTSC options.
    /// </summary>
    /// <returns>One case per signal file.</returns>
    public static IEnumerable<TestCaseData> NtscDefaultCells()
    {
        foreach (string path in FrameGoldenHelper.ListSignalGoldenPaths())
        {
            yield return new TestCaseData(path).SetName($"{FrameGoldenHelper.SignalStem(path)}_ntsc_default");
        }
    }

    /// <summary>
    /// Gets every signal golden through four-dot NTSC with crisp lo-res.
    /// </summary>
    /// <returns>One case per signal file.</returns>
    public static IEnumerable<TestCaseData> NtscCrispLoResCells()
    {
        foreach (string path in FrameGoldenHelper.ListSignalGoldenPaths())
        {
            yield return new TestCaseData(path).SetName($"{FrameGoldenHelper.SignalStem(path)}_ntsc_crisp_lores");
        }
    }

    /// <summary>
    /// Gets every signal golden through filtered YIQ with crisp lo-res.
    /// </summary>
    /// <returns>One case per signal file.</returns>
    public static IEnumerable<TestCaseData> NtscYiqCrispLoResCells()
    {
        foreach (string path in FrameGoldenHelper.ListSignalGoldenPaths())
        {
            yield return new TestCaseData(path).SetName($"{FrameGoldenHelper.SignalStem(path)}_ntsc_yiq_crisp_lores");
        }
    }

    /// <summary>
    /// Gets the hand-built RGB samples.
    /// </summary>
    /// <returns>One case per sample.</returns>
    public static IEnumerable<TestCaseData> RgbCells()
    {
        foreach ((string name, HandBuiltRgbSignal _) in HandBuiltRgbSignal.Samples())
        {
            yield return new TestCaseData(name).SetName($"rgb_{name}");
        }
    }

    /// <summary>
    /// Gets the shaded monochrome golden cells.
    /// </summary>
    /// <returns>One case per shaded stem, phosphor, and crisp-text setting that has a golden.</returns>
    public static IEnumerable<TestCaseData> ShadedCells()
    {
        foreach (string stem in FrameGoldenHelper.ShadedGoldenStems())
        {
            foreach (string providerId in new[] { "greyscale", "greenscale", "amberscale" })
            {
                yield return new TestCaseData(stem, providerId, true)
                    .SetName($"{stem}_{FrameGoldenHelper.ShadedFileId(providerId, crispText: true)}");
                if (stem.Contains("Mixed", StringComparison.Ordinal))
                {
                    yield return new TestCaseData(stem, providerId, false)
                        .SetName($"{stem}_{FrameGoldenHelper.ShadedFileId(providerId, crispText: false)}");
                }
            }
        }
    }

    /// <summary>
    /// The checked-in signal files are the step-5b matrix and nothing else.
    /// </summary>
    [Test]
    public void SignalGoldenFiles_MatchTheStep5Matrix()
    {
        var expected = new HashSet<string>(StringComparer.Ordinal);
        foreach ((VideoMode mode, bool isPage2, bool useAltCharSet, bool flashOn) in FrameGoldenHelper.EnumerateCells())
        {
            string page = isPage2 ? "p2" : "p1";
            string alt = useAltCharSet ? "altchar1" : "altchar0";
            string flash = flashOn ? "flash1" : "flash0";
            expected.Add($"{mode}_{page}_{alt}_{flash}.signal.gz");
        }

        var actual = new List<string>();
        foreach (string path in FrameGoldenHelper.ListSignalGoldenPaths())
        {
            actual.Add(Path.GetFileName(path) ?? string.Empty);
        }

        Assert.That(actual, Is.EquivalentTo(expected));
    }

    /// <summary>
    /// Verifies one phosphor frame matches its PNG golden.
    /// </summary>
    /// <param name="signalPath">The step-5b signal golden.</param>
    /// <param name="providerId">The phosphor provider id.</param>
    [TestCaseSource(nameof(CompositeCells))]
    public void PhosphorFrame_MatchesStoredPng(string signalPath, string providerId)
    {
        GoldenCompositeSignal signal = FrameGoldenHelper.LoadSignal(signalPath);
        IFrameProvider<ICompositeSignal> provider = FrameGoldenHelper.Phosphors.First(pair => pair.Provider.Id == providerId).Provider;
        VideoFrameGeometry geometry = provider.GetOutputGeometry(signal);
        var pixels = new uint[geometry.Stride * geometry.Height];
        provider.Provide(signal, pixels);
        string fileName = FrameGoldenHelper.FrameFileName(FrameGoldenHelper.SignalStem(signalPath), provider.Id);
        AssertStoredPng(pixels, geometry, fileName);
    }

    /// <summary>
    /// Verifies one NTSC frame matches its PNG golden. The golden is pinned to the exact options.
    /// </summary>
    /// <param name="signalPath">The step-5b signal golden.</param>
    [TestCaseSource(nameof(NtscCells))]
    public void NtscFrame_MatchesStoredPng(string signalPath)
    {
        GoldenCompositeSignal signal = FrameGoldenHelper.LoadSignal(signalPath);
        NtscFrameProvider provider = FrameGoldenHelper.Ntsc;
        Assert.That(provider.Options, Is.EqualTo(FrameGoldenHelper.FourDotPlain));
        VideoFrameGeometry geometry = provider.GetOutputGeometry(signal);
        var pixels = new uint[geometry.Stride * geometry.Height];
        provider.Provide(signal, pixels);
        string fileName = FrameGoldenHelper.FrameFileName(FrameGoldenHelper.SignalStem(signalPath), provider.Id);
        AssertStoredPng(pixels, geometry, fileName);
    }

    /// <summary>
    /// Verifies one filtered-YIQ NTSC frame matches its PNG golden.
    /// </summary>
    /// <param name="signalPath">The step-5b signal golden.</param>
    [TestCaseSource(nameof(NtscYiqCells))]
    public void NtscYiqFrame_MatchesStoredPng(string signalPath)
    {
        GoldenCompositeSignal signal = FrameGoldenHelper.LoadSignal(signalPath);
        NtscFrameProvider provider = FrameGoldenHelper.NtscYiq;
        Assert.That(provider.Options, Is.EqualTo(FrameGoldenHelper.FilteredPlain));
        VideoFrameGeometry geometry = provider.GetOutputGeometry(signal);
        var pixels = new uint[geometry.Stride * geometry.Height];
        provider.Provide(signal, pixels);
        string fileName = FrameGoldenHelper.FrameFileName(
            FrameGoldenHelper.SignalStem(signalPath),
            FrameGoldenHelper.NtscYiqFileId);
        AssertStoredPng(pixels, geometry, fileName);
    }

    /// <summary>
    /// Verifies one four-dot frame with crisp text lines matches its PNG golden.
    /// </summary>
    /// <param name="signalPath">The step-5b mixed-mode signal golden.</param>
    [TestCaseSource(nameof(NtscMonoTextCells))]
    public void NtscMonoTextFrame_MatchesStoredPng(string signalPath)
    {
        AssertNtscOptionsFrame(
            signalPath,
            FrameGoldenHelper.NtscMonoText,
            FrameGoldenHelper.FourDotMonoText,
            FrameGoldenHelper.NtscMonoTextFileId);
    }

    /// <summary>
    /// Verifies one filtered-YIQ frame with crisp text lines matches its PNG golden.
    /// </summary>
    /// <param name="signalPath">The step-5b mixed-mode signal golden.</param>
    [TestCaseSource(nameof(NtscYiqMonoTextCells))]
    public void NtscYiqMonoTextFrame_MatchesStoredPng(string signalPath)
    {
        AssertNtscOptionsFrame(
            signalPath,
            FrameGoldenHelper.NtscYiqMonoText,
            FrameGoldenHelper.FilteredMonoText,
            FrameGoldenHelper.NtscYiqMonoTextFileId);
    }

    /// <summary>
    /// Verifies one default-option NTSC frame matches its PNG golden.
    /// </summary>
    /// <param name="signalPath">The step-5b signal golden.</param>
    [TestCaseSource(nameof(NtscDefaultCells))]
    public void NtscDefaultFrame_MatchesStoredPng(string signalPath)
    {
        AssertNtscOptionsFrame(
            signalPath,
            FrameGoldenHelper.NtscDefault,
            new NtscOptions(),
            FrameGoldenHelper.NtscDefaultFileId);
    }

    /// <summary>
    /// Verifies one four-dot frame with crisp lo-res matches its PNG golden.
    /// </summary>
    /// <param name="signalPath">The step-5b signal golden.</param>
    [TestCaseSource(nameof(NtscCrispLoResCells))]
    public void NtscCrispLoResFrame_MatchesStoredPng(string signalPath)
    {
        AssertNtscOptionsFrame(
            signalPath,
            FrameGoldenHelper.NtscCrispLoRes,
            FrameGoldenHelper.FourDotCrispLoRes,
            FrameGoldenHelper.NtscCrispLoResFileId);
    }

    /// <summary>
    /// Verifies one filtered-YIQ frame with crisp lo-res matches its PNG golden.
    /// </summary>
    /// <param name="signalPath">The step-5b signal golden.</param>
    [TestCaseSource(nameof(NtscYiqCrispLoResCells))]
    public void NtscYiqCrispLoResFrame_MatchesStoredPng(string signalPath)
    {
        AssertNtscOptionsFrame(
            signalPath,
            FrameGoldenHelper.NtscYiqCrispLoRes,
            FrameGoldenHelper.FilteredCrispLoRes,
            FrameGoldenHelper.NtscYiqCrispLoResFileId);
    }

    /// <summary>
    /// Verifies one shaded monochrome frame matches its PNG golden.
    /// </summary>
    /// <param name="stem">The signal golden stem.</param>
    /// <param name="providerId">The greyscale-family provider id.</param>
    /// <param name="crispText">Whether mixed-mode text is crisp.</param>
    [TestCaseSource(nameof(ShadedCells))]
    public void ShadedFrame_MatchesStoredPng(string stem, string providerId, bool crispText)
    {
        string path = FrameGoldenHelper.ListSignalGoldenPaths()
            .Single(candidate => FrameGoldenHelper.SignalStem(candidate) == stem);
        GoldenCompositeSignal signal = FrameGoldenHelper.LoadSignal(path);
        MonochromeOptions options = crispText ? FrameGoldenHelper.ShadedCrisp : FrameGoldenHelper.ShadedDots;
        IFrameProvider<ICompositeSignal> provider = FrameGoldenHelper.ShadedProvider(providerId, options);
        Assert.That(provider.Options, Is.EqualTo(options));
        VideoFrameGeometry geometry = provider.GetOutputGeometry(signal);
        var pixels = new uint[geometry.Stride * geometry.Height];
        provider.Provide(signal, pixels);
        string fileName = FrameGoldenHelper.FrameFileName(stem, FrameGoldenHelper.ShadedFileId(providerId, crispText));
        AssertStoredPng(pixels, geometry, fileName);
    }

    /// <summary>
    /// Verifies one RGB sample matches its PNG golden.
    /// </summary>
    /// <param name="sampleName">The hand-built sample name.</param>
    [TestCaseSource(nameof(RgbCells))]
    public void RgbFrame_MatchesStoredPng(string sampleName)
    {
        HandBuiltRgbSignal signal = HandBuiltRgbSignal.Samples().First(sample => sample.Name == sampleName).Signal;
        var provider = new RgbFrameProvider();
        VideoFrameGeometry geometry = provider.GetOutputGeometry(signal);
        var pixels = new uint[geometry.Stride * geometry.Height];
        provider.Provide(signal, pixels);
        uint[] presented = FrameGoldenHelper.PresentDefaultCrt(
            pixels,
            geometry,
            DisplayFrameHints.FromRgb(signal),
            out VideoFrameGeometry presentedGeometry);
        AssertStoredPresentedPng(presented, presentedGeometry, FrameGoldenHelper.RgbFrameFileName(sampleName));
    }

    private static IEnumerable<string> MixedSignalPaths()
    {
        foreach (string path in FrameGoldenHelper.ListSignalGoldenPaths())
        {
            FrameGoldenHelper.ParseSignalName(path, out VideoMode mode, out _, out _, out _);
            if (FrameGoldenHelper.IsMixedMode(mode))
            {
                yield return path;
            }
        }
    }

    private static void AssertNtscOptionsFrame(
        string signalPath,
        NtscFrameProvider provider,
        NtscOptions options,
        string fileId)
    {
        GoldenCompositeSignal signal = FrameGoldenHelper.LoadSignal(signalPath);
        Assert.That(provider.Options, Is.EqualTo(options));
        VideoFrameGeometry geometry = provider.GetOutputGeometry(signal);
        var pixels = new uint[geometry.Stride * geometry.Height];
        provider.Provide(signal, pixels);
        string fileName = FrameGoldenHelper.FrameFileName(FrameGoldenHelper.SignalStem(signalPath), fileId);
        AssertStoredPng(pixels, geometry, fileName);
    }

    private static void AssertStoredPng(ReadOnlySpan<uint> pixels, VideoFrameGeometry geometry, string fileName)
    {
        string path = FrameGoldenHelper.ResolveFramePath(fileName);
        if (!File.Exists(path))
        {
            Assert.Fail($"Frame golden not found: {path}. Set {FrameGoldenHelper.UpdateGoldenEnvironmentVariable}=1 to write it.");
        }

        uint[] presented = FrameGoldenHelper.PresentDefaultCrt(pixels, geometry, hints: null, out VideoFrameGeometry presentedGeometry);
        PngDecoder.DecodedPng decoded = PngDecoder.Decode(File.ReadAllBytes(path));
        Assert.Multiple(() =>
        {
            Assert.That(decoded.Width, Is.EqualTo(presentedGeometry.Width), fileName);
            Assert.That(decoded.Height, Is.EqualTo(presentedGeometry.Height), fileName);
            Assert.That(decoded.BitDepth, Is.EqualTo(8), fileName);
            Assert.That(decoded.ColorType, Is.EqualTo(6), fileName);
        });
        uint[] actual = FrameGoldenHelper.CopyActive(presented, presentedGeometry);
        FrameGoldenHelper.AssertSamePixels(actual, decoded.Pixels, presentedGeometry.Width, fileName);
    }

    private static void AssertStoredPresentedPng(ReadOnlySpan<uint> pixels, VideoFrameGeometry geometry, string fileName)
    {
        string path = FrameGoldenHelper.ResolveFramePath(fileName);
        if (!File.Exists(path))
        {
            Assert.Fail($"Frame golden not found: {path}. Set {FrameGoldenHelper.UpdateGoldenEnvironmentVariable}=1 to write it.");
        }

        PngDecoder.DecodedPng decoded = PngDecoder.Decode(File.ReadAllBytes(path));
        Assert.Multiple(() =>
        {
            Assert.That(decoded.Width, Is.EqualTo(geometry.Width), fileName);
            Assert.That(decoded.Height, Is.EqualTo(geometry.Height), fileName);
            Assert.That(decoded.BitDepth, Is.EqualTo(8), fileName);
            Assert.That(decoded.ColorType, Is.EqualTo(6), fileName);
        });
        uint[] actual = FrameGoldenHelper.CopyActive(pixels, geometry);
        FrameGoldenHelper.AssertSamePixels(actual, decoded.Pixels, geometry.Width, fileName);
    }
}