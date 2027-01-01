// <copyright file="Program.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

using BadMango.Emulator.Core.Diagnostics;
using BadMango.Emulator.Host.Server;

using Microsoft.Extensions.Hosting;

try
{
    return await EmuHostApplication.RunAsync(args);
}
catch (Exception ex) when (HostProcessExceptions.IsHostFailure(ex) || ex is HostAbortedException)
{
    Console.Error.WriteLine($"Fatal error: {ex.Message}");
    return 1;
}