// <copyright file="D64HostServiceCall.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Arguments and results of one catalog operation for services 1–8.
/// </summary>
public sealed class D64HostServiceCall
{
    /// <summary>
    /// Initializes a new instance of the <see cref="D64HostServiceCall"/> class.
    /// </summary>
    /// <param name="service">The service id.</param>
    /// <param name="operation">The operation id.</param>
    /// <param name="partitionIndex">The named partition index.</param>
    /// <param name="r2">Argument <c>R2</c>.</param>
    /// <param name="r3">Argument <c>R3</c>.</param>
    /// <param name="r4">Argument <c>R4</c>.</param>
    /// <param name="r5">Argument <c>R5</c>.</param>
    /// <param name="r6">Argument <c>R6</c>.</param>
    /// <param name="r7">Argument <c>R7</c>.</param>
    public D64HostServiceCall(
        ushort service,
        ushort operation,
        int partitionIndex,
        ulong r2,
        ulong r3,
        ulong r4,
        ulong r5,
        ulong r6,
        ulong r7)
    {
        Service = service;
        Operation = operation;
        PartitionIndex = partitionIndex;
        R2 = r2;
        R3 = r3;
        R4 = r4;
        R5 = r5;
        R6 = r6;
        R7 = r7;
    }

    /// <summary>Gets the service id.</summary>
    public ushort Service { get; }

    /// <summary>Gets the operation id.</summary>
    public ushort Operation { get; }

    /// <summary>Gets the named partition index.</summary>
    public int PartitionIndex { get; }

    /// <summary>Gets argument <c>R2</c>.</summary>
    public ulong R2 { get; }

    /// <summary>Gets argument <c>R3</c>.</summary>
    public ulong R3 { get; }

    /// <summary>Gets argument <c>R4</c>.</summary>
    public ulong R4 { get; }

    /// <summary>Gets argument <c>R5</c>.</summary>
    public ulong R5 { get; }

    /// <summary>Gets argument <c>R6</c>.</summary>
    public ulong R6 { get; }

    /// <summary>Gets argument <c>R7</c>.</summary>
    public ulong R7 { get; }

    /// <summary>Gets or sets result <c>R1</c>.</summary>
    public ulong Result1 { get; set; }

    /// <summary>Gets or sets result <c>R2</c>.</summary>
    public ulong Result2 { get; set; }

    /// <summary>Gets or sets result <c>R3</c>.</summary>
    public ulong Result3 { get; set; }

    /// <summary>Gets or sets result <c>R4</c>.</summary>
    public ulong Result4 { get; set; }

    /// <summary>Gets or sets result <c>R5</c>.</summary>
    public ulong Result5 { get; set; }
}