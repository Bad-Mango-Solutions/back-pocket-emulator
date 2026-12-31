// <copyright file="GateCompareResult.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Benchmarks.Gate;

/// <summary>
/// The outcome of <see cref="GateComparer.Compare"/>.
/// </summary>
/// <param name="ExitCode">The process exit code.</param>
/// <param name="Report">The Markdown report.</param>
public sealed record GateCompareResult(int ExitCode, string Report);