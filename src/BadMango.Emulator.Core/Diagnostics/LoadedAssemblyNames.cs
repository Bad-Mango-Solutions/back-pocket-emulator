// <copyright file="LoadedAssemblyNames.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core.Diagnostics;

/// <summary>
/// Lists the simple names of assemblies loaded in the current process.
/// </summary>
public static class LoadedAssemblyNames
{
    /// <summary>
    /// Returns loaded assembly names in ordinal order.
    /// </summary>
    /// <returns>The distinct assembly names.</returns>
    public static IReadOnlyList<string> Read()
    {
        return AppDomain.CurrentDomain.GetAssemblies()
            .Select(static assembly => assembly.GetName().Name)
            .Where(static name => !string.IsNullOrEmpty(name))
            .Select(static name => name!)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(static name => name, StringComparer.Ordinal)
            .ToArray();
    }
}