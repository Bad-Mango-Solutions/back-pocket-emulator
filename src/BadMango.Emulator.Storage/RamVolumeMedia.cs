// <copyright file="RamVolumeMedia.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Storage;

using BadMango.Emulator.Storage.Backends;
using BadMango.Emulator.Storage.Formats;
using BadMango.Emulator.Storage.Media;

/// <summary>
/// In-memory block media with optional host persistence to a headerless block image.
/// </summary>
public sealed class RamVolumeMedia : IBlockMedia, IDisposable
{
    private const int DefaultBlockSize = 512;
    private readonly RamStorageBackend backend;
    private readonly BlockImageMedia blockMedia;
    private readonly string? saveImagePath;

    private bool disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="RamVolumeMedia"/> class.
    /// </summary>
    /// <param name="blockCount">The number of 512-byte blocks in the volume.</param>
    /// <param name="writeProtected">Whether guest writes are rejected.</param>
    /// <param name="saveImagePath">The optional resolved save-image path.</param>
    public RamVolumeMedia(int blockCount, bool writeProtected, string? saveImagePath)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(blockCount);
        backend = new RamStorageBackend((long)blockCount * DefaultBlockSize);
        blockMedia = new BlockImageMedia(backend, blockCount, DefaultBlockSize, writeProtected: writeProtected);
        this.saveImagePath = string.IsNullOrWhiteSpace(saveImagePath) ? null : saveImagePath;
    }

    /// <inheritdoc />
    public int BlockSize => blockMedia.BlockSize;

    /// <inheritdoc />
    public int BlockCount => blockMedia.BlockCount;

    /// <inheritdoc />
    public bool IsReadOnly => blockMedia.IsReadOnly;

    /// <inheritdoc />
    public void ReadBlock(int blockIndex, Span<byte> destination)
    {
        ThrowIfDisposed();
        blockMedia.ReadBlock(blockIndex, destination);
    }

    /// <inheritdoc />
    public void WriteBlock(int blockIndex, ReadOnlySpan<byte> source)
    {
        ThrowIfDisposed();
        blockMedia.WriteBlock(blockIndex, source);
    }

    /// <inheritdoc />
    public void Flush()
    {
        ThrowIfDisposed();
        blockMedia.Flush();
        if (saveImagePath is null)
        {
            return;
        }

        PersistSaveImage();
    }

    /// <summary>
    /// Loads a headerless block image into this volume.
    /// </summary>
    /// <param name="source">The source stream.</param>
    public void Load(Stream source)
    {
        ArgumentNullException.ThrowIfNull(source);
        ThrowIfDisposed();
        var buffer = new byte[DefaultBlockSize];
        for (int block = 0; block < BlockCount; block++)
        {
            FillExactly(source, buffer);
            backend.Write((long)block * DefaultBlockSize, buffer);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        backend.Dispose();
        GC.SuppressFinalize(this);
    }

    private static void FillExactly(Stream source, byte[] destination)
    {
        int offset = 0;
        while (offset < destination.Length)
        {
            int read = source.Read(destination, offset, destination.Length - offset);
            if (read == 0)
            {
                throw new EndOfStreamException("Source image ended before the expected block count.");
            }

            offset += read;
        }
    }

    private void PersistSaveImage()
    {
        string destinationPath = saveImagePath!;
        string? destinationDirectory = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(destinationDirectory))
        {
            Directory.CreateDirectory(destinationDirectory);
        }

        string stagingDirectory = string.IsNullOrEmpty(destinationDirectory) ? "." : destinationDirectory;
        string fileName = Path.GetFileName(destinationPath);
        string tempPath = Path.Join(stagingDirectory, $".{fileName}.{Guid.NewGuid():N}.tmp");

        try
        {
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var buffer = new byte[BlockSize];
                for (int block = 0; block < BlockCount; block++)
                {
                    ReadBlock(block, buffer);
                    stream.Write(buffer, 0, buffer.Length);
                }
            }

            File.Move(tempPath, destinationPath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDeleteTempFile(tempPath);
            throw;
        }
    }

    private void TryDeleteTempFile(string tempPath)
    {
        if (!File.Exists(tempPath))
        {
            return;
        }

        try
        {
            File.Delete(tempPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup.
        }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
    }
}