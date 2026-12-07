// <copyright file="DebugJsonContext.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Abstractions;

using System.Text.Json.Serialization;

/// <summary>
/// The source-generated JSON context for debug session contracts.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UseStringEnumConverter = false)]
[JsonSerializable(typeof(RegisterSnapshot))]
[JsonSerializable(typeof(MemoryBlock))]
[JsonSerializable(typeof(DisassemblyLine))]
[JsonSerializable(typeof(Breakpoint))]
[JsonSerializable(typeof(Watchpoint))]
[JsonSerializable(typeof(RunCondition))]
[JsonSerializable(typeof(RunBudget))]
[JsonSerializable(typeof(RunResult))]
[JsonSerializable(typeof(MachineInfo))]
[JsonSerializable(typeof(ScreenTextSnapshot))]
[JsonSerializable(typeof(VideoStateSnapshot))]
[JsonSerializable(typeof(TypeKeysReceipt))]
[JsonSerializable(typeof(DiskGeometrySnapshot))]
[JsonSerializable(typeof(DiskDriveSnapshot))]
[JsonSerializable(typeof(DiskControllerSnapshot))]
[JsonSerializable(typeof(IReadOnlyList<DiskControllerSnapshot>))]
[JsonSerializable(typeof(ScreenTextWaitResult))]
[JsonSerializable(typeof(ScreenTextWaitReason))]
[JsonSerializable(typeof(StepReceipt))]
[JsonSerializable(typeof(ResetReceipt))]
[JsonSerializable(typeof(AbortReceipt))]
[JsonSerializable(typeof(MapTraceReceipt))]
[JsonSerializable(typeof(MapTraceLine))]
[JsonSerializable(typeof(MapTraceSwitch))]
[JsonSerializable(typeof(IReadOnlyList<MapTraceLine>))]
[JsonSerializable(typeof(IReadOnlyList<MapTraceSwitch>))]
[JsonSerializable(typeof(IReadOnlyList<DisassemblyLine>))]
[JsonSerializable(typeof(IReadOnlyList<Breakpoint>))]
[JsonSerializable(typeof(IReadOnlyList<Watchpoint>))]
[JsonSerializable(typeof(DebugEnvelope<RegisterSnapshot>))]
[JsonSerializable(typeof(DebugEnvelope<MemoryBlock>))]
[JsonSerializable(typeof(DebugEnvelope<DisassemblyLine>))]
[JsonSerializable(typeof(DebugEnvelope<IReadOnlyList<DisassemblyLine>>))]
[JsonSerializable(typeof(DebugEnvelope<Breakpoint>))]
[JsonSerializable(typeof(DebugEnvelope<IReadOnlyList<Breakpoint>>))]
[JsonSerializable(typeof(DebugEnvelope<Watchpoint>))]
[JsonSerializable(typeof(DebugEnvelope<IReadOnlyList<Watchpoint>>))]
[JsonSerializable(typeof(DebugEnvelope<RunCondition>))]
[JsonSerializable(typeof(DebugEnvelope<RunBudget>))]
[JsonSerializable(typeof(DebugEnvelope<RunResult>))]
[JsonSerializable(typeof(DebugEnvelope<MachineInfo>))]
[JsonSerializable(typeof(DebugEnvelope<StepReceipt>))]
[JsonSerializable(typeof(DebugEnvelope<ResetReceipt>))]
[JsonSerializable(typeof(DebugEnvelope<AbortReceipt>))]
[JsonSerializable(typeof(DebugEnvelope<MapTraceReceipt>))]
[JsonSerializable(typeof(DebugEnvelope<ScreenTextSnapshot>))]
[JsonSerializable(typeof(DebugEnvelope<VideoStateSnapshot>))]
[JsonSerializable(typeof(DebugEnvelope<TypeKeysReceipt>))]
[JsonSerializable(typeof(DebugEnvelope<DiskControllerSnapshot>))]
[JsonSerializable(typeof(DebugEnvelope<IReadOnlyList<DiskControllerSnapshot>>))]
[JsonSerializable(typeof(DiskFileSystemInfoPayload))]
[JsonSerializable(typeof(DiskFileSystemProbePayload))]
[JsonSerializable(typeof(IReadOnlyList<DiskFileSystemProbePayload>))]
[JsonSerializable(typeof(DiskContainerInfoPayload))]
[JsonSerializable(typeof(DiskTwoImgHeaderPayload))]
[JsonSerializable(typeof(DiskCopyHeaderPayload))]
[JsonSerializable(typeof(DiskSpaceInfoPayload))]
[JsonSerializable(typeof(DiskCatalogPayload))]
[JsonSerializable(typeof(DiskCatalogEntryPayload))]
[JsonSerializable(typeof(DiskCatalogTimestamp))]
[JsonSerializable(typeof(IReadOnlyList<DiskCatalogEntryPayload>))]
[JsonSerializable(typeof(DiskFilePayload))]
[JsonSerializable(typeof(DebugEnvelope<DiskFileSystemInfoPayload>))]
[JsonSerializable(typeof(DebugEnvelope<DiskCatalogPayload>))]
[JsonSerializable(typeof(DebugEnvelope<DiskFilePayload>))]
[JsonSerializable(typeof(DiskHeaderFindingPayload))]
[JsonSerializable(typeof(IReadOnlyList<DiskHeaderFindingPayload>))]
[JsonSerializable(typeof(DiskHeaderCheckPayload))]
[JsonSerializable(typeof(DiskHeaderPatchPayload))]
[JsonSerializable(typeof(IReadOnlyList<DiskHeaderPatchPayload>))]
[JsonSerializable(typeof(IReadOnlyList<string>))]
[JsonSerializable(typeof(DiskHeaderRepairPayload))]
[JsonSerializable(typeof(DebugEnvelope<DiskHeaderCheckPayload>))]
[JsonSerializable(typeof(DebugEnvelope<DiskHeaderRepairPayload>))]
public partial class DebugSessionJsonContext : JsonSerializerContext
{
}