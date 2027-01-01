// <copyright file="CpuTestCpuKind.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Tests.TestHelpers;

/// <summary>
/// Selects whether a <see cref="CpuTestBase"/> fixture constructs a standalone 65C02
/// or a 65C02 created by <c>CpuD64.CreateCpu65C02State</c>.
/// </summary>
public enum CpuTestCpuKind
{
    /// <summary>Construct a standalone <c>Cpu65C02</c>.</summary>
    Standalone = 0,

    /// <summary>Construct the 65C02 through <c>CpuD64.CreateCpu65C02State</c>.</summary>
    CpuD64 = 1,
}