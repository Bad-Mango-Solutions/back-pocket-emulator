// <copyright file="TrapRegistry.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Bus;

using BadMango.Emulator.Core;
using BadMango.Emulator.Core.Interfaces.Cpu;

using Interfaces;

/// <summary>
/// High-performance trap registry with O(1) lookup for ROM routine interception.
/// </summary>
/// <remarks>
/// <para>
/// The trap registry enables native implementations of ROM routines and I/O operations
/// for performance optimization. Traps are organized by address, operation type, and
/// memory context.
/// </para>
/// <para>
/// The registry is context-aware, supporting:
/// </para>
/// <list type="bullet">
/// <item><description>Slot dependency checks for slot ROM traps ($Cn00-$CnFF)</description></item>
/// <item><description>Expansion ROM selection checks for expansion ROM traps ($C800-$CFFF)</description></item>
/// <item><description>Memory context checks for different RAM banks (LC RAM, Aux RAM, ProDOS, etc.)</description></item>
/// </list>
/// </remarks>
public sealed class TrapRegistry : ITrapRegistry, ITrapRegistryObserver
{
    /// <summary>
    /// Slot value for a trap that is not slot-dependent. Slots 1-7 are expansion slots.
    /// </summary>
    private const int SlotIndependent = 0;

    /// <summary>
    /// 4KB pages in the low 64KB. The CPU write fast path tests one bit of this mask.
    /// </summary>
    private const int LowWriteTrapPages = 16;

    /// <summary>
    /// Page shift for the write-trap mask. Matches <see cref="MainBus"/> 4KB pages.
    /// </summary>
    private const int WriteTrapPageShift = 12;

    /// <summary>
    /// O(1) lookup for traps by address, operation, and memory context.
    /// </summary>
    private readonly Dictionary<TrapKey, TrapEntry> traps = [];

    /// <summary>
    /// O(1) address-only index for fast pre-screening in the CPU hot loop.
    /// Maps each trapped address to the number of traps registered at that address,
    /// enabling reference-counted maintenance during register/unregister operations.
    /// </summary>
    private readonly Dictionary<Addr, int> trappedAddresses = [];

    /// <summary>
    /// Reference counts of traps by address and operation, ignoring slot and memory context.
    /// </summary>
    private readonly Dictionary<OperationAddressKey, int> operationCounts = [];

    /// <summary>
    /// Category enable/disable state. Contains disabled categories.
    /// </summary>
    private readonly HashSet<TrapCategory> disabledCategories = [];

    /// <summary>
    /// Slot manager for context checks.
    /// </summary>
    private readonly ISlotManager? slotManager;

    /// <summary>
    /// Language Card state for LC RAM state checks.
    /// </summary>
    private readonly ILanguageCardState? languageCard;

    /// <summary>
    /// Optional delegate to determine the active memory context for an address.
    /// </summary>
    private readonly Func<Addr, MemoryContext>? memoryContextResolver;

    /// <summary>
    /// Write-trap counts for the sixteen 4KB pages of the low 64KB.
    /// </summary>
    private readonly int[] lowWriteTrapPageCounts = new int[LowWriteTrapPages];

    /// <summary>
    /// Internal ROM overlay state for slot ROM trap gating.
    /// Assigned again when the I/O page is mapped after this registry is constructed.
    /// </summary>
    private IInternalRomHandler? internalRomHandler;

    /// <summary>
    /// How many read traps are registered. The bus checks this before any address lookup.
    /// </summary>
    private int readTrapCount;

    /// <summary>
    /// How many write traps are registered. The bus checks this before any address lookup.
    /// </summary>
    private int writeTrapCount;

    /// <summary>
    /// Write traps registered above <c>$FFFF</c>. The low-64KB page mask does not cover them.
    /// </summary>
    private int highWriteTrapCount;

    /// <summary>
    /// Bit <c>n</c> is set while page <c>n</c> of the low 64KB has a write trap.
    /// </summary>
    private ushort writeTrapPageMask;

    /// <summary>
    /// How many call traps are registered. The CPU fetch path checks this before any address lookup.
    /// </summary>
    private int callTrapCount;

    /// <summary>
    /// Initializes a new instance of the <see cref="TrapRegistry"/> class.
    /// </summary>
    public TrapRegistry()
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="TrapRegistry"/> class
    /// with slot manager for context-aware trap execution.
    /// </summary>
    /// <param name="slotManager">The slot manager for slot dependency checks.</param>
    public TrapRegistry(ISlotManager slotManager)
    {
        this.slotManager = slotManager;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="TrapRegistry"/> class
    /// with slot manager and Language Card state for full context-awareness.
    /// </summary>
    /// <param name="slotManager">The slot manager for slot dependency checks.</param>
    /// <param name="languageCard">The Language Card state for RAM state checks.</param>
    public TrapRegistry(ISlotManager slotManager, ILanguageCardState? languageCard)
    {
        this.slotManager = slotManager;
        this.languageCard = languageCard;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="TrapRegistry"/> class
    /// with a custom memory context resolver for advanced memory configurations.
    /// </summary>
    /// <param name="slotManager">The slot manager for slot dependency checks.</param>
    /// <param name="languageCard">The Language Card state for RAM state checks.</param>
    /// <param name="memoryContextResolver">
    /// A delegate that determines the active memory context for a given address.
    /// If null, the default behavior uses Language Card state for $D000-$FFFF addresses.
    /// </param>
    /// <param name="internalRomHandler">
    /// The internal ROM handler used to suppress slot ROM traps while INTCXROM/INTC3ROM overlays are active.
    /// </param>
    public TrapRegistry(
        ISlotManager? slotManager,
        ILanguageCardState? languageCard,
        Func<Addr, MemoryContext>? memoryContextResolver,
        IInternalRomHandler? internalRomHandler = null)
    {
        this.slotManager = slotManager;
        this.languageCard = languageCard;
        this.memoryContextResolver = memoryContextResolver;
        this.internalRomHandler = internalRomHandler;
    }

    /// <inheritdoc cref="ITrapRegistryObserver.TrapRegistered" />
    public event Action<TrapInfo>? TrapRegistered;

    /// <inheritdoc cref="ITrapRegistryObserver.TrapUnregistered" />
    public event Action<Addr, TrapOperation, MemoryContext>? TrapUnregistered;

    /// <inheritdoc cref="ITrapRegistryObserver.TrapInvoked" />
    public event Action<TrapInfo, TrapResult, Cycle>? TrapInvoked;

    /// <inheritdoc cref="ITrapRegistryObserver.TrapEnabledChanged" />
    public event Action<Addr, TrapOperation, MemoryContext, bool>? TrapEnabledChanged;

    /// <inheritdoc />
    public int Count => traps.Count;

    /// <summary>
    /// Gets a value indicating whether no trap addresses are registered.
    /// </summary>
    /// <remarks>
    /// Cheap check used by the CPU to skip the per-instruction
    /// <see cref="ContainsAddress"/> lookup when no traps exist.
    /// </remarks>
    public bool IsEmpty
    {
        get => trappedAddresses.Count == 0;
    }

    /// <summary>
    /// Gets or sets the internal ROM handler that suppresses slot-ROM traps while an overlay is active.
    /// </summary>
    /// <value>
    /// The handler captured at construction, or the I/O page assigned after
    /// <c>WithPocket2eIOPage</c> maps it. <see langword="null"/> when the machine has no overlay.
    /// </value>
    public IInternalRomHandler? InternalRomHandler
    {
        get => internalRomHandler;
        set => internalRomHandler = value;
    }

    /// <summary>
    /// Gets a value indicating whether any read trap is registered.
    /// </summary>
    internal bool HasReadTraps => readTrapCount != 0;

    /// <summary>
    /// Gets a value indicating whether any write trap is registered.
    /// </summary>
    internal bool HasWriteTraps => writeTrapCount != 0;

    /// <summary>
    /// Gets the 4KB-page mask of write traps in the low 64KB. Bit <c>n</c> is page <c>n</c>.
    /// </summary>
    internal ushort WriteTrapPageMask => writeTrapPageMask;

    /// <summary>
    /// Gets a value indicating whether a write trap is registered above <c>$FFFF</c>.
    /// </summary>
    internal bool HasWriteTrapsAbove64K => highWriteTrapCount != 0;

    /// <inheritdoc />
    public void Register(
        Addr address,
        string name,
        TrapCategory category,
        TrapHandler handler,
        string? description = null,
        TrapScope scope = TrapScope.Machine)
    {
        Register(address, TrapOperation.Call, name, category, handler, description, scope);
    }

    /// <inheritdoc />
    public void Register(
        Addr address,
        TrapOperation operation,
        string name,
        TrapCategory category,
        TrapHandler handler,
        string? description = null,
        TrapScope scope = TrapScope.Machine)
    {
        RegisterWithContext(address, operation, MemoryContexts.Rom, name, category, handler, description, scope);
    }

    /// <inheritdoc />
    public void RegisterWithContext(
        Addr address,
        MemoryContext memoryContext,
        string name,
        TrapCategory category,
        TrapHandler handler,
        string? description = null,
        TrapScope scope = TrapScope.Machine)
    {
        RegisterWithContext(address, TrapOperation.Call, memoryContext, name, category, handler, description, scope);
    }

    /// <inheritdoc />
    public void RegisterWithContext(
        Addr address,
        TrapOperation operation,
        MemoryContext memoryContext,
        string name,
        TrapCategory category,
        TrapHandler handler,
        string? description = null,
        TrapScope scope = TrapScope.Machine)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(handler);

        var key = new TrapKey(address, operation, memoryContext, SlotIndependent);
        if (traps.ContainsKey(key))
        {
            throw new InvalidOperationException(
                $"A trap for operation '{operation}' in context '{memoryContext}' is already registered at address ${address:X4}.");
        }

        var entry = new TrapEntry
        {
            Address = address,
            Operation = operation,
            Name = name,
            Category = category,
            Handler = handler,
            Description = description,
            MemoryContext = memoryContext,
            Scope = scope,
        };

        traps[key] = entry;

        // Update address index
        NoteRegistered(address, operation);

        // Notify observers
        TrapRegistered?.Invoke(entry.ToTrapInfo());
    }

    /// <inheritdoc />
    public void RegisterSlotDependent(
        Addr address,
        int slot,
        string name,
        TrapCategory category,
        TrapHandler handler,
        string? description = null,
        TrapScope scope = TrapScope.Card)
    {
        RegisterSlotDependent(address, TrapOperation.Call, slot, name, category, handler, description, scope);
    }

    /// <inheritdoc />
    public void RegisterSlotDependent(
        Addr address,
        TrapOperation operation,
        int slot,
        string name,
        TrapCategory category,
        TrapHandler handler,
        string? description = null,
        TrapScope scope = TrapScope.Card)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(handler);
        ValidateSlotNumber(slot);

        var key = new TrapKey(address, operation, MemoryContexts.Rom, slot);
        if (traps.ContainsKey(key))
        {
            throw new InvalidOperationException(
                $"A trap for operation '{operation}' in slot {slot} is already registered at address ${address:X4}.");
        }

        // Determine if this is in expansion ROM space ($C800-$CFFF)
        bool requiresExpansionRom = address >= 0xC800 && address <= 0xCFFF;

        var entry = new TrapEntry
        {
            Address = address,
            Operation = operation,
            Name = name,
            Category = category,
            Handler = handler,
            Description = description,
            SlotNumber = slot,
            RequiresExpansionRom = requiresExpansionRom,
            MemoryContext = MemoryContexts.Rom,
            Scope = scope,
        };

        traps[key] = entry;

        // Update address index
        NoteRegistered(address, operation);

        // Notify observers
        TrapRegistered?.Invoke(entry.ToTrapInfo());
    }

    /// <inheritdoc />
    public void RegisterLanguageCardRam(
        Addr address,
        string name,
        TrapCategory category,
        TrapHandler handler,
        string? description = null,
        TrapScope scope = TrapScope.Machine)
    {
        RegisterLanguageCardRam(address, TrapOperation.Call, name, category, handler, description, scope);
    }

    /// <inheritdoc />
    public void RegisterLanguageCardRam(
        Addr address,
        TrapOperation operation,
        string name,
        TrapCategory category,
        TrapHandler handler,
        string? description = null,
        TrapScope scope = TrapScope.Machine)
    {
        RegisterWithContext(address, operation, MemoryContexts.LanguageCardRam, name, category, handler, description, scope);
    }

    /// <inheritdoc />
    public bool Unregister(Addr address)
    {
        return Unregister(address, TrapOperation.Call);
    }

    /// <inheritdoc />
    public bool Unregister(Addr address, TrapOperation operation)
    {
        return UnregisterWithContext(address, operation, MemoryContexts.Rom);
    }

    /// <inheritdoc />
    public bool UnregisterWithContext(Addr address, MemoryContext memoryContext)
    {
        return UnregisterWithContext(address, TrapOperation.Call, memoryContext);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Removes the slot-independent trap only. Slot-dependent traps stay until
    /// <see cref="UnregisterSlotTraps"/>.
    /// </remarks>
    public bool UnregisterWithContext(Addr address, TrapOperation operation, MemoryContext memoryContext)
    {
        var key = new TrapKey(address, operation, memoryContext, SlotIndependent);
        if (!traps.Remove(key))
        {
            return false;
        }

        NoteRemoved(address, operation);
        TrapUnregistered?.Invoke(address, operation, memoryContext);
        return true;
    }

    /// <inheritdoc />
    public bool UnregisterLanguageCardRam(Addr address)
    {
        return UnregisterLanguageCardRam(address, TrapOperation.Call);
    }

    /// <inheritdoc />
    public bool UnregisterLanguageCardRam(Addr address, TrapOperation operation)
    {
        return UnregisterWithContext(address, operation, MemoryContexts.LanguageCardRam);
    }

    /// <inheritdoc />
    public bool UnregisterSlotDependent(Addr address, int slot)
    {
        ValidateSlotNumber(slot);
        var key = new TrapKey(address, TrapOperation.Call, MemoryContexts.Rom, slot);
        if (!traps.Remove(key))
        {
            return false;
        }

        NoteRemoved(address, TrapOperation.Call);
        TrapUnregistered?.Invoke(address, TrapOperation.Call, MemoryContexts.Rom);
        return true;
    }

    /// <inheritdoc />
    public void UnregisterSlotTraps(int slot)
    {
        ValidateSlotNumber(slot);

        // SlotNumber is set only by RegisterSlotDependent. Fixed-address traps have none.
        var keysToRemove = traps
            .Where(kvp => kvp.Value.SlotNumber == slot)
            .Select(kvp => kvp.Key)
            .ToList();

        foreach (var key in keysToRemove)
        {
            traps.Remove(key);
            NoteRemoved(key.Address, key.Operation);
            TrapUnregistered?.Invoke(key.Address, key.Operation, key.MemoryContext);
        }
    }

    /// <inheritdoc />
    public void UnregisterContextTraps(MemoryContext memoryContext)
    {
        var keysToRemove = traps
            .Where(kvp => kvp.Value.MemoryContext == memoryContext)
            .Select(kvp => kvp.Key)
            .ToList();

        foreach (var key in keysToRemove)
        {
            traps.Remove(key);
            NoteRemoved(key.Address, key.Operation);
            TrapUnregistered?.Invoke(key.Address, key.Operation, key.MemoryContext);
        }
    }

    /// <inheritdoc />
    public int UnregisterScope(TrapScope scope)
    {
        var keysToRemove = traps
            .Where(kvp => kvp.Value.Scope == scope)
            .Select(kvp => kvp.Key)
            .ToList();

        foreach (var key in keysToRemove)
        {
            traps.Remove(key);
            NoteRemoved(key.Address, key.Operation);
            TrapUnregistered?.Invoke(key.Address, key.Operation, key.MemoryContext);
        }

        return keysToRemove.Count;
    }

    /// <inheritdoc />
    public TrapResult TryExecute(Addr address, ICpu cpu, IMemoryBus bus, IEventContext context)
    {
        return TryExecute(address, TrapOperation.Call, cpu, bus, context);
    }

    /// <inheritdoc />
    public TrapResult TryExecute(Addr address, TrapOperation operation, ICpu cpu, IMemoryBus bus, IEventContext context)
    {
        // Determine which memory context is active
        var activeContext = ResolveMemoryContext(address);

        // Slot-dependent entries are keyed by slot so two cards can share $C800.
        // The active slot (expansion ROM) or the slot page ($Cnxx) selects which one runs.
        if (!TrySelectEntry(address, operation, activeContext, out var entry))
        {
            return TrapResult.NotHandled;
        }

        // Check if trap is enabled
        if (!entry.IsEnabled)
        {
            return TrapResult.NotHandled;
        }

        // Check if category is disabled
        if (disabledCategories.Contains(entry.Category))
        {
            return TrapResult.NotHandled;
        }

        // Check context conditions (for slot-dependent traps)
        if (!CheckContext(entry))
        {
            return TrapResult.NotHandled;
        }

        // Execute the handler
        var result = entry.Handler(cpu, bus, context);

        // Notify observers after execution
        TrapInvoked?.Invoke(entry.ToTrapInfo(), result, context.Scheduler.Now);

        return result;
    }

    /// <inheritdoc />
    public bool ContainsAddress(Addr address)
    {
        return trappedAddresses.ContainsKey(address);
    }

    /// <inheritdoc />
    public bool HasTrap(Addr address)
    {
        return HasTrap(address, TrapOperation.Call);
    }

    /// <inheritdoc />
    public bool HasTrap(Addr address, TrapOperation operation)
    {
        if (!IsOperationRegistered(operation))
        {
            return false;
        }

        return operationCounts.ContainsKey(new OperationAddressKey(address, operation));
    }

    /// <summary>
    /// Checks whether a call trap is registered at <paramref name="address"/>.
    /// </summary>
    /// <param name="address">The instruction fetch address.</param>
    /// <returns>
    /// <see langword="false"/> when no call traps are registered, without an address lookup.
    /// Otherwise <see langword="true"/> when a call trap exists at the address in any context or slot.
    /// </returns>
    /// <remarks>
    /// The CPU fetch path calls this so a read-only or write-only trap at the program counter
    /// is not treated as a call trap. An empty registry, or one with only read and write traps,
    /// returns after reading <see cref="callTrapCount"/>.
    /// </remarks>
    public bool MayHaveCallTrap(Addr address)
    {
        return callTrapCount != 0
            && operationCounts.ContainsKey(new OperationAddressKey(address, TrapOperation.Call));
    }

    /// <inheritdoc />
    public TrapInfo? GetTrapInfo(Addr address)
    {
        return GetTrapInfo(address, TrapOperation.Call);
    }

    /// <inheritdoc />
    public TrapInfo? GetTrapInfo(Addr address, TrapOperation operation)
    {
        return GetTrapInfo(address, operation, MemoryContexts.Rom);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Returns the trap <see cref="TryExecute(Addr, TrapOperation, ICpu, IMemoryBus, IEventContext)"/>
    /// would select: the active slot for slot and expansion ROM, otherwise the slot-independent trap.
    /// </remarks>
    public TrapInfo? GetTrapInfo(Addr address, TrapOperation operation, MemoryContext memoryContext)
    {
        if (!TrySelectEntry(address, operation, memoryContext, out TrapEntry entry))
        {
            return null;
        }

        return entry.ToTrapInfo();
    }

    /// <inheritdoc />
    public IEnumerable<TrapInfo> GetTrapsAtAddress(Addr address)
    {
        return GetTrapsAtAddress(address, TrapOperation.Call);
    }

    /// <inheritdoc />
    public IEnumerable<TrapInfo> GetTrapsAtAddress(Addr address, TrapOperation operation)
    {
        return traps
            .Where(kvp => kvp.Key.Address == address && kvp.Key.Operation == operation)
            .Select(kvp => kvp.Value.ToTrapInfo());
    }

    /// <inheritdoc />
    public bool SetEnabled(Addr address, bool enabled)
    {
        return SetEnabled(address, TrapOperation.Call, enabled);
    }

    /// <inheritdoc />
    public bool SetEnabled(Addr address, TrapOperation operation, bool enabled)
    {
        return SetEnabled(address, operation, enabled, MemoryContexts.Rom);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Updates the slot-independent trap only. Slot-dependent traps are unchanged.
    /// </remarks>
    public bool SetEnabled(Addr address, TrapOperation operation, bool enabled, MemoryContext memoryContext)
    {
        var key = new TrapKey(address, operation, memoryContext, SlotIndependent);
        if (!traps.TryGetValue(key, out TrapEntry? entry) || entry is null)
        {
            return false;
        }

        bool previousState = entry.IsEnabled;
        entry.IsEnabled = enabled;
        if (previousState != enabled)
        {
            TrapEnabledChanged?.Invoke(address, operation, memoryContext, enabled);
        }

        return true;
    }

    /// <inheritdoc />
    public int SetCategoryEnabled(TrapCategory category, bool enabled)
    {
        int count = 0;

        if (enabled)
        {
            // Remove from disabled set
            if (disabledCategories.Remove(category))
            {
                // Count traps in this category
                count = traps.Values.Count(e => e.Category == category);
            }
        }
        else
        {
            // Add to disabled set
            if (disabledCategories.Add(category))
            {
                // Count traps in this category
                count = traps.Values.Count(e => e.Category == category);
            }
        }

        return count;
    }

    /// <inheritdoc />
    public IEnumerable<Addr> GetRegisteredAddresses()
    {
        return traps.Keys.Select(k => k.Address).Distinct();
    }

    /// <inheritdoc />
    public IEnumerable<TrapInfo> GetAllTraps()
    {
        return traps.Values.Select(e => e.ToTrapInfo());
    }

    /// <inheritdoc />
    public IEnumerable<MemoryContext> GetRegisteredContexts()
    {
        return traps.Keys.Select(k => k.MemoryContext).Distinct();
    }

    /// <inheritdoc />
    public void Clear()
    {
        traps.Clear();
        trappedAddresses.Clear();
        operationCounts.Clear();
        disabledCategories.Clear();
        readTrapCount = 0;
        writeTrapCount = 0;
        callTrapCount = 0;
        Array.Clear(lowWriteTrapPageCounts);
        highWriteTrapCount = 0;
        writeTrapPageMask = 0;
    }

    /// <summary>
    /// Checks whether a trap for <paramref name="operation"/> is registered at <paramref name="address"/>.
    /// </summary>
    /// <param name="address">The address to check.</param>
    /// <param name="operation">The operation to check.</param>
    /// <returns>
    /// <see langword="true"/> when at least one trap for that operation exists at the address.
    /// </returns>
    internal bool ContainsOperation(Addr address, TrapOperation operation)
    {
        return operationCounts.ContainsKey(new OperationAddressKey(address, operation));
    }

    /// <summary>
    /// Validates that a slot number is in the valid range (1-7).
    /// </summary>
    /// <param name="slot">The slot number to validate.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when <paramref name="slot"/> is not in the range 1-7.
    /// </exception>
    private static void ValidateSlotNumber(int slot)
    {
        if (slot < 1 || slot > 7)
        {
            throw new ArgumentOutOfRangeException(
                nameof(slot),
                slot,
                "Slot number must be between 1 and 7.");
        }
    }

    /// <summary>
    /// Selects the trap for an address. A slot-dependent entry for the active slot wins
    /// over a slot-independent entry at the same address.
    /// </summary>
    /// <param name="address">The address being executed or accessed.</param>
    /// <param name="operation">The operation being performed.</param>
    /// <param name="activeContext">The memory context resolved for <paramref name="address"/>.</param>
    /// <param name="entry">The selected entry when this method returns <see langword="true"/>.</param>
    /// <returns><see langword="true"/> when an entry is registered for the active slot or for no slot.</returns>
    private bool TrySelectEntry(
        Addr address,
        TrapOperation operation,
        MemoryContext activeContext,
        out TrapEntry entry)
    {
        int? activeSlot = ResolveActiveSlot(address);
        if (activeSlot is int slot
            && traps.TryGetValue(new TrapKey(address, operation, activeContext, slot), out TrapEntry? slotEntry)
            && slotEntry is not null)
        {
            entry = slotEntry;
            return true;
        }

        if (traps.TryGetValue(
                new TrapKey(address, operation, activeContext, SlotIndependent),
                out TrapEntry? fixedEntry)
            && fixedEntry is not null)
        {
            entry = fixedEntry;
            return true;
        }

        entry = null!;
        return false;
    }

    /// <summary>
    /// Resolves which slot's trap is visible at <paramref name="address"/>.
    /// </summary>
    /// <param name="address">The address being executed or accessed.</param>
    /// <returns>
    /// The active expansion slot for <c>$C800-$CFFF</c>, the slot encoded in a
    /// <c>$C100-$C7FF</c> address, or <see langword="null"/> when no slot applies.
    /// </returns>
    private int? ResolveActiveSlot(Addr address)
    {
        if (slotManager is null || address < 0xC100 || address > 0xCFFF)
        {
            return null;
        }

        if (address >= 0xC800)
        {
            return slotManager.ActiveExpansionSlot;
        }

        int slotFromPage = (int)((address >> 8) & 0x0F);
        return slotFromPage is >= 1 and <= 7 ? slotFromPage : null;
    }

    /// <summary>
    /// Resolves the active memory context for an address.
    /// </summary>
    /// <param name="address">The address to resolve.</param>
    /// <returns>The active memory context for the address.</returns>
    private MemoryContext ResolveMemoryContext(Addr address)
    {
        // Use custom resolver if provided
        if (memoryContextResolver is not null)
        {
            return memoryContextResolver(address);
        }

        // Default behavior: check Language Card state for $D000-$FFFF
        if (address >= 0xD000 && languageCard is not null && languageCard.IsRamReadEnabled)
        {
            return MemoryContexts.LanguageCardRam;
        }

        return MemoryContexts.Rom;
    }

    /// <summary>
    /// Checks if the context conditions for a trap are met.
    /// </summary>
    /// <param name="entry">The trap entry to check.</param>
    /// <returns><see langword="true"/> if the trap should fire; otherwise, <see langword="false"/>.</returns>
    /// <remarks>
    /// This method checks slot-dependent conditions. Memory context selection is handled
    /// in the TryExecute method by selecting the appropriate trap key based on
    /// the active memory context.
    /// </remarks>
    private bool CheckContext(TrapEntry entry)
    {
        // Check slot dependency for slot ROM traps
        if (entry.SlotNumber is { } slot)
        {
            if (slotManager is null)
            {
                return false;
            }

            // Check if the slot has a card installed
            if (slotManager.GetCard(slot) is null)
            {
                return false;
            }

            if (IsSuppressedByInternalRomOverlay(entry.Address))
            {
                return false;
            }

            // Check expansion ROM selection for $C800-$CFFF traps
            if (entry.RequiresExpansionRom && slotManager.ActiveExpansionSlot != slot)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Determines whether slot ROM trap execution is suppressed by active internal ROM overlays.
    /// </summary>
    /// <param name="address">The trap address.</param>
    /// <returns><see langword="true"/> when the internal ROM overlay suppresses the trap.</returns>
    private bool IsSuppressedByInternalRomOverlay(Addr address)
    {
        if (internalRomHandler is null || address < 0xC100 || address > 0xCFFF)
        {
            return false;
        }

        if (internalRomHandler.IsIntCxRomEnabled)
        {
            return true;
        }

        if (internalRomHandler.IsIntC3RomEnabled && address >= 0xC300 && address <= 0xC3FF)
        {
            return true;
        }

        return internalRomHandler.IsIntC8RomEnabled && address >= 0xC800 && address <= 0xCFFF;
    }

    /// <summary>
    /// Adds an address to the address index, incrementing its reference count.
    /// </summary>
    /// <param name="address">The address to add.</param>
    private void AddToAddressIndex(Addr address)
    {
        trappedAddresses[address] = trappedAddresses.TryGetValue(address, out var count)
            ? count + 1
            : 1;
    }

    /// <summary>
    /// Removes an address from the address index, decrementing its reference count.
    /// Removes the entry entirely when the count reaches zero.
    /// </summary>
    /// <param name="address">The address to remove.</param>
    private void RemoveFromAddressIndex(Addr address)
    {
        if (trappedAddresses.TryGetValue(address, out var count))
        {
            if (count <= 1)
            {
                trappedAddresses.Remove(address);
            }
            else
            {
                trappedAddresses[address] = count - 1;
            }
        }
    }

    /// <summary>
    /// Records one new trap in the address and operation indexes.
    /// </summary>
    /// <param name="address">The trap address.</param>
    /// <param name="operation">The operation that triggers the trap.</param>
    private void NoteRegistered(Addr address, TrapOperation operation)
    {
        AddToAddressIndex(address);
        AddOperation(address, operation);
    }

    /// <summary>
    /// Drops one trap from the address and operation indexes.
    /// </summary>
    /// <param name="address">The trap address.</param>
    /// <param name="operation">The operation that triggered the trap.</param>
    private void NoteRemoved(Addr address, TrapOperation operation)
    {
        RemoveFromAddressIndex(address);
        RemoveOperation(address, operation);
    }

    /// <summary>
    /// Increments the operation index and the per-operation counter.
    /// </summary>
    /// <param name="address">The trap address.</param>
    /// <param name="operation">The operation that triggers the trap.</param>
    private void AddOperation(Addr address, TrapOperation operation)
    {
        var operationKey = new OperationAddressKey(address, operation);
        operationCounts[operationKey] = operationCounts.TryGetValue(operationKey, out int count)
            ? count + 1
            : 1;

        switch (operation)
        {
            case TrapOperation.Read:
                readTrapCount++;
                break;
            case TrapOperation.Write:
                writeTrapCount++;
                NoteWriteTrapPage(address, 1);
                break;
            case TrapOperation.Call:
                callTrapCount++;
                break;
        }
    }

    /// <summary>
    /// Decrements the operation index and the per-operation counter.
    /// </summary>
    /// <param name="address">The trap address.</param>
    /// <param name="operation">The operation that triggered the trap.</param>
    private void RemoveOperation(Addr address, TrapOperation operation)
    {
        var operationKey = new OperationAddressKey(address, operation);
        if (!operationCounts.TryGetValue(operationKey, out int count))
        {
            return;
        }

        if (count <= 1)
        {
            operationCounts.Remove(operationKey);
        }
        else
        {
            operationCounts[operationKey] = count - 1;
        }

        switch (operation)
        {
            case TrapOperation.Read:
                if (readTrapCount > 0)
                {
                    readTrapCount--;
                }

                break;
            case TrapOperation.Write:
                if (writeTrapCount > 0)
                {
                    writeTrapCount--;
                }

                NoteWriteTrapPage(address, -1);
                break;
            case TrapOperation.Call:
                if (callTrapCount > 0)
                {
                    callTrapCount--;
                }

                break;
        }
    }

    /// <summary>
    /// Keeps the low-64KB page mask and the high-address counter aligned with one write trap.
    /// </summary>
    /// <param name="address">The write-trap address.</param>
    /// <param name="delta"><c>1</c> when the trap is added and <c>-1</c> when it is removed.</param>
    private void NoteWriteTrapPage(Addr address, int delta)
    {
        if (address <= 0xFFFF)
        {
            int page = (int)(address >> WriteTrapPageShift);
            int count = lowWriteTrapPageCounts[page] + delta;
            if (count < 0)
            {
                count = 0;
            }

            lowWriteTrapPageCounts[page] = count;
            ushort bit = (ushort)(1u << page);
            writeTrapPageMask = count > 0
                ? (ushort)(writeTrapPageMask | bit)
                : (ushort)(writeTrapPageMask & (ushort)~bit);
            return;
        }

        highWriteTrapCount = Math.Max(0, highWriteTrapCount + delta);
    }

    /// <summary>
    /// Reports whether any trap of <paramref name="operation"/> is registered.
    /// </summary>
    /// <param name="operation">The operation to check.</param>
    /// <returns><see langword="true"/> when the matching counter is non-zero.</returns>
    private bool IsOperationRegistered(TrapOperation operation)
    {
        return operation switch
        {
            TrapOperation.Read => readTrapCount != 0,
            TrapOperation.Write => writeTrapCount != 0,
            TrapOperation.Call => callTrapCount != 0,
            _ => false,
        };
    }

    /// <summary>
    /// Key for the operation index. Slot and memory context are resolved later.
    /// </summary>
    /// <param name="Address">The memory address.</param>
    /// <param name="Operation">The operation type (read, write, call).</param>
    private readonly record struct OperationAddressKey(Addr Address, TrapOperation Operation);

    /// <summary>
    /// Key for the trap dictionary combining address, operation, memory context, and slot.
    /// </summary>
    /// <param name="Address">The memory address.</param>
    /// <param name="Operation">The operation type (read, write, call).</param>
    /// <param name="MemoryContext">The memory context this trap targets.</param>
    /// <param name="Slot">
    /// The expansion slot for a slot-dependent trap, or <see cref="SlotIndependent"/> otherwise.
    /// </param>
    private readonly record struct TrapKey(Addr Address, TrapOperation Operation, MemoryContext MemoryContext, int Slot);

    /// <summary>
    /// Internal storage for a registered trap entry.
    /// </summary>
    private sealed class TrapEntry
    {
        /// <summary>
        /// Gets or sets the memory address where this trap is registered.
        /// </summary>
        public required Addr Address { get; set; }

        /// <summary>
        /// Gets or sets the operation type that triggers this trap.
        /// </summary>
        public required TrapOperation Operation { get; set; }

        /// <summary>
        /// Gets or sets the human-readable name for the trap.
        /// </summary>
        public required string Name { get; set; }

        /// <summary>
        /// Gets or sets the classification of the trap for filtering.
        /// </summary>
        public required TrapCategory Category { get; set; }

        /// <summary>
        /// Gets or sets the native implementation delegate.
        /// </summary>
        public required TrapHandler Handler { get; set; }

        /// <summary>
        /// Gets or sets the optional detailed description for tooling.
        /// </summary>
        public string? Description { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether this trap is enabled.
        /// </summary>
        public bool IsEnabled { get; set; } = true;

        /// <summary>
        /// Gets or sets the slot number for slot-dependent traps.
        /// </summary>
        public int? SlotNumber { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether this trap requires expansion ROM.
        /// </summary>
        public bool RequiresExpansionRom { get; set; }

        /// <summary>
        /// Gets or sets the memory context this trap targets.
        /// </summary>
        public MemoryContext MemoryContext { get; set; } = MemoryContexts.Rom;

        /// <summary>
        /// Gets or sets who owns this trap. Not consulted by <see cref="TryExecute(Addr, TrapOperation, ICpu, IMemoryBus, IEventContext)"/>.
        /// </summary>
        public TrapScope Scope { get; set; } = TrapScope.Machine;

        /// <summary>
        /// Creates a TrapInfo from this entry.
        /// </summary>
        /// <returns>The trap information.</returns>
        public TrapInfo ToTrapInfo() => new(
            Address,
            Name,
            Category,
            Operation,
            Handler,
            Description,
            IsEnabled,
            SlotNumber,
            MemoryContext,
            Scope);
    }
}