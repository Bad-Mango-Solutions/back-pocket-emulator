// <copyright file="VideoPipelineBuilderExtensions.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering;

using BadMango.Emulator.Bus;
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
        /// <param name="profile">The profile the machine is built from. Reserved for later default-output keys.</param>
        /// <returns>This builder instance for method chaining.</returns>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="builder"/> or <paramref name="profile"/> is <see langword="null"/>.
        /// </exception>
        /// <remarks>
        /// The factory runs after device initialization. It registers a hub, a
        /// <see cref="Pocket2VideoScanner"/>, and a <see cref="Composite560Out"/> only when the
        /// machine has a <see cref="VideoDevice"/>. Machines without a video device, including
        /// <c>pocket2e-min</c> and <c>simple-65c02</c>, register nothing and still build.
        /// Consumers find outputs with <c>machine.GetComponents&lt;IVideoOutput&gt;()</c>.
        /// </remarks>
        public MachineBuilder WithVideoPipeline(MachineProfile profile)
        {
            ArgumentNullException.ThrowIfNull(builder);
            ArgumentNullException.ThrowIfNull(profile);
            return builder.AddComponentFactory(Pocket2VideoPipeline.Register);
        }
    }
}