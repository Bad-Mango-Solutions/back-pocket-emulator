// <copyright file="FrameProvidersTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering.Tests;

using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// Locks the provider catalog (§14.3): exact instances, ids, and the single type switch.
/// </summary>
[TestFixture]
public sealed class FrameProvidersTests
{
    /// <summary>
    /// A signal marker that is neither composite nor RGB. The catalog must not list it.
    /// </summary>
    private interface IOtherSignal : IVideoSignal
    {
    }

    /// <summary>
    /// Composite lists the four monitors. RGB lists only the pass-through provider.
    /// Any other signal type is empty. Each call returns the same list.
    /// </summary>
    [Test]
    public void For_ListsTheExactProvidersForEachSignal()
    {
        IReadOnlyList<IFrameProvider<ICompositeSignal>> composite = FrameProviders.For<ICompositeSignal>();
        IReadOnlyList<IFrameProvider<IRgbSignal>> rgb = FrameProviders.For<IRgbSignal>();
        IReadOnlyList<IFrameProvider<IOtherSignal>> other = FrameProviders.For<IOtherSignal>();

        Assert.Multiple(() =>
        {
            Assert.That(composite, Is.SameAs(FrameProviders.For<ICompositeSignal>()));
            Assert.That(rgb, Is.SameAs(FrameProviders.For<IRgbSignal>()));
            Assert.That(composite.Select(provider => provider.Id), Is.EqualTo(new[] { "greyscale", "greenscale", "amberscale", "ntsc" }));
            Assert.That(composite[0], Is.InstanceOf<GreyscaleFrameProvider>());
            Assert.That(composite[1], Is.InstanceOf<GreenscaleFrameProvider>());
            Assert.That(composite[2], Is.InstanceOf<AmberscaleFrameProvider>());
            Assert.That(composite[3], Is.InstanceOf<NtscFrameProvider>());
            Assert.That(composite[0].Options, Is.EqualTo(new MonochromeOptions()));
            Assert.That(composite[1].Options, Is.EqualTo(new MonochromeOptions()));
            Assert.That(composite[2].Options, Is.EqualTo(new MonochromeOptions()));
            Assert.That(composite[3].Options, Is.EqualTo(new NtscOptions()));
            Assert.That(rgb.Select(provider => provider.Id), Is.EqualTo(new[] { "rgb" }));
            Assert.That(rgb[0], Is.InstanceOf<RgbFrameProvider>());
            Assert.That(rgb[0].Options, Is.EqualTo(new RgbOptions()));
            Assert.That(other, Is.Empty);
        });
    }

    /// <summary>
    /// <see cref="FrameProviders.TryGet{TSignal}"/> finds each catalog id and rejects the others.
    /// </summary>
    [Test]
    public void TryGet_FindsEachProviderById()
    {
        IReadOnlyList<IFrameProvider<ICompositeSignal>> composite = FrameProviders.For<ICompositeSignal>();
        IFrameProvider<IRgbSignal> rgb = FrameProviders.For<IRgbSignal>()[0];

        Assert.Multiple(() =>
        {
            for (int index = 0; index < composite.Count; index++)
            {
                bool found = FrameProviders.TryGet(composite[index].Id, out IFrameProvider<ICompositeSignal>? provider);
                Assert.That(found, Is.True, composite[index].Id);
                Assert.That(provider, Is.SameAs(composite[index]));
            }

            bool rgbFound = FrameProviders.TryGet("rgb", out IFrameProvider<IRgbSignal>? rgbProvider);
            Assert.That(rgbFound, Is.True);
            Assert.That(rgbProvider, Is.SameAs(rgb));
            Assert.That(FrameProviders.TryGet<ICompositeSignal>("rgb", out IFrameProvider<ICompositeSignal>? wrongSignal), Is.False);
            Assert.That(wrongSignal, Is.Null);
            Assert.That(FrameProviders.TryGet<IRgbSignal>("ntsc", out IFrameProvider<IRgbSignal>? wrongRgb), Is.False);
            Assert.That(wrongRgb, Is.Null);
            Assert.That(FrameProviders.TryGet<ICompositeSignal>("NTSC", out _), Is.False);
            Assert.That(FrameProviders.TryGet<ICompositeSignal>("missing", out _), Is.False);
            Assert.That(FrameProviders.TryGet<IOtherSignal>("ntsc", out IFrameProvider<IOtherSignal>? other), Is.False);
            Assert.That(other, Is.Null);
            Assert.Throws<ArgumentNullException>(() => FrameProviders.TryGet<ICompositeSignal>(null!, out _));
        });
    }
}