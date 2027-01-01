// <copyright file="D64HvCallResult.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Result of one firmware <c>HVCALL</c> dispatch.
/// </summary>
/// <param name="Error">The §3.1 error code, or <see cref="D64HvCallError.None"/> on success.</param>
/// <param name="Result1">Success result written to <c>R1</c>.</param>
/// <param name="Result2">Success result written to <c>R2</c>.</param>
/// <param name="Result3">Success result written to <c>R3</c>.</param>
/// <param name="Result4">Success result written to <c>R4</c>.</param>
/// <param name="Result5">Success result written to <c>R5</c>.</param>
/// <param name="Terminal">Whether the call does not return to firmware.</param>
internal readonly record struct D64HvCallResult(
    D64HvCallError Error,
    ulong Result1 = 0,
    ulong Result2 = 0,
    ulong Result3 = 0,
    ulong Result4 = 0,
    ulong Result5 = 0,
    bool Terminal = false)
{
    /// <summary>
    /// Creates a successful result.
    /// </summary>
    /// <param name="result1">The <c>R1</c> result.</param>
    /// <param name="result2">The <c>R2</c> result.</param>
    /// <param name="result3">The <c>R3</c> result.</param>
    /// <param name="result4">The <c>R4</c> result.</param>
    /// <param name="result5">The <c>R5</c> result.</param>
    /// <returns>The success result.</returns>
    internal static D64HvCallResult Success(
        ulong result1 = 0,
        ulong result2 = 0,
        ulong result3 = 0,
        ulong result4 = 0,
        ulong result5 = 0) =>
        new(D64HvCallError.None, result1, result2, result3, result4, result5);

    /// <summary>
    /// Creates a failed result.
    /// </summary>
    /// <param name="error">The error code.</param>
    /// <returns>The failed result.</returns>
    internal static D64HvCallResult Fail(D64HvCallError error) => new(error);
}