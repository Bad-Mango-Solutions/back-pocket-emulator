// <copyright file="ProfileBootScanOptions.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Bus;

/// <summary>
/// Boot-scan options declared by a machine profile.
/// </summary>
public sealed class ProfileBootScanOptions
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ProfileBootScanOptions"/> class.
    /// </summary>
    /// <param name="skipEmptyDrives">
    /// <see langword="true"/> when scan-initiated boot should skip empty targets.
    /// </param>
    /// <param name="order">The optional custom boot order.</param>
    public ProfileBootScanOptions(bool skipEmptyDrives, IReadOnlyList<BootScanTarget> order)
    {
        this.SkipEmptyDrives = skipEmptyDrives;
        this.Order = order;
    }

    /// <summary>
    /// Gets a value indicating whether scan-initiated boot should skip empty targets.
    /// </summary>
    public bool SkipEmptyDrives { get; }

    /// <summary>
    /// Gets the custom scan-initiated boot order.
    /// </summary>
    public IReadOnlyList<BootScanTarget> Order { get; }
}