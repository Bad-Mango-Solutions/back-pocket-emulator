// <copyright file="ID64CreatedPartition.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

using BadMango.Emulator.Bus.Interfaces;

/// <summary>
/// One machine built by the Milestone 1 <c>Create</c> callout.
/// </summary>
public interface ID64CreatedPartition : IDisposable
{
    /// <summary>
    /// Gets the unique opaque partition identity string.
    /// </summary>
    string Identity { get; }

    /// <summary>
    /// Gets the constructed machine, left power Off after creation.
    /// </summary>
    IMachine Machine { get; }
}