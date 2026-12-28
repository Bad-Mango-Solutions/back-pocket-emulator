// <copyright file="PocketSerialCrFilter.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Shared §10.3 CR filter that drops a NUL or LF immediately after CR.
/// </summary>
/// <remarks>
/// The pending-CR flag survives across socket reads so a CR at the end of one read and a
/// NUL or LF at the start of the next still strip.
/// </remarks>
internal sealed class PocketSerialCrFilter
{
    private readonly bool stripNullAfterCr;
    private readonly bool stripLfAfterCr;
    private bool pendingCr;

    /// <summary>
    /// Initializes a new instance of the <see cref="PocketSerialCrFilter"/> class.
    /// </summary>
    /// <param name="stripNullAfterCr">Whether a NUL immediately after CR is dropped.</param>
    /// <param name="stripLfAfterCr">Whether an LF immediately after CR is dropped.</param>
    public PocketSerialCrFilter(bool stripNullAfterCr, bool stripLfAfterCr)
    {
        this.stripNullAfterCr = stripNullAfterCr;
        this.stripLfAfterCr = stripLfAfterCr;
    }

    /// <summary>
    /// Clears the pending-CR flag for a new connection.
    /// </summary>
    public void Reset() => pendingCr = false;

    /// <summary>
    /// Accepts one guest-visible byte after CR filtering.
    /// </summary>
    /// <param name="value">The candidate guest byte.</param>
    /// <returns>
    /// <see langword="true"/> when <paramref name="value"/> should be delivered to the guest;
    /// <see langword="false"/> when the byte is a stripped NUL or LF after CR.
    /// </returns>
    public bool Accept(byte value)
    {
        if (pendingCr)
        {
            pendingCr = false;
            if ((stripNullAfterCr && value == 0x00) || (stripLfAfterCr && value == 0x0A))
            {
                return false;
            }
        }

        pendingCr = value == 0x0D;
        return true;
    }
}