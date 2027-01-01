// <copyright file="D64CreatedPartition.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Systems;

using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Machine built by the Milestone 1 <c>Create</c> callout.
/// </summary>
internal sealed class D64CreatedPartition : ID64CreatedPartition
{
    private bool disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="D64CreatedPartition"/> class.
    /// </summary>
    /// <param name="machine">The constructed machine.</param>
    public D64CreatedPartition(IMachine machine)
    {
        ArgumentNullException.ThrowIfNull(machine);
        Machine = machine;
        Identity = Guid.NewGuid().ToString("n");
    }

    /// <inheritdoc />
    public string Identity { get; }

    /// <inheritdoc />
    public IMachine Machine { get; }

    /// <inheritdoc />
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        Machine.Dispose();
        disposed = true;
    }
}