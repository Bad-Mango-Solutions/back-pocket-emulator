// <copyright file="SpeakerControllerFallbackTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host.Server.Tests;

using BadMango.Emulator.Devices.Speaker;

/// <summary>
/// Speaker construction must succeed when OpenAL is not in the emuhost output.
/// </summary>
[TestFixture]
public sealed class SpeakerControllerFallbackTests
{
    /// <summary>
    /// Constructing and disposing <see cref="SpeakerController"/> does not throw without OpenAL.
    /// </summary>
    [Test]
    public void SpeakerController_WithoutOpenAl_ConstructsAndDisposes()
    {
        string openAl = Path.Join(AppContext.BaseDirectory, "OpenTK.Audio.OpenAL.dll");
        Assert.That(File.Exists(openAl), Is.False, "emuhost test output must not include OpenAL.");

        Assert.DoesNotThrow(() =>
        {
            using var speaker = new SpeakerController();
            Assert.That(speaker, Is.Not.Null);
        });
    }
}