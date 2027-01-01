// <copyright file="D64HostServiceCatalog.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

using System.Globalization;

/// <summary>
/// Shared catalog for host services 1–12. Guest lookups of services 10–12 are denied.
/// </summary>
public sealed class D64HostServiceCatalog
{
    /// <summary>Highest defined catalog service id.</summary>
    public const int MaximumServiceId = 12;

    private static readonly string[] ServiceNames =
    [
        string.Empty,
        "BlockStorage",
        "Clock",
        "Serial",
        "FilesAndMount",
        "Display",
        "Audio",
        "Input",
        "Memory",
        "Capabilities",
        "PartitionMemory",
        "PartitionControl",
        "HostControl",
    ];

    private readonly ID64HostServiceBackend?[,] backends = new ID64HostServiceBackend?[MaximumServiceId + 1, 16];

    /// <summary>
    /// Returns the immutable catalog name of <paramref name="service"/>.
    /// </summary>
    /// <param name="service">The service id.</param>
    /// <returns>The service name, or an empty string when the service is undefined.</returns>
    public static string ServiceName(ushort service) =>
        service < ServiceNames.Length ? ServiceNames[service] : string.Empty;

    /// <summary>
    /// Determines whether <paramref name="service"/> is a defined catalog service.
    /// </summary>
    /// <param name="service">The service id.</param>
    /// <returns><see langword="true"/> when the service is defined.</returns>
    public static bool IsDefinedService(ushort service) => service is >= 1 and <= MaximumServiceId;

    /// <summary>
    /// Determines whether <paramref name="operation"/> is a defined operation of <paramref name="service"/>.
    /// </summary>
    /// <param name="service">The service id.</param>
    /// <param name="operation">The operation id.</param>
    /// <returns><see langword="true"/> when the operation is defined.</returns>
    public static bool IsDefinedOperation(ushort service, ushort operation) =>
        service switch
        {
            1 => operation <= 4,
            2 => operation == 0,
            3 => operation <= 2,
            4 => operation <= 3,
            5 => operation <= 1,
            6 => operation == 0,
            7 => operation <= 6,
            8 => operation <= 1,
            9 => operation == 0,
            10 => operation <= 6,
            11 => operation <= 14,
            12 => operation <= 7,
            _ => false,
        };

    /// <summary>
    /// Gets the grant bit required by one services 1–8 operation.
    /// </summary>
    /// <param name="service">The service id.</param>
    /// <param name="operation">The operation id.</param>
    /// <returns>The grant bit, or 0 when the operation needs no grant.</returns>
    public static ulong RequiredGrant(ushort service, ushort operation) =>
        service switch
        {
            1 => operation is 1 or 4 ? 1UL << 1 : 1UL << 0,
            2 => 1UL << 2,
            3 => operation == 1 ? 1UL << 4 : 1UL << 3,
            4 => 1UL << 5,
            5 => 1UL << 6,
            6 => 1UL << 7,
            7 => 1UL << 8,
            8 => 1UL << 9,
            _ => 0,
        };

    /// <summary>
    /// Gets the argument register that holds the partition index for one catalog operation.
    /// </summary>
    /// <param name="service">The service id.</param>
    /// <param name="operation">The operation id.</param>
    /// <returns>The register index, or -1 when the operation names no partition.</returns>
    public static int PartitionRegister(ushort service, ushort operation) =>
        (service, operation) switch
        {
            (1, 0) or (1, 1) => 4,
            (1, 2) => 3,
            (1, 3) or (1, 4) => 5,
            (2, 0) => 2,
            (3, _) => 2,
            (4, _) => 2,
            (5, _) => 2,
            (6, 0) => 2,
            (7, _) => 2,
            (8, _) => 2,
            (9, 0) => 2,
            (10, _) => 2,
            (11, 0) => -1,
            (11, _) => 2,
            (12, 6) => 3,
            _ => -1,
        };

    /// <summary>
    /// Registers a backend for one services 1–8 operation.
    /// </summary>
    /// <param name="service">The service id, 1–8.</param>
    /// <param name="operation">The operation id.</param>
    /// <param name="backend">The backend.</param>
    public void Register(ushort service, ushort operation, ID64HostServiceBackend backend)
    {
        ArgumentNullException.ThrowIfNull(backend);
        if (service is < 1 or > 8 || !IsDefinedOperation(service, operation))
        {
            throw new ArgumentOutOfRangeException(nameof(service));
        }

        backends[service, operation] = backend;
    }

    /// <summary>
    /// Enumerates registered services 1–8 backends in service and operation order.
    /// Identical entries are listed once.
    /// </summary>
    /// <returns>The registered backends. The catalog's internal array is not exposed.</returns>
    public IReadOnlyList<RegisteredBackend> EnumerateRegisteredBackends()
    {
        var entries = new List<RegisteredBackend>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (ushort service = 1; service <= 8; service++)
        {
            for (ushort operation = 0; operation < backends.GetLength(1); operation++)
            {
                ID64HostServiceBackend? backend = backends[service, operation];
                if (backend is null)
                {
                    continue;
                }

                var entry = new RegisteredBackend(service, operation, backend.GetType().Name);
                if (seen.Add(entry.ToString()))
                {
                    entries.Add(entry);
                }
            }
        }

        return entries;
    }

    /// <summary>
    /// Finds a registered backend.
    /// </summary>
    /// <param name="service">The service id.</param>
    /// <param name="operation">The operation id.</param>
    /// <returns>The backend, or <see langword="null"/>.</returns>
    public ID64HostServiceBackend? FindBackend(ushort service, ushort operation) =>
        service < backends.GetLength(0) && operation < backends.GetLength(1)
            ? backends[service, operation]
            : null;

    /// <summary>
    /// Looks up a guest catalog operation. Services 10–12 return <see cref="D64HvCallError.CapabilityDenied"/>.
    /// </summary>
    /// <param name="service">The service id.</param>
    /// <param name="operation">The operation id.</param>
    /// <returns>The lookup result. Success means the pair is a defined guest-visible operation.</returns>
    public D64HvCallError GuestLookup(ushort service, ushort operation)
    {
        if (!IsDefinedService(service))
        {
            return D64HvCallError.BadService;
        }

        if (!IsDefinedOperation(service, operation))
        {
            return D64HvCallError.BadOperation;
        }

        return service >= 10 ? D64HvCallError.CapabilityDenied : D64HvCallError.None;
    }

    /// <summary>
    /// One registered services 1–8 backend.
    /// </summary>
    /// <param name="Service">The service id.</param>
    /// <param name="Operation">The operation id.</param>
    /// <param name="BackendType">The backend type name.</param>
    public readonly record struct RegisteredBackend(ushort Service, ushort Operation, string BackendType)
    {
        /// <summary>
        /// Formats this backend as <c>service:operation=backend type</c>.
        /// </summary>
        /// <returns>The device-list entry.</returns>
        public override string ToString() =>
            this.Service.ToString(CultureInfo.InvariantCulture)
            + ":"
            + this.Operation.ToString(CultureInfo.InvariantCulture)
            + "="
            + this.BackendType;
    }
}