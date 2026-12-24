// <copyright file="FrameGoldenHelper.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering.Tests;

using System.IO.Compression;
using System.Runtime.CompilerServices;

using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// Loads step-5b signal goldens and reads or writes the PNG frame goldens for this slice.
/// </summary>
public static class FrameGoldenHelper
{
    /// <summary>
    /// Environment variable that rewrites the checked-in frame goldens.
    /// </summary>
    public const string UpdateGoldenEnvironmentVariable = "BPE_UPDATE_FRAME_GOLDENS";

    /// <summary>
    /// File id for <see cref="NtscDecoder.FilteredYiq"/> frame goldens.
    /// </summary>
    public const string NtscYiqFileId = "ntsc_yiq";

    /// <summary>
    /// File id for four-dot NTSC frames that draw text lines in white.
    /// </summary>
    public const string NtscMonoTextFileId = "ntsc_monotext";

    /// <summary>
    /// File id for filtered-YIQ frames that draw text lines in white.
    /// </summary>
    public const string NtscYiqMonoTextFileId = "ntsc_yiq_monotext";

    /// <summary>
    /// File id for the default NTSC options.
    /// </summary>
    public const string NtscDefaultFileId = "ntsc_default";

    /// <summary>
    /// File id for four-dot frames with crisp lo-res.
    /// </summary>
    public const string NtscCrispLoResFileId = "ntsc_crisp_lores";

    /// <summary>
    /// File id for filtered-YIQ frames with crisp lo-res.
    /// </summary>
    public const string NtscYiqCrispLoResFileId = "ntsc_yiq_crisp_lores";

    private const string SignalSuffix = ".signal.gz";

    /// <summary>
    /// Gets a value indicating whether this run should rewrite the frame goldens.
    /// </summary>
    /// <value><see langword="true"/> when <see cref="UpdateGoldenEnvironmentVariable"/> is <c>1</c>.</value>
    public static bool UpdateRequested =>
        string.Equals(Environment.GetEnvironmentVariable(UpdateGoldenEnvironmentVariable), "1", StringComparison.Ordinal);

    /// <summary>
    /// Gets the three phosphor monitors and the step-1 color key each one must match for text.
    /// </summary>
    /// <value>Greyscale to white, greenscale to green, and amberscale to amber.</value>
    public static IReadOnlyList<(string ColorKey, IFrameProvider<ICompositeSignal> Provider)> Phosphors { get; } =
    [
        ("White", new GreyscaleFrameProvider()),
        ("Green", new GreenscaleFrameProvider()),
        ("Amber", new AmberscaleFrameProvider()),
    ];

    /// <summary>
    /// Gets the plain four-dot options that the original <c>ntsc</c> goldens pin.
    /// </summary>
    public static NtscOptions FourDotPlain { get; } = new()
    {
        Decoder = NtscDecoder.FourDotWindow,
        MonochromeTextLines = false,
        CrispLoRes = false,
    };

    /// <summary>
    /// Gets the plain filtered-YIQ options that the <c>ntsc_yiq</c> goldens pin.
    /// </summary>
    public static NtscOptions FilteredPlain { get; } = new()
    {
        Decoder = NtscDecoder.FilteredYiq,
        MonochromeTextLines = false,
        CrispLoRes = false,
    };

    /// <summary>
    /// Gets the four-dot options with crisp text and plain lo-res.
    /// </summary>
    public static NtscOptions FourDotMonoText { get; } = new()
    {
        Decoder = NtscDecoder.FourDotWindow,
        MonochromeTextLines = true,
        CrispLoRes = false,
    };

    /// <summary>
    /// Gets the filtered-YIQ options with crisp text and plain lo-res.
    /// </summary>
    public static NtscOptions FilteredMonoText { get; } = new()
    {
        Decoder = NtscDecoder.FilteredYiq,
        MonochromeTextLines = true,
        CrispLoRes = false,
    };

    /// <summary>
    /// Gets the four-dot options with crisp lo-res and plain text.
    /// </summary>
    public static NtscOptions FourDotCrispLoRes { get; } = new()
    {
        Decoder = NtscDecoder.FourDotWindow,
        MonochromeTextLines = false,
        CrispLoRes = true,
    };

    /// <summary>
    /// Gets the filtered-YIQ options with crisp lo-res and plain text.
    /// </summary>
    public static NtscOptions FilteredCrispLoRes { get; } = new()
    {
        Decoder = NtscDecoder.FilteredYiq,
        MonochromeTextLines = false,
        CrispLoRes = true,
    };

    /// <summary>
    /// Gets the NTSC provider pinned to the plain four-dot options. Frame goldens use this instance.
    /// </summary>
    /// <value>An <see cref="NtscFrameProvider"/> constructed with <see cref="FourDotPlain"/>.</value>
    public static NtscFrameProvider Ntsc { get; } = new(FourDotPlain);

    /// <summary>
    /// Gets the NTSC provider pinned to plain <see cref="NtscDecoder.FilteredYiq"/>.
    /// </summary>
    /// <value>An <see cref="NtscFrameProvider"/> whose decoder is filtered YIQ and whose crisp options are off.</value>
    public static NtscFrameProvider NtscYiq { get; } = new(FilteredPlain);

    /// <summary>
    /// Gets the four-dot NTSC provider that draws text lines in white.
    /// </summary>
    /// <value>An <see cref="NtscFrameProvider"/> with crisp text and plain lo-res.</value>
    public static NtscFrameProvider NtscMonoText { get; } = new(FourDotMonoText);

    /// <summary>
    /// Gets the filtered-YIQ provider that draws text lines in white.
    /// </summary>
    /// <value>
    /// An <see cref="NtscFrameProvider"/> with <see cref="NtscDecoder.FilteredYiq"/>,
    /// crisp text, and plain lo-res.
    /// </value>
    public static NtscFrameProvider NtscYiqMonoText { get; } = new(FilteredMonoText);

    /// <summary>
    /// Gets the NTSC provider pinned to the default options.
    /// </summary>
    public static NtscFrameProvider NtscDefault { get; } = new();

    /// <summary>
    /// Gets the four-dot provider with crisp lo-res.
    /// </summary>
    public static NtscFrameProvider NtscCrispLoRes { get; } = new(FourDotCrispLoRes);

    /// <summary>
    /// Gets the filtered-YIQ provider with crisp lo-res.
    /// </summary>
    public static NtscFrameProvider NtscYiqCrispLoRes { get; } = new(FilteredCrispLoRes);

    /// <summary>
    /// Gets the shaded monochrome options with crisp mixed-mode text.
    /// </summary>
    public static MonochromeOptions ShadedCrisp { get; } = new()
    {
        Mode = MonochromeMode.Shaded,
        MonochromeTextLines = true,
    };

    /// <summary>
    /// Gets the shaded monochrome options with mixed-mode text left on the shaded decode.
    /// </summary>
    public static MonochromeOptions ShadedDots { get; } = new()
    {
        Mode = MonochromeMode.Shaded,
        MonochromeTextLines = false,
    };

    /// <summary>
    /// Enumerates the signal-golden matrix. Graphics-only modes do not vary ALTCHAR or flash.
    /// </summary>
    /// <returns>The mode, page, ALTCHAR, and flash combinations stored by step 5b.</returns>
    public static IEnumerable<(VideoMode Mode, bool IsPage2, bool UseAltCharSet, bool FlashOn)> EnumerateCells()
    {
        VideoMode[] modes =
        [
            VideoMode.Text40,
            VideoMode.Text80,
            VideoMode.LoRes,
            VideoMode.DoubleLoRes,
            VideoMode.HiRes,
            VideoMode.DoubleHiRes,
            VideoMode.LoResMixed,
            VideoMode.DoubleLoResMixed,
            VideoMode.HiResMixed,
            VideoMode.DoubleHiResMixed,
        ];

        foreach (VideoMode mode in modes)
        {
            bool includesText = mode is VideoMode.Text40
                or VideoMode.Text80
                or VideoMode.LoResMixed
                or VideoMode.DoubleLoResMixed
                or VideoMode.HiResMixed
                or VideoMode.DoubleHiResMixed;
            foreach (bool isPage2 in new[] { false, true })
            {
                if (!includesText)
                {
                    yield return (mode, isPage2, false, false);
                    continue;
                }

                foreach (bool useAltCharSet in new[] { false, true })
                {
                    foreach (bool flashOn in new[] { false, true })
                    {
                        yield return (mode, isPage2, useAltCharSet, flashOn);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Lists the checked-in signal goldens in ordinal path order.
    /// </summary>
    /// <returns>The absolute paths of the gzip files.</returns>
    public static string[] ListSignalGoldenPaths()
    {
        string[] paths = Directory.GetFiles(GetSignalGoldenDirectory(), "*" + SignalSuffix);
        Array.Sort(paths, StringComparer.Ordinal);
        return paths;
    }

    /// <summary>
    /// Loads one signal golden.
    /// </summary>
    /// <param name="path">The absolute path of the gzip file.</param>
    /// <returns>The composite signal stored in the file.</returns>
    /// <exception cref="FileNotFoundException">Thrown when <paramref name="path"/> is missing.</exception>
    public static GoldenCompositeSignal LoadSignal(string path)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"Signal golden not found: {path}", path);
        }

        using var input = File.OpenRead(path);
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        using var memory = new MemoryStream();
        gzip.CopyTo(memory);
        return GoldenCompositeSignal.FromPayload(memory.ToArray(), path);
    }

    /// <summary>
    /// Reports whether <paramref name="mode"/> has a four-row text window under graphics.
    /// </summary>
    /// <param name="mode">The video mode from a signal-golden name.</param>
    /// <returns><see langword="true"/> for the four mixed modes.</returns>
    public static bool IsMixedMode(VideoMode mode) =>
        mode is VideoMode.LoResMixed
            or VideoMode.DoubleLoResMixed
            or VideoMode.HiResMixed
            or VideoMode.DoubleHiResMixed;

    /// <summary>
    /// Gets the stem of a signal golden, without <c>.signal.gz</c>.
    /// </summary>
    /// <param name="path">The signal golden path.</param>
    /// <returns>The file name used to build the frame-golden name.</returns>
    public static string SignalStem(string path)
    {
        string fileName = Path.GetFileName(path);
        if (!fileName.EndsWith(SignalSuffix, StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Signal golden name '{fileName}' does not end with {SignalSuffix}.");
        }

        return fileName[..^SignalSuffix.Length];
    }

    /// <summary>
    /// Reads the mode and switches from a signal-golden file name.
    /// </summary>
    /// <param name="path">The signal golden path.</param>
    /// <param name="mode">The video mode.</param>
    /// <param name="isPage2">Whether the name selects page 2.</param>
    /// <param name="useAltCharSet">Whether the name selects ALTCHAR.</param>
    /// <param name="flashOn">Whether the name selects flash on.</param>
    /// <exception cref="InvalidDataException">Thrown when the name is not <c>mode_page_alt_flash</c>.</exception>
    public static void ParseSignalName(
        string path,
        out VideoMode mode,
        out bool isPage2,
        out bool useAltCharSet,
        out bool flashOn)
    {
        string[] parts = SignalStem(path).Split('_');
        if (parts.Length != 4 || !Enum.TryParse(parts[0], out mode))
        {
            throw new InvalidDataException($"Signal golden name '{Path.GetFileName(path)}' is not mode_page_alt_flash.");
        }

        if (parts[1] == "p1")
        {
            isPage2 = false;
        }
        else if (parts[1] == "p2")
        {
            isPage2 = true;
        }
        else
        {
            throw new InvalidDataException($"Signal golden page '{parts[1]}' is not p1 or p2.");
        }

        if (parts[2] == "altchar0")
        {
            useAltCharSet = false;
        }
        else if (parts[2] == "altchar1")
        {
            useAltCharSet = true;
        }
        else
        {
            throw new InvalidDataException($"Signal golden ALTCHAR '{parts[2]}' is not altchar0 or altchar1.");
        }

        if (parts[3] == "flash0")
        {
            flashOn = false;
        }
        else if (parts[3] == "flash1")
        {
            flashOn = true;
        }
        else
        {
            throw new InvalidDataException($"Signal golden flash '{parts[3]}' is not flash0 or flash1.");
        }
    }

    /// <summary>
    /// Gets the PNG name for one signal through one provider.
    /// </summary>
    /// <param name="signalStem">The signal file stem.</param>
    /// <param name="providerId">The provider id.</param>
    /// <returns>The PNG file name.</returns>
    public static string FrameFileName(string signalStem, string providerId) => $"{signalStem}_{providerId}.png";

    /// <summary>
    /// Gets the PNG name for one hand-built RGB sample.
    /// </summary>
    /// <param name="sampleName">The sample name.</param>
    /// <returns>The PNG file name.</returns>
    public static string RgbFrameFileName(string sampleName) => $"rgb_{sampleName}.png";

    /// <summary>
    /// Resolves a frame golden, preferring the build-output copy.
    /// </summary>
    /// <param name="fileName">The PNG file name.</param>
    /// <returns>The absolute path to read.</returns>
    public static string ResolveFramePath(string fileName)
    {
        string outputPath = Path.Join(AppContext.BaseDirectory, "Goldens", "Frame", fileName);
        if (File.Exists(outputPath))
        {
            return outputPath;
        }

        return Path.Join(GetSourceFrameDirectory(), fileName);
    }

    /// <summary>
    /// Renders every signal golden through the three phosphor providers,
    /// <see cref="NtscFrameProvider"/> with the exact options, and
    /// <see cref="NtscFrameProvider"/> with <see cref="NtscDecoder.FilteredYiq"/>.
    /// Mixed-mode signals are also rendered with crisp white text lines.
    /// Hand-built RGB samples go through <see cref="RgbFrameProvider"/>. The method writes the PNGs.
    /// </summary>
    public static void WriteAll()
    {
        foreach (string path in ListSignalGoldenPaths())
        {
            GoldenCompositeSignal signal = LoadSignal(path);
            string stem = SignalStem(path);
            foreach ((string _, IFrameProvider<ICompositeSignal> provider) in Phosphors)
            {
                VideoFrameGeometry geometry = provider.GetOutputGeometry(signal);
                uint[] pixels = new uint[geometry.Stride * geometry.Height];
                provider.Provide(signal, pixels);
                WritePresentedFrame(FrameFileName(stem, provider.Id), pixels, geometry);
            }

            VideoFrameGeometry ntscGeometry = Ntsc.GetOutputGeometry(signal);
            uint[] ntscPixels = new uint[ntscGeometry.Stride * ntscGeometry.Height];
            Ntsc.Provide(signal, ntscPixels);
            WritePresentedFrame(FrameFileName(stem, Ntsc.Id), ntscPixels, ntscGeometry);

            VideoFrameGeometry yiqGeometry = NtscYiq.GetOutputGeometry(signal);
            uint[] yiqPixels = new uint[yiqGeometry.Stride * yiqGeometry.Height];
            NtscYiq.Provide(signal, yiqPixels);
            WritePresentedFrame(FrameFileName(stem, NtscYiqFileId), yiqPixels, yiqGeometry);

            ParseSignalName(path, out VideoMode mode, out _, out _, out _);
            if (!IsMixedMode(mode))
            {
                continue;
            }

            VideoFrameGeometry monoGeometry = NtscMonoText.GetOutputGeometry(signal);
            uint[] monoPixels = new uint[monoGeometry.Stride * monoGeometry.Height];
            NtscMonoText.Provide(signal, monoPixels);
            WritePresentedFrame(FrameFileName(stem, NtscMonoTextFileId), monoPixels, monoGeometry);

            VideoFrameGeometry yiqMonoGeometry = NtscYiqMonoText.GetOutputGeometry(signal);
            uint[] yiqMonoPixels = new uint[yiqMonoGeometry.Stride * yiqMonoGeometry.Height];
            NtscYiqMonoText.Provide(signal, yiqMonoPixels);
            WritePresentedFrame(FrameFileName(stem, NtscYiqMonoTextFileId), yiqMonoPixels, yiqMonoGeometry);
        }

        foreach (string path in ListSignalGoldenPaths())
        {
            GoldenCompositeSignal signal = LoadSignal(path);
            string stem = SignalStem(path);
            WriteProviderFrame(stem, NtscDefault, NtscDefaultFileId, signal);
            WriteProviderFrame(stem, NtscCrispLoRes, NtscCrispLoResFileId, signal);
            WriteProviderFrame(stem, NtscYiqCrispLoRes, NtscYiqCrispLoResFileId, signal);
        }

        WriteShadedGoldens();

        var rgb = new RgbFrameProvider();
        foreach ((string name, HandBuiltRgbSignal signal) in HandBuiltRgbSignal.Samples())
        {
            VideoFrameGeometry geometry = rgb.GetOutputGeometry(signal);
            uint[] pixels = new uint[geometry.Stride * geometry.Height];
            rgb.Provide(signal, pixels);
            uint[] presented = PresentDefaultCrt(pixels, geometry, DisplayFrameHints.FromRgb(signal), out VideoFrameGeometry presentedGeometry);
            WriteFrame(RgbFrameFileName(name), presented, presentedGeometry.Width, presentedGeometry.Height, presentedGeometry.Stride);
        }
    }

    /// <summary>
    /// Presents a decoded frame through the default CRT surface.
    /// </summary>
    /// <param name="pixels">The true-resolution decoded pixels.</param>
    /// <param name="geometry">The decoded geometry.</param>
    /// <param name="hints">Optional RGB text-fetch hints.</param>
    /// <param name="presentedGeometry">The CRT geometry.</param>
    /// <returns>The presented CRT pixels.</returns>
    public static uint[] PresentDefaultCrt(
        ReadOnlySpan<uint> pixels,
        VideoFrameGeometry geometry,
        DisplayFrameHints? hints,
        out VideoFrameGeometry presentedGeometry) =>
        DisplaySurfaces.Apply(
            new CrtDisplaySurface(),
            pixels,
            geometry,
            hints ?? DisplayFrameHints.None,
            out presentedGeometry);

    /// <summary>
    /// Copies the active pixels of a frame, dropping per-row padding.
    /// </summary>
    /// <param name="frame">The provided pixels.</param>
    /// <param name="geometry">The geometry the provider reported.</param>
    /// <returns>A tightly packed <c>width * height</c> buffer.</returns>
    public static uint[] CopyActive(ReadOnlySpan<uint> frame, VideoFrameGeometry geometry)
    {
        var tight = new uint[checked(geometry.Width * geometry.Height)];
        for (int y = 0; y < geometry.Height; y++)
        {
            frame.Slice(y * geometry.Stride, geometry.Width).CopyTo(tight.AsSpan(y * geometry.Width, geometry.Width));
        }

        return tight;
    }

    /// <summary>
    /// Fails at the first pixel that differs.
    /// </summary>
    /// <param name="actual">The pixels under test.</param>
    /// <param name="expected">The pixels they must match.</param>
    /// <param name="width">The row width used to report a coordinate.</param>
    /// <param name="name">The case name included in the failure.</param>
    public static void AssertSamePixels(ReadOnlySpan<uint> actual, ReadOnlySpan<uint> expected, int width, string name)
    {
        if (actual.Length != expected.Length)
        {
            Assert.Fail($"{name} length {actual.Length} does not equal {expected.Length}.");
        }

        if (actual.SequenceEqual(expected))
        {
            return;
        }

        for (int i = 0; i < actual.Length; i++)
        {
            if (actual[i] != expected[i])
            {
                int x = width == 0 ? 0 : i % width;
                int y = width == 0 ? 0 : i / width;
                Assert.Fail($"{name} differs at {x},{y} (index {i}): actual 0x{actual[i]:X8}, expected 0x{expected[i]:X8}.");
            }
        }
    }

    /// <summary>
    /// Signal stems that pin shaded monochrome goldens.
    /// </summary>
    /// <returns>Hi-res, lo-res, text, and mixed-mode stems.</returns>
    public static IEnumerable<string> ShadedGoldenStems()
    {
        yield return "HiRes_p1_altchar0_flash0";
        yield return "LoRes_p1_altchar0_flash0";
        yield return "Text40_p1_altchar0_flash0";
        yield return "HiResMixed_p1_altchar0_flash0";
    }

    /// <summary>
    /// Builds a shaded phosphor provider for <paramref name="providerId"/>.
    /// </summary>
    /// <param name="providerId">The greyscale-family provider id.</param>
    /// <param name="options">The monochrome options.</param>
    /// <returns>The configured provider.</returns>
    public static IFrameProvider<ICompositeSignal> ShadedProvider(string providerId, MonochromeOptions options) =>
        providerId switch
        {
            "greenscale" => new GreenscaleFrameProvider(options),
            "amberscale" => new AmberscaleFrameProvider(options),
            _ => new GreyscaleFrameProvider(options),
        };

    /// <summary>
    /// File id for a shaded phosphor golden.
    /// </summary>
    /// <param name="providerId">The greyscale-family provider id.</param>
    /// <param name="crispText">Whether mixed-mode text is crisp.</param>
    /// <returns>The golden file id.</returns>
    public static string ShadedFileId(string providerId, bool crispText) =>
        crispText ? providerId + "_shaded" : providerId + "_shaded_dots";

    private static void WriteShadedGoldens()
    {
        foreach (string path in ListSignalGoldenPaths())
        {
            string stem = SignalStem(path);
            if (!ShadedGoldenStems().Contains(stem, StringComparer.Ordinal))
            {
                continue;
            }

            GoldenCompositeSignal signal = LoadSignal(path);
            foreach (string providerId in new[] { "greyscale", "greenscale", "amberscale" })
            {
                WriteShadedFrame(stem, providerId, ShadedCrisp, crispText: true, signal);
                if (stem.Contains("Mixed", StringComparison.Ordinal))
                {
                    WriteShadedFrame(stem, providerId, ShadedDots, crispText: false, signal);
                }
            }
        }
    }

    private static void WriteShadedFrame(
        string stem,
        string providerId,
        MonochromeOptions options,
        bool crispText,
        GoldenCompositeSignal signal)
    {
        IFrameProvider<ICompositeSignal> provider = ShadedProvider(providerId, options);
        VideoFrameGeometry geometry = provider.GetOutputGeometry(signal);
        uint[] pixels = new uint[geometry.Stride * geometry.Height];
        provider.Provide(signal, pixels);
        WritePresentedFrame(FrameFileName(stem, ShadedFileId(providerId, crispText)), pixels, geometry);
    }

    private static void WriteProviderFrame(
        string stem,
        NtscFrameProvider provider,
        string fileId,
        GoldenCompositeSignal signal)
    {
        VideoFrameGeometry geometry = provider.GetOutputGeometry(signal);
        uint[] pixels = new uint[geometry.Stride * geometry.Height];
        provider.Provide(signal, pixels);
        WritePresentedFrame(FrameFileName(stem, fileId), pixels, geometry);
    }

    private static void WritePresentedFrame(string fileName, ReadOnlySpan<uint> pixels, VideoFrameGeometry geometry)
    {
        uint[] presented = PresentDefaultCrt(pixels, geometry, hints: null, out VideoFrameGeometry presentedGeometry);
        WriteFrame(fileName, presented, presentedGeometry.Width, presentedGeometry.Height, presentedGeometry.Stride);
    }

    private static void WriteFrame(string fileName, ReadOnlySpan<uint> pixels, int width, int height, int stride)
    {
        byte[] png = PngWriter.Encode(pixels, width, height, stride);
        string sourcePath = Path.Join(GetSourceFrameDirectory(), fileName);
        WriteBytes(sourcePath, png);
        string outputPath = Path.Join(AppContext.BaseDirectory, "Goldens", "Frame", fileName);
        if (!string.Equals(Path.GetFullPath(sourcePath), Path.GetFullPath(outputPath), StringComparison.OrdinalIgnoreCase))
        {
            WriteBytes(outputPath, png);
        }
    }

    private static void WriteBytes(string path, byte[] png)
    {
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllBytes(path, png);
    }

    private static string GetSignalGoldenDirectory()
    {
        string? tests = Path.GetDirectoryName(GetRenderingTestsDirectory());
        if (string.IsNullOrEmpty(tests))
        {
            throw new InvalidOperationException("Unable to locate the tests directory.");
        }

        string directory = Path.Join(tests, "BadMango.Emulator.Devices.Tests", "Goldens", "Signal");
        if (!Directory.Exists(directory))
        {
            throw new DirectoryNotFoundException($"Signal goldens not found: {directory}");
        }

        return directory;
    }

    private static string GetSourceFrameDirectory()
    {
        string directory = Path.Join(GetRenderingTestsDirectory(), "Goldens", "Frame");
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static string GetRenderingTestsDirectory([CallerFilePath] string helperSourcePath = "")
    {
        string? fromCaller = DirectoryWithProject(Path.GetDirectoryName(helperSourcePath));
        if (fromCaller is not null)
        {
            return fromCaller;
        }

        var walked = new DirectoryInfo(AppContext.BaseDirectory);
        while (walked is not null)
        {
            string? match = DirectoryWithProject(walked.FullName);
            if (match is not null)
            {
                return match;
            }

            walked = walked.Parent;
        }

        throw new InvalidOperationException(
            "Unable to locate tests/BadMango.Emulator.Rendering.Tests from '"
            + helperSourcePath
            + "' or '"
            + AppContext.BaseDirectory
            + "'.");
    }

    private static string? DirectoryWithProject(string? directory)
    {
        if (string.IsNullOrEmpty(directory))
        {
            return null;
        }

        string project = Path.Join(directory, "BadMango.Emulator.Rendering.Tests.csproj");
        return File.Exists(project) ? directory : null;
    }
}