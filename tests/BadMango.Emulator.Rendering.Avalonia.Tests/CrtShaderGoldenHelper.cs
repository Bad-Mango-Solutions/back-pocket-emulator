// <copyright file="CrtShaderGoldenHelper.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering.Avalonia.Tests;

using System.Runtime.CompilerServices;

using BadMango.Emulator.Rendering;
using BadMango.Unit.Components;

using SkiaSharp;

/// <summary>
/// Frozen CRT-surface input, raster shader draws, and PNG golden read/write for Slice 3.
/// </summary>
internal static class CrtShaderGoldenHelper
{
    /// <summary>
    /// Environment variable that rewrites the checked-in CRT shader goldens.
    /// </summary>
    public const string UpdateGoldenEnvironmentVariable = "BPE_UPDATE_FRAME_GOLDENS";

    /// <summary>
    /// Pocket2 CRT surface width after scanline doubling.
    /// </summary>
    public const int SourceWidth = 560;

    /// <summary>
    /// Pocket2 CRT surface height after scanline doubling.
    /// </summary>
    public const int SourceHeight = 384;

    /// <summary>
    /// Gets a value indicating whether this run should rewrite the CRT shader goldens.
    /// </summary>
    public static bool UpdateRequested =>
        string.Equals(Environment.GetEnvironmentVariable(UpdateGoldenEnvironmentVariable), "1", StringComparison.Ordinal);

    /// <summary>
    /// Gets the Custom glow-only options used by the single-effect golden.
    /// </summary>
    public static CrtShaderOptions GlowOnly { get; } =
        CrtShaderOptions.FromStrengths(0.45f, 0f, 0f, CrtMaskStyle.ApertureGrille);

    /// <summary>
    /// Gets the Custom curvature-only options used by the single-effect golden.
    /// </summary>
    public static CrtShaderOptions CurvatureOnly { get; } =
        CrtShaderOptions.FromStrengths(0f, 0.22f, 0f, CrtMaskStyle.ApertureGrille);

    /// <summary>
    /// Gets the Custom aperture-grille-only options used by the single-effect golden.
    /// </summary>
    public static CrtShaderOptions ApertureGrilleOnly { get; } =
        CrtShaderOptions.FromStrengths(0f, 0f, 0.35f, CrtMaskStyle.ApertureGrille);

    /// <summary>
    /// Gets the Custom shadow-mask-only options used by the single-effect golden.
    /// </summary>
    public static CrtShaderOptions ShadowMaskOnly { get; } =
        CrtShaderOptions.FromStrengths(0f, 0f, 0.35f, CrtMaskStyle.ShadowMask);

    /// <summary>
    /// Gets every raster golden case required by Slice 3.
    /// </summary>
    /// <returns>The file id, options, integer scale, and render scaling.</returns>
    public static IReadOnlyList<GoldenCase> Cases { get; } =
    [
        new("subtle_1x", CrtShaderOptions.Subtle, 1, 1f),
        new("subtle_2x", CrtShaderOptions.Subtle, 2, 1f),
        new("classic_1x", CrtShaderOptions.Classic, 1, 1f),
        new("classic_2x", CrtShaderOptions.Classic, 2, 1f),
        new("classic_4x", CrtShaderOptions.Classic, 4, 1f),
        new("custom_glow", GlowOnly, 1, 1f),
        new("custom_curvature", CurvatureOnly, 1, 1f),
        new("custom_aperture_grille", ApertureGrilleOnly, 1, 1f),
        new("custom_shadow_mask", ShadowMaskOnly, 1, 1f),
    ];

    /// <summary>
    /// Builds the frozen CRT-surface frame: hi-res color, mixed text, and a black border.
    /// </summary>
    /// <returns>Tightly packed 560×384 BGRA pixels.</returns>
    public static uint[] CreateFrozenFrame()
    {
        var pixels = new uint[SourceWidth * SourceHeight];
        Array.Fill(pixels, 0xFF000000);
        const int border = 24;
        for (int y = border; y < SourceHeight - border; y++)
        {
            bool textBand = y >= SourceHeight - border - 48;
            for (int x = border; x < SourceWidth - border; x++)
            {
                pixels[(y * SourceWidth) + x] = textBand
                    ? TextPixel(x, y)
                    : HiResPixel(x, y);
            }
        }

        return pixels;
    }

    /// <summary>
    /// Draws one golden case through Skia raster.
    /// </summary>
    /// <param name="runtime">The shader runtime.</param>
    /// <param name="source">The frozen CRT-surface pixels.</param>
    /// <param name="goldenCase">The preset, scale, and scaling.</param>
    /// <returns>The physical destination pixels.</returns>
    public static uint[] RenderRaster(CrtShaderRuntime runtime, uint[] source, GoldenCase goldenCase)
    {
        int physicalWidth = SourceWidth * goldenCase.Scale * (int)goldenCase.RenderScaling;
        int physicalHeight = SourceHeight * goldenCase.Scale * (int)goldenCase.RenderScaling;
        return runtime.RenderRaster(
            source,
            SourceWidth,
            SourceHeight,
            SourceWidth,
            physicalWidth,
            physicalHeight,
            goldenCase.RenderScaling,
            goldenCase.Options,
            false);
    }

    /// <summary>
    /// Writes every raster golden PNG.
    /// </summary>
    public static void WriteAll()
    {
        uint[] source = CreateFrozenFrame();
        using var runtime = new CrtShaderRuntime(Generator.Log().Object);
        foreach (GoldenCase goldenCase in Cases)
        {
            uint[] drawn = RenderRaster(runtime, source, goldenCase);
            int width = SourceWidth * goldenCase.Scale;
            int height = SourceHeight * goldenCase.Scale;
            WriteGolden(goldenCase.FileName, drawn, width, height);
        }
    }

    /// <summary>
    /// Resolves a golden PNG, preferring the build-output copy.
    /// </summary>
    /// <param name="fileName">The PNG file name.</param>
    /// <returns>The absolute path to read.</returns>
    public static string ResolvePath(string fileName)
    {
        string outputPath = Path.Join(AppContext.BaseDirectory, "Goldens", "CrtShader", fileName);
        return File.Exists(outputPath) ? outputPath : Path.Join(GetSourceDirectory(), fileName);
    }

    /// <summary>
    /// Decodes a golden PNG into tightly packed <c>0xAARRGGBB</c> pixels.
    /// </summary>
    /// <param name="path">The PNG path.</param>
    /// <param name="width">The expected width.</param>
    /// <param name="height">The expected height.</param>
    /// <returns>The decoded pixels.</returns>
    public static uint[] ReadGolden(string path, int width, int height)
    {
        using SKBitmap decoded = SKBitmap.Decode(path)
            ?? throw new InvalidDataException($"Unable to decode CRT shader golden '{path}'.");
        if (decoded.Width != width || decoded.Height != height)
        {
            throw new InvalidDataException(
                $"Golden '{path}' is {decoded.Width}x{decoded.Height}, expected {width}x{height}.");
        }

        using var bgra = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        if (!decoded.CopyTo(bgra))
        {
            throw new InvalidDataException($"Unable to convert CRT shader golden '{path}' to BGRA.");
        }

        var pixels = new uint[checked(width * height)];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                SKColor color = bgra.GetPixel(x, y);
                pixels[(y * width) + x] = (uint)((color.Alpha << 24) | (color.Red << 16) | (color.Green << 8) | color.Blue);
            }
        }

        return pixels;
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

    private static uint HiResPixel(int x, int y)
    {
        int band = ((x - 24) / 32) % 6;
        uint color = band switch
        {
            0 => 0xFFCC44FFu,
            1 => 0xFF44CC44u,
            2 => 0xFFFF8844u,
            3 => 0xFF4488FFu,
            4 => 0xFFFFFF66u,
            _ => 0xFFFF66AAu,
        };
        bool lit = ((x + y) & 2) == 0;
        return lit ? color : 0xFF101018;
    }

    private static uint TextPixel(int x, int y)
    {
        int cellX = (x - 24) / 7;
        int cellY = (y - (SourceHeight - 24 - 48)) / 8;
        bool glyph = ((cellX + cellY) & 1) == 0 && ((x + y) % 7) < 5;
        return glyph ? 0xFFF0F0F0 : 0xFF101010;
    }

    private static void WriteGolden(string fileName, uint[] pixels, int width, int height)
    {
        byte[] png = PngWriter.Encode(pixels, width, height, width);
        string sourcePath = Path.Join(GetSourceDirectory(), fileName);
        WriteBytes(sourcePath, png);
        string outputPath = Path.Join(AppContext.BaseDirectory, "Goldens", "CrtShader", fileName);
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

    private static string GetSourceDirectory([CallerFilePath] string helperSourcePath = "")
    {
        string? directory = Path.GetDirectoryName(helperSourcePath);
        if (string.IsNullOrEmpty(directory))
        {
            throw new InvalidOperationException("Unable to locate the CRT shader golden directory.");
        }

        string goldens = Path.Join(directory, "Goldens", "CrtShader");
        Directory.CreateDirectory(goldens);
        return goldens;
    }

    /// <summary>
    /// One raster golden case.
    /// </summary>
    /// <param name="FileId">The file stem.</param>
    /// <param name="Options">The shader options.</param>
    /// <param name="Scale">The integer window scale.</param>
    /// <param name="RenderScaling">The render scaling.</param>
    internal readonly record struct GoldenCase(string FileId, CrtShaderOptions Options, int Scale, float RenderScaling)
    {
        /// <summary>
        /// Gets the PNG file name.
        /// </summary>
        public string FileName => FileId + ".png";
    }
}