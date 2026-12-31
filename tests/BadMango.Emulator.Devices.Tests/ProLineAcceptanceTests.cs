// <copyright file="ProLineAcceptanceTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Debug.Abstractions;
using BadMango.Emulator.Debug.Infrastructure;
using BadMango.Emulator.Debug.Infrastructure.Commands;
using BadMango.Emulator.Devices.Interfaces;
using BadMango.Emulator.Systems;

/// <summary>
/// Opt-in ProLine 3.0 acceptance over the Hayes transport.
/// </summary>
/// <remarks>
/// <para>
/// Set <c>PROLINE_PROFILE</c> to a Pocket2e machine profile with the ProLine
/// volume mounted, a clock card, and a <c>pocketserial</c> card in slot 2 using
/// jumper <c>modem</c>, cable <c>proline-ssc</c>, and transport
/// <c>{ kind: hayes, bind: 127.0.0.1, mode: telnet }</c>. Leave
/// <c>honorRts</c>, <c>dtrHangup</c>, <c>stripNullAfterCr</c>, and
/// <c>linePolicy</c> at their defaults. Set <c>PROLINE_USER</c> and
/// <c>PROLINE_PASSWORD</c> to a ProLine account that uses the default
/// <c>csh</c> login script and can write files in its home directory.
/// Optional <c>PROLINE_START</c> is the BASIC commands that start ProLine,
/// separated by <c>;</c>, such as <c>PREFIX /APPS/PL;-STARTUP</c>.
/// </para>
/// <para>
/// The ProLine volume's <c>etc/rsrc/startup.rsrc</c> loads the <c>Modem</c>
/// module with the stock <c>Std.Hayes.Modem</c> modemcap.
/// </para>
/// <para>
/// Run with:
/// <c>dotnet test tests/BadMango.Emulator.Devices.Tests/BadMango.Emulator.Devices.Tests.csproj -c Release --filter "FullyQualifiedName~ProLineAcceptanceTests"</c>.
/// </para>
/// </remarks>
[TestFixture]
public sealed class ProLineAcceptanceTests
{
    private const int Slot = 2;
    private const ushort CursorRowAddress = 0x25;
    private const ushort CursorColumn40Address = 0x24;
    private const ushort CursorColumn80Address = 0x057B;
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(20);
    private static readonly TimeSpan BootCeiling = TimeSpan.FromSeconds(180);
    private static readonly TimeSpan TransferCeiling = TimeSpan.FromSeconds(300);
    private static readonly TimeSpan DefaultCeiling = TimeSpan.FromSeconds(60);
    private static readonly Regex IdlePrompt = new(@"^Waiting < \d\d:\d\d:\d\d > $", RegexOptions.CultureInvariant);
    private static readonly Regex ShellPrompt = new(@"^\d+[%#] $", RegexOptions.CultureInvariant);

    /// <summary>
    /// Runs the telnet ProLine acceptance path, including local login and binary XMODEM.
    /// </summary>
    /// <returns>A task that completes when the acceptance steps finish.</returns>
    [Test]
    [Explicit]
    public async Task Telnet_LocalAndRemoteAcceptance()
        => await RunAcceptanceAsync(raw: false).ConfigureAwait(false);

    /// <summary>
    /// Runs the raw-mode ProLine remote acceptance path.
    /// </summary>
    /// <returns>A task that completes when the acceptance steps finish.</returns>
    [Test]
    [Explicit]
    public async Task Raw_RemoteAcceptance()
        => await RunAcceptanceAsync(raw: true).ConfigureAwait(false);

    /// <summary>
    /// Copies drive images to <paramref name="tempDirectory"/> and rewrites the effective slot 2 transport.
    /// </summary>
    /// <param name="profile">The machine profile to mutate.</param>
    /// <param name="resolver">The path resolver for profile-relative image paths.</param>
    /// <param name="tempDirectory">The directory that receives copied drive images.</param>
    /// <param name="raw"><see langword="true"/> to select raw Hayes mode; otherwise telnet.</param>
    internal static void PrepareProfile(
        MachineProfile profile,
        ProfilePathResolver resolver,
        string tempDirectory,
        bool raw)
    {
        int copyIndex = 0;
        object? effectiveSlot2 = EffectiveSlotCard(profile, Slot);
        ForEachMutableCard(
            profile,
            (entry, _, _, config, setConfig) =>
            {
                if (config is not JsonElement cardConfig)
                {
                    return;
                }

                JsonObject configObject = JsonNode.Parse(cardConfig.GetRawText())!.AsObject();
                RewriteDriveImages(configObject, resolver, tempDirectory, ref copyIndex);
                if (ReferenceEquals(entry, effectiveSlot2))
                {
                    JsonObject transport = configObject["transport"]!.AsObject();
                    transport["listenPort"] = 0;
                    transport["mode"] = raw ? "raw" : "telnet";
                    if (raw)
                    {
                        transport["stripNullAfterCr"] = false;
                    }
                }

                setConfig(JsonSerializer.SerializeToElement(configObject));
            },
            allNamedSets: true);
    }

    private static async Task RunAcceptanceAsync(bool raw)
    {
        AcceptanceInputs inputs = AssumeInputs();
        string? tempDirectory = null;
        IMachine? machine = null;
        DebugContext? debugContext = null;
        Task? runTask = null;
        AcceptanceRun? run = null;
        ExceptionDispatchInfo? failure = null;
        try
        {
            tempDirectory = Path.Join(Path.GetTempPath(), "bpe-proline-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDirectory);
            PrepareProfile(inputs.Profile, inputs.Resolver, tempDirectory, raw);
            machine = MachineFactory.CreateMachine(inputs.Profile, inputs.Resolver);
            Assert.That(
                machine.ClockSpeedHz,
                Is.GreaterThan(0),
                "cpu.clockSpeed must be greater than 0.");
            await machine.PowerOnAsync().ConfigureAwait(false);
            runTask = machine.RunAsync();
            debugContext = new DebugContext(new CommandDispatcher(), TextWriter.Null, TextWriter.Null);
            debugContext.AttachMachine(machine);
            var session = new MachineDebugSession(debugContext);
            run = new AcceptanceRun(machine, session, runTask, inputs.User, inputs.Password, raw);
            run.BootToIdle();
            if (!raw)
            {
                run.LocalLoginAndLogout();
            }

            ProLineTestClient remote = run.ConnectAndRemoteLogin();
            if (!raw)
            {
                run.EnableTelnetBinary(remote);
            }

            run.XmodemRoundTrip(remote);
            run.RemoteLogout(remote);
            run.CarrierLossOnDisconnect();
        }
        catch (Exception ex) when (IsRecoverable(ex))
        {
            failure = ExceptionDispatchInfo.Capture(ex);
        }
        finally
        {
            failure = RunTeardownStep(failure, () => run?.Dispose());
            failure = RunTeardownStep(failure, () => machine?.Stop());
            if (runTask is not null)
            {
                Task machineRun = runTask;
                failure = await RunTeardownStepAsync(failure, () => machineRun).ConfigureAwait(false);
            }

            if (machine is not null)
            {
                IMachine runningMachine = machine;
                failure = await RunTeardownStepAsync(failure, () => runningMachine.PowerOffAsync()).ConfigureAwait(false);
                failure = RunTeardownStep(failure, runningMachine.Dispose);
            }

            failure = RunTeardownStep(failure, () => debugContext?.Dispose());
            if (tempDirectory is not null && Directory.Exists(tempDirectory))
            {
                string directory = tempDirectory;
                failure = RunTeardownStep(failure, () => Directory.Delete(directory, recursive: true));
            }
        }

        failure?.Throw();
    }

    private static ExceptionDispatchInfo? RunTeardownStep(ExceptionDispatchInfo? failure, Action step)
    {
        try
        {
            step();
        }
        catch (Exception ex) when (IsRecoverable(ex))
        {
            failure ??= ExceptionDispatchInfo.Capture(ex);
        }

        return failure;
    }

    private static async Task<ExceptionDispatchInfo?> RunTeardownStepAsync(
        ExceptionDispatchInfo? failure,
        Func<Task> step)
    {
        try
        {
            await step().ConfigureAwait(false);
        }
        catch (Exception ex) when (IsRecoverable(ex))
        {
            failure ??= ExceptionDispatchInfo.Capture(ex);
        }

        return failure;
    }

    private static bool IsRecoverable(Exception exception)
        => exception is not OutOfMemoryException
            and not StackOverflowException
            and not AccessViolationException;

    private static AcceptanceInputs AssumeInputs()
    {
        string? profileVariable = Environment.GetEnvironmentVariable("PROLINE_PROFILE");
        string? user = Environment.GetEnvironmentVariable("PROLINE_USER");
        string? password = Environment.GetEnvironmentVariable("PROLINE_PASSWORD");
        Assume.That(profileVariable, Is.Not.Null.And.Not.Empty, "PROLINE_PROFILE is not set.");
        Assume.That(user, Is.Not.Null.And.Not.Empty, "PROLINE_USER is not set.");
        Assume.That(password, Is.Not.Null.And.Not.Empty, "PROLINE_PASSWORD is not set.");

        string profilePath = Path.GetFullPath(profileVariable!);
        Assume.That(File.Exists(profilePath), Is.True, $"PROLINE_PROFILE file '{profilePath}' does not exist.");
        MachineProfile? loaded = null;
        string? loadError = null;
        try
        {
            loaded = new MachineProfileLoader().LoadProfileFromFile(profilePath);
        }
        catch (Exception ex) when (ex is IOException
            or UnauthorizedAccessException
            or InvalidOperationException
            or JsonException
            or ArgumentException)
        {
            loadError = ex.Message;
        }

        string loadMessage = loadError is null
            ? $"PROLINE_PROFILE file '{profilePath}' failed to load."
            : $"PROLINE_PROFILE file '{profilePath}' failed to load: {loadError}";
        Assume.That(loaded, Is.Not.Null, loadMessage);
        MachineProfile profile = loaded as MachineProfile ?? throw new InvalidOperationException(loadMessage);

        var resolver = new ProfilePathResolver(new DebugPathResolver().LibraryRoot, profilePath);
        foreach (RomImageProfile romImage in profile.Memory.RomImages ?? [])
        {
            if (ProfilePathResolver.IsEmbeddedResource(romImage.Source))
            {
                continue;
            }

            string resolvedRom = resolver.Resolve(romImage.Source);
            Assume.That(
                File.Exists(resolvedRom),
                Is.True,
                $"PROLINE_PROFILE ROM image '{resolvedRom}' does not exist.");
        }

        AssumeDriveImages(profile, resolver);

        object? effectiveSlot = EffectiveSlotCard(profile, Slot);
        Assume.That(effectiveSlot, Is.Not.Null, "PROLINE_PROFILE slot 2 is missing.");
        (string cardType, JsonElement? slotCardConfig) = ReadMutableCard(effectiveSlot!);
        Assume.That(
            cardType,
            Is.EqualTo("pocketserial").IgnoreCase,
            "PROLINE_PROFILE slot 2 is not a pocketserial card.");
        Assume.That(slotCardConfig, Is.Not.Null, "PROLINE_PROFILE slot 2 pocketserial config is missing.");
        JsonObject slotConfig = JsonNode.Parse(slotCardConfig!.Value.GetRawText())!.AsObject();
        string? kind = slotConfig["transport"]?["kind"]?.GetValue<string>();
        Assume.That(
            kind,
            Is.EqualTo("hayes").IgnoreCase,
            "PROLINE_PROFILE slot 2 transport.kind is not hayes.");
        return new AcceptanceInputs(profile, resolver, user!, password!);
    }

    private static void AssumeDriveImages(MachineProfile profile, ProfilePathResolver resolver)
    {
        ForEachMutableCard(profile, (_, cardSlot, cardType, config, _) =>
        {
            var card = new SlotCardProfile
            {
                Slot = cardSlot,
                Type = cardType,
                Config = config,
            };
            foreach (DriveDeclaration drive in SlotCardDriveParser.Parse(card))
            {
                if (drive.Image is null)
                {
                    continue;
                }

                string resolvedImage = resolver.Resolve(drive.Image);
                Assume.That(
                    File.Exists(resolvedImage),
                    Is.True,
                    $"PROLINE_PROFILE drive image '{resolvedImage}' does not exist.");
            }
        });
    }

    private static void ForEachMutableCard(
        MachineProfile profile,
        Action<object, int, string, JsonElement?, Action<JsonElement?>> visit,
        bool allNamedSets = false)
    {
        foreach (SlotCardProfile card in profile.Slots?.Cards ?? [])
        {
            if (string.IsNullOrWhiteSpace(card.Type))
            {
                continue;
            }

            visit(card, card.Slot, card.Type, card.Config, value => card.Config = value);
        }

        if (allNamedSets)
        {
            if (profile.Slots?.Sets is not null)
            {
                foreach (SlotCardSetProfile setProfile in profile.Slots.Sets.Values)
                {
                    VisitMutableSetCards(setProfile, visit);
                }
            }

            return;
        }

        SlotCardSetProfile? defaultSet = FindDefaultSet(profile);
        if (defaultSet is not null)
        {
            VisitMutableSetCards(defaultSet, visit);
        }
    }

    private static void VisitMutableSetCards(
        SlotCardSetProfile setProfile,
        Action<object, int, string, JsonElement?, Action<JsonElement?>> visit)
    {
        foreach (SlotSetCardProfile card in setProfile.Cards ?? [])
        {
            if (string.IsNullOrWhiteSpace(card.Type))
            {
                continue;
            }

            visit(card, card.Slot, card.Type!, card.Config, value => card.Config = value);
        }
    }

    private static (string Type, JsonElement? Config) ReadMutableCard(object entry)
        => entry switch
        {
            SlotCardProfile card => (card.Type, card.Config),
            SlotSetCardProfile card => (card.Type ?? string.Empty, card.Config),
            _ => throw new InvalidOperationException("Slot card entry type is not supported."),
        };

    private static SlotCardSetProfile? FindDefaultSet(MachineProfile profile)
    {
        SlotSystemProfile? slots = profile.Slots;
        if (slots?.Sets is null || slots.Sets.Count == 0 || string.IsNullOrWhiteSpace(slots.DefaultSet))
        {
            return null;
        }

        foreach ((string setName, SlotCardSetProfile setProfile) in slots.Sets)
        {
            if (string.Equals(setName, slots.DefaultSet, StringComparison.OrdinalIgnoreCase))
            {
                return setProfile;
            }
        }

        return null;
    }

    private static object? EffectiveSlotCard(MachineProfile profile, int slotNumber)
    {
        object? current = null;
        foreach (SlotCardProfile card in (profile.Slots?.Cards ?? []).Where(entry => entry.Slot == slotNumber))
        {
            current = card;
        }

        SlotCardSetProfile? defaultSet = FindDefaultSet(profile);
        if (defaultSet?.Cards is null)
        {
            return current;
        }

        foreach (SlotSetCardProfile overlay in defaultSet.Cards.Where(entry => entry.Slot == slotNumber))
        {
            return string.IsNullOrWhiteSpace(overlay.Type) ? null : overlay;
        }

        return current;
    }

    private static void RewriteDriveImages(
        JsonObject configObject,
        ProfilePathResolver resolver,
        string tempDirectory,
        ref int copyIndex)
    {
        if (configObject["drives"] is not JsonArray drives)
        {
            return;
        }

        foreach (JsonNode? driveNode in drives)
        {
            if (driveNode is not JsonObject drive)
            {
                continue;
            }

            RewriteDrivePath(drive, "image", resolver, tempDirectory, ref copyIndex, copyWhenMissing: false);
            RewriteDrivePath(drive, "saveImage", resolver, tempDirectory, ref copyIndex, copyWhenMissing: true);
        }
    }

    private static void RewriteDrivePath(
        JsonObject drive,
        string key,
        ProfilePathResolver resolver,
        string tempDirectory,
        ref int copyIndex,
        bool copyWhenMissing)
    {
        if (drive[key] is not JsonValue value || !value.TryGetValue(out string? original) || string.IsNullOrWhiteSpace(original))
        {
            return;
        }

        string resolved = resolver.Resolve(original);
        string destination = Path.Join(tempDirectory, $"{copyIndex}-{Path.GetFileName(resolved)}");
        copyIndex++;
        if (File.Exists(resolved))
        {
            File.Copy(resolved, destination);
        }
        else if (!copyWhenMissing)
        {
            Assert.Fail($"PROLINE_PROFILE drive image '{resolved}' does not exist.");
        }

        drive[key] = destination;
    }

    private static byte[] CreateTransferFile()
    {
        byte[] payload = new byte[1300];
        for (int repeat = 0; repeat < 4; repeat++)
        {
            for (int value = 0; value < 256; value++)
            {
                payload[(repeat * 256) + value] = (byte)value;
            }
        }

        payload[1024] = 0x0D;
        payload[1025] = 0x00;
        payload[1026] = 0x0D;
        payload[1027] = 0x0A;
        payload[1028] = 0xFF;
        payload[1029] = 0xFF;
        return payload;
    }

    private sealed record AcceptanceInputs(
        MachineProfile Profile,
        ProfilePathResolver Resolver,
        string User,
        string Password);

    private sealed class AcceptanceRun : IDisposable
    {
        private readonly IMachine machine;
        private readonly MachineDebugSession session;
        private readonly Task runTask;
        private readonly IKeyboardInput keyboard;
        private readonly IMainMemoryProvider memory;
        private readonly IVideoDevice video;
        private readonly PocketSerialCard card;
        private readonly HayesSerialTransport hayes;
        private readonly string user;
        private readonly string password;
        private readonly bool raw;
        private ProLineTestClient? client;
        private DateTime transferDeadlineUtc;

        public AcceptanceRun(
            IMachine machineInstance,
            MachineDebugSession debugSession,
            Task machineRunTask,
            string accountUser,
            string accountPassword,
            bool rawMode)
        {
            machine = machineInstance;
            session = debugSession;
            runTask = machineRunTask;
            user = accountUser;
            password = accountPassword;
            raw = rawMode;
            keyboard = machine.GetComponent<IKeyboardInput>()
                ?? throw new InvalidOperationException("The machine has no keyboard input.");
            memory = machine.GetComponent<IMainMemoryProvider>()
                ?? throw new InvalidOperationException("The machine has no main memory provider.");
            video = machine.GetComponent<IVideoDevice>()
                ?? throw new InvalidOperationException("The machine has no video device.");
            ISlotManager slots = machine.GetComponent<ISlotManager>()
                ?? throw new InvalidOperationException("The machine has no slot manager.");
            card = (PocketSerialCard)slots.Slots[Slot];
            hayes = (HayesSerialTransport)card.Transport;
        }

        public void Dispose()
        {
            client?.Dispose();
            client = null;
        }

        public void BootToIdle()
        {
            string? start = Environment.GetEnvironmentVariable("PROLINE_START");
            if (!string.IsNullOrEmpty(start))
            {
                WaitLocal("BASIC prompt", BootCeiling, prompt => prompt == "]");
                foreach (string command in start.Split(';'))
                {
                    if (command.Length == 0)
                    {
                        continue;
                    }

                    TypeLine(command);
                }
            }

            WaitIdle("Waiting after boot", BootCeiling);
        }

        public void LocalLoginAndLogout()
        {
            TypeLine(string.Empty);
            WaitLocal("local login", DefaultCeiling, prompt => prompt.EndsWith("login: ", StringComparison.Ordinal));
            WaitEmulatedSeconds(10);
            Assert.That(
                LocalPrompt(),
                Does.EndWith("login: "),
                Failure("local login stayed up", clientBytes: null));
            TypeText(user);
            WaitLocal(
                "local user name",
                DefaultCeiling,
                prompt => prompt.EndsWith("login: " + user, StringComparison.Ordinal));
            TypeLine(string.Empty);
            WaitLocal("local password", DefaultCeiling, prompt => prompt.EndsWith("Password: ", StringComparison.Ordinal));
            TypeLine(password);
            ReachLocalShell();
            TypeLine("logout");
            WaitIdle("Waiting after local logout", DefaultCeiling);
        }

        public ProLineTestClient ConnectAndRemoteLogin()
        {
            ProLineTestClient remote = ConnectInbound("ready for inbound call");
            WaitRemote("remote login", DefaultCeiling, prompt => prompt.EndsWith("login: ", StringComparison.Ordinal));
            Assert.That(hayes.IsOnline, Is.True, Failure("Hayes online after answer", remote));
            remote.WriteLine(user);
            WaitRemote("remote password", DefaultCeiling, prompt => prompt.EndsWith("Password: ", StringComparison.Ordinal));
            remote.WriteLine(password);
            ReachRemoteShell(remote);
            return remote;
        }

        public void EnableTelnetBinary(ProLineTestClient remote)
        {
            remote.Pump();
            Assert.That(
                remote.BinaryOffer,
                Is.EqualTo(TelnetTestClient.ExpectedBinaryOffer),
                Failure("telnet binary offer", remote));
            remote.WriteRaw(
            [
                TelnetTestClient.TelnetIac, TelnetTestClient.TelnetDo, 0x00,
                TelnetTestClient.TelnetIac, TelnetTestClient.TelnetWill, 0x00,
            ]);
            remote.EnableBinary();
        }

        public void XmodemRoundTrip(ProLineTestClient remote)
        {
            byte[] transferFile = CreateTransferFile();
            remote.WriteLine("rx -r bpe.xfer");
            WaitConsumeThrough(remote, "Control-X keys to cancel", TransferCeiling);
            transferDeadlineUtc = DateTime.UtcNow + TransferCeiling;
            var sender = new XmodemTestTransfer(remote.Write, timeout => ReadPayload(remote, timeout));
            sender.Send(transferFile);
            WaitRemote("C-Shell after upload", DefaultCeiling, prompt => ShellPrompt.IsMatch(prompt));

            remote.WriteLine("sx bpe.xfer");
            WaitConsumeThrough(remote, "Control-X keys to cancel", TransferCeiling);
            transferDeadlineUtc = DateTime.UtcNow + TransferCeiling;
            var receiver = new XmodemTestTransfer(remote.Write, timeout => ReadPayload(remote, timeout));
            byte[] downloaded = receiver.Receive();
            Assert.That(downloaded, Has.Length.EqualTo(1408), Failure("XMODEM download length", remote));
            Assert.That(
                downloaded.AsSpan(0, transferFile.Length).ToArray(),
                Is.EqualTo(transferFile),
                Failure("XMODEM download bytes", remote));
            WaitRemote("C-Shell after download", DefaultCeiling, prompt => ShellPrompt.IsMatch(prompt));
        }

        public void RemoteLogout(ProLineTestClient remote)
        {
            remote.WriteLine("logout");
            WaitUntil(
                "remote logout hangup",
                DefaultCeiling,
                () => remote.IsPeerClosed() && !hayes.IsOnline && IsIdle());
            Dispose();
        }

        public void CarrierLossOnDisconnect()
        {
            ProLineTestClient remote = ConnectInbound("ready for second inbound call");
            WaitRemote("remote login before disconnect", DefaultCeiling, prompt => prompt.EndsWith("login: ", StringComparison.Ordinal));
            remote.Dispose();
            client = null;
            ulong start = machine.Now.Value;
            ulong limit = (ulong)(20 * machine.ClockSpeedHz);
            WaitUntil(
                "carrier loss after disconnect",
                DefaultCeiling,
                () =>
                {
                    if (machine.Now.Value - start > limit)
                    {
                        Assert.Fail(Failure("carrier loss exceeded 20 emulated seconds", clientBytes: null));
                    }

                    return !hayes.IsOnline && IsIdle();
                });
        }

        private ProLineTestClient ConnectInbound(string waitName)
        {
            WaitUntil(
                waitName,
                DefaultCeiling,
                () => IsIdle() && card.DtrAsserted && !hayes.IsOnline);
            client = raw
                ? ProLineTestClient.ConnectRaw(hayes.BoundListenPort)
                : ProLineTestClient.ConnectTelnet(hayes.BoundListenPort);
            return client;
        }

        private void ReachLocalShell()
            => ReachShell(
                "local C-Shell",
                LocalPrompt,
                TypeText,
                () => FailIfLoginIncorrect(local: true, remote: null),
                onShell: null);

        private void ReachRemoteShell(ProLineTestClient remote)
            => ReachShell(
                "remote C-Shell",
                remote.RemotePrompt,
                remote.WriteText,
                () => FailIfLoginIncorrect(local: false, remote),
                () => remote.Consume(remote.Unread.Count));

        private void ReachShell(
            string name,
            Func<string?> readPrompt,
            Action<string> sendKey,
            Action failIfLoginIncorrect,
            Action? onShell)
        {
            bool sentPager = false;
            bool sentMenu = false;
            WaitUntil(
                name,
                DefaultCeiling,
                () =>
                {
                    failIfLoginIncorrect();
                    string? prompt = readPrompt();
                    if (prompt is null)
                    {
                        return false;
                    }

                    if (ShellPrompt.IsMatch(prompt))
                    {
                        onShell?.Invoke();
                        return true;
                    }

                    if (prompt.EndsWith("--More--", StringComparison.Ordinal))
                    {
                        if (!sentPager)
                        {
                            sendKey("-");
                            sentPager = true;
                        }

                        sentMenu = false;
                        return false;
                    }

                    sentPager = false;
                    if (prompt.Contains("Main Menu: ", StringComparison.Ordinal))
                    {
                        if (!sentMenu)
                        {
                            sendKey("X");
                            sentMenu = true;
                        }

                        return false;
                    }

                    sentMenu = false;
                    return false;
                });
        }

        private void WaitIdle(string name, TimeSpan ceiling)
            => WaitLocal(name, ceiling, prompt => IdlePrompt.IsMatch(prompt));

        private bool IsIdle()
        {
            string? prompt = LocalPrompt();
            return prompt is not null && IdlePrompt.IsMatch(prompt);
        }

        private void WaitLocal(string name, TimeSpan ceiling, Func<string, bool> match)
        {
            WaitUntil(
                name,
                ceiling,
                () =>
                {
                    FailIfLoginIncorrect(local: true, remote: client);
                    string? prompt = LocalPrompt();
                    return prompt is not null && match(prompt);
                });
        }

        private void WaitRemote(string name, TimeSpan ceiling, Func<string, bool> match)
        {
            ProLineTestClient remote = client ?? throw new InvalidOperationException("No remote client is connected.");
            WaitUntil(
                name,
                ceiling,
                () =>
                {
                    FailIfLoginIncorrect(local: false, remote);
                    if (!match(remote.RemotePrompt()))
                    {
                        return false;
                    }

                    remote.Consume(remote.Unread.Count);
                    return true;
                });
        }

        private void WaitConsumeThrough(ProLineTestClient remote, string marker, TimeSpan ceiling)
        {
            WaitUntil(
                marker,
                ceiling,
                () =>
                {
                    string text = remote.UnreadAscii();
                    int index = text.IndexOf(marker, StringComparison.Ordinal);
                    if (index < 0)
                    {
                        return false;
                    }

                    remote.Consume(index + marker.Length);
                    return true;
                });
        }

        private void WaitEmulatedSeconds(int seconds)
        {
            ulong start = machine.Now.Value;
            ulong limit = (ulong)(seconds * machine.ClockSpeedHz);
            WaitUntil(
                $"{seconds} emulated seconds",
                DefaultCeiling,
                () => machine.Now.Value - start >= limit);
        }

        private void WaitUntil(string name, TimeSpan ceiling, Func<bool> condition)
        {
            DateTime deadline = DateTime.UtcNow + ceiling;
            while (true)
            {
                client?.Pump();
                if (runTask.IsCompleted)
                {
                    Assert.Fail(Failure($"{name} because the machine run loop completed", client));
                }

                if (condition())
                {
                    return;
                }

                if (DateTime.UtcNow >= deadline)
                {
                    Assert.Fail(Failure($"{name} timed out", client));
                }

                Thread.Sleep(PollInterval);
            }
        }

        private byte? ReadPayload(ProLineTestClient remote, TimeSpan timeout)
        {
            DateTime deadline = DateTime.UtcNow + timeout;
            while (true)
            {
                remote.Pump();
                if (runTask.IsCompleted)
                {
                    Assert.Fail(Failure("XMODEM transfer because the machine run loop completed", remote));
                }

                if (DateTime.UtcNow >= transferDeadlineUtc)
                {
                    Assert.Fail(Failure("XMODEM transfer timed out", remote));
                }

                byte? value = remote.TryDequeueUnread();
                if (value is not null)
                {
                    return value;
                }

                if (DateTime.UtcNow >= deadline)
                {
                    return null;
                }

                Thread.Sleep(PollInterval);
            }
        }

        private void TypeLine(string text)
            => TypeText(text + "\r");

        private void TypeText(string text)
        {
            TypeTextReceipt receipt = keyboard.TypeText(text);
            Assert.That(receipt.Rejected, Is.False, Failure("keyboard rejected typed text", client));
            Assert.That(receipt.Skipped, Is.Empty, Failure("keyboard skipped typed characters", client));
            WaitUntil("typed text finished", DefaultCeiling, () => !keyboard.IsTyping);
        }

        private string? LocalPrompt()
        {
            ScreenTextSnapshot screen = session.GetScreenText();
            int row = memory.ReadMainRam(CursorRowAddress);
            int column = memory.ReadMainRam(video.Is80Column ? CursorColumn80Address : CursorColumn40Address);
            if (row < 0 || row >= screen.Lines.Count || column < 0 || column > screen.Lines[row].Length)
            {
                return null;
            }

            return screen.Lines[row][..column];
        }

        private void FailIfLoginIncorrect(bool local, ProLineTestClient? remote)
        {
            if (local && session.GetScreenText().CombinedText.Contains("Login incorrect", StringComparison.Ordinal))
            {
                Assert.Fail(Failure("Login incorrect on the local screen", remote));
            }

            if (remote is not null && remote.UnreadAscii().Contains("Login incorrect", StringComparison.Ordinal))
            {
                Assert.Fail(Failure("Login incorrect in the remote bytes", remote));
            }
        }

        private string Failure(string name, ProLineTestClient? remote)
            => Failure(name, remote?.CapturedHex());

        private string Failure(string name, string? clientBytes)
        {
            string screen = session.GetScreenText().CombinedText;
            string bytes = clientBytes ?? Convert.ToHexString(Encoding.ASCII.GetBytes(client?.UnreadAscii() ?? string.Empty));
            return $"{name}. Screen:{Environment.NewLine}{screen}{Environment.NewLine}Client: {bytes}";
        }
    }
}