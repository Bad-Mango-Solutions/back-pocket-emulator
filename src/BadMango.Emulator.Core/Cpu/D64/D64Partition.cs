// <copyright file="D64Partition.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

using BadMango.Emulator.Bus.Interfaces;

/// <summary>
/// One attached guest partition held by <see cref="CpuD64"/>.
/// </summary>
internal sealed class D64Partition
{
    private D64PendingRequestedExit? pendingRequestedExit;

    /// <summary>
    /// Initializes a new instance of the <see cref="D64Partition"/> class.
    /// </summary>
    /// <param name="partitionIndex">The partition index, 1–16.</param>
    /// <param name="guestMode">The attached guest <c>MODE</c>.</param>
    /// <param name="cpu65C02State">The 65C02 state, or <see langword="null"/> for a D64 guest.</param>
    /// <param name="memory">The D64 guest memory, or <see langword="null"/> for a 65C02 guest.</param>
    public D64Partition(int partitionIndex, byte guestMode, D64Cpu65C02? cpu65C02State, ID64GuestMemory? memory)
    {
        Index = partitionIndex;
        GuestMode = guestMode;
        Cpu65C02State = cpu65C02State;
        GuestMemory = memory;
        GuestState = new byte[D64Constants.GuestStateRecordSize];
        ExitFrame = new byte[D64Constants.ExitFrameRecordSize];
        TrapPolicy = new byte[D64Constants.TrapPolicyRecordSize];
        FaultRecord = new byte[D64Constants.ExitFrameRecordSize];
        D64GuestStateRecord.Initialize(GuestState, guestMode);
        D64TrapPolicyRecord.Initialize(TrapPolicy);
        Mapping = CreateMapping(cpu65C02State, memory);
        PowerState = D64PartitionPowerState.Off;
        RunState = D64PartitionRunState.Created;
    }

    /// <summary>Gets the partition index.</summary>
    public int Index { get; }

    /// <summary>Gets the attached guest <c>MODE</c>.</summary>
    public byte GuestMode { get; }

    /// <summary>Gets the 65C02 state, or <see langword="null"/> for a D64 guest.</summary>
    public D64Cpu65C02? Cpu65C02State { get; }

    /// <summary>Gets the D64 guest memory, or <see langword="null"/> for a 65C02 guest.</summary>
    public ID64GuestMemory? GuestMemory { get; }

    /// <summary>Gets the guest-state record.</summary>
    public byte[] GuestState { get; }

    /// <summary>Gets the latest exit-frame record.</summary>
    public byte[] ExitFrame { get; }

    /// <summary>Gets or sets a value indicating whether an exit has happened.</summary>
    public bool HasExit { get; set; }

    /// <summary>Gets the trap-policy record.</summary>
    public byte[] TrapPolicy { get; }

    /// <summary>Gets or sets the firmware register file saved at guest entry.</summary>
    public D64CpuSnapshot? SavedFirmware { get; set; }

    /// <summary>Gets or sets the firmware continuation <c>PC</c>.</summary>
    public ulong FirmwareContinuation { get; set; }

    /// <summary>Gets the pending requested exit.</summary>
    public D64PendingRequestedExit? PendingRequestedExit => pendingRequestedExit;

    /// <summary>Gets or sets the accumulated D64 guest root ticks.</summary>
    public ulong GuestRootTicks { get; set; }

    /// <summary>Gets or sets the translation-invalidation callback.</summary>
    public Action? TranslationInvalidation { get; set; }

    /// <summary>Gets a value indicating whether this partition is a 65C02 guest.</summary>
    public bool IsCpu65C02 => GuestMode == D64Constants.Mode65C02;

    /// <summary>Gets the guest mapping used by service 10.</summary>
    public D64PartitionMapping Mapping { get; }

    /// <summary>Gets or sets the opaque partition identity.</summary>
    public string Identity { get; set; } = string.Empty;

    /// <summary>Gets or sets the constructed machine, if any.</summary>
    public IMachine? Machine { get; set; }

    /// <summary>Gets or sets the created-partition owner, if any.</summary>
    public ID64CreatedPartition? CreatedPartition { get; set; }

    /// <summary>Gets or sets the power state.</summary>
    public D64PartitionPowerState PowerState { get; set; }

    /// <summary>Gets or sets the run state.</summary>
    public D64PartitionRunState RunState { get; set; }

    /// <summary>Gets or sets the grant mask.</summary>
    public ulong Grants { get; set; }

    /// <summary>Gets or sets a value indicating whether power-on leaves the partition paused.</summary>
    public bool StartPaused { get; set; }

    /// <summary>Gets or sets the partition epoch.</summary>
    public ulong Epoch { get; set; }

    /// <summary>Gets the stored fault record.</summary>
    public byte[] FaultRecord { get; }

    /// <summary>Gets or sets a value indicating whether a fault record is stored.</summary>
    public bool HasFaultRecord { get; set; }

    /// <summary>
    /// Releases the constructed machine, if any.
    /// </summary>
    public void ReleaseMachine()
    {
        try
        {
            CreatedPartition?.Dispose();
        }
        finally
        {
            CreatedPartition = null;
            Machine = null;
        }
    }

    /// <summary>
    /// Records one pending requested exit.
    /// </summary>
    /// <param name="pending">The requested exit.</param>
    /// <returns><see langword="true"/> when the request was recorded.</returns>
    public bool TryRecordRequestedExit(D64PendingRequestedExit pending) =>
        Interlocked.CompareExchange(ref pendingRequestedExit, pending, null) is null;

    /// <summary>
    /// Takes the pending requested exit, if any.
    /// </summary>
    /// <returns>The pending request, or <see langword="null"/>.</returns>
    public D64PendingRequestedExit? TakeRequestedExit() =>
        Interlocked.Exchange(ref pendingRequestedExit, null);

    /// <summary>
    /// Clears any pending requested exit.
    /// </summary>
    public void ClearRequestedExit() => Interlocked.Exchange(ref pendingRequestedExit, null);

    private static D64PartitionMapping CreateMapping(D64Cpu65C02? cpu65C02State, ID64GuestMemory? memory)
    {
        if (memory is D64IdentityGuestMemory identity)
        {
            return new D64PartitionMapping(identity.Bytes);
        }

        if (cpu65C02State is not null)
        {
            return new D64PartitionMapping(cpu65C02State.Cpu.EventContext.Bus);
        }

        return new D64PartitionMapping(new byte[D64Constants.MappingPageSize]);
    }
}