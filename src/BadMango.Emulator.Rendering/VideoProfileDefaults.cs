// <copyright file="VideoProfileDefaults.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering;

/// <summary>
/// Immutable video output and monitor defaults resolved from a machine profile.
/// </summary>
/// <param name="DefaultOutput">The output <c>Name</c>: <c>composite</c> or <c>rgb</c>.</param>
/// <param name="DefaultMonitor">The frame-provider <c>Id</c> compatible with <paramref name="DefaultOutput"/>.</param>
/// <remarks>
/// Step 8a's window and step 8b's commands read this component with
/// <c>machine.GetComponent&lt;VideoProfileDefaults&gt;()</c>. Machines with no video device
/// register no instance.
/// </remarks>
public sealed record VideoProfileDefaults(string DefaultOutput, string DefaultMonitor);