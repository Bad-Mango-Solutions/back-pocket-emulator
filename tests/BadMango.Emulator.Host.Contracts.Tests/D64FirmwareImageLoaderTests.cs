// <copyright file="D64FirmwareImageLoaderTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host.Contracts.Tests;

using System.Buffers.Binary;

using BadMango.Emulator.Systems;

/// <summary>
/// Firmware-image loader checks for reserved header bytes and ordered failures.
/// </summary>
[TestFixture]
public class D64FirmwareImageLoaderTests
{
    /// <summary>
    /// The committed image still loads.
    /// </summary>
    [Test]
    public void TryLoad_CommittedImage_Succeeds()
    {
        byte[] image = D64CommittedFirmwareImage.Read();
        bool loaded = D64FirmwareImageLoader.TryLoad(image, out byte[] header, out byte[] payload, out D64FirmwareLoadFailure failure);
        Assert.Multiple(() =>
        {
            Assert.That(loaded, Is.True);
            Assert.That(failure, Is.EqualTo(D64FirmwareLoadFailure.None));
            Assert.That(header, Has.Length.EqualTo(64));
            Assert.That(payload, Is.Not.Empty);
        });
    }

    /// <summary>
    /// A nonzero reserved header byte or flags byte is rejected with empty outputs.
    /// </summary>
    /// <param name="offset">The header offset set to 1.</param>
    [TestCase(13)]
    [TestCase(14)]
    [TestCase(15)]
    [TestCase(32)]
    [TestCase(63)]
    public void TryLoad_NonzeroReservedHeaderByte_ReturnsReservedHeaderBytes(int offset)
    {
        byte[] image = D64CommittedFirmwareImage.Read();
        image[offset] = 1;
        bool loaded = D64FirmwareImageLoader.TryLoad(image, out byte[] header, out byte[] payload, out D64FirmwareLoadFailure failure);
        Assert.Multiple(() =>
        {
            Assert.That(loaded, Is.False);
            Assert.That(failure, Is.EqualTo(D64FirmwareLoadFailure.ReservedHeaderBytes));
            Assert.That(header, Is.Empty);
            Assert.That(payload, Is.Empty);
        });
    }

    /// <summary>
    /// An unsupported format version is reported before a nonzero reserved byte.
    /// </summary>
    [Test]
    public void TryLoad_UnsupportedVersionAndNonzeroReservedByte_ReturnsUnsupportedVersion()
    {
        byte[] image = D64CommittedFirmwareImage.Read();
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(8), 2);
        image[13] = 1;
        bool loaded = D64FirmwareImageLoader.TryLoad(image, out byte[] header, out byte[] payload, out D64FirmwareLoadFailure failure);
        Assert.Multiple(() =>
        {
            Assert.That(loaded, Is.False);
            Assert.That(failure, Is.EqualTo(D64FirmwareLoadFailure.UnsupportedVersion));
            Assert.That(header, Is.Empty);
            Assert.That(payload, Is.Empty);
        });
    }

    /// <summary>
    /// A nonzero reserved byte is reported before a bad load address.
    /// </summary>
    [Test]
    public void TryLoad_NonzeroReservedByteAndBadLoadAddress_ReturnsReservedHeaderBytes()
    {
        byte[] image = D64CommittedFirmwareImage.Read();
        image[13] = 1;
        BinaryPrimitives.WriteUInt64LittleEndian(image.AsSpan(16), 0x2000);
        bool loaded = D64FirmwareImageLoader.TryLoad(image, out byte[] header, out byte[] payload, out D64FirmwareLoadFailure failure);
        Assert.Multiple(() =>
        {
            Assert.That(loaded, Is.False);
            Assert.That(failure, Is.EqualTo(D64FirmwareLoadFailure.ReservedHeaderBytes));
            Assert.That(header, Is.Empty);
            Assert.That(payload, Is.Empty);
        });
    }
}