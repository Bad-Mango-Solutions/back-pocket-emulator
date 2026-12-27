// <copyright file="HostPresentationPairing.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host.Contracts;

/// <summary>
/// Runtime signal, monitor, and provider-options pairing for host subscriptions.
/// </summary>
/// <remarks>
/// Compile-time pairing stays on <c>IVideoSignalSource{TSignal}</c>. Host clients hold outputs
/// as kinds, so the same rule is this runtime check. A mismatch throws
/// <see cref="InvalidOperationException"/>. Unknown option values throw
/// <see cref="NotSupportedException"/>, matching the frame-provider constructors.
/// </remarks>
public static class HostPresentationPairing
{
    /// <summary>
    /// Reports whether <paramref name="monitor"/> fits <paramref name="kind"/>.
    /// </summary>
    /// <param name="kind">The output signal kind.</param>
    /// <param name="monitor">The window monitor choice.</param>
    /// <returns><see langword="true"/> when the pair is legal.</returns>
    public static bool MonitorFits(HostVideoKind kind, HostMonitorChoice monitor)
    {
        if (kind == HostVideoKind.Rgb)
        {
            return monitor == HostMonitorChoice.Rgb;
        }

        return monitor is HostMonitorChoice.Mono
            or HostMonitorChoice.Green
            or HostMonitorChoice.Amber
            or HostMonitorChoice.Ntsc;
    }

    /// <summary>
    /// Returns the default monitor for <paramref name="kind"/>.
    /// </summary>
    /// <param name="kind">The output signal kind.</param>
    /// <returns><see cref="HostMonitorChoice.Rgb"/> for RGB, otherwise <see cref="HostMonitorChoice.Ntsc"/>.</returns>
    public static HostMonitorChoice DefaultMonitor(HostVideoKind kind) =>
        kind == HostVideoKind.Rgb ? HostMonitorChoice.Rgb : HostMonitorChoice.Ntsc;

    /// <summary>
    /// Returns the default output name for <paramref name="kind"/>.
    /// </summary>
    /// <param name="kind">The output signal kind.</param>
    /// <returns><c>rgb</c> or <c>composite</c>.</returns>
    public static string DefaultOutputName(HostVideoKind kind) =>
        kind == HostVideoKind.Rgb
            ? HostPresentationDefaults.RgbOutputName
            : HostPresentationDefaults.CompositeOutputName;

    /// <summary>
    /// Rejects a monitor that does not fit <paramref name="kind"/>.
    /// </summary>
    /// <param name="kind">The output signal kind.</param>
    /// <param name="monitor">The window monitor choice.</param>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="monitor"/> is not defined.</exception>
    /// <exception cref="InvalidOperationException">Thrown when the choice does not match the output.</exception>
    public static void RequireMonitor(HostVideoKind kind, HostMonitorChoice monitor)
    {
        if (!Enum.IsDefined(monitor))
        {
            throw new ArgumentOutOfRangeException(nameof(monitor), monitor, "The monitor choice is not defined.");
        }

        if (!MonitorFits(kind, monitor))
        {
            throw new InvalidOperationException($"Monitor {monitor} does not match a {kind} output.");
        }
    }

    /// <summary>
    /// Resolves options for <paramref name="monitor"/> and rejects a mismatch or an unknown value.
    /// </summary>
    /// <param name="kind">The output signal kind.</param>
    /// <param name="monitor">The accepted monitor.</param>
    /// <param name="options">The submitted options, or <see langword="null"/> for the defaults.</param>
    /// <returns>The options to store on the subscription.</returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the monitor does not fit the output, or the options belong to another monitor.
    /// </exception>
    /// <exception cref="NotSupportedException">Thrown when an option value is unknown or unimplemented.</exception>
    public static HostProviderOptions RequireOptions(
        HostVideoKind kind,
        HostMonitorChoice monitor,
        HostProviderOptions? options)
    {
        RequireMonitor(kind, monitor);
        HostProviderOptions resolved = options ?? HostProviderOptions.DefaultFor(monitor);
        if (resolved.Monitor != monitor)
        {
            throw new InvalidOperationException(
                $"Provider options for {resolved.Monitor} do not belong to a {monitor} monitor.");
        }

        RequireKnownOptionValues(monitor, resolved);
        return resolved;
    }

    private static void RequireKnownOptionValues(HostMonitorChoice monitor, HostProviderOptions options)
    {
        if (monitor == HostMonitorChoice.Ntsc)
        {
            if (options.ColorKillerLagLines != 0)
            {
                throw new NotSupportedException("Color killer lag is not supported in v1.");
            }

            if (options.Decoder is not (0 or 1))
            {
                throw new NotSupportedException(
                    "NTSC decoders other than the four-dot window and filtered YIQ are not supported in v1.");
            }

            return;
        }

        if (monitor is HostMonitorChoice.Mono or HostMonitorChoice.Green or HostMonitorChoice.Amber)
        {
            if (options.MonochromeMode is not (0 or 1))
            {
                throw new NotSupportedException("Monochrome modes other than raw dots and shaded are not supported.");
            }

            return;
        }

        if (options.HiResDecode is not (0 or 1 or 2))
        {
            throw new NotSupportedException("Unknown Video-7 hi-res decode.");
        }
    }
}