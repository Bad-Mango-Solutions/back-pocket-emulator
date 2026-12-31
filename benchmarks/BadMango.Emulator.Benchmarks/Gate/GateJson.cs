// <copyright file="GateJson.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Benchmarks.Gate;

using System.Text.Json;
using System.Text.Json.Serialization;

/// <summary>
/// JSON serializer options for gate files.
/// </summary>
internal static class GateJson
{
    /// <summary>
    /// Gets the indented camel-case serializer options.
    /// </summary>
    public static JsonSerializerOptions Options { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        PropertyNameCaseInsensitive = false,
        NumberHandling = JsonNumberHandling.Strict,
    };
}