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
    /// <param name="removableMediaPrecedence">
    /// <see langword="true"/> when inserted removable media boot before fixed disks.
    /// </param>
    /// <param name="bootOrder">The optional custom boot order.</param>
    public ProfileBootScanOptions(
        bool skipEmptyDrives,
        bool removableMediaPrecedence,
        IReadOnlyList<BootScanTarget> bootOrder)
    {
        this.SkipEmptyDrives = skipEmptyDrives;
        this.RemovableMediaPrecedence = removableMediaPrecedence;
        this.BootOrder = bootOrder;
    }

    /// <summary>
    /// Gets a value indicating whether scan-initiated boot should skip empty targets.
    /// </summary>
    public bool SkipEmptyDrives { get; }

    /// <summary>
    /// Gets a value indicating whether inserted removable media boot before fixed disks.
    /// </summary>
    public bool RemovableMediaPrecedence { get; }

    /// <summary>
    /// Gets the custom scan-initiated boot order.
    /// </summary>
    public IReadOnlyList<BootScanTarget> BootOrder { get; }
}