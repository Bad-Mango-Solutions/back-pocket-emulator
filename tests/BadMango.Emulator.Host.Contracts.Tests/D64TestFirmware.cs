// <copyright file="D64TestFirmware.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host.Contracts.Tests;

using BadMango.Emulator.Systems;

/// <summary>
/// Shared D64 firmware fixtures for host boot tests.
/// </summary>
internal static class D64TestFirmware
{
    /// <summary>
    /// In-memory firmware image source used by boot tests.
    /// </summary>
    internal sealed class ArrayImageSource : ID64FirmwareImageSource
    {
        private readonly byte[]? storedImage;

        /// <summary>
        /// Initializes a new instance of the <see cref="ArrayImageSource"/> class.
        /// </summary>
        /// <param name="image">The image bytes, or <see langword="null"/> for a missing image.</param>
        /// <param name="sourceDescription">The source description logged at boot.</param>
        public ArrayImageSource(byte[]? image, string sourceDescription = "embedded")
        {
            this.storedImage = image;
            this.SourceDescription = sourceDescription;
        }

        /// <inheritdoc />
        public string SourceDescription { get; }

        /// <inheritdoc />
        public bool TryRead(out byte[] image)
        {
            if (this.storedImage is null)
            {
                image = [];
                return false;
            }

            image = this.storedImage;
            return true;
        }
    }
}