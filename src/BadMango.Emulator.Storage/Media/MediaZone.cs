// <copyright file="MediaZone.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Storage.Media;

/// <summary>
/// One constant-density band of a <see cref="MediaFormat"/>: a run of cylinders that share a sector count.
/// </summary>
/// <param name="FirstCylinder">Zero-based cylinder where the band starts.</param>
/// <param name="CylinderCount">Number of cylinders in the band. Positive.</param>
/// <param name="SectorsPerTrack">Sectors on one side of one cylinder in the band. Positive.</param>
public readonly record struct MediaZone(int FirstCylinder, int CylinderCount, int SectorsPerTrack);