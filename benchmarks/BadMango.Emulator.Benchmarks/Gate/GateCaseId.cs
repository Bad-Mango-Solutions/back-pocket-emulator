// <copyright file="GateCaseId.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Benchmarks.Gate;

using System.Globalization;
using System.Reflection;

using BenchmarkDotNet.Parameters;
using BenchmarkDotNet.Running;

/// <summary>
/// Builds the stable identifier of one gate case.
/// </summary>
internal static class GateCaseId
{
    /// <summary>
    /// Builds the identifier for <paramref name="benchmarkCase"/>, applying a
    /// <see cref="GateVariantAttribute"/> prefix when the declaring type is a variant.
    /// </summary>
    /// <param name="benchmarkCase">The BenchmarkDotNet case.</param>
    /// <returns>The gate identifier.</returns>
    public static string FromBenchmarkCase(BenchmarkCase benchmarkCase)
    {
        ArgumentNullException.ThrowIfNull(benchmarkCase);
        Type declared = benchmarkCase.Descriptor.Type;
        GateVariantAttribute? variant = declared.GetCustomAttribute<GateVariantAttribute>();
        Type identityType = variant?.Original ?? declared;
        string id = Format(identityType, benchmarkCase.Descriptor.WorkloadMethod.Name, benchmarkCase.Parameters);
        return variant is null ? id : variant.Prefix + id;
    }

    /// <summary>
    /// Formats <c>FullTypeName.Method</c> and optional <c>|Name=Value</c> parameters.
    /// </summary>
    /// <param name="type">The type whose full name is recorded.</param>
    /// <param name="methodName">The benchmark method name.</param>
    /// <param name="parameters">The parameter combination, in declaration order.</param>
    /// <returns>The identifier without a variant prefix.</returns>
    public static string Format(Type type, string methodName, ParameterInstances parameters)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentException.ThrowIfNullOrEmpty(methodName);
        ArgumentNullException.ThrowIfNull(parameters);

        string id = type.FullName + "." + methodName;
        if (parameters.Count == 0)
        {
            return id;
        }

        var parts = new string[parameters.Count];
        for (int i = 0; i < parameters.Count; i++)
        {
            ParameterInstance parameter = parameters[i];
            parts[i] = parameter.Name + "=" + FormatValue(parameter.Value);
        }

        return id + "|" + string.Join(",", parts);
    }

    /// <summary>
    /// Removes a known variant prefix when present.
    /// </summary>
    /// <param name="id">The recorded identifier.</param>
    /// <returns>The original identifier.</returns>
    public static string WithoutPrefix(string id)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        if (id.StartsWith(GateConstants.CpuD64Prefix, StringComparison.Ordinal))
        {
            return id[GateConstants.CpuD64Prefix.Length..];
        }

        if (id.StartsWith(GateConstants.PartitionPrefix, StringComparison.Ordinal))
        {
            return id[GateConstants.PartitionPrefix.Length..];
        }

        return id;
    }

    private static string FormatValue(object? value)
    {
        if (value is null)
        {
            return string.Empty;
        }

        return value is IFormattable formattable
            ? formattable.ToString(null, CultureInfo.InvariantCulture) ?? string.Empty
            : Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
    }
}