// <copyright file="HostVideoOutputInfo.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host.Contracts;

/// <summary>
/// One live video output on a machine.
/// </summary>
/// <param name="Name">The output name, such as <c>composite</c> or <c>rgb</c>.</param>
/// <param name="Index">The 0-based index among that machine's live outputs.</param>
/// <param name="Kind">The signal kind this output publishes.</param>
public sealed record HostVideoOutputInfo(
    string Name,
    int Index,
    HostVideoKind Kind);