// <copyright file="EmuHostDependencyTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host.Server.Tests;

using System.Text.Json;

/// <summary>
/// emuhost must not depend on UI, Avalonia, or OpenAL packages.
/// </summary>
[TestFixture]
public sealed class EmuHostDependencyTests
{
    /// <summary>
    /// <c>emuhost.deps.json</c> lists none of the forbidden UI or host-audio packages.
    /// </summary>
    [Test]
    public void DepsJson_DoesNotListUiAvaloniaOrOpenAl()
    {
        string depsPath = Path.Join(AppContext.BaseDirectory, "emuhost.deps.json");
        Assert.That(File.Exists(depsPath), Is.True, $"Missing {depsPath}.");

        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(depsPath));
        JsonElement libraries = document.RootElement.GetProperty("libraries");
        var names = libraries.EnumerateObject().Select(static property => property.Name).ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(names, Does.Not.Contain("BadMango.Emulator.UI/1.0.0"));
            Assert.That(names, Does.Not.Contain("BadMango.Emulator.Rendering.Avalonia/1.0.0"));
            Assert.That(names, Does.Not.Contain("BadMango.Emulator.Debug.UI/1.0.0"));
            Assert.That(names.Any(static name => name.StartsWith("Avalonia", StringComparison.OrdinalIgnoreCase)), Is.False, string.Join(", ", names));
            Assert.That(names.Any(IsOpenAlPackage), Is.False, string.Join(", ", names));
        });
    }

    private static bool IsOpenAlPackage(string name)
    {
        return name.Contains("OpenAL", StringComparison.OrdinalIgnoreCase)
            || name.Contains("OpenTK", StringComparison.OrdinalIgnoreCase);
    }
}