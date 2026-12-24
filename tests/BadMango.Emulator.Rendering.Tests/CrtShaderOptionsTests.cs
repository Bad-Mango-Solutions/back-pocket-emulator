// <copyright file="CrtShaderOptionsTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering.Tests;

/// <summary>
/// CRT shader options, presets, validation, and integer percent mapping.
/// </summary>
[TestFixture]
public sealed class CrtShaderOptionsTests
{
    /// <summary>
    /// Defaults and the Off preset skip the GPU pass.
    /// </summary>
    [Test]
    public void Off_IsDefaultAndSkipsThePass()
    {
        var options = new CrtShaderOptions();

        Assert.Multiple(() =>
        {
            Assert.That(options.IsOff, Is.True);
            Assert.That(options.Preset, Is.EqualTo(CrtShaderPreset.Off));
            Assert.That(CrtShaderOptions.Off.IsOff, Is.True);
            Assert.That(CrtShaderOptions.Off.MaskStyle, Is.EqualTo(CrtMaskStyle.ApertureGrille));
        });
    }

    /// <summary>
    /// Named presets match the published strength table.
    /// </summary>
    [Test]
    public void NamedPresets_MatchThePublishedTable()
    {
        Assert.Multiple(() =>
        {
            Assert.That(CrtShaderOptions.Subtle.Preset, Is.EqualTo(CrtShaderPreset.Subtle));
            Assert.That(CrtShaderOptions.Subtle.GlowStrength, Is.EqualTo(0.20f));
            Assert.That(CrtShaderOptions.Subtle.CurvatureStrength, Is.EqualTo(0.08f));
            Assert.That(CrtShaderOptions.Subtle.MaskStrength, Is.EqualTo(0.15f));
            Assert.That(CrtShaderOptions.Subtle.MaskStyle, Is.EqualTo(CrtMaskStyle.ApertureGrille));
            Assert.That(CrtShaderOptions.Subtle.IsOff, Is.False);

            Assert.That(CrtShaderOptions.Classic.Preset, Is.EqualTo(CrtShaderPreset.Classic));
            Assert.That(CrtShaderOptions.Classic.GlowStrength, Is.EqualTo(0.45f));
            Assert.That(CrtShaderOptions.Classic.CurvatureStrength, Is.EqualTo(0.22f));
            Assert.That(CrtShaderOptions.Classic.MaskStrength, Is.EqualTo(0.35f));
            Assert.That(CrtShaderOptions.Classic.MaskStyle, Is.EqualTo(CrtMaskStyle.ApertureGrille));
        });
    }

    /// <summary>
    /// Non-finite and out-of-range strengths are rejected.
    /// </summary>
    /// <param name="value">The invalid strength.</param>
    [TestCase(float.NaN)]
    [TestCase(float.PositiveInfinity)]
    [TestCase(float.NegativeInfinity)]
    [TestCase(-0.01f)]
    [TestCase(1.01f)]
    public void Strengths_RejectNonFiniteAndOutOfRangeValues(float value)
    {
        Assert.Multiple(() =>
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => _ = new CrtShaderOptions { GlowStrength = value });
            Assert.Throws<ArgumentOutOfRangeException>(() => _ = new CrtShaderOptions { CurvatureStrength = value });
            Assert.Throws<ArgumentOutOfRangeException>(() => _ = new CrtShaderOptions { MaskStrength = value });
        });
    }

    /// <summary>
    /// Unknown enum values are rejected.
    /// </summary>
    [Test]
    public void Enums_RejectUnknownValues()
    {
        Assert.Multiple(() =>
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => _ = new CrtShaderOptions { Preset = (CrtShaderPreset)99 });
            Assert.Throws<ArgumentOutOfRangeException>(() => _ = new CrtShaderOptions { MaskStyle = (CrtMaskStyle)99 });
        });
    }

    /// <summary>
    /// A named preset whose strengths do not match the table is rejected.
    /// </summary>
    [Test]
    public void NamedPreset_RejectsMismatchedStrengths()
    {
        var mismatched = new CrtShaderOptions
        {
            Preset = CrtShaderPreset.Subtle,
            GlowStrength = 0.50f,
            CurvatureStrength = 0.08f,
            MaskStrength = 0.15f,
        };

        Assert.Throws<ArgumentException>(() => mismatched.EnsureConsistent());
    }

    /// <summary>
    /// Editing one strength marks Custom unless the result matches a named preset.
    /// </summary>
    [Test]
    public void WithGlowStrength_MarksCustomUnlessANamedPresetMatches()
    {
        CrtShaderOptions custom = CrtShaderOptions.Classic.WithGlowStrength(0.10f);
        CrtShaderOptions snapped = CrtShaderOptions.Off.WithGlowPercent(20).WithCurvaturePercent(8).WithMaskPercent(15);

        Assert.Multiple(() =>
        {
            Assert.That(custom.Preset, Is.EqualTo(CrtShaderPreset.Custom));
            Assert.That(custom.GlowStrength, Is.EqualTo(0.10f));
            Assert.That(custom.CurvatureStrength, Is.EqualTo(0.22f));
            Assert.That(snapped, Is.EqualTo(CrtShaderOptions.Subtle));
        });
    }

    /// <summary>
    /// Selecting Custom keeps the current strengths even when they match a named preset.
    /// </summary>
    [Test]
    public void WithPreset_Custom_KeepsStrengthsWithoutSnapping()
    {
        CrtShaderOptions custom = CrtShaderOptions.Classic.WithPreset(CrtShaderPreset.Custom);

        Assert.Multiple(() =>
        {
            Assert.That(custom.Preset, Is.EqualTo(CrtShaderPreset.Custom));
            Assert.That(custom.GlowStrength, Is.EqualTo(CrtShaderOptions.Classic.GlowStrength));
            Assert.That(custom.CurvatureStrength, Is.EqualTo(CrtShaderOptions.Classic.CurvatureStrength));
            Assert.That(custom.MaskStrength, Is.EqualTo(CrtShaderOptions.Classic.MaskStrength));
        });
    }

    /// <summary>
    /// Integer percents map onto the 0.0..1.0 strength range used by #1060.
    /// </summary>
    [Test]
    public void Percents_MapToUnitStrengths()
    {
        Assert.Multiple(() =>
        {
            Assert.That(CrtShaderOptions.PercentToStrength(0), Is.EqualTo(0f));
            Assert.That(CrtShaderOptions.PercentToStrength(45), Is.EqualTo(0.45f));
            Assert.That(CrtShaderOptions.PercentToStrength(100), Is.EqualTo(1f));
            Assert.That(CrtShaderOptions.StrengthToPercent(0.45f), Is.EqualTo(45));
            Assert.Throws<ArgumentOutOfRangeException>(() => CrtShaderOptions.PercentToStrength(-1));
            Assert.Throws<ArgumentOutOfRangeException>(() => CrtShaderOptions.PercentToStrength(101));
        });
    }

    /// <summary>
    /// Custom with every strength at zero is Off for presentation.
    /// </summary>
    [Test]
    public void CustomWithZeroStrengths_IsOffForPresentation()
    {
        var customOff = new CrtShaderOptions
        {
            Preset = CrtShaderPreset.Custom,
            MaskStyle = CrtMaskStyle.ShadowMask,
        };

        Assert.That(customOff.IsOff, Is.True);
    }

    /// <summary>
    /// FromPreset rejects Custom and returns the named records.
    /// </summary>
    [Test]
    public void FromPreset_ReturnsNamedRecords()
    {
        Assert.Multiple(() =>
        {
            Assert.That(CrtShaderOptions.FromPreset(CrtShaderPreset.Off), Is.SameAs(CrtShaderOptions.Off));
            Assert.That(CrtShaderOptions.FromPreset(CrtShaderPreset.Classic), Is.SameAs(CrtShaderOptions.Classic));
            Assert.Throws<ArgumentOutOfRangeException>(() => CrtShaderOptions.FromPreset(CrtShaderPreset.Custom));
        });
    }
}