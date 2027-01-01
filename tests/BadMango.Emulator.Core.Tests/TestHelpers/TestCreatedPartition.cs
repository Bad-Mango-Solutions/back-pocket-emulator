// <copyright file="TestCreatedPartition.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Tests.TestHelpers;

using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Created partition wrapper used by tests.
/// </summary>
internal sealed class TestCreatedPartition : ID64CreatedPartition
{
    /// <summary>
    /// Initializes a new instance of the <see cref="TestCreatedPartition"/> class.
    /// </summary>
    /// <param name="machine">The constructed machine.</param>
    public TestCreatedPartition(IMachine machine)
    {
        Machine = machine;
        Identity = Guid.NewGuid().ToString("n");
    }

    /// <inheritdoc />
    public string Identity { get; }

    /// <inheritdoc />
    public IMachine Machine { get; }

    /// <inheritdoc />
    public void Dispose() => Machine.Dispose();
}