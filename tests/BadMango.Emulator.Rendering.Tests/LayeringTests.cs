// <copyright file="LayeringTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering.Tests;

using System.Reflection;

/// <summary>
/// Architecture checks for video-pipeline layering (§14.26).
/// </summary>
[TestFixture]
public sealed class LayeringTests
{
    /// <summary>
    /// <c>BadMango.Emulator.Rendering</c> references no Avalonia assembly.
    /// </summary>
    [Test]
    public void RenderingAssembly_ReferencesNoAvalonia()
    {
        AssertNoAvaloniaReferences(Assembly.Load("BadMango.Emulator.Rendering"));
    }

    /// <summary>
    /// <c>BadMango.Emulator.Rendering</c> references no SkiaSharp assembly.
    /// </summary>
    [Test]
    public void RenderingAssembly_ReferencesNoSkiaSharp()
    {
        Assembly assembly = Assembly.Load("BadMango.Emulator.Rendering");
        string[] skiaReferences = assembly
            .GetReferencedAssemblies()
            .Select(reference => reference.Name ?? string.Empty)
            .Where(name => name.StartsWith("SkiaSharp", StringComparison.Ordinal))
            .ToArray();

        Assert.That(
            skiaReferences,
            Is.Empty,
            $"{assembly.GetName().Name} references {string.Join(", ", skiaReferences)}.");
    }

    /// <summary>
    /// <c>BadMango.Emulator.Devices</c> references no Avalonia assembly.
    /// </summary>
    [Test]
    public void DevicesAssembly_ReferencesNoAvalonia()
    {
        AssertNoAvaloniaReferences(Assembly.Load("BadMango.Emulator.Devices"));
    }

    private static void AssertNoAvaloniaReferences(Assembly assembly)
    {
        string[] avaloniaReferences = assembly
            .GetReferencedAssemblies()
            .Select(reference => reference.Name ?? string.Empty)
            .Where(name => name.StartsWith("Avalonia", StringComparison.Ordinal))
            .ToArray();

        Assert.That(
            avaloniaReferences,
            Is.Empty,
            $"{assembly.GetName().Name} references {string.Join(", ", avaloniaReferences)}.");
    }
}