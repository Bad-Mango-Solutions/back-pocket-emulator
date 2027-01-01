// <copyright file="HostProcessRun.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Unit.Components;

/// <summary>
/// Captured result of a host child process.
/// </summary>
/// <param name="Exited">Whether the process exited before the wait timeout.</param>
/// <param name="ExitCode">The process exit code when <paramref name="Exited"/> is <see langword="true"/>; otherwise <c>-1</c>.</param>
/// <param name="Stdout">Captured standard output.</param>
/// <param name="Stderr">Captured standard error.</param>
public readonly record struct HostProcessRun(bool Exited, int ExitCode, string Stdout, string Stderr);