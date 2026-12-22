// <copyright file="FrameProviders.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering;

using System.Diagnostics.CodeAnalysis;

using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// Immutable catalog of the v1 frame providers, one default-option instance of each.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="For{TSignal}"/> is the only runtime type switch in the video pipeline.
/// It lists the four composite monitors for <see cref="ICompositeSignal"/> and
/// <see cref="RgbFrameProvider"/> for <see cref="IRgbSignal"/>. Any other signal type
/// gets an empty list. The tables are readonly and are never replaced.
/// </para>
/// <para>
/// Menu code that holds only an <see cref="IVideoOutput"/> reaches this list from
/// <c>Accept(visitor)</c>, inside <c>Visit&lt;TSignal&gt;</c>.
/// </para>
/// </remarks>
public static class FrameProviders
{
    private static readonly IFrameProvider<ICompositeSignal>[] CompositeInstances =
    [
        new GreyscaleFrameProvider(),
        new GreenscaleFrameProvider(),
        new AmberscaleFrameProvider(),
        new NtscFrameProvider(),
    ];

    private static readonly IFrameProvider<IRgbSignal>[] RgbInstances =
    [
        new RgbFrameProvider(),
    ];

    private static readonly IReadOnlyList<IFrameProvider<ICompositeSignal>> Composite =
        Array.AsReadOnly(CompositeInstances);

    private static readonly IReadOnlyList<IFrameProvider<IRgbSignal>> Rgb =
        Array.AsReadOnly(RgbInstances);

    /// <summary>
    /// Lists every provider compatible with <typeparamref name="TSignal"/>, at the default options.
    /// </summary>
    /// <typeparam name="TSignal">The signal marker the caller can supply.</typeparam>
    /// <returns>
    /// The composite providers, the RGB provider, or an empty list. The same list is returned
    /// for every call with the same signal type.
    /// </returns>
    public static IReadOnlyList<IFrameProvider<TSignal>> For<TSignal>()
        where TSignal : class, IVideoSignal =>
        typeof(TSignal) == typeof(ICompositeSignal)
            ? (IReadOnlyList<IFrameProvider<TSignal>>)(object)Composite
            : typeof(TSignal) == typeof(IRgbSignal)
                ? (IReadOnlyList<IFrameProvider<TSignal>>)(object)Rgb
                : Array.Empty<IFrameProvider<TSignal>>();

    /// <summary>
    /// Finds the provider with <paramref name="id"/> among those compatible with <typeparamref name="TSignal"/>.
    /// </summary>
    /// <typeparam name="TSignal">The signal marker the caller can supply.</typeparam>
    /// <param name="id">The provider id, compared ordinal-sensitively. For example <c>ntsc</c>.</param>
    /// <param name="provider">
    /// When this method returns <see langword="true"/>, the catalog instance. <see langword="null"/>
    /// when this method returns <see langword="false"/>.
    /// </param>
    /// <returns><see langword="true"/> when a compatible provider has <paramref name="id"/>.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="id"/> is <see langword="null"/>.</exception>
    public static bool TryGet<TSignal>(
        string id,
        [MaybeNullWhen(false)] out IFrameProvider<TSignal> provider)
        where TSignal : class, IVideoSignal
    {
        ArgumentNullException.ThrowIfNull(id);
        IReadOnlyList<IFrameProvider<TSignal>> providers = For<TSignal>();
        for (int index = 0; index < providers.Count; index++)
        {
            IFrameProvider<TSignal> candidate = providers[index];
            if (string.Equals(candidate.Id, id, StringComparison.Ordinal))
            {
                provider = candidate;
                return true;
            }
        }

        provider = null;
        return false;
    }
}