// <copyright file="DriveStepResult.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Result of <see cref="IDriveLines.SetPhaseLines"/>.
/// </summary>
/// <param name="Kind">Whether the head moved, stayed, or the update was not a step.</param>
/// <param name="OldQuarterTrack">Quarter-track before the update.</param>
/// <param name="NewQuarterTrack">Quarter-track after the update.</param>
/// <param name="Delta">Requested quarter-track delta. Zero when the phase sequence does not step.</param>
/// <param name="Flushed"><see langword="true"/> when a dirty track was written before the head moved.</param>
public readonly record struct DriveStepResult(DriveStepKind Kind, int OldQuarterTrack, int NewQuarterTrack, int Delta, bool Flushed);