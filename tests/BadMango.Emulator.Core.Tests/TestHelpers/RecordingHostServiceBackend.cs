// <copyright file="RecordingHostServiceBackend.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Tests.TestHelpers;

using BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Test backend that records catalog arguments.
/// </summary>
internal sealed class RecordingHostServiceBackend : ID64HostServiceBackend
{
    /// <summary>Gets the last call, or <see langword="null"/>.</summary>
    public D64HostServiceCall? LastCall { get; private set; }

    /// <summary>Gets or sets a value indicating whether the next call throws.</summary>
    public bool ThrowOnExecute { get; set; }

    /// <inheritdoc />
    public D64HvCallError Execute(D64HostServiceCall call)
    {
        LastCall = call;
        if (ThrowOnExecute)
        {
            throw new InvalidOperationException("backend failed");
        }

        call.Result1 = 0x11;
        call.Result2 = 0x22;
        return D64HvCallError.None;
    }
}