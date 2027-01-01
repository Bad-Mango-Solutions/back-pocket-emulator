// <copyright file="AssemblyInformationalVersion.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core.Diagnostics;

using System.Reflection;

/// <summary>
/// Reads an assembly's informational version, falling back to the assembly version.
/// </summary>
public static class AssemblyInformationalVersion
{
    /// <summary>
    /// Returns the informational version of <paramref name="assembly"/>.
    /// </summary>
    /// <param name="assembly">The assembly to inspect.</param>
    /// <returns>The informational version, the assembly version, or <c>Unknown</c>.</returns>
    public static string Read(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        string version = assembly.GetName().Version?.ToString() ?? "Unknown";
        string? informational = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;
        return string.IsNullOrWhiteSpace(informational) ? version : informational;
    }
}