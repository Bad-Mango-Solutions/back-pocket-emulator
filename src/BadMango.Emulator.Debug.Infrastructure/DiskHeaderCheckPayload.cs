// <copyright file="DiskHeaderCheckPayload.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Abstractions;

/// <summary>
/// JSON payload for <c>disk check</c>.
/// </summary>
/// <param name="Source"><c>image</c> or <c>drive</c>.</param>
/// <param name="Location">The image path or <c>slot:drive</c>.</param>
/// <param name="MediaBlocks">Blocks the media exposes, or <see langword="null"/> when the image has no block view.</param>
/// <param name="ErrorCount">Findings whose severity is <c>error</c>.</param>
/// <param name="WarningCount">Findings whose severity is <c>warning</c>.</param>
/// <param name="InfoCount">Findings whose severity is <c>info</c>.</param>
/// <param name="Findings">Every finding, errors first.</param>
public sealed record DiskHeaderCheckPayload(
    string Source,
    string Location,
    int? MediaBlocks,
    int ErrorCount,
    int WarningCount,
    int InfoCount,
    IReadOnlyList<DiskHeaderFindingPayload> Findings);