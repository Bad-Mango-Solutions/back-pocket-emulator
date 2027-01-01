// <copyright file="ThrowingCreatedPartition.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Tests.TestHelpers;

using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Created partition whose disposal throws a realistic host failure.
/// </summary>
internal sealed class ThrowingCreatedPartition : ID64CreatedPartition
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ThrowingCreatedPartition"/> class.
    /// </summary>
    /// <param name="machine">The constructed machine.</param>
    public ThrowingCreatedPartition(IMachine machine)
    {
        Machine = machine;
        Identity = Guid.NewGuid().ToString("n");
    }

    /// <inheritdoc />
    public string Identity { get; }

    /// <inheritdoc />
    public IMachine Machine { get; }

    /// <inheritdoc />
    public void Dispose() => throw new InvalidOperationException("destroy failed");
}