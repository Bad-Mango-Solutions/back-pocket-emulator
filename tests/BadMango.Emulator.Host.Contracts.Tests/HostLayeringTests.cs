// <copyright file="HostLayeringTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host.Contracts.Tests;

using System.Reflection;
using System.Xml.Linq;

using BadMango.Emulator.Host;
using BadMango.Unit.Components;

/// <summary>
/// Protects Host and Systems from Avalonia and Systems from debugger assemblies.
/// </summary>
[TestFixture]
public class HostLayeringTests
{
    private static readonly string[] DebuggerProjects =
    [
        "BadMango.Emulator.Debug.Infrastructure",
        "BadMango.Emulator.Debug",
        "BadMango.Emulator.Debug.UI",
        "BadMango.Emulator.Debug.Mcp",
    ];

    private static readonly string[] ForbiddenUiProjects =
    [
        "BadMango.Emulator.Rendering.Avalonia",
        "BadMango.Emulator.Debug.UI",
        "BadMango.Emulator.UI",
        "BadMango.Emulator.TextEditor",
    ];

    /// <summary>
    /// Systems reaches Rendering and does not reach debugger assemblies.
    /// </summary>
    [Test]
    public void SystemsGraph_IncludesRenderingAndExcludesDebuggerAssemblies()
    {
        string root = RepositoryRoot.Locate();
        HashSet<string> graph = WalkProjectGraph(ProjectPath(root, "BadMango.Emulator.Systems"));

        Assert.Multiple(() =>
        {
            Assert.That(graph, Does.Contain("BadMango.Emulator.Rendering"));
            foreach (string debuggerProject in DebuggerProjects)
            {
                Assert.That(graph, Does.Not.Contain(debuggerProject));
            }
        });
    }

    /// <summary>
    /// Host references Systems directly, and the Host graph includes Systems and Rendering.
    /// </summary>
    [Test]
    public void HostGraph_IncludesSystemsAndRendering()
    {
        string root = RepositoryRoot.Locate();
        string hostProject = ProjectPath(root, "BadMango.Emulator.Host");
        HashSet<string> direct = ReadDirectProjectReferences(hostProject);
        HashSet<string> graph = WalkProjectGraph(hostProject);

        Assert.Multiple(() =>
        {
            Assert.That(direct, Does.Contain("BadMango.Emulator.Systems"));
            Assert.That(graph, Does.Contain("BadMango.Emulator.Systems"));
            Assert.That(graph, Does.Contain("BadMango.Emulator.Rendering"));
        });
    }

    /// <summary>
    /// Host, Systems, and the shared props files stay free of Avalonia and UI projects.
    /// </summary>
    [Test]
    public void HostAndSystems_DoNotReachAvaloniaOrUiProjects()
    {
        string root = RepositoryRoot.Locate();
        string systemsProject = ProjectPath(root, "BadMango.Emulator.Systems");
        string hostProject = ProjectPath(root, "BadMango.Emulator.Host");

        Assert.Multiple(() =>
        {
            AssertNoForbiddenUiReferences(WalkProjectFiles(systemsProject));
            AssertNoForbiddenUiReferences(WalkProjectFiles(hostProject));
            AssertNoForbiddenUiItems(Path.Join(root, "Directory.Build.props"));
            AssertNoForbiddenUiItems(Path.Join(root, "src", "Directory.Build.props"));
        });
    }

    /// <summary>
    /// <see cref="BadMango.Emulator.Systems.MachineFactory"/> lives in the Systems assembly.
    /// </summary>
    [Test]
    public void MachineFactory_IsInSystemsAssembly()
    {
        Assert.That(
            typeof(BadMango.Emulator.Systems.MachineFactory).Assembly.GetName().Name,
            Is.EqualTo("BadMango.Emulator.Systems"));
    }

    /// <summary>
    /// The Host assembly references Systems.
    /// </summary>
    [Test]
    public void HostAssembly_ReferencesSystems()
    {
        Assembly hostAssembly = typeof(InProcessHostSession).Assembly;
        Assert.That(hostAssembly.GetName().Name, Is.EqualTo("BadMango.Emulator.Host"));
        Assert.That(
            hostAssembly.GetReferencedAssemblies().Select(static name => name.Name),
            Does.Contain("BadMango.Emulator.Systems"));
    }

    private static string ProjectPath(string root, string projectName)
    {
        return Path.Join(root, "src", projectName, projectName + ".csproj");
    }

    private static HashSet<string> WalkProjectGraph(string projectPath)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string file in WalkProjectFiles(projectPath))
        {
            names.Add(Path.GetFileNameWithoutExtension(file));
        }

        return names;
    }

    private static HashSet<string> WalkProjectFiles(string projectPath)
    {
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<string>();
        pending.Push(NormalizePath(projectPath));

        while (pending.Count > 0)
        {
            string current = pending.Pop();
            if (!visited.Add(current))
            {
                continue;
            }

            if (!File.Exists(current))
            {
                Assert.Fail($"Referenced project file does not exist: {current}");
            }

            foreach (string referenced in ReadProjectReferencePaths(current))
            {
                pending.Push(referenced);
            }
        }

        return visited;
    }

    private static HashSet<string> ReadDirectProjectReferences(string projectPath)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string referenced in ReadProjectReferencePaths(projectPath))
        {
            names.Add(Path.GetFileNameWithoutExtension(referenced));
        }

        return names;
    }

    private static IEnumerable<string> ReadProjectReferencePaths(string projectPath)
    {
        XDocument document = XDocument.Load(projectPath);
        string projectDirectory = Path.GetDirectoryName(projectPath)
            ?? throw new InvalidOperationException($"Project path has no directory: {projectPath}");

        foreach (XElement reference in document.Descendants().Where(static element => element.Name.LocalName == "ProjectReference"))
        {
            string? include = (string?)reference.Attribute("Include") ?? (string?)reference.Attribute("Update");
            if (string.IsNullOrWhiteSpace(include))
            {
                continue;
            }

            string normalized = include.Replace('\\', '/');
            yield return NormalizePath(Path.GetFullPath(Path.Join(projectDirectory, normalized)));
        }
    }

    private static void AssertNoForbiddenUiReferences(IEnumerable<string> projectFiles)
    {
        foreach (string projectFile in projectFiles)
        {
            AssertNoForbiddenUiItems(projectFile);
        }
    }

    private static void AssertNoForbiddenUiItems(string projectFile)
    {
        if (!File.Exists(projectFile))
        {
            Assert.Fail($"Referenced project file does not exist: {projectFile}");
        }

        XDocument document = XDocument.Load(projectFile);
        foreach (XElement element in document.Descendants())
        {
            string localName = element.Name.LocalName;
            if (localName is not ("ProjectReference" or "PackageReference" or "Reference"))
            {
                continue;
            }

            string? include = (string?)element.Attribute("Include") ?? (string?)element.Attribute("Update");
            if (string.IsNullOrWhiteSpace(include))
            {
                continue;
            }

            string fileName = Path.GetFileName(include.Replace('\\', '/'));
            string packageOrFileName = localName == "PackageReference"
                ? include
                : Path.GetFileNameWithoutExtension(fileName);

            Assert.That(
                packageOrFileName.StartsWith("Avalonia", StringComparison.OrdinalIgnoreCase),
                Is.False,
                $"{projectFile} references Avalonia via {localName} '{include}'.");

            if (localName == "ProjectReference")
            {
                string projectName = Path.GetFileNameWithoutExtension(fileName);
                Assert.That(
                    ForbiddenUiProjects.Contains(projectName, StringComparer.OrdinalIgnoreCase),
                    Is.False,
                    $"{projectFile} references forbidden UI project '{projectName}'.");
            }
        }
    }

    private static string NormalizePath(string path)
    {
        return Path.GetFullPath(path.Replace('\\', '/'));
    }
}