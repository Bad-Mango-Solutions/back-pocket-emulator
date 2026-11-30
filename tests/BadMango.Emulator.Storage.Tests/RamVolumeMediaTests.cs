// <copyright file="RamVolumeMediaTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Storage.Tests;

/// <summary>
/// Unit tests for <see cref="RamVolumeMedia"/>.
/// </summary>
[TestFixture]
public sealed class RamVolumeMediaTests
{
    /// <summary>
    /// Verifies flush writes a full headerless block image and replaces prior contents.
    /// </summary>
    [Test]
    public void Flush_WritesSaveImageAndReplacesExistingFile()
    {
        string root = CreateTempRoot();
        try
        {
            string savePath = Path.Join(root, "ram.po");
            File.WriteAllBytes(savePath, Enumerable.Repeat((byte)0x11, 1024).ToArray());
            using var media = new RamVolumeMedia(blockCount: 2, writeProtected: false, savePath);
            byte[] written = Enumerable.Repeat((byte)0x7C, 512).ToArray();
            media.WriteBlock(1, written);
            media.Flush();

            byte[] bytes = File.ReadAllBytes(savePath);
            Assert.Multiple(() =>
            {
                Assert.That(bytes.Length, Is.EqualTo(1024));
                Assert.That(bytes.Take(512), Is.All.EqualTo(0x00));
                Assert.That(bytes.Skip(512), Is.EqualTo(written));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies a failed staged write leaves the existing destination file unchanged.
    /// </summary>
    [Test]
    public void Flush_WhenTempWriteFails_LeavesExistingDestinationUnchanged()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string root = CreateTempRoot();
        string savePath = Path.Join(root, "ram.po");
        byte[] original = Enumerable.Repeat((byte)0x2F, 1024).ToArray();
        try
        {
            File.WriteAllBytes(savePath, original);
            using var media = new RamVolumeMedia(blockCount: 2, writeProtected: false, savePath);
            media.WriteBlock(1, Enumerable.Repeat((byte)0x9A, 512).ToArray());
            UnixFileMode originalMode = File.GetUnixFileMode(root);
            try
            {
                File.SetUnixFileMode(root, UnixFileMode.UserRead | UnixFileMode.UserExecute);
                Assert.That(
                    () => media.Flush(),
                    Throws.TypeOf<IOException>().Or.TypeOf<UnauthorizedAccessException>());
            }
            finally
            {
                File.SetUnixFileMode(root, originalMode);
            }

            Assert.That(File.ReadAllBytes(savePath), Is.EqualTo(original));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static string CreateTempRoot()
    {
        string root = Path.Join(Path.GetTempPath(), Path.GetRandomFileName());
        Directory.CreateDirectory(root);
        return root;
    }
}