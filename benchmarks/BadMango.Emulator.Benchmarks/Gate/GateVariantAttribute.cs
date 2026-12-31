// <copyright file="GateVariantAttribute.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Benchmarks.Gate;

/// <summary>
/// Marks a benchmark class as a Milestone 1 gate variant of an original case class.
/// </summary>
/// <remarks>
/// Allowed prefixes are <c>CpuD64/</c> and <c>Partition/</c>. The marked class uses the
/// same benchmark method names and parameters as <see cref="Original"/>. Recorded IDs
/// are the prefix followed by the ID the method would have on the original class.
/// </remarks>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class GateVariantAttribute : Attribute
{
    /// <summary>
    /// Initializes a new instance of the <see cref="GateVariantAttribute"/> class.
    /// </summary>
    /// <param name="prefix">The recorded ID prefix, including the trailing slash.</param>
    /// <param name="original">The original benchmark class whose IDs this variant reuses.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="prefix"/> is null or empty.</exception>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="original"/> is null.</exception>
    public GateVariantAttribute(string prefix, Type original)
    {
        ArgumentException.ThrowIfNullOrEmpty(prefix);
        ArgumentNullException.ThrowIfNull(original);
        Prefix = prefix;
        Original = original;
    }

    /// <summary>
    /// Gets the recorded ID prefix, including the trailing slash.
    /// </summary>
    public string Prefix { get; }

    /// <summary>
    /// Gets the original benchmark class whose method IDs this variant reuses.
    /// </summary>
    public Type Original { get; }
}