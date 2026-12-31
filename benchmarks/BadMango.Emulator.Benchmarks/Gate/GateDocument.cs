// <copyright file="GateDocument.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Benchmarks.Gate;

/// <summary>
/// One recorded or candidate Milestone 1 gate result file.
/// </summary>
public sealed class GateDocument
{
    /// <summary>
    /// Gets or sets the schema version. The current version is 1.
    /// </summary>
    public int SchemaVersion { get; set; }

    /// <summary>
    /// Gets or sets the profile name. The current profile is <c>gate-v1</c>.
    /// </summary>
    public string Profile { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the UTC timestamp when the file was recorded.
    /// </summary>
    public string RecordedAtUtc { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the full 40-character commit SHA of the recorded checkout.
    /// </summary>
    public string Commit { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the machine and runtime environment.
    /// </summary>
    public GateEnvironment Environment { get; set; } = new();

    /// <summary>
    /// Gets or sets the fixed job settings.
    /// </summary>
    public GateSettings Settings { get; set; } = new();

    /// <summary>
    /// Gets or sets the per-case results, sorted by identifier.
    /// </summary>
    public List<GateCaseResult> Results { get; set; } = [];
}