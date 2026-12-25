// <copyright file="DisplaySurfaceOptions.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Subscriber-owned presentation options for a Display Surface.
/// </summary>
/// <remarks>
/// <para>
/// Each window or subscriber keeps its own record. Decoder options stay on
/// <see cref="FrameProviderOptions"/>. Future GPU CRT shaders (#1054) extend this
/// record or add a derived CRT options type without changing the decoder boundary.
/// </para>
/// <para>
/// Backend picture dials are floats. User-facing Display Options and <c>video surface</c>
/// controls use integer monitor scales and map with the <c>PercentTo*</c> helpers:
/// </para>
/// <list type="bullet">
/// <item><description>Brightness, Contrast, Sharpness, Saturation, and Gamma: <c>0…100</c>, neutral <c>50</c>.</description></item>
/// <item><description>Tint and Color Temperature: <c>-100…100</c>, neutral <c>0</c>.</description></item>
/// </list>
/// <para>
/// Brightness, Contrast, Sharpness, and Saturation map <c>percent / 50</c>, so <c>50</c> is
/// the <c>1.0</c> pass-through and <c>100</c> is twice identity. Gamma maps
/// <c>2^((percent − 50) / 50)</c>, so <c>0</c> is <c>0.5</c>, <c>50</c> is <c>1.0</c>, and
/// <c>100</c> is <c>2.0</c>. Tint and Color Temperature map <c>signedPercent / 100</c>.
/// </para>
/// </remarks>
public sealed record DisplaySurfaceOptions
{
    /// <summary>
    /// Lowest user-facing percent for the <c>0…100</c> picture dials.
    /// </summary>
    public const int MinimumPercent = 0;

    /// <summary>
    /// Neutral user-facing percent for Brightness, Contrast, Sharpness, Saturation, and Gamma.
    /// </summary>
    public const int NeutralPercent = 50;

    /// <summary>
    /// Highest user-facing percent for the <c>0…100</c> picture dials.
    /// </summary>
    public const int MaximumPercent = 100;

    /// <summary>
    /// Lowest user-facing signed percent for Tint and Color Temperature.
    /// </summary>
    public const int MinimumSignedPercent = -100;

    /// <summary>
    /// Neutral user-facing signed percent for Tint and Color Temperature.
    /// </summary>
    public const int NeutralSignedPercent = 0;

    /// <summary>
    /// Highest user-facing signed percent for Tint and Color Temperature.
    /// </summary>
    public const int MaximumSignedPercent = 100;

    /// <summary>
    /// Absolute tolerance used when deciding whether a picture dial is at its neutral pass-through value.
    /// </summary>
    /// <remarks>
    /// Far smaller than one user-facing percent step (at least <c>0.01</c> on the backend scale), so a
    /// dial moved by a single integer step is never treated as neutral.
    /// </remarks>
    public const float PictureDialTolerance = 1e-6f;

    /// <summary>
    /// Gets the default CRT options that keep the previous window appearance.
    /// </summary>
    public static DisplaySurfaceOptions DefaultCrt { get; } = new();

    /// <summary>
    /// Gets the default LCD/LED options: crisp pixels, no CRT softening or gaps.
    /// </summary>
    public static DisplaySurfaceOptions DefaultLcdLed { get; } = new()
    {
        Kind = DisplaySurfaceKind.LcdLed,
        PhosphorSoftening = false,
    };

    /// <summary>
    /// Gets the default direct options used by headless true-resolution subscribers.
    /// </summary>
    public static DisplaySurfaceOptions DefaultDirect { get; } = new()
    {
        Kind = DisplaySurfaceKind.Direct,
        PhosphorSoftening = false,
    };

    /// <summary>
    /// Gets the surface technology.
    /// </summary>
    /// <value><see cref="DisplaySurfaceKind.Crt"/> is the default window appearance.</value>
    public DisplaySurfaceKind Kind { get; init; } = DisplaySurfaceKind.Crt;

    /// <summary>
    /// Gets a value indicating whether CRT scanline gaps darken the second copy of each line.
    /// </summary>
    /// <value><see langword="false"/> is the default, matching the previous doubled picture.</value>
    public bool ScanlineGaps { get; init; }

    /// <summary>
    /// Gets a value indicating whether CRT phosphor softening remaps pure RGB text black and white.
    /// </summary>
    /// <value>
    /// <see langword="true"/> by default. Text fetches then map <c>0xFF000000</c> to
    /// <c>0xFF101010</c> and <c>0xFFFFFFFF</c> to <c>0xFFF0F0F0</c>. Graphics pixels stay crisp.
    /// </value>
    public bool PhosphorSoftening { get; init; } = true;

    /// <summary>
    /// Gets the brightness scale applied after surface geometry.
    /// </summary>
    /// <value><c>1.0</c> is an exact pass-through. User-facing scale is <c>0…100</c> with <c>50</c> neutral.</value>
    public float Brightness { get; init; } = 1.0f;

    /// <summary>
    /// Gets the contrast scale applied around mid-gray after brightness.
    /// </summary>
    /// <value><c>1.0</c> is an exact pass-through. User-facing scale is <c>0…100</c> with <c>50</c> neutral.</value>
    public float Contrast { get; init; } = 1.0f;

    /// <summary>
    /// Gets the sharpness scale applied to spatial neighbors before the color dials.
    /// </summary>
    /// <value>
    /// <c>1.0</c> is an exact pass-through. Values below <c>1.0</c> soften toward a 3×3 average;
    /// values above <c>1.0</c> apply an unsharp mask. User-facing scale is <c>0…100</c> with <c>50</c> neutral.
    /// </value>
    public float Sharpness { get; init; } = 1.0f;

    /// <summary>
    /// Gets the saturation scale applied around Rec. 601 luma.
    /// </summary>
    /// <value>
    /// <c>1.0</c> is an exact pass-through. <c>0.0</c> is grayscale. User-facing scale is
    /// <c>0…100</c> with <c>50</c> neutral.
    /// </value>
    public float Saturation { get; init; } = 1.0f;

    /// <summary>
    /// Gets the tint (hue) offset applied in YIQ chroma.
    /// </summary>
    /// <value>
    /// <c>0.0</c> is an exact pass-through. The backend range is <c>[-1, 1]</c>, rotating hue by
    /// <c>Tint × 180</c> degrees. User-facing scale is <c>-100…100</c> with <c>0</c> neutral.
    /// </value>
    public float Tint { get; init; }

    /// <summary>
    /// Gets the gamma exponent applied to each channel in <c>[0, 1]</c>.
    /// </summary>
    /// <value>
    /// <c>1.0</c> is an exact pass-through. Values above <c>1.0</c> darken midtones; values below
    /// <c>1.0</c> lift them. User-facing scale is <c>0…100</c> with <c>50</c> neutral.
    /// </value>
    public float Gamma { get; init; } = 1.0f;

    /// <summary>
    /// Gets the color-temperature offset applied as opposing red and blue gains.
    /// </summary>
    /// <value>
    /// <c>0.0</c> is an exact pass-through. The backend range is <c>[-1, 1]</c>. Negative values
    /// cool the picture (more blue); positive values warm it (more red). User-facing scale is
    /// <c>-100…100</c> with <c>0</c> neutral.
    /// </value>
    public float ColorTemperature { get; init; }

    /// <summary>
    /// Gets a value indicating whether every picture dial is at its neutral pass-through default.
    /// </summary>
    public bool HasNeutralPictureDials =>
        IsNeutralDial(Brightness, 1.0f)
        && IsNeutralDial(Contrast, 1.0f)
        && IsNeutralDial(Sharpness, 1.0f)
        && IsNeutralDial(Saturation, 1.0f)
        && IsNeutralDial(Tint, 0.0f)
        && IsNeutralDial(Gamma, 1.0f)
        && IsNeutralDial(ColorTemperature, 0.0f);

    /// <summary>
    /// Maps a user-facing integer percent in <c>0…100</c> to a scale where <c>50</c> is <c>1.0</c>.
    /// </summary>
    /// <param name="percent">The integer percent.</param>
    /// <returns><c>percent / 50</c>.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="percent"/> is outside <c>0…100</c>.</exception>
    public static float PercentToScale(int percent)
    {
        RequirePercent(percent);
        return percent / (float)NeutralPercent;
    }

    /// <summary>
    /// Maps a scale where <c>1.0</c> is identity to the nearest user-facing integer percent.
    /// </summary>
    /// <param name="scale">The backend scale.</param>
    /// <returns>The rounded percent in <c>0…100</c>.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when <paramref name="scale"/> is not finite or is negative.
    /// </exception>
    public static int ScaleToPercent(float scale)
    {
        if (!float.IsFinite(scale) || scale < 0.0f)
        {
            throw new ArgumentOutOfRangeException(nameof(scale), scale, "Surface scales must be finite and non-negative.");
        }

        int percent = (int)Math.Round(scale * NeutralPercent, MidpointRounding.AwayFromZero);
        return percent < MinimumPercent
            ? MinimumPercent
            : percent > MaximumPercent
                ? MaximumPercent
                : percent;
    }

    /// <summary>
    /// Maps a user-facing gamma percent in <c>0…100</c> to a gamma exponent.
    /// </summary>
    /// <param name="percent">The integer percent.</param>
    /// <returns><c>2^((percent − 50) / 50)</c>.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="percent"/> is outside <c>0…100</c>.</exception>
    public static float PercentToGamma(int percent)
    {
        RequirePercent(percent);
        return MathF.Pow(2f, (percent - NeutralPercent) / (float)NeutralPercent);
    }

    /// <summary>
    /// Maps a gamma exponent to the nearest user-facing integer percent.
    /// </summary>
    /// <param name="gamma">The backend gamma. <c>1.0</c> is identity.</param>
    /// <returns>The rounded percent in <c>0…100</c>.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when <paramref name="gamma"/> is not finite or is not greater than zero.
    /// </exception>
    public static int GammaToPercent(float gamma)
    {
        if (!float.IsFinite(gamma) || gamma <= 0.0f)
        {
            throw new ArgumentOutOfRangeException(nameof(gamma), gamma, "Gamma must be finite and greater than zero.");
        }

        int percent = (int)Math.Round(
            NeutralPercent + (NeutralPercent * MathF.Log2(gamma)),
            MidpointRounding.AwayFromZero);
        return percent < MinimumPercent
            ? MinimumPercent
            : percent > MaximumPercent
                ? MaximumPercent
                : percent;
    }

    /// <summary>
    /// Maps a user-facing signed percent in <c>-100…100</c> to a unit offset in <c>[-1, 1]</c>.
    /// </summary>
    /// <param name="percent">The integer signed percent.</param>
    /// <returns><c>percent / 100</c>.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="percent"/> is outside <c>-100…100</c>.</exception>
    public static float SignedPercentToUnit(int percent)
    {
        RequireSignedPercent(percent);
        return percent / (float)MaximumSignedPercent;
    }

    /// <summary>
    /// Maps a unit offset in <c>[-1, 1]</c> to the nearest user-facing signed percent.
    /// </summary>
    /// <param name="unit">The backend unit offset. <c>0.0</c> is identity.</param>
    /// <returns>The rounded signed percent in <c>-100…100</c>.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when <paramref name="unit"/> is not finite or is outside <c>[-1, 1]</c>.
    /// </exception>
    public static int UnitToSignedPercent(float unit)
    {
        if (!float.IsFinite(unit) || unit < -1.0f || unit > 1.0f)
        {
            throw new ArgumentOutOfRangeException(nameof(unit), unit, "Signed surface units must be finite values in [-1, 1].");
        }

        int percent = (int)Math.Round(unit * MaximumSignedPercent, MidpointRounding.AwayFromZero);
        return percent < MinimumSignedPercent
            ? MinimumSignedPercent
            : percent > MaximumSignedPercent
                ? MaximumSignedPercent
                : percent;
    }

    /// <summary>
    /// Rejects a percent outside <c>0…100</c>.
    /// </summary>
    /// <param name="percent">The integer percent.</param>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="percent"/> is outside <c>0…100</c>.</exception>
    public static void RequirePercent(int percent)
    {
        if (percent is < MinimumPercent or > MaximumPercent)
        {
            throw new ArgumentOutOfRangeException(
                nameof(percent),
                percent,
                $"Surface percents must be in {MinimumPercent}…{MaximumPercent}.");
        }
    }

    /// <summary>
    /// Rejects a signed percent outside <c>-100…100</c>.
    /// </summary>
    /// <param name="percent">The integer signed percent.</param>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="percent"/> is outside <c>-100…100</c>.</exception>
    public static void RequireSignedPercent(int percent)
    {
        if (percent is < MinimumSignedPercent or > MaximumSignedPercent)
        {
            throw new ArgumentOutOfRangeException(
                nameof(percent),
                percent,
                $"Signed surface percents must be in {MinimumSignedPercent}…{MaximumSignedPercent}.");
        }
    }

    /// <summary>
    /// Determines whether a picture dial is at its neutral pass-through value, within
    /// <see cref="PictureDialTolerance"/>.
    /// </summary>
    /// <param name="value">The backend dial value.</param>
    /// <param name="neutral">The dial's neutral pass-through value.</param>
    /// <returns><see langword="true"/> when <paramref name="value"/> is within tolerance of <paramref name="neutral"/>.</returns>
    internal static bool IsNeutralDial(float value, float neutral) =>
        MathF.Abs(value - neutral) <= PictureDialTolerance;
}