// <copyright file="FrameProviderPairingTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering.Tests;

using System.Reflection;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

/// <summary>
/// Compiles the real providers against stub outputs and checks CS1503 (§14.3).
/// </summary>
[TestFixture]
public sealed class FrameProviderPairingTests
{
    private const string RgbProviderOnCompositeSource = """
        using BadMango.Emulator.Devices.Interfaces;
        using BadMango.Emulator.Rendering;
        using BadMango.Emulator.Rendering.Tests;

        public static class Probe
        {
            public static void Run()
            {
                var composite = new PairingStubOutput<ICompositeSignal>("composite");
                composite.TryAcquireLatestFrame(new RgbFrameProvider(), out _);
            }
        }
        """;

    private const string NtscProviderOnRgbSource = """
        using BadMango.Emulator.Devices.Interfaces;
        using BadMango.Emulator.Rendering;
        using BadMango.Emulator.Rendering.Tests;

        public static class Probe
        {
            public static void Run()
            {
                var rgbOut = new PairingStubOutput<IRgbSignal>("rgb");
                rgbOut.TryAcquireLatestFrame(new NtscFrameProvider(), out _);
            }
        }
        """;

    private const string ValidPairings = """
        using BadMango.Emulator.Devices.Interfaces;
        using BadMango.Emulator.Rendering;
        using BadMango.Emulator.Rendering.Tests;

        public static class Probe
        {
            public static void Run()
            {
                var composite = new PairingStubOutput<ICompositeSignal>("composite");
                composite.TryAcquireLatestFrame(new GreyscaleFrameProvider(), out _);
                composite.TryAcquireLatestFrame(new GreenscaleFrameProvider(), out _);
                composite.TryAcquireLatestFrame(new AmberscaleFrameProvider(), out _);
                composite.TryAcquireLatestFrame(new NtscFrameProvider(), out _);

                var rgbOut = new PairingStubOutput<IRgbSignal>("rgb");
                rgbOut.TryAcquireLatestFrame(new RgbFrameProvider(), out _);
            }
        }
        """;

    private static readonly MetadataReference[] References = CreateReferences();

    /// <summary>
    /// An RGB provider cannot be passed to a composite output.
    /// </summary>
    [Test]
    public void RgbProvider_OnCompositeOutput_FailsWithCs1503()
    {
        AssertCs1503(RgbProviderOnCompositeSource);
    }

    /// <summary>
    /// An NTSC provider cannot be passed to an RGB output.
    /// </summary>
    [Test]
    public void NtscProvider_OnRgbOutput_FailsWithCs1503()
    {
        AssertCs1503(NtscProviderOnRgbSource);
    }

    /// <summary>
    /// Every compatible provider compiles against its output.
    /// </summary>
    [Test]
    public void ValidPairings_Compile()
    {
        Diagnostic[] errors = Compile(ValidPairings);
        Assert.That(errors, Is.Empty, Format(errors));
    }

    private static void AssertCs1503(string source)
    {
        Diagnostic[] errors = Compile(source);
        Assert.That(
            errors.Select(diagnostic => diagnostic.Id).ToArray(),
            Is.EqualTo(new[] { "CS1503" }),
            Format(errors));
    }

    private static Diagnostic[] Compile(string source)
    {
        SyntaxTree tree = CSharpSyntaxTree.ParseText(
            source,
            new CSharpParseOptions(LanguageVersion.Preview));
        var compilation = CSharpCompilation.Create(
            "NtscFrameProviderPairingProbe",
            [tree],
            References,
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable));

        using var pe = new MemoryStream();
        Microsoft.CodeAnalysis.Emit.EmitResult result = compilation.Emit(pe);
        return result.Diagnostics
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .ToArray();
    }

    private static MetadataReference[] CreateReferences()
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string platform)
        {
            foreach (string path in platform.Split(Path.PathSeparator))
            {
                if (path.Length > 0)
                {
                    paths.Add(path);
                }
            }
        }

        foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (!assembly.IsDynamic && !string.IsNullOrEmpty(assembly.Location))
            {
                paths.Add(assembly.Location);
            }
        }

        return paths.Select(path => (MetadataReference)MetadataReference.CreateFromFile(path)).ToArray();
    }

    private static string Format(Diagnostic[] errors)
    {
        return string.Join(Environment.NewLine, errors.Select(diagnostic => diagnostic.ToString()));
    }
}