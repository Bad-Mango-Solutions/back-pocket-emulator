// <copyright file="GateEnvironmentCapture.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Benchmarks.Gate;

using System.Globalization;
using System.Reflection;
using System.Runtime;
using System.Runtime.InteropServices;

using BenchmarkDotNet.Running;

using Microsoft.Win32;

/// <summary>
/// Captures the machine and runtime values stored in a gate file.
/// </summary>
internal static class GateEnvironmentCapture
{
    /// <summary>
    /// Reads the current environment.
    /// </summary>
    /// <returns>The captured environment.</returns>
    /// <exception cref="InvalidOperationException">Thrown when a required value cannot be read.</exception>
    public static GateEnvironment Capture()
    {
        IReadOnlyDictionary<string, object> gc = GC.GetConfigurationVariables();
        return new GateEnvironment
        {
            ProcessorName = ReadProcessorName(),
            PhysicalCoreCount = ReadPhysicalCoreCount(),
            LogicalCoreCount = Environment.ProcessorCount,
            Os = RuntimeInformation.OSDescription,
            Architecture = RuntimeInformation.ProcessArchitecture.ToString(),
            RuntimeVersion = RuntimeInformation.FrameworkDescription,
            SdkVersion = ReadSdkVersion(),
            BenchmarkDotNetVersion = ReadBenchmarkDotNetVersion(),
            BuildConfiguration = ReadBuildConfiguration(),
            ServerGc = ReadGcFlag(gc, "ServerGC", GCSettings.IsServerGC),
            ConcurrentGc = ReadGcFlag(gc, "ConcurrentGC", fallback: false),
        };
    }

    /// <summary>
    /// Reads the build configuration of the benchmark assembly.
    /// </summary>
    /// <returns>The configuration name.</returns>
    public static string ReadBuildConfiguration()
    {
        AssemblyConfigurationAttribute? attribute = typeof(GateEnvironmentCapture).Assembly
            .GetCustomAttribute<AssemblyConfigurationAttribute>();
        return attribute?.Configuration ?? string.Empty;
    }

    private static string ReadProcessorName()
    {
        if (OperatingSystem.IsWindows())
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(
                @"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            string? name = key?.GetValue("ProcessorNameString") as string;
            if (!string.IsNullOrWhiteSpace(name))
            {
                return name.Trim();
            }

            throw new InvalidOperationException("The processor name could not be read.");
        }

        if (OperatingSystem.IsMacOS())
        {
            string name = GateProcess.Run(
                "sysctl",
                "-n machdep.cpu.brand_string",
                Environment.CurrentDirectory).Trim();
            if (name.Length == 0)
            {
                throw new InvalidOperationException("The processor name could not be read.");
            }

            return name;
        }

        if (OperatingSystem.IsLinux())
        {
            return ReadLinuxProcessorName();
        }

        throw new InvalidOperationException("The processor name could not be read on this platform.");
    }

    private static int ReadPhysicalCoreCount()
    {
        if (OperatingSystem.IsWindows())
        {
            string output = GateProcess.Run(
                "powershell",
                "-NoProfile -Command \"(Get-CimInstance Win32_Processor | Measure-Object -Property NumberOfCores -Sum).Sum\"",
                Environment.CurrentDirectory).Trim();
            if (!int.TryParse(output, NumberStyles.Integer, CultureInfo.InvariantCulture, out int cores) || cores <= 0)
            {
                throw new InvalidOperationException("The physical core count could not be read.");
            }

            return cores;
        }

        if (OperatingSystem.IsMacOS())
        {
            string output = GateProcess.Run("sysctl", "-n hw.physicalcpu", Environment.CurrentDirectory).Trim();
            if (!int.TryParse(output, NumberStyles.Integer, CultureInfo.InvariantCulture, out int cores) || cores <= 0)
            {
                throw new InvalidOperationException("The physical core count could not be read.");
            }

            return cores;
        }

        if (OperatingSystem.IsLinux())
        {
            return ReadLinuxPhysicalCoreCount();
        }

        throw new InvalidOperationException("The physical core count could not be read on this platform.");
    }

    private static string ReadLinuxProcessorName()
    {
        if (File.Exists("/proc/cpuinfo"))
        {
            foreach (string line in File.ReadLines("/proc/cpuinfo"))
            {
                if (line.StartsWith("model name", StringComparison.OrdinalIgnoreCase))
                {
                    int separator = line.IndexOf(':');
                    if (separator >= 0)
                    {
                        return line[(separator + 1)..].Trim();
                    }
                }
            }
        }

        throw new InvalidOperationException("The processor name could not be read.");
    }

    private static int ReadLinuxPhysicalCoreCount()
    {
        if (File.Exists("/proc/cpuinfo"))
        {
            var cores = new HashSet<string>(StringComparer.Ordinal);
            string physicalId = "0";
            string? coreId = null;
            foreach (string line in File.ReadLines("/proc/cpuinfo"))
            {
                if (line.Length == 0)
                {
                    if (coreId is not null)
                    {
                        cores.Add(physicalId + ":" + coreId);
                    }

                    physicalId = "0";
                    coreId = null;
                    continue;
                }

                if (line.StartsWith("physical id", StringComparison.OrdinalIgnoreCase))
                {
                    physicalId = ValueAfterColon(line);
                }
                else if (line.StartsWith("core id", StringComparison.OrdinalIgnoreCase))
                {
                    coreId = ValueAfterColon(line);
                }
            }

            if (coreId is not null)
            {
                cores.Add(physicalId + ":" + coreId);
            }

            if (cores.Count > 0)
            {
                return cores.Count;
            }
        }

        throw new InvalidOperationException("The physical core count could not be read.");
    }

    private static string ReadSdkVersion()
    {
        string output = GateProcess.Run("dotnet", "--version", Environment.CurrentDirectory).Trim();
        if (output.Length == 0)
        {
            throw new InvalidOperationException("dotnet --version failed.");
        }

        return output;
    }

    private static string ReadBenchmarkDotNetVersion()
    {
        Assembly assembly = typeof(BenchmarkRunner).Assembly;
        AssemblyInformationalVersionAttribute? informational = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>();
        if (!string.IsNullOrWhiteSpace(informational?.InformationalVersion))
        {
            string version = informational.InformationalVersion;
            int plus = version.IndexOf('+');
            return plus >= 0 ? version[..plus] : version;
        }

        return assembly.GetName().Version?.ToString() ?? "unknown";
    }

    private static bool ReadGcFlag(IReadOnlyDictionary<string, object> gc, string key, bool fallback)
    {
        if (gc.TryGetValue(key, out object? value))
        {
            return value switch
            {
                bool flag => flag,
                string text => bool.Parse(text),
                _ => Convert.ToBoolean(value, CultureInfo.InvariantCulture),
            };
        }

        return fallback;
    }

    private static string ValueAfterColon(string line)
    {
        int separator = line.IndexOf(':');
        return separator >= 0 ? line[(separator + 1)..].Trim() : string.Empty;
    }
}