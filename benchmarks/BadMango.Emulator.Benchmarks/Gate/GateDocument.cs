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
    public required int SchemaVersion { get; set; }

    /// <summary>
    /// Gets or sets the profile name. The current profile is <c>gate-v1</c>.
    /// </summary>
    public required string Profile { get; set; }

    /// <summary>
    /// Gets or sets the UTC timestamp when the file was recorded.
    /// </summary>
    public required string RecordedAtUtc { get; set; }

    /// <summary>
    /// Gets or sets the full 40-character commit SHA of the recorded checkout.
    /// </summary>
    public required string Commit { get; set; }

    /// <summary>
    /// Gets or sets the machine and runtime environment.
    /// </summary>
    public required GateEnvironment Environment { get; set; }

    /// <summary>
    /// Gets or sets the fixed job settings.
    /// </summary>
    public required GateSettings Settings { get; set; }

    /// <summary>
    /// Gets or sets the per-case results, sorted by identifier.
    /// </summary>
    public required List<GateCaseResult> Results { get; set; }
}