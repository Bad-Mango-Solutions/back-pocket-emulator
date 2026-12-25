// <copyright file="CrtShaderOptions.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering;

/// <summary>
/// CRT shader strengths for one subscriber. Defaults are Off.
/// </summary>
/// <remarks>
/// Strengths are floats in <c>[0, 1]</c>. User-facing Display Options and <c>video crt</c>
/// controls use integer percents <c>0…100</c> and map with <see cref="PercentToStrength"/>.
/// Named presets must match the published strength table. Callers that edit one field
/// should use the <c>With*</c> helpers so the preset becomes <see cref="CrtShaderPreset.Custom"/>
/// unless the result matches a named preset exactly.
/// </remarks>
public sealed record CrtShaderOptions
{
    /// <summary>
    /// Lowest user-facing strength percent.
    /// </summary>
    public const int MinimumPercent = 0;

    /// <summary>
    /// Highest user-facing strength percent.
    /// </summary>
    public const int MaximumPercent = 100;

    private readonly CrtShaderPreset preset = CrtShaderPreset.Off;
    private readonly float glowStrength;
    private readonly float curvatureStrength;
    private readonly float maskStrength;
    private readonly CrtMaskStyle maskStyle = CrtMaskStyle.ApertureGrille;

    /// <summary>
    /// Gets the Off preset: every strength is zero.
    /// </summary>
    public static CrtShaderOptions Off { get; } = new();

    /// <summary>
    /// Gets the Subtle preset.
    /// </summary>
    public static CrtShaderOptions Subtle { get; } = new()
    {
        Preset = CrtShaderPreset.Subtle,
        GlowStrength = 0.20f,
        CurvatureStrength = 0.08f,
        MaskStrength = 0.15f,
        MaskStyle = CrtMaskStyle.ApertureGrille,
    };

    /// <summary>
    /// Gets the Classic CRT preset.
    /// </summary>
    public static CrtShaderOptions Classic { get; } = new()
    {
        Preset = CrtShaderPreset.Classic,
        GlowStrength = 0.45f,
        CurvatureStrength = 0.22f,
        MaskStrength = 0.35f,
        MaskStyle = CrtMaskStyle.ApertureGrille,
    };

    /// <summary>
    /// Gets the named preset, or <see cref="CrtShaderPreset.Custom"/>.
    /// </summary>
    public CrtShaderPreset Preset
    {
        get => preset;
        init
        {
            RequirePreset(value);
            preset = value;
        }
    }

    /// <summary>
    /// Gets the phosphor glow strength in <c>[0, 1]</c>.
    /// </summary>
    public float GlowStrength
    {
        get => glowStrength;
        init
        {
            RequireStrength(value, nameof(GlowStrength));
            glowStrength = value;
        }
    }

    /// <summary>
    /// Gets the barrel-curvature strength in <c>[0, 1]</c>.
    /// </summary>
    public float CurvatureStrength
    {
        get => curvatureStrength;
        init
        {
            RequireStrength(value, nameof(CurvatureStrength));
            curvatureStrength = value;
        }
    }

    /// <summary>
    /// Gets the aperture-grille or shadow-mask strength in <c>[0, 1]</c>.
    /// </summary>
    public float MaskStrength
    {
        get => maskStrength;
        init
        {
            RequireStrength(value, nameof(MaskStrength));
            maskStrength = value;
        }
    }

    /// <summary>
    /// Gets the mask pattern used when <see cref="MaskStrength"/> is greater than zero.
    /// </summary>
    public CrtMaskStyle MaskStyle
    {
        get => maskStyle;
        init
        {
            RequireMaskStyle(value);
            maskStyle = value;
        }
    }

    /// <summary>
    /// Gets a value indicating whether the GPU pass is skipped.
    /// </summary>
    /// <value>
    /// <see langword="true"/> when glow, curvature, and mask strengths are all zero,
    /// including Custom records whose strengths are all zero.
    /// </value>
    public bool IsOff =>
        GlowStrength == 0f && CurvatureStrength == 0f && MaskStrength == 0f;

    /// <summary>
    /// Returns the options for a named preset.
    /// </summary>
    /// <param name="preset">The preset to select. <see cref="CrtShaderPreset.Custom"/> is rejected.</param>
    /// <returns>The matching named options record.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when <paramref name="preset"/> is not a defined named preset.
    /// </exception>
    public static CrtShaderOptions FromPreset(CrtShaderPreset preset) =>
        preset switch
        {
            CrtShaderPreset.Off => Off,
            CrtShaderPreset.Subtle => Subtle,
            CrtShaderPreset.Classic => Classic,
            _ => throw new ArgumentOutOfRangeException(
                nameof(preset),
                preset,
                "FromPreset accepts Off, Subtle, or Classic. Custom keeps the current strengths."),
        };

    /// <summary>
    /// Maps a user-facing integer percent in <c>0…100</c> to a shader strength in <c>[0, 1]</c>.
    /// </summary>
    /// <param name="percent">The integer percent.</param>
    /// <returns><c>percent / 100</c>.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="percent"/> is outside <c>0…100</c>.</exception>
    public static float PercentToStrength(int percent)
    {
        if (percent is < MinimumPercent or > MaximumPercent)
        {
            throw new ArgumentOutOfRangeException(
                nameof(percent),
                percent,
                $"CRT shader percents must be in {MinimumPercent}…{MaximumPercent}.");
        }

        return percent / 100f;
    }

    /// <summary>
    /// Maps a shader strength in <c>[0, 1]</c> to the nearest user-facing integer percent.
    /// </summary>
    /// <param name="strength">The shader strength.</param>
    /// <returns>The rounded percent in <c>0…100</c>.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when <paramref name="strength"/> is not finite or is outside <c>[0, 1]</c>.
    /// </exception>
    public static int StrengthToPercent(float strength)
    {
        RequireStrength(strength, nameof(strength));
        int percent = (int)Math.Round(strength * MaximumPercent, MidpointRounding.AwayFromZero);
        return percent < MinimumPercent
            ? MinimumPercent
            : percent > MaximumPercent
                ? MaximumPercent
                : percent;
    }

    /// <summary>
    /// Builds a Custom record from user-facing integer percents, snapping to a named preset when the result matches one.
    /// </summary>
    /// <param name="glowPercent">Glow percent in <c>0…100</c>.</param>
    /// <param name="curvaturePercent">Curvature percent in <c>0…100</c>.</param>
    /// <param name="maskPercent">Mask percent in <c>0…100</c>.</param>
    /// <param name="maskStyle">The mask pattern.</param>
    /// <returns>A validated options record.</returns>
    public static CrtShaderOptions FromPercents(
        int glowPercent,
        int curvaturePercent,
        int maskPercent,
        CrtMaskStyle maskStyle) =>
        FromStrengths(
            PercentToStrength(glowPercent),
            PercentToStrength(curvaturePercent),
            PercentToStrength(maskPercent),
            maskStyle);

    /// <summary>
    /// Builds options from strengths, snapping to a named preset when the result matches one.
    /// </summary>
    /// <param name="glowStrength">Glow strength in <c>[0, 1]</c>.</param>
    /// <param name="curvatureStrength">Curvature strength in <c>[0, 1]</c>.</param>
    /// <param name="maskStrength">Mask strength in <c>[0, 1]</c>.</param>
    /// <param name="maskStyle">The mask pattern.</param>
    /// <returns>A validated options record.</returns>
    public static CrtShaderOptions FromStrengths(
        float glowStrength,
        float curvatureStrength,
        float maskStrength,
        CrtMaskStyle maskStyle)
    {
        var candidate = new CrtShaderOptions
        {
            Preset = CrtShaderPreset.Custom,
            GlowStrength = glowStrength,
            CurvatureStrength = curvatureStrength,
            MaskStrength = maskStrength,
            MaskStyle = maskStyle,
        };
        return SnapPreset(candidate);
    }

    /// <summary>
    /// Rejects a named preset whose strengths or mask style do not match the published table.
    /// </summary>
    /// <returns>This instance when it is consistent.</returns>
    /// <exception cref="ArgumentException">Thrown when a named preset does not match its table.</exception>
    public CrtShaderOptions EnsureConsistent()
    {
        if (Preset == CrtShaderPreset.Custom)
        {
            return this;
        }

        CrtShaderOptions named = FromPreset(Preset);
        if (GlowStrength == named.GlowStrength
            && CurvatureStrength == named.CurvatureStrength
            && MaskStrength == named.MaskStrength
            && MaskStyle == named.MaskStyle)
        {
            return this;
        }

        throw new ArgumentException(
            $"Preset {Preset} requires glow {named.GlowStrength}, curvature {named.CurvatureStrength}, mask {named.MaskStrength}, and style {named.MaskStyle}.",
            nameof(Preset));
    }

    /// <summary>
    /// Returns a copy that uses <paramref name="selectedPreset"/>. Custom keeps the current strengths.
    /// </summary>
    /// <param name="selectedPreset">The preset to apply.</param>
    /// <returns>The named preset record, or this record marked Custom.</returns>
    public CrtShaderOptions WithPreset(CrtShaderPreset selectedPreset) =>
        selectedPreset == CrtShaderPreset.Custom
            ? this with { Preset = CrtShaderPreset.Custom }
            : FromPreset(selectedPreset);

    /// <summary>
    /// Returns a copy with a new glow strength. The preset becomes Custom unless the result matches a named preset.
    /// </summary>
    /// <param name="newGlowStrength">Glow strength in <c>[0, 1]</c>.</param>
    /// <returns>The updated options.</returns>
    public CrtShaderOptions WithGlowStrength(float newGlowStrength) =>
        SnapPreset(this with { Preset = CrtShaderPreset.Custom, GlowStrength = newGlowStrength });

    /// <summary>
    /// Returns a copy with a new curvature strength. The preset becomes Custom unless the result matches a named preset.
    /// </summary>
    /// <param name="newCurvatureStrength">Curvature strength in <c>[0, 1]</c>.</param>
    /// <returns>The updated options.</returns>
    public CrtShaderOptions WithCurvatureStrength(float newCurvatureStrength) =>
        SnapPreset(this with { Preset = CrtShaderPreset.Custom, CurvatureStrength = newCurvatureStrength });

    /// <summary>
    /// Returns a copy with a new mask strength. The preset becomes Custom unless the result matches a named preset.
    /// </summary>
    /// <param name="newMaskStrength">Mask strength in <c>[0, 1]</c>.</param>
    /// <returns>The updated options.</returns>
    public CrtShaderOptions WithMaskStrength(float newMaskStrength) =>
        SnapPreset(this with { Preset = CrtShaderPreset.Custom, MaskStrength = newMaskStrength });

    /// <summary>
    /// Returns a copy with a new mask style. The preset becomes Custom unless the result matches a named preset.
    /// </summary>
    /// <param name="newMaskStyle">The mask pattern.</param>
    /// <returns>The updated options.</returns>
    public CrtShaderOptions WithMaskStyle(CrtMaskStyle newMaskStyle) =>
        SnapPreset(this with { Preset = CrtShaderPreset.Custom, MaskStyle = newMaskStyle });

    /// <summary>
    /// Returns a copy with glow set from a user-facing percent.
    /// </summary>
    /// <param name="percent">Glow percent in <c>0…100</c>.</param>
    /// <returns>The updated options.</returns>
    public CrtShaderOptions WithGlowPercent(int percent) => WithGlowStrength(PercentToStrength(percent));

    /// <summary>
    /// Returns a copy with curvature set from a user-facing percent.
    /// </summary>
    /// <param name="percent">Curvature percent in <c>0…100</c>.</param>
    /// <returns>The updated options.</returns>
    public CrtShaderOptions WithCurvaturePercent(int percent) =>
        WithCurvatureStrength(PercentToStrength(percent));

    /// <summary>
    /// Returns a copy with mask strength set from a user-facing percent.
    /// </summary>
    /// <param name="percent">Mask percent in <c>0…100</c>.</param>
    /// <returns>The updated options.</returns>
    public CrtShaderOptions WithMaskPercent(int percent) => WithMaskStrength(PercentToStrength(percent));

    private static CrtShaderOptions SnapPreset(CrtShaderOptions candidate)
    {
        if (Matches(candidate, Off))
        {
            return Off;
        }

        if (Matches(candidate, Subtle))
        {
            return Subtle;
        }

        return Matches(candidate, Classic) ? Classic : candidate with { Preset = CrtShaderPreset.Custom };
    }

    private static bool Matches(CrtShaderOptions left, CrtShaderOptions right) =>
        left.GlowStrength == right.GlowStrength
        && left.CurvatureStrength == right.CurvatureStrength
        && left.MaskStrength == right.MaskStrength
        && left.MaskStyle == right.MaskStyle;

    private static void RequireStrength(float value, string paramName)
    {
        if (!float.IsFinite(value) || value < 0f || value > 1f)
        {
            throw new ArgumentOutOfRangeException(
                paramName,
                value,
                "CRT shader strengths must be finite values in [0, 1].");
        }
    }

    private static void RequirePreset(CrtShaderPreset value)
    {
        if (value is not (CrtShaderPreset.Off or CrtShaderPreset.Subtle or CrtShaderPreset.Classic or CrtShaderPreset.Custom))
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, "Unknown CRT shader preset.");
        }
    }

    private static void RequireMaskStyle(CrtMaskStyle value)
    {
        if (value is not (CrtMaskStyle.ApertureGrille or CrtMaskStyle.ShadowMask))
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, "Unknown CRT mask style.");
        }
    }
}