// <copyright file="ExceptionFilterTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Tests;

using System.Collections;
using System.Reflection;

using BadMango.Emulator.Core.Diagnostics;
using BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Table-driven coverage of the host and D64 exception filters.
/// </summary>
[TestFixture]
public sealed class ExceptionFilterTests
{
    /// <summary>
    /// Verifies that each listed exception is classified by the host and D64 filters.
    /// </summary>
    /// <param name="exception">The exception to classify.</param>
    /// <param name="hostFailure">Whether the host filter handles the exception.</param>
    /// <param name="containable">Whether the D64 filter contains the exception.</param>
    [TestCaseSource(nameof(FilterCases))]
    public void Filters_ClassifyListedException(Exception exception, bool hostFailure, bool containable)
    {
        Assert.Multiple(() =>
        {
            Assert.That(HostProcessExceptions.IsHostFailure(exception), Is.EqualTo(hostFailure));
            Assert.That(D64ContainableException.IsContainable(exception), Is.EqualTo(containable));
        });
    }

    /// <summary>
    /// Verifies that a null exception keeps each filter's current behavior.
    /// </summary>
    [Test]
    public void Filters_NullException_KeepsCurrentBehavior()
    {
        Assert.Multiple(() =>
        {
            Assert.That(
                () => HostProcessExceptions.IsHostFailure(null!),
                Throws.ArgumentNullException);
            Assert.That(D64ContainableException.IsContainable(null!), Is.False);
        });
    }

    private static IEnumerable FilterCases()
    {
        yield return Case(new InvalidOperationException(), hostFailure: true, containable: true);
        yield return Case(new ArgumentException(), hostFailure: true, containable: true);
        yield return Case(new IOException(), hostFailure: true, containable: true);
        yield return Case(new UnauthorizedAccessException(), hostFailure: true, containable: true);
        yield return Case(new NotSupportedException(), hostFailure: true, containable: true);
        yield return Case(new FormatException(), hostFailure: true, containable: true);
        yield return Case(new ObjectDisposedException("filter"), hostFailure: true, containable: true);
        yield return Case(new ArgumentNullException("filter"), hostFailure: true, containable: true);
        yield return Case(new FileNotFoundException(), hostFailure: true, containable: true);
        yield return Case(new KeyNotFoundException(), hostFailure: false, containable: true);
        yield return Case(new OperationCanceledException(), hostFailure: true, containable: false);
        yield return Case(new TaskCanceledException(), hostFailure: true, containable: false);
        yield return Case(new AggregateException(), hostFailure: true, containable: false);
        yield return Case(new TypeInitializationException("Filter", new InvalidOperationException()), hostFailure: true, containable: false);
        yield return Case(new TargetInvocationException(new InvalidOperationException()), hostFailure: true, containable: false);
        yield return Case(new OutOfMemoryException(), hostFailure: false, containable: false);
        yield return Case(new NullReferenceException(), hostFailure: false, containable: false);
        yield return Case(new Exception(), hostFailure: false, containable: false);
    }

    private static TestCaseData Case(Exception exception, bool hostFailure, bool containable) =>
        new TestCaseData(exception, hostFailure, containable).SetName(exception.GetType().Name);
}