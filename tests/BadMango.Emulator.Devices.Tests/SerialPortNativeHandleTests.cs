// <copyright file="SerialPortNativeHandleTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using System.IO.Ports;
using System.Reflection;

/// <summary>
/// Guards the <see cref="SerialPort"/> fields borrowed by <c>SerialPortNativeHandle</c>.
/// </summary>
[TestFixture]
public sealed class SerialPortNativeHandleTests
{
    /// <summary>
    /// Verifies <see cref="SerialPort"/> still exposes <c>_internalSerialStream</c>.
    /// </summary>
    [Test]
    public void SerialPort_InternalSerialStreamField_IsPresent()
    {
        FieldInfo? field = typeof(SerialPort).GetField(
            "_internalSerialStream",
            BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.That(field, Is.Not.Null);
    }

    /// <summary>
    /// Verifies the internal serial stream still exposes <c>_handle</c>.
    /// </summary>
    [Test]
    public void SerialStream_HandleField_IsPresent()
    {
        FieldInfo? streamField = typeof(SerialPort).GetField(
            "_internalSerialStream",
            BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.That(streamField, Is.Not.Null);
        Type streamType = streamField!.FieldType;
        FieldInfo? handleField = streamType.GetField(
            "_handle",
            BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.That(handleField, Is.Not.Null);
    }
}