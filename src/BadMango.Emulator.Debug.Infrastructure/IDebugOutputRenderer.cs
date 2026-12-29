// <copyright file="IDebugOutputRenderer.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Infrastructure;

using BadMango.Emulator.Debug.Abstractions;

/// <summary>
/// Writes one command result as either human text or an <c>emudbg/v1</c> JSON envelope.
/// </summary>
public interface IDebugOutputRenderer
{
    /// <summary>
    /// Gets a value indicating whether results are written as JSON envelopes.
    /// </summary>
    bool JsonOutput { get; }

    /// <summary>
    /// Gets the process <c>--max-cycles</c> budget, when one was supplied.
    /// </summary>
    ulong? DefaultMaxCycles { get; }

    /// <summary>
    /// Writes a register snapshot.
    /// </summary>
    /// <param name="output">The writer that receives the result.</param>
    /// <param name="snapshot">The registers to write.</param>
    void WriteRegisters(TextWriter output, RegisterSnapshot snapshot);

    /// <summary>
    /// Writes a memory block.
    /// </summary>
    /// <param name="output">The writer that receives the result.</param>
    /// <param name="block">The bytes to write.</param>
    void WriteMemory(TextWriter output, MemoryBlock block);

    /// <summary>
    /// Writes disassembly lines.
    /// </summary>
    /// <param name="output">The writer that receives the result.</param>
    /// <param name="lines">The lines to write.</param>
    void WriteDisassembly(TextWriter output, IReadOnlyList<DisassemblyLine> lines);

    /// <summary>
    /// Writes a run result.
    /// </summary>
    /// <param name="output">The writer that receives the result.</param>
    /// <param name="result">The run that finished.</param>
    void WriteRun(TextWriter output, RunResult result);

    /// <summary>
    /// Writes a step receipt.
    /// </summary>
    /// <param name="output">The writer that receives the result.</param>
    /// <param name="receipt">The step that finished.</param>
    void WriteStep(TextWriter output, StepReceipt receipt);

    /// <summary>
    /// Writes the current breakpoints.
    /// </summary>
    /// <param name="output">The writer that receives the result.</param>
    /// <param name="breakpoints">The breakpoints to write.</param>
    /// <param name="text">The human-readable listing used when JSON is off.</param>
    void WriteBreakpoints(TextWriter output, IReadOnlyList<Breakpoint> breakpoints, string text);

    /// <summary>
    /// Writes one breakpoint.
    /// </summary>
    /// <param name="output">The writer that receives the result.</param>
    /// <param name="breakpoint">The breakpoint to write.</param>
    /// <param name="text">The human-readable line used when JSON is off.</param>
    void WriteBreakpoint(TextWriter output, Breakpoint breakpoint, string text);

    /// <summary>
    /// Writes the current watchpoints.
    /// </summary>
    /// <param name="output">The writer that receives the result.</param>
    /// <param name="watchpoints">The watchpoints to write.</param>
    /// <param name="text">The human-readable listing used when JSON is off.</param>
    void WriteWatchpoints(TextWriter output, IReadOnlyList<Watchpoint> watchpoints, string text);

    /// <summary>
    /// Writes one watchpoint.
    /// </summary>
    /// <param name="output">The writer that receives the result.</param>
    /// <param name="watchpoint">The watchpoint to write.</param>
    /// <param name="text">The human-readable line used when JSON is off.</param>
    void WriteWatchpoint(TextWriter output, Watchpoint watchpoint, string text);

    /// <summary>
    /// Writes a disk-controller listing.
    /// </summary>
    /// <param name="output">The writer that receives the result.</param>
    /// <param name="controllers">The controllers to write.</param>
    /// <param name="text">The human-readable listing used when JSON is off.</param>
    /// <param name="forceJson">
    /// When <see langword="true"/>, write the envelope even if <see cref="JsonOutput"/> is false.
    /// <c>disk-drives --json</c> uses this.
    /// </param>
    void WriteDiskControllers(TextWriter output, IReadOnlyList<DiskControllerSnapshot> controllers, string text, bool forceJson = false);

    /// <summary>
    /// Writes a reset receipt.
    /// </summary>
    /// <param name="output">The writer that receives the result.</param>
    /// <param name="receipt">The reset that finished.</param>
    /// <param name="text">The human-readable lines used when JSON is off.</param>
    void WriteReset(TextWriter output, ResetReceipt receipt, string text);

    /// <summary>
    /// Writes the current abort reaction.
    /// </summary>
    /// <param name="output">The writer that receives the result.</param>
    /// <param name="receipt">The reaction now in effect.</param>
    /// <param name="text">The human-readable line used when JSON is off.</param>
    void WriteAbort(TextWriter output, AbortReceipt receipt, string text);

    /// <summary>
    /// Writes file-system detection details.
    /// </summary>
    /// <param name="output">The writer that receives the result.</param>
    /// <param name="payload">The detection payload.</param>
    /// <param name="text">The human-readable listing used when JSON is off.</param>
    /// <param name="forceJson">
    /// When <see langword="true"/>, write the envelope even if <see cref="JsonOutput"/> is false.
    /// <c>disk fsinfo --json</c> uses this.
    /// </param>
    void WriteDiskFileSystemInfo(TextWriter output, DiskFileSystemInfoPayload payload, string text, bool forceJson = false);

    /// <summary>
    /// Writes a catalog listing.
    /// </summary>
    /// <param name="output">The writer that receives the result.</param>
    /// <param name="payload">The catalog payload.</param>
    /// <param name="text">The human-readable listing used when JSON is off.</param>
    /// <param name="forceJson">
    /// When <see langword="true"/>, write the envelope even if <see cref="JsonOutput"/> is false.
    /// <c>disk cat --json</c> uses this.
    /// </param>
    void WriteDiskCatalog(TextWriter output, DiskCatalogPayload payload, string text, bool forceJson = false);

    /// <summary>
    /// Writes one file read.
    /// </summary>
    /// <param name="output">The writer that receives the result.</param>
    /// <param name="payload">The file payload.</param>
    /// <param name="text">The human-readable rendering used when JSON is off.</param>
    /// <param name="forceJson">
    /// When <see langword="true"/>, write the envelope even if <see cref="JsonOutput"/> is false.
    /// <c>disk read --json</c> uses this.
    /// </param>
    void WriteDiskFile(TextWriter output, DiskFilePayload payload, string text, bool forceJson = false);

    /// <summary>
    /// Writes header findings from <c>disk check</c>.
    /// </summary>
    /// <param name="output">The writer that receives the result.</param>
    /// <param name="payload">The findings payload.</param>
    /// <param name="text">The human-readable listing used when JSON is off.</param>
    /// <param name="forceJson">
    /// When <see langword="true"/>, write the envelope even if <see cref="JsonOutput"/> is false.
    /// <c>disk check --json</c> uses this.
    /// </param>
    void WriteDiskHeaderCheck(TextWriter output, DiskHeaderCheckPayload payload, string text, bool forceJson = false);

    /// <summary>
    /// Writes the byte patches from <c>disk repair</c>.
    /// </summary>
    /// <param name="output">The writer that receives the result.</param>
    /// <param name="payload">The repair payload.</param>
    /// <param name="text">The human-readable listing used when JSON is off.</param>
    /// <param name="forceJson">
    /// When <see langword="true"/>, write the envelope even if <see cref="JsonOutput"/> is false.
    /// <c>disk repair --json</c> uses this.
    /// </param>
    void WriteDiskHeaderRepair(TextWriter output, DiskHeaderRepairPayload payload, string text, bool forceJson = false);

    /// <summary>
    /// Writes the mapping-trace state and ring.
    /// </summary>
    /// <param name="output">The writer that receives the result.</param>
    /// <param name="receipt">Whether trace is on, the range, and the ring.</param>
    /// <param name="text">The human-readable listing used when JSON is off.</param>
    void WriteMapTrace(TextWriter output, MapTraceReceipt receipt, string text);

    /// <summary>
    /// Writes a PocketSerial <c>serial</c> command result.
    /// </summary>
    /// <param name="output">The writer that receives the result.</param>
    /// <param name="payload">The serial command payload.</param>
    /// <param name="text">The human-readable listing used when JSON is off.</param>
    /// <param name="forceJson">
    /// When <see langword="true"/>, write the envelope even if <see cref="JsonOutput"/> is false.
    /// <c>serial ... --json</c> uses this.
    /// </param>
    void WriteSerial(TextWriter output, SerialCommandPayload payload, string text, bool forceJson = false);
}