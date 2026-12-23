// <copyright file="IAvaloniaBootstrapper.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.UI.Services;

/// <summary>
/// Bootstraps and manages the Avalonia UI thread for the console debugger.
/// </summary>
public interface IAvaloniaBootstrapper : IDisposable
{
    /// <summary>
    /// Gets a value indicating whether Avalonia has been initialized and is running.
    /// </summary>
    bool IsRunning { get; }

    /// <summary>
    /// Ensures Avalonia is initialized and running on a background thread.
    /// </summary>
    /// <remarks>
    /// This method is thread-safe and can be called multiple times. Subsequent
    /// calls after a successful start return immediately. A failed start leaves
    /// the bootstrapper uninitialized so a later call can retry.
    /// </remarks>
    void EnsureInitialized();

    /// <summary>
    /// Shuts down Avalonia gracefully.
    /// </summary>
    void Shutdown();
}