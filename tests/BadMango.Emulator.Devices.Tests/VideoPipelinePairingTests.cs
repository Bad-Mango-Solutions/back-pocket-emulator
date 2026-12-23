// <copyright file="VideoPipelinePairingTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using System.Reflection;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

/// <summary>
/// Compiles stub pairing snippets against the built assemblies and checks CS1503 (§14.3).
/// The real-provider and catalog halves live in the rendering tests.
/// </summary>
[TestFixture]
public class VideoPipelinePairingTests
{
    private const string RgbProviderOnCompositeSource = """
        using BadMango.Emulator.Devices.Tests;

        public static class Probe
        {
            public static void Run()
            {
                var composite = new CompositeStubOutput();
                composite.TryAcquireLatestFrame(new RgbStubFrameProvider(), out _);
            }
        }
        """;

    private const string CompositeProviderOnRgbSource = """
        using BadMango.Emulator.Devices.Tests;

        public static class Probe
        {
            public static void Run()
            {
                var rgb = new RgbStubOutput();
                rgb.TryAcquireLatestFrame(new CompositeStubFrameProvider(), out _);
            }
        }
        """;

    private const string CompositeProviderOnCompositeSource = """
        using BadMango.Emulator.Devices.Tests;

        public static class Probe
        {
            public static void Run()
            {
                var composite = new CompositeStubOutput();
                composite.TryAcquireLatestFrame(new CompositeStubFrameProvider(), out _);
            }
        }
        """;

    private const string RgbProviderOnRgbSource = """
        using BadMango.Emulator.Devices.Tests;

        public static class Probe
        {
            public static void Run()
            {
                var rgb = new RgbStubOutput();
                rgb.TryAcquireLatestFrame(new RgbStubFrameProvider(), out _);
            }
        }
        """;

    private const string RgbProviderOnComposite560OutSource = """
        using BadMango.Emulator.Devices;
        using BadMango.Emulator.Rendering;

        public static class Probe
        {
            public static void Run()
            {
                var composite = new Composite560Out();
                composite.TryAcquireLatestFrame(new RgbFrameProvider(), out _);
            }
        }
        """;

    private const string NtscProviderOnRgbOutSource = """
        using BadMango.Emulator.Devices;
        using BadMango.Emulator.Rendering;

        public static class Probe
        {
            public static void Run()
            {
                var rgbOut = new RgbOut();
                rgbOut.TryAcquireLatestFrame(new NtscFrameProvider(), out _);
            }
        }
        """;

    private const string RgbProviderOnRgbOutSource = """
        using BadMango.Emulator.Devices;
        using BadMango.Emulator.Rendering;

        public static class Probe
        {
            public static void Run()
            {
                var rgbOut = new RgbOut();
                rgbOut.TryAcquireLatestFrame(new RgbFrameProvider(), out _);
            }
        }
        """;

    private const string GreyscaleProviderOnComposite560OutSource = """
        using BadMango.Emulator.Devices;
        using BadMango.Emulator.Rendering;

        public static class Probe
        {
            public static void Run()
            {
                var composite = new Composite560Out();
                composite.TryAcquireLatestFrame(new GreyscaleFrameProvider(), out _);
                composite.TryAcquireLatestFrame(new GreenscaleFrameProvider(), out _);
                composite.TryAcquireLatestFrame(new AmberscaleFrameProvider(), out _);
                composite.TryAcquireLatestFrame(new NtscFrameProvider(), out _);
            }
        }
        """;

    private static readonly MetadataReference[] References = CreateReferences();

    /// <summary>
    /// An RGB provider cannot be passed to a composite source.
    /// </summary>
    [Test]
    public void RgbProvider_OnCompositeSource_FailsWithCs1503()
    {
        AssertCs1503(RgbProviderOnCompositeSource);
    }

    /// <summary>
    /// A composite provider cannot be passed to an RGB source.
    /// </summary>
    [Test]
    public void CompositeProvider_OnRgbSource_FailsWithCs1503()
    {
        AssertCs1503(CompositeProviderOnRgbSource);
    }

    /// <summary>
    /// A composite provider compiles against a composite source.
    /// </summary>
    [Test]
    public void CompositeProvider_OnCompositeSource_Compiles()
    {
        AssertCompiles(CompositeProviderOnCompositeSource);
    }

    /// <summary>
    /// An RGB provider compiles against an RGB source.
    /// </summary>
    [Test]
    public void RgbProvider_OnRgbSource_Compiles()
    {
        AssertCompiles(RgbProviderOnRgbSource);
    }

    /// <summary>
    /// An RGB provider cannot be passed to the real composite output.
    /// </summary>
    [Test]
    public void RgbProvider_OnComposite560Out_FailsWithCs1503()
    {
        AssertCs1503(RgbProviderOnComposite560OutSource);
    }

    /// <summary>
    /// Every composite provider compiles against the real composite output.
    /// </summary>
    [Test]
    public void CompositeProviders_OnComposite560Out_Compile()
    {
        AssertCompiles(GreyscaleProviderOnComposite560OutSource);
    }

    /// <summary>
    /// An NTSC provider cannot be passed to the real RGB output.
    /// </summary>
    [Test]
    public void NtscProvider_OnRgbOut_FailsWithCs1503()
    {
        AssertCs1503(NtscProviderOnRgbOutSource);
    }

    /// <summary>
    /// The RGB provider compiles against the real RGB output.
    /// </summary>
    [Test]
    public void RgbProvider_OnRgbOut_Compiles()
    {
        AssertCompiles(RgbProviderOnRgbOutSource);
    }

    private static void AssertCs1503(string source)
    {
        Diagnostic[] errors = Compile(source);
        Assert.That(
            errors.Select(diagnostic => diagnostic.Id).ToArray(),
            Is.EqualTo(new[] { "CS1503" }),
            Format(errors));
    }

    private static void AssertCompiles(string source)
    {
        Diagnostic[] errors = Compile(source);
        Assert.That(errors, Is.Empty, Format(errors));
    }

    private static Diagnostic[] Compile(string source)
    {
        SyntaxTree tree = CSharpSyntaxTree.ParseText(
            source,
            new CSharpParseOptions(LanguageVersion.Preview));
        var compilation = CSharpCompilation.Create(
            "VideoPipelinePairingProbe",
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