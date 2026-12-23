// <copyright file="VideoPipelineBuilderExtensions.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Devices;

/// <summary>
/// Extension methods for <see cref="MachineBuilder"/> that register the video pipeline.
/// </summary>
public static class VideoPipelineBuilderExtensions
{
    /// <summary>
    /// Extension block for <see cref="MachineBuilder"/> providing video-pipeline registration.
    /// </summary>
    extension(MachineBuilder builder)
    {
        /// <summary>
        /// Registers the Pocket2 video pipeline after the machine is built.
        /// </summary>
        /// <param name="profile">The profile the machine is built from. Supplies <c>defaultOutput</c> and <c>defaultMonitor</c>.</param>
        /// <returns>This builder instance for method chaining.</returns>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="builder"/> or <paramref name="profile"/> is <see langword="null"/>.
        /// </exception>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the video device <c>config</c> names an invalid <c>defaultOutput</c> or
        /// <c>defaultMonitor</c>.
        /// </exception>
        /// <remarks>
        /// The factory runs after device initialization. It registers a hub, a
        /// <see cref="Pocket2VideoScanner"/>, and a <see cref="Composite560Out"/> only when the
        /// machine has a <see cref="VideoDevice"/>. When the profile also enables the RGB card,
        /// the factory registers <see cref="RgbOut"/> on the same hub. Machines without a video
        /// device, including <c>pocket2e-min</c> and <c>simple-65c02</c>, register nothing and
        /// still build. When a video device is present, the factory also adds a
        /// <see cref="VideoProfileDefaults"/> component parsed from the first enabled
        /// <c>video</c> motherboard entry.
        /// Consumers find outputs with <c>machine.GetComponents&lt;IVideoOutput&gt;()</c>.
        /// </remarks>
        public MachineBuilder WithVideoPipeline(MachineProfile profile)
        {
            ArgumentNullException.ThrowIfNull(builder);
            ArgumentNullException.ThrowIfNull(profile);
            return builder.AddComponentFactory(machine => Register(machine, profile));
        }
    }

    private static Composite560Out? Register(IMachine machine, MachineProfile profile)
    {
        Composite560Out? output = Pocket2VideoPipeline.Register(machine);
        if (output is null)
        {
            return null;
        }

        machine.AddComponent(VideoProfileDefaultsParser.Resolve(profile));
        return output;
    }
}