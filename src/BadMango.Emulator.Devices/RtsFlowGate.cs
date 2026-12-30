// <copyright file="RtsFlowGate.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Shared honor-RTS receive gate. Flow control stays disarmed until the guest first asserts RTS.
/// </summary>
/// <remarks>
/// A new gate is unarmed with RTS recorded as deasserted. The owner serializes access; this type
/// takes no lock.
/// </remarks>
internal sealed class RtsFlowGate
{
    private readonly bool honorRts;
    private bool armed;
    private bool rtsAsserted;

    /// <summary>
    /// Initializes a new instance of the <see cref="RtsFlowGate"/> class.
    /// </summary>
    /// <param name="honorRts">Whether RTS flow control is honored once the gate is armed.</param>
    public RtsFlowGate(bool honorRts)
    {
        this.honorRts = honorRts;
    }

    /// <summary>
    /// Gets a value indicating whether inbound data may proceed.
    /// </summary>
    public bool AllowsReceive => !honorRts || !armed || rtsAsserted;

    /// <summary>
    /// Records the current RTS state and arms the gate when RTS is asserted.
    /// </summary>
    /// <param name="asserted">Whether guest RTS is asserted.</param>
    public void Update(bool asserted)
    {
        rtsAsserted = asserted;
        if (asserted)
        {
            armed = true;
        }
    }

    /// <summary>
    /// Clears the armed flag and the recorded RTS state.
    /// </summary>
    public void Reset()
    {
        armed = false;
        rtsAsserted = false;
    }
}