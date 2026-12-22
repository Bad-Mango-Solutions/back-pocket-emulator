// <copyright file="IWriteableBitmapPresenter.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering.Avalonia;

using BadMango.Emulator.Rendering;

using global::Avalonia.Media.Imaging;

/// <summary>
/// An <see cref="IFramePresenter"/> that exposes a <see cref="WriteableBitmap"/> for an <c>Image.Source</c>.
/// </summary>
public interface IWriteableBitmapPresenter : IFramePresenter
{
    /// <summary>
    /// Gets the bitmap that a window assigns to <c>Image.Source</c>.
    /// </summary>
    WriteableBitmap Bitmap { get; }
}