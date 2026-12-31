// <copyright file="GateCatalog.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Benchmarks.Gate;

using System.Reflection;

using BadMango.Emulator.Benchmarks.Bus;
using BadMango.Emulator.Benchmarks.Cpu;

using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Running;

/// <summary>
/// Discovers the benchmark classes and case identifiers that belong to the gate.
/// </summary>
public static class GateCatalog
{
    /// <summary>
    /// Returns every gate benchmark type in <paramref name="assembly"/>, ordered by full name.
    /// </summary>
    /// <param name="assembly">The benchmark assembly.</param>
    /// <returns>The types the recorder runs.</returns>
    public static IReadOnlyList<Type> DiscoverTypes(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        var types = new List<Type>();
        foreach (Type type in assembly.GetTypes())
        {
            if (!type.IsClass || type.IsAbstract)
            {
                continue;
            }

            bool inGateNamespace = type.Namespace is GateConstants.CpuNamespace or GateConstants.BusNamespace;
            bool variant = type.GetCustomAttribute<GateVariantAttribute>() is not null;
            if (!inGateNamespace && !variant)
            {
                continue;
            }

            if (!type.GetMethods().Any(method => method.GetCustomAttribute<BenchmarkAttribute>() is not null))
            {
                continue;
            }

            if (variant)
            {
                ValidateVariant(type);
            }

            types.Add(type);
        }

        types.Sort(static (left, right) => string.CompareOrdinal(left.FullName, right.FullName));
        return types;
    }

    /// <summary>
    /// Returns every gate case identifier in <paramref name="assembly"/>, in ordinal order.
    /// </summary>
    /// <param name="assembly">The benchmark assembly.</param>
    /// <returns>The recorded identifiers.</returns>
    public static IReadOnlyList<string> DiscoverIds(Assembly assembly)
    {
        var ids = new List<string>();
        foreach (Type type in DiscoverTypes(assembly))
        {
            BenchmarkRunInfo runInfo = BenchmarkConverter.TypeToBenchmarks(type, DefaultConfig.Instance);
            foreach (BenchmarkCase benchmarkCase in runInfo.BenchmarksCases)
            {
                ids.Add(GateCaseId.FromBenchmarkCase(benchmarkCase));
            }
        }

        ids.Sort(StringComparer.Ordinal);
        return ids;
    }

    /// <summary>
    /// Returns the 63 original case identifiers, excluding variant prefixes.
    /// </summary>
    /// <param name="assembly">The benchmark assembly.</param>
    /// <returns>The original identifiers in ordinal order.</returns>
    public static IReadOnlyList<string> OriginalIds(Assembly assembly)
    {
        return DiscoverIds(assembly)
            .Where(id => !id.StartsWith(GateConstants.CpuD64Prefix, StringComparison.Ordinal)
                && !id.StartsWith(GateConstants.PartitionPrefix, StringComparison.Ordinal))
            .ToArray();
    }

    /// <summary>
    /// Returns the candidate identifiers required by <paramref name="stage"/>.
    /// </summary>
    /// <param name="assembly">The benchmark assembly.</param>
    /// <param name="stage">The comparison stage.</param>
    /// <returns>The required candidate identifiers in ordinal order.</returns>
    public static IReadOnlyList<string> RequiredCandidateIds(Assembly assembly, string stage)
    {
        IReadOnlyList<string> original = OriginalIds(assembly);
        if (string.Equals(stage, "baseline", StringComparison.Ordinal))
        {
            return original;
        }

        var required = new List<string>(original);
        foreach (string id in original)
        {
            if (IsCpuStageVariantSource(id))
            {
                required.Add(GateConstants.CpuD64Prefix + id);
            }
        }

        if (string.Equals(stage, "cpu", StringComparison.Ordinal))
        {
            required.Sort(StringComparer.Ordinal);
            return required;
        }

        if (!string.Equals(stage, "partition", StringComparison.Ordinal))
        {
            throw new ArgumentOutOfRangeException(nameof(stage), stage, "Stage must be baseline, cpu, or partition.");
        }

        foreach (string id in original)
        {
            if (IsPartitionVariantSource(id))
            {
                required.Add(GateConstants.PartitionPrefix + id);
            }
        }

        required.Sort(StringComparer.Ordinal);
        return required;
    }

    private static bool IsCpuStageVariantSource(string id)
    {
        return id.StartsWith(typeof(FlagsTransferDispatchBenchmark).FullName + ".", StringComparison.Ordinal)
            || id.StartsWith(typeof(LoadStoreDispatchBenchmark).FullName + ".", StringComparison.Ordinal)
            || id.StartsWith(typeof(WorkloadMhzDispatchBenchmark).FullName + ".", StringComparison.Ordinal)
            || id.StartsWith(typeof(TrapCheckBenchmark).FullName + ".", StringComparison.Ordinal)
            || id.StartsWith(typeof(DevicePageLoopBenchmark).FullName + ".", StringComparison.Ordinal);
    }

    private static bool IsPartitionVariantSource(string id)
    {
        return id.StartsWith(typeof(WorkloadMhzDispatchBenchmark).FullName + ".", StringComparison.Ordinal)
            || id.StartsWith(typeof(TrapCheckBenchmark).FullName + ".", StringComparison.Ordinal)
            || id.StartsWith(typeof(DevicePageLoopBenchmark).FullName + ".", StringComparison.Ordinal);
    }

    private static void ValidateVariant(Type type)
    {
        GateVariantAttribute variant = type.GetCustomAttribute<GateVariantAttribute>()
            ?? throw new InvalidOperationException($"{type.FullName} is missing {nameof(GateVariantAttribute)}.");
        if (variant.Prefix is not (GateConstants.CpuD64Prefix or GateConstants.PartitionPrefix))
        {
            throw new InvalidOperationException(
                $"{type.FullName} uses unsupported gate prefix '{variant.Prefix}'.");
        }
    }
}