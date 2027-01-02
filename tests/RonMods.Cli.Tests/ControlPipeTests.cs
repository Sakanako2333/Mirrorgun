using System.Diagnostics;
using System.IO.Pipes;
using System.Reflection;
using System.Text;
using System.Text.Json;
using RonMods.Cli;
using RonMods.Contracts;
using RonMods.Control;

namespace RonMods.Cli.Tests;

[Collection("Sandbox")]
public sealed class ControlPipeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static JsonElement ToParams<T>(T value) =>
        JsonSerializer.SerializeToElement(value, ControlProtocol.Json);

    private static async Task<ControlResponse> SendRequiredAsync(string dataRoot, string command, object? parameters = null)
    {
        var req = new ControlRequest(
            Guid.NewGuid().ToString("N")[..8],
            command,
            parameters is null ? null : ToParams(parameters));

        var response = await ControlPipeClient.TrySendAsync(
            dataRoot,
            req,
            connectTimeoutMs: 2000,
            ioTimeout: TimeSpan.FromSeconds(30),
            ct: Ct);

        Assert.NotNull(response);
        return response!;
    }

    [Fact]
    public async Task HotReload_FullLifecycle_UpdatesHostManagerStateAndDisk()
    {
        using var sandbox = new CliSandboxFixture();
        using var host = await sandbox.StartPipeHostAsync(Ct);

        var zipA = sandbox.CreatePakModZip("ModAlpha-1001-1-0.zip", "pakchunk99-Mods_Alpha_P.pak");
        var zipB = sandbox.CreatePakModZip("ModBeta-1002-1-0.zip", "pakchunk99-Mods_Beta_P.pak");

        // 1. ping
        var ping = await SendRequiredAsync(sandbox.DataRoot, "ping");
        Assert.True(ping.Ok, ping.Error);
        Assert.Equal("gui-pipe", ping.Mode);
        Assert.NotNull(ping.Data);
        Assert.Equal(ControlProtocol.ProtocolVersion, ping.Data!.Value.GetProperty("protocolVersion").GetInt32());
        Assert.Equal(Path.GetFullPath(sandbox.DataRoot), ping.Data.Value.GetProperty("dataRoot").GetString(), ignoreCase: true);
        Assert.True(ping.Data.Value.GetProperty("ready").GetBoolean());

        // 2. import A (apply: false)
        var eventsBeforeA = host.StateChangedCount;
        var importA = await SendRequiredAsync(sandbox.DataRoot, "import", new ImportParams([zipA], Apply: false));
        Assert.True(importA.Ok, importA.Error);
        Assert.Equal("gui-pipe", importA.Mode);
        var idA = importA.Data!.Value.GetProperty("id").GetGuid();
        var folderA = importA.Data.Value.GetProperty("folder").GetString()!;
        Assert.False(importA.Data.Value.GetProperty("applied").GetBoolean());
        Assert.True(importA.Data.Value.GetProperty("enabled").GetBoolean());

        Assert.True(host.StateChangedCount > eventsBeforeA, "Expected manager.StateChanged to fire after importing A.");
        var rowAInHost = Assert.Single(host.Manager.State!.Mods, r => r.Mod.Id == idA);
        Assert.True(rowAInHost.Enabled);
        Assert.False(rowAInHost.Applied);
        Assert.Contains(host.StateSnapshots.Last().Mods, r => r.Mod.Id == idA);
        Assert.Empty(sandbox.ListDeployedPaks());

        // 3. import B (apply: false)
        var eventsBeforeB = host.StateChangedCount;
        var importB = await SendRequiredAsync(sandbox.DataRoot, "import", new ImportParams([zipB], Apply: false));
        Assert.True(importB.Ok, importB.Error);
        var idB = importB.Data!.Value.GetProperty("id").GetGuid();
        Assert.True(host.StateChangedCount > eventsBeforeB, "Expected manager.StateChanged to fire after importing B.");
        Assert.Equal(2, host.Manager.State!.Mods.Count);

        // 4. order-move A --higher-than B (lowest-priority-first => A must be AFTER B in ActiveProfile.Order)
        var eventsBeforeOrder = host.StateChangedCount;
        var orderMove = await SendRequiredAsync(
            sandbox.DataRoot,
            "order-move",
            new OrderMoveParams(Mod: idA.ToString(), HigherThan: idB.ToString(), Apply: false));
        Assert.True(orderMove.Ok, orderMove.Error);
        Assert.True(host.StateChangedCount > eventsBeforeOrder, "Expected manager.StateChanged to fire after order-move.");

        var order = host.Manager.State!.ActiveProfile.Order.ToList();
        var indexA = order.IndexOf(idA);
        var indexB = order.IndexOf(idB);
        Assert.True(indexB >= 0 && indexA >= 0);
        Assert.True(indexA > indexB, $"Expected A ({indexA}) to come AFTER B ({indexB}) in lowest-priority-first ActiveProfile.Order.");

        // 5. apply -> verify disk deployment and prefix numbering B < A
        var eventsBeforeApply = host.StateChangedCount;
        var apply = await SendRequiredAsync(sandbox.DataRoot, "apply");
        Assert.True(apply.Ok, apply.Error);
        Assert.True(host.StateChangedCount > eventsBeforeApply, "Expected manager.StateChanged to fire after apply.");
        Assert.Equal(0, host.Manager.State!.PendingChanges);

        var deployed = sandbox.ListDeployedPaks();
        Assert.Equal(2, deployed.Count);
        var deployedA = Assert.Single(deployed, p => p.PakFileName.Equals("pakchunk99-Mods_Alpha_P.pak", StringComparison.OrdinalIgnoreCase));
        var deployedB = Assert.Single(deployed, p => p.PakFileName.Equals("pakchunk99-Mods_Beta_P.pak", StringComparison.OrdinalIgnoreCase));
        Assert.True(deployedB.Slot < deployedA.Slot, $"Expected deployed pak prefix B ({deployedB.Slot:D4}) < A ({deployedA.Slot:D4}).");

        // 6. disable A + apply -> A removed from game dir, B intact
        var eventsBeforeDisable = host.StateChangedCount;
        var disableA = await SendRequiredAsync(
            sandbox.DataRoot,
            "disable",
            new ToggleModsParams([idA.ToString()], Enabled: false, Apply: true));
        Assert.True(disableA.Ok, disableA.Error);
        Assert.True(host.StateChangedCount > eventsBeforeDisable);
        Assert.Equal(0, host.Manager.State!.PendingChanges);

        var deployedAfterDisable = sandbox.ListDeployedPaks();
        var onlyB = Assert.Single(deployedAfterDisable);
        Assert.Equal("pakchunk99-Mods_Beta_P.pak", onlyB.PakFileName, ignoreCase: true);
        Assert.True(File.Exists(onlyB.FullPath));
        Assert.False(File.Exists(deployedA.FullPath));

        // 7. remove A -> removed from library and host manager state refreshed
        var eventsBeforeRemove = host.StateChangedCount;
        var removeA = await SendRequiredAsync(sandbox.DataRoot, "remove", new RemoveModParams(Mod: idA.ToString(), Apply: false));
        Assert.True(removeA.Ok, removeA.Error);
        Assert.True(host.StateChangedCount > eventsBeforeRemove);

        var remaining = Assert.Single(host.Manager.State!.Mods);
        Assert.Equal(idB, remaining.Mod.Id);
        Assert.False(Directory.Exists(sandbox.ModLibraryFolder(folderA)));
        Assert.Single(sandbox.ListDeployedPaks(), p => p.PakFileName.Equals("pakchunk99-Mods_Beta_P.pak", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task SandboxIsolation_DifferentDataRoot_ReturnsNull()
    {
        using var sandbox = new CliSandboxFixture();
        using var host = await sandbox.StartPipeHostAsync(Ct);

        var otherDataRoot = Path.Combine(sandbox.Root, "OtherDataRoot");
        Directory.CreateDirectory(otherDataRoot);

        Assert.NotEqual(
            ControlProtocol.PipeNameFor(sandbox.DataRoot),
            ControlProtocol.PipeNameFor(otherDataRoot));

        var probe = await ControlPipeClient.TrySendAsync(
            otherDataRoot,
            new ControlRequest("iso-1", "ping"),
            connectTimeoutMs: 150,
            ioTimeout: TimeSpan.FromSeconds(2),
            ct: Ct);

        Assert.Null(probe);

        // Host's own dataRoot still responds cleanly.
        var realPing = await SendRequiredAsync(sandbox.DataRoot, "ping");
        Assert.True(realPing.Ok, realPing.Error);
    }

    [Fact]
    public async Task MalformedJsonFrame_ReturnsErrorAndServerContinuesServing()
    {
        using var sandbox = new CliSandboxFixture();
        using var host = await sandbox.StartPipeHostAsync(Ct);

        // 1. Send syntactically broken JSON frame directly over the named pipe.
        var badJsonReply = await SendRawFrameAsync(host.Server.PipeName, "{not-valid-json\n", Ct);
        Assert.False(badJsonReply.Ok);
        Assert.Equal(nameof(JsonException), badJsonReply.ErrorKind);
        Assert.False(string.IsNullOrWhiteSpace(badJsonReply.Error));

        // 2. Send literal "null" JSON frame.
        var nullReply = await SendRawFrameAsync(host.Server.PipeName, "null\n", Ct);
        Assert.False(nullReply.Ok);
        Assert.False(string.IsNullOrWhiteSpace(nullReply.Error));

        // 3. Server must remain healthy and serve subsequent normal requests.
        var ping = await SendRequiredAsync(sandbox.DataRoot, "ping");
        Assert.True(ping.Ok, ping.Error);
        Assert.Equal("gui-pipe", ping.Mode);
        Assert.Equal(ControlProtocol.ProtocolVersion, ping.Data!.Value.GetProperty("protocolVersion").GetInt32());
    }

    [Fact]
    public async Task RedLine1_RemoveModWithUnregisteredAddedFile_BlocksUntilConfirmed()
    {
        using var sandbox = new CliSandboxFixture();
        using var host = await sandbox.StartPipeHostAsync(Ct);

        var zipA = sandbox.CreatePakModZip("ProtectedMod-2001-1-0.zip", "pakchunk99-Mods_Protected_P.pak");
        var import = await SendRequiredAsync(sandbox.DataRoot, "import", new ImportParams([zipA], Apply: false));
        Assert.True(import.Ok, import.Error);

        var modId = import.Data!.Value.GetProperty("id").GetGuid();
        var modFolder = import.Data.Value.GetProperty("folder").GetString()!;
        var notePath = Path.Combine(sandbox.ModLibraryFolder(modFolder), "user_note.txt");
        await File.WriteAllTextAsync(notePath, "player custom note", Encoding.UTF8, Ct);

        // Remove without ConfirmDeleteAdded must be refused and keep both mod and user_note.txt intact.
        var blocked = await SendRequiredAsync(sandbox.DataRoot, "remove", new RemoveModParams(Mod: modId.ToString(), ConfirmDeleteAdded: false));
        Assert.False(blocked.Ok);
        Assert.Equal("AddedFilesConfirmationRequired", blocked.ErrorKind);
        Assert.Contains("user_note.txt", blocked.Error ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(blocked.Data);
        var addedList = blocked.Data!.Value.GetProperty("addedFiles").EnumerateArray().Select(e => e.GetString()).ToArray();
        Assert.Contains(addedList, p => string.Equals(p, "user_note.txt", StringComparison.OrdinalIgnoreCase));

        Assert.Single(host.Manager.State!.Mods, r => r.Mod.Id == modId);
        Assert.True(File.Exists(notePath));

        // Explicit ConfirmDeleteAdded = true succeeds and removes both mod and file.
        var confirmed = await SendRequiredAsync(sandbox.DataRoot, "remove", new RemoveModParams(Mod: modId.ToString(), ConfirmDeleteAdded: true));
        Assert.True(confirmed.Ok, confirmed.Error);
        Assert.Empty(host.Manager.State!.Mods);
        Assert.False(File.Exists(notePath));
        Assert.False(Directory.Exists(sandbox.ModLibraryFolder(modFolder)));
    }

    [Fact]
    public async Task InvalidOrAmbiguousTargets_AndUnconfirmedRestore_FailWithZeroSideEffects()
    {
        using var sandbox = new CliSandboxFixture();
        using var host = await sandbox.StartPipeHostAsync(Ct);

        var zip1 = sandbox.CreatePakModZip("DupOne-3001-1-0.zip", "pakchunk99-Mods_DupOne_P.pak");
        var zip2 = sandbox.CreatePakModZip("DupTwo-3002-1-0.zip", "pakchunk99-Mods_DupTwo_P.pak");

        var imp1 = await SendRequiredAsync(sandbox.DataRoot, "import", new ImportParams([zip1], Name: "SameDisplayName", Mode: "new", Apply: false));
        Assert.True(imp1.Ok, imp1.Error);
        var imp2 = await SendRequiredAsync(sandbox.DataRoot, "import", new ImportParams([zip2], Name: "SameDisplayName", Mode: "new", Apply: true));
        Assert.True(imp2.Ok, imp2.Error);

        var orderBefore = host.Manager.State!.ActiveProfile.Order.ToArray();
        var enabledBefore = host.Manager.State.ActiveProfile.Enabled.OrderBy(x => x).ToArray();
        var deployedBefore = sandbox.ListDeployedPaks().Select(p => p.FullPath).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
        Assert.Equal(2, deployedBefore.Length);

        // Nonexistent target errors.
        var missingMove = await SendRequiredAsync(sandbox.DataRoot, "order-move", new OrderMoveParams(Mod: "DoesNotExist", Highest: true));
        var missingRemove = await SendRequiredAsync(sandbox.DataRoot, "remove", new RemoveModParams(Mod: "DoesNotExist"));
        var missingEnable = await SendRequiredAsync(sandbox.DataRoot, "enable", new ToggleModsParams(["DoesNotExist"], Enabled: true));
        Assert.False(missingMove.Ok);
        Assert.False(missingRemove.Ok);
        Assert.False(missingEnable.Ok);

        // Ambiguous target errors.
        var ambigMove = await SendRequiredAsync(sandbox.DataRoot, "order-move", new OrderMoveParams(Mod: "SameDisplayName", Highest: true));
        var ambigRemove = await SendRequiredAsync(sandbox.DataRoot, "remove", new RemoveModParams(Mod: "SameDisplayName"));
        var ambigEnable = await SendRequiredAsync(sandbox.DataRoot, "enable", new ToggleModsParams(["SameDisplayName"], Enabled: true));
        Assert.False(ambigMove.Ok);
        Assert.False(ambigRemove.Ok);
        Assert.False(ambigEnable.Ok);
        Assert.Contains("Ambiguous", ambigMove.Error ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Ambiguous", ambigRemove.Error ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Ambiguous", ambigEnable.Error ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        // Unconfirmed restore refused.
        var unconfirmedRestore = await SendRequiredAsync(sandbox.DataRoot, "restore", new RestoreParams(Confirm: false));
        Assert.False(unconfirmedRestore.Ok);
        Assert.Equal("ConfirmationRequired", unconfirmedRestore.ErrorKind);

        // Verify zero side effects across in-memory state and game folder.
        Assert.Equal(orderBefore, host.Manager.State!.ActiveProfile.Order.ToArray());
        Assert.Equal(enabledBefore, host.Manager.State.ActiveProfile.Enabled.OrderBy(x => x).ToArray());
        Assert.Equal(2, host.Manager.State.Mods.Count);
        var deployedAfter = sandbox.ListDeployedPaks().Select(p => p.FullPath).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
        Assert.Equal(deployedBefore, deployedAfter);
    }

    [Fact]
    public async Task PipeProtocolRobustness_OversizedFrame_HalfFrameEof_AndPipeNameNormalization()
    {
        // 1. Trailing directory separator normalization produces identical pipe names.
        Assert.Equal(
            ControlProtocol.PipeNameFor(@"C:\sandbox\a\"),
            ControlProtocol.PipeNameFor(@"C:\sandbox\a"));
        Assert.Equal(
            ControlProtocol.PipeNameFor(@"C:\sandbox\A\"),
            ControlProtocol.PipeNameFor("C:/sandbox/a"));

        using var sandbox = new CliSandboxFixture();
        using var host = await sandbox.StartPipeHostAsync(Ct);

        // 2. Oversized frame (> 1 MiB) returns FrameTooLarge and does not crash server.
        var oversizedResp = await SendOversizedFrameAsync(host.Server.PipeName, ControlProtocol.MaxFrameBytes + 8192, Ct);
        Assert.False(oversizedResp.Ok);
        Assert.Equal("FrameTooLarge", oversizedResp.ErrorKind);
        Assert.False(string.IsNullOrWhiteSpace(oversizedResp.Error));

        var pingAfterOversized = await SendRequiredAsync(sandbox.DataRoot, "ping");
        Assert.True(pingAfterOversized.Ok, pingAfterOversized.Error);

        // 3. Partial frame without '\n' followed by immediate client disconnect is ignored cleanly.
        await using (var halfPipe = new NamedPipeClientStream(
            ".",
            host.Server.PipeName,
            PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
        {
            await halfPipe.ConnectAsync(2000, Ct);
            var partial = Encoding.UTF8.GetBytes("{\"id\":\"half\",\"command\":\"pi");
            await halfPipe.WriteAsync(partial, Ct);
            await halfPipe.FlushAsync(Ct);
        }

        // Server must not hang and must serve subsequent normal pings cleanly.
        var pingAfterHalf = await SendRequiredAsync(sandbox.DataRoot, "ping");
        Assert.True(pingAfterHalf.Ok, pingAfterHalf.Error);
        Assert.Equal("gui-pipe", pingAfterHalf.Mode);
    }

    [Fact]
    public async Task ConcurrentClients_OrderMoveAndToggle_RemainSerializedAndConsistent()
    {
        using var sandbox = new CliSandboxFixture();
        using var host = await sandbox.StartPipeHostAsync(Ct);

        var zipA = sandbox.CreatePakModZip("ConcA-3101-1-0.zip", "pakchunk99-Mods_ConcA_P.pak");
        var zipB = sandbox.CreatePakModZip("ConcB-3102-1-0.zip", "pakchunk99-Mods_ConcB_P.pak");
        var zipC = sandbox.CreatePakModZip("ConcC-3103-1-0.zip", "pakchunk99-Mods_ConcC_P.pak");

        var idA = (await SendRequiredAsync(sandbox.DataRoot, "import", new ImportParams([zipA], Apply: false))).Data!.Value.GetProperty("id").GetGuid();
        var idB = (await SendRequiredAsync(sandbox.DataRoot, "import", new ImportParams([zipB], Apply: false))).Data!.Value.GetProperty("id").GetGuid();
        var idC = (await SendRequiredAsync(sandbox.DataRoot, "import", new ImportParams([zipC], Apply: false))).Data!.Value.GetProperty("id").GetGuid();
        var expectedIds = new HashSet<Guid> { idA, idB, idC };

        // Two clients concurrently hammering order-move / enable / disable against the same ControlPipeServer.
        Task<List<ControlResponse>> client1 = Task.Run(async () =>
        {
            var results = new List<ControlResponse>();
            for (var round = 0; round < 8; round++)
            {
                results.Add(await SendRequiredAsync(sandbox.DataRoot, "order-move", new OrderMoveParams(Mod: idA.ToString(), HigherThan: idB.ToString())));
                results.Add(await SendRequiredAsync(sandbox.DataRoot, "disable", new ToggleModsParams([idB.ToString()], Enabled: false)));
                results.Add(await SendRequiredAsync(sandbox.DataRoot, "order-move", new OrderMoveParams(Mod: idC.ToString(), Lowest: true)));
                results.Add(await SendRequiredAsync(sandbox.DataRoot, "enable", new ToggleModsParams([idB.ToString()], Enabled: true)));
            }
            return results;
        }, Ct);

        Task<List<ControlResponse>> client2 = Task.Run(async () =>
        {
            var results = new List<ControlResponse>();
            for (var round = 0; round < 8; round++)
            {
                results.Add(await SendRequiredAsync(sandbox.DataRoot, "order-move", new OrderMoveParams(Mod: idB.ToString(), HigherThan: idC.ToString())));
                results.Add(await SendRequiredAsync(sandbox.DataRoot, "disable", new ToggleModsParams([idA.ToString()], Enabled: false)));
                results.Add(await SendRequiredAsync(sandbox.DataRoot, "order-move", new OrderMoveParams(Mod: idA.ToString(), Highest: true)));
                results.Add(await SendRequiredAsync(sandbox.DataRoot, "enable", new ToggleModsParams([idA.ToString()], Enabled: true)));
            }
            return results;
        }, Ct);

        var allBatches = await Task.WhenAll(client1, client2);
        var allResponses = allBatches.SelectMany(b => b).ToArray();
        Assert.Equal(64, allResponses.Length);
        Assert.All(allResponses, r => Assert.True(r.Ok, $"Concurrent request failed: {r.ErrorKind}: {r.Error}"));

        // In-memory state must remain completely self-consistent without lost mods or order corruption.
        var midState = host.Manager.State!;
        Assert.Equal(3, midState.Mods.Count);
        Assert.Equal(3, midState.ActiveProfile.Order.Count);
        Assert.True(expectedIds.SetEquals(midState.ActiveProfile.Order));
        Assert.Equal(midState.ActiveProfile.Order, midState.Mods.Select(r => r.Mod.Id));
        Assert.True(midState.ActiveProfile.Enabled.SetEquals(midState.Mods.Where(r => r.Enabled).Select(r => r.Mod.Id)));

        // Final deterministic moves + enable + apply verify no stale or dropped updates remain.
        Assert.True((await SendRequiredAsync(sandbox.DataRoot, "enable", new ToggleModsParams([idA.ToString(), idB.ToString(), idC.ToString()], Enabled: true))).Ok);
        Assert.True((await SendRequiredAsync(sandbox.DataRoot, "order-move", new OrderMoveParams(Mod: idC.ToString(), Lowest: true))).Ok);
        Assert.True((await SendRequiredAsync(sandbox.DataRoot, "order-move", new OrderMoveParams(Mod: idA.ToString(), Highest: true))).Ok);
        Assert.True((await SendRequiredAsync(sandbox.DataRoot, "apply")).Ok);

        var finalState = host.Manager.State!;
        Assert.Equal([idC, idB, idA], finalState.ActiveProfile.Order);
        Assert.Equal(0, finalState.PendingChanges);

        var deployed = sandbox.ListDeployedPaks();
        Assert.Equal(3, deployed.Count);
        var pakA = Assert.Single(deployed, p => p.PakFileName.Equals("pakchunk99-Mods_ConcA_P.pak", StringComparison.OrdinalIgnoreCase));
        var pakB = Assert.Single(deployed, p => p.PakFileName.Equals("pakchunk99-Mods_ConcB_P.pak", StringComparison.OrdinalIgnoreCase));
        var pakC = Assert.Single(deployed, p => p.PakFileName.Equals("pakchunk99-Mods_ConcC_P.pak", StringComparison.OrdinalIgnoreCase));
        Assert.True(pakC.Slot < pakB.Slot && pakB.Slot < pakA.Slot,
            $"Expected deterministic deployed slots C ({pakC.Slot:D4}) < B ({pakB.Slot:D4}) < A ({pakA.Slot:D4}).");
    }

    [Fact]
    public async Task ControlPipeServer_PauseResumeAndInFlightDrain_PreventsNewClientsAndWaitsForInFlight()
    {
        using var sandbox = new CliSandboxFixture();
        using var host = await sandbox.StartPipeHostAsync(Ct);

        // 1. Pausing while idle keeps the pipe responsive with structured ServerClosing (never forcing --mode auto into headless fallback).
        host.Server.PauseAccepting();
        var whilePaused = await SendRequiredAsync(sandbox.DataRoot, "ping");
        Assert.False(whilePaused.Ok);
        Assert.Equal("ServerClosing", whilePaused.ErrorKind);
        Assert.False(host.Server.HasInFlightOperations);

        // 2. Resuming immediately restores normal request handling.
        host.Server.ResumeAccepting();
        var resumed = await SendRequiredAsync(sandbox.DataRoot, "ping");
        Assert.True(resumed.Ok, resumed.Error);

        // 3. An idle client socket that has not sent a frame must NOT be counted as an in-flight operation blocking window close.
        await using (var idleSocket = new NamedPipeClientStream(
            ".",
            host.Server.PipeName,
            PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
        {
            await idleSocket.ConnectAsync(2000, Ct);
            await idleSocket.WriteAsync("{"u8.ToArray(), Ct);
            await idleSocket.FlushAsync(Ct);
            await Task.Delay(100, Ct);
            Assert.False(host.Server.HasInFlightOperations);
        }

        // 4. Dedicated server with a blocking ApplyAsync verifies real in-flight tracking, ServerClosing rejection,
        //    cooperative cancellation, and draining through response flush.
        var applyStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var applyCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gateDataRoot = Path.Combine(sandbox.Root, "CloseDrainData");
        Directory.CreateDirectory(gateDataRoot);

        var proxy = BlockingApplyProxy.Wrap(host.Manager, async ct =>
        {
            applyStarted.TrySetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            catch (OperationCanceledException)
            {
                applyCancelled.TrySetResult();
                throw;
            }
        });

        using var server = new ControlPipeServer(gateDataRoot, new ControlDispatcher(proxy, gateDataRoot, "gui-pipe"));
        server.Listen();

        ControlResponse? ready = null;
        for (var i = 0; i < 40 && ready is not { Ok: true }; i++)
        {
            ready = await ControlPipeClient.TrySendAsync(gateDataRoot, new ControlRequest("r", "ping"), 100, TimeSpan.FromSeconds(2), Ct);
            if (ready is not { Ok: true }) await Task.Delay(50, Ct);
        }
        Assert.True(ready is { Ok: true }, "Dedicated close-drain control server did not become ready.");

        var inFlightCall = SendRequiredAsync(gateDataRoot, "apply");
        await applyStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.True(server.HasInFlightOperations);

        server.PauseAccepting();
        var rejectedWhileBusy = await SendRequiredAsync(gateDataRoot, "ping");
        Assert.False(rejectedWhileBusy.Ok);
        Assert.Equal("ServerClosing", rejectedWhileBusy.ErrorKind);

        var waitTask = server.WaitForInFlightAsync();
        Assert.False(waitTask.IsCompleted);

        server.CancelInFlight();
        await applyCancelled.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        await waitTask.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.False(server.HasInFlightOperations);

        var applyResp = await inFlightCall.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.False(applyResp.Ok);
        Assert.Equal(nameof(OperationCanceledException), applyResp.ErrorKind);

        // 5. Resuming after CancelInFlight serves subsequent requests cleanly.
        server.ResumeAccepting();
        var afterCancel = await SendRequiredAsync(gateDataRoot, "ping");
        Assert.True(afterCancel.Ok, afterCancel.Error);
    }

    [Fact]
    public async Task HandPlacedLock_GameUnavailableFailsClosed_AndZeroHandPlacedAllowsWrites()
    {
        using var sandbox = new CliSandboxFixture();
        using var host = await sandbox.StartPipeHostAsync(Ct);

        var migratedZip = sandbox.CreatePakModZip("MigratedOffline-6001-1-0.zip", "pakchunk99-Mods_MigratedOffline_P.pak");
        var extraZip = sandbox.CreatePakModZip("ExtraOffline-6002-1-0.zip", "pakchunk99-Mods_ExtraOffline_P.pak");

        // Simulate Vortex migration when the game has ZERO hand-placed mods: must NOT false-lock writes.
        await using (var session = await host.Manager.BeginImportAsNewAsync(migratedZip, Ct))
        {
            var choices = ImportChoices.Defaults(session.Analysis) with { IsMigration = true };
            await host.Manager.CommitImportAsync(session, choices, null, null, Ct);
        }
        Assert.True(host.Manager.State!.CanMigrate);
        Assert.True(host.Manager.State.Settings.AsksForHandPlaced);
        Assert.Equal(0, host.Manager.State.HandPlaced);

        var zeroStatus = await SendRequiredAsync(sandbox.DataRoot, "status");
        Assert.True(zeroStatus.Ok, zeroStatus.Error);
        Assert.False(zeroStatus.Data!.Value.GetProperty("asksForHandPlaced").GetBoolean());

        // Move game directory offline mid-session while AsksForHandPlaced=true: fail-closed must block import and preserve CanMigrate.
        var movedGameRoot = sandbox.GameRoot + ".offline";
        Directory.Move(sandbox.GameRoot, movedGameRoot);
        try
        {
            var offlineRefresh = await SendRequiredAsync(sandbox.DataRoot, "refresh");
            Assert.True(offlineRefresh.Ok, offlineRefresh.Error);
            Assert.True(offlineRefresh.Data!.Value.GetProperty("asksForHandPlaced").GetBoolean());

            var rendered = new StringWriter();
            CliOutput.Render("status", offlineRefresh, asJson: false, stdout: rendered, stderr: new StringWriter());
            Assert.Contains("game folder unavailable", rendered.ToString(), StringComparison.OrdinalIgnoreCase);

            var blockedOffline = await SendRequiredAsync(sandbox.DataRoot, "import", new ImportParams([extraZip], Apply: false));
            Assert.False(blockedOffline.Ok);
            Assert.Equal("HandPlacedDecisionRequired", blockedOffline.ErrorKind);
            Assert.True(blockedOffline.Data!.Value.GetProperty("gameUnavailable").GetBoolean());
            Assert.True(host.Manager.State!.CanMigrate);
            Assert.Single(host.Manager.State.Mods);
        }
        finally
        {
            Directory.Move(movedGameRoot, sandbox.GameRoot);
        }

        // Restoring the readable game folder with 0 hand-placed mods unlocks writes cleanly.
        var backOnline = await SendRequiredAsync(sandbox.DataRoot, "refresh");
        Assert.True(backOnline.Ok, backOnline.Error);
        Assert.False(backOnline.Data!.Value.GetProperty("asksForHandPlaced").GetBoolean());

        // On Windows, a directory junction at Paks\~mods makes the hand-placed scan incomplete (HandPlacedIncomplete=true, HandPlaced=0):
        // must fail-closed so CanMigrate cannot be bypassed via a reparse point.
        if (OperatingSystem.IsWindows())
        {
            var junctionTarget = Path.Combine(sandbox.Root, "JunctionTarget");
            Directory.CreateDirectory(junctionTarget);
            if (Directory.Exists(sandbox.ManagedPaksDir))
                Directory.Delete(sandbox.ManagedPaksDir, recursive: true);

            using var mklink = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{sandbox.ManagedPaksDir}\" \"{junctionTarget}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            Assert.NotNull(mklink);
            await mklink!.WaitForExitAsync(Ct);
            Assert.Equal(0, mklink.ExitCode);

            try
            {
                var junctionRefresh = await SendRequiredAsync(sandbox.DataRoot, "refresh");
                Assert.True(junctionRefresh.Ok, junctionRefresh.Error);
                Assert.True(host.Manager.State!.HandPlacedIncomplete);
                Assert.Equal(0, host.Manager.State.HandPlaced);
                Assert.True(junctionRefresh.Data!.Value.GetProperty("asksForHandPlaced").GetBoolean());

                var blockedJunction = await SendRequiredAsync(sandbox.DataRoot, "import", new ImportParams([extraZip], Apply: false));
                Assert.False(blockedJunction.Ok);
                Assert.Equal("HandPlacedDecisionRequired", blockedJunction.ErrorKind);
                Assert.True(blockedJunction.Data!.Value.GetProperty("gameUnavailable").GetBoolean());
                Assert.True(host.Manager.State.CanMigrate);
                Assert.Single(host.Manager.State.Mods);
            }
            finally
            {
                Directory.Delete(sandbox.ManagedPaksDir);
            }

            var clearedRefresh = await SendRequiredAsync(sandbox.DataRoot, "refresh");
            Assert.True(clearedRefresh.Ok, clearedRefresh.Error);
            Assert.False(host.Manager.State!.HandPlacedIncomplete);
            Assert.False(clearedRefresh.Data!.Value.GetProperty("asksForHandPlaced").GetBoolean());
        }

        var allowedImport = await SendRequiredAsync(sandbox.DataRoot, "import", new ImportParams([extraZip], Apply: false));
        Assert.True(allowedImport.Ok, allowedImport.Error);
    }

    private class BlockingApplyProxy : DispatchProxy
    {
        private IModManager _inner = null!;
        private Func<CancellationToken, Task> _onApply = null!;

        public static IModManager Wrap(IModManager inner, Func<CancellationToken, Task> onApply)
        {
            var proxy = Create<IModManager, BlockingApplyProxy>();
            var self = (BlockingApplyProxy)(object)proxy;
            self._inner = inner;
            self._onApply = onApply;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(IModManager.ApplyAsync) && args is [_, CancellationToken ct])
                return _onApply(ct);
            return targetMethod!.Invoke(_inner, args);
        }
    }

    [Fact]
    public async Task HandPlacedLock_ExposesStatusFields_AndBlocksAllMutatingCommandsConsistently()
    {
        using var sandbox = new CliSandboxFixture();

        // Put a hand-placed pak into ~mods before starting the manager, matching the post-Vortex migration lock state.
        Directory.CreateDirectory(sandbox.ManagedPaksDir);
        var handPlacedPak = Path.Combine(sandbox.ManagedPaksDir, "pakchunk99-HandPlaced_P.pak");
        await File.WriteAllBytesAsync(handPlacedPak, new byte[64], Ct);

        using var host = await sandbox.StartPipeHostAsync(Ct);

        // Simulate a Vortex migration import (sets MigratedMods, RestoreAfterMigration=true, AsksForHandPlaced=true while keeping CanMigrate=true).
        var migratedZip = sandbox.CreatePakModZip("MigratedMod-4001-1-0.zip", "pakchunk99-Mods_Migrated_P.pak");
        await using (var session = await host.Manager.BeginImportAsNewAsync(migratedZip, Ct))
        {
            var choices = ImportChoices.Defaults(session.Analysis) with { IsMigration = true };
            await host.Manager.CommitImportAsync(session, choices, null, null, Ct);
        }
        var migratedMod = Assert.Single(host.Manager.State!.Mods).Mod;
        Assert.True(host.Manager.State.CanMigrate);
        Assert.True(host.Manager.State.Settings.AsksForHandPlaced);
        Assert.Equal(1, host.Manager.State.HandPlaced);

        // 1. status must expose handPlaced=1, asksForHandPlaced=true, isVortexLocked=false, canMigrate=true.
        var status = await SendRequiredAsync(sandbox.DataRoot, "status");
        Assert.True(status.Ok, status.Error);
        Assert.Equal(1, status.Data!.Value.GetProperty("handPlaced").GetInt32());
        Assert.True(status.Data.Value.GetProperty("asksForHandPlaced").GetBoolean());
        Assert.False(status.Data.Value.GetProperty("isVortexLocked").GetBoolean());
        Assert.True(status.Data.Value.GetProperty("canMigrate").GetBoolean());

        var rendered = new StringWriter();
        CliOutput.Render("status", status, asJson: false, stdout: rendered, stderr: new StringWriter());
        Assert.Contains("HandPlaced", rendered.ToString(), StringComparison.Ordinal);
        Assert.Contains("decision required in GUI", rendered.ToString(), StringComparison.OrdinalIgnoreCase);

        // 2. Read-only commands, import --dry-run, and launch --no-apply must still work.
        var newZip = sandbox.CreatePakModZip("AnotherMod-4002-1-0.zip", "pakchunk99-Mods_Another_P.pak");
        Assert.True((await SendRequiredAsync(sandbox.DataRoot, "list")).Ok);
        Assert.True((await SendRequiredAsync(sandbox.DataRoot, "preview")).Ok);
        Assert.True((await SendRequiredAsync(sandbox.DataRoot, "refresh")).Ok);
        var dryRun = await SendRequiredAsync(sandbox.DataRoot, "import", new ImportParams([newZip], DryRun: true));
        Assert.True(dryRun.Ok, dryRun.Error);
        var launchNoApply = await SendRequiredAsync(sandbox.DataRoot, "launch", new LaunchParams(NoApply: true));
        Assert.True(launchNoApply.Ok, launchNoApply.Error);
        Assert.True(launchNoApply.Data!.Value.GetProperty("launched").GetBoolean());
        Assert.False(launchNoApply.Data.Value.GetProperty("applied").GetBoolean());

        // 3. Mutating and deployment commands must be blocked with HandPlacedDecisionRequired and zero side effects.
        var blockedCalls = new List<(string Name, ControlResponse Resp)>
        {
            ("apply", await SendRequiredAsync(sandbox.DataRoot, "apply")),
            ("import", await SendRequiredAsync(sandbox.DataRoot, "import", new ImportParams([newZip], Apply: false))),
            ("import --apply", await SendRequiredAsync(sandbox.DataRoot, "import", new ImportParams([newZip], Apply: true))),
            ("enable", await SendRequiredAsync(sandbox.DataRoot, "enable", new ToggleModsParams([migratedMod.Id.ToString()], Enabled: true, Apply: false))),
            ("enable --apply", await SendRequiredAsync(sandbox.DataRoot, "enable", new ToggleModsParams([migratedMod.Id.ToString()], Enabled: true, Apply: true))),
            ("disable", await SendRequiredAsync(sandbox.DataRoot, "disable", new ToggleModsParams([migratedMod.Id.ToString()], Enabled: false, Apply: false))),
            ("order-move", await SendRequiredAsync(sandbox.DataRoot, "order-move", new OrderMoveParams(Mod: migratedMod.Id.ToString(), Highest: true))),
            ("order-set", await SendRequiredAsync(sandbox.DataRoot, "order-set", new OrderSetParams([migratedMod.Id.ToString()]))),
            ("config", await SendRequiredAsync(sandbox.DataRoot, "config", new ConfigParams(migratedMod.Id.ToString(), "choice-1", ["opt-1"]))),
            ("trust", await SendRequiredAsync(sandbox.DataRoot, "trust", new TrustModsParams([migratedMod.Id.ToString()], Enable: false, Apply: false))),
            ("remove", await SendRequiredAsync(sandbox.DataRoot, "remove", new RemoveModParams(Mod: migratedMod.Id.ToString()))),
            ("profile-create", await SendRequiredAsync(sandbox.DataRoot, "profile-create", new ProfileCreateParams("Second"))),
            ("profile-switch", await SendRequiredAsync(sandbox.DataRoot, "profile-switch", new ProfileSwitchParams(host.Manager.State.ActiveProfile.Id.ToString()))),
            ("restore", await SendRequiredAsync(sandbox.DataRoot, "restore", new RestoreParams(Confirm: true))),
            ("launch", await SendRequiredAsync(sandbox.DataRoot, "launch", new LaunchParams(NoApply: false))),
        };

        foreach (var (name, resp) in blockedCalls)
        {
            Assert.False(resp.Ok, $"Expected '{name}' to be blocked while asksForHandPlaced=true.");
            Assert.Equal("HandPlacedDecisionRequired", resp.ErrorKind);
            Assert.NotNull(resp.Data);
            Assert.Equal(1, resp.Data!.Value.GetProperty("handPlaced").GetInt32());
            Assert.True(resp.Data.Value.GetProperty("asksForHandPlaced").GetBoolean());
        }

        // Verify zero side effects on library, migration eligibility, and game folder.
        Assert.Single(host.Manager.State!.Mods);
        Assert.True(host.Manager.State.CanMigrate);
        Assert.True(File.Exists(handPlacedPak));
        Assert.DoesNotContain(sandbox.ListDeployedPaks(), p => p.PakFileName.Equals("pakchunk99-Mods_Migrated_P.pak", StringComparison.OrdinalIgnoreCase));

        // 4. Settling AsksForHandPlaced (as the GUI lock page does) unlocks status and write operations immediately.
        await host.Manager.UpdateSettingsAsync(s => s with { AsksForHandPlaced = false });
        var unlockedStatus = await SendRequiredAsync(sandbox.DataRoot, "status");
        Assert.True(unlockedStatus.Ok, unlockedStatus.Error);
        Assert.False(unlockedStatus.Data!.Value.GetProperty("asksForHandPlaced").GetBoolean());
        Assert.Equal(0, unlockedStatus.Data.Value.GetProperty("handPlaced").GetInt32());

        var enableAfter = await SendRequiredAsync(sandbox.DataRoot, "enable", new ToggleModsParams([migratedMod.Id.ToString()], Enabled: true, Apply: true));
        Assert.True(enableAfter.Ok, enableAfter.Error);
        Assert.Contains(sandbox.ListDeployedPaks(), p => p.PakFileName.Equals("pakchunk99-Mods_Migrated_P.pak", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task VortexAndHandPlacedCombinedLock_BlocksLibraryWritesAndPreservesCanMigrate()
    {
        using var sandbox = new CliSandboxFixture();

        // Populate both a Vortex deployment manifest + file and a hand-placed pak before starting.
        Directory.CreateDirectory(sandbox.ManagedPaksDir);
        var vortexPak = Path.Combine(sandbox.ManagedPaksDir, "pakchunk99-Vortex_P.pak");
        var handPlacedPak = Path.Combine(sandbox.ManagedPaksDir, "pakchunk99-HandPlaced_P.pak");
        var vortexManifest = Path.Combine(sandbox.ManagedPaksDir, "vortex.deployment.json");
        await File.WriteAllBytesAsync(vortexPak, new byte[64], Ct);
        await File.WriteAllBytesAsync(handPlacedPak, new byte[64], Ct);
        await File.WriteAllTextAsync(vortexManifest, """{"files":[{"source":"VortexMod","relPath":"pakchunk99-Vortex_P.pak"}]}""", Ct);

        using var host = await sandbox.StartPipeHostAsync(Ct);

        // Simulate migrating from Vortex while Vortex is still deployed (GUI shows Vortex lock page, AsksForHandPlaced=true, CanMigrate=true).
        var migratedZip = sandbox.CreatePakModZip("MigratedFromVortex-5001-1-0.zip", "pakchunk99-Mods_FromVortex_P.pak");
        await using (var session = await host.Manager.BeginImportAsNewAsync(migratedZip, Ct))
        {
            var choices = ImportChoices.Defaults(session.Analysis) with { IsMigration = true };
            await host.Manager.CommitImportAsync(session, choices, null, null, Ct);
        }
        var migratedMod = Assert.Single(host.Manager.State!.Mods).Mod;
        Assert.True(host.Manager.State.CanMigrate);
        Assert.True(host.Manager.State.Settings.AsksForHandPlaced);
        // Before Vortex Purge removes pakchunk99-Vortex_P.pak, HandPlaced counts both unmanaged paks in ~mods.
        Assert.Equal(2, host.Manager.State.HandPlaced);

        // 1. status mirrors GUI LockPage mutually-exclusive presentation: isVortexLocked=true, asksForHandPlaced=false.
        var lockedStatus = await SendRequiredAsync(sandbox.DataRoot, "status");
        Assert.True(lockedStatus.Ok, lockedStatus.Error);
        Assert.True(lockedStatus.Data!.Value.GetProperty("isVortexLocked").GetBoolean());
        Assert.False(lockedStatus.Data.Value.GetProperty("asksForHandPlaced").GetBoolean());
        Assert.Equal(2, lockedStatus.Data.Value.GetProperty("handPlaced").GetInt32());
        Assert.True(lockedStatus.Data.Value.GetProperty("canMigrate").GetBoolean());

        // 2. Non-deploy library writes (e.g. import without --apply) MUST still be blocked so CanMigrate is never spoiled before Vortex Purge.
        var extraZip = sandbox.CreatePakModZip("BypassAttempt-5002-1-0.zip", "pakchunk99-Mods_Bypass_P.pak");
        var blockedCalls = new List<(string Name, ControlResponse Resp)>
        {
            ("import", await SendRequiredAsync(sandbox.DataRoot, "import", new ImportParams([extraZip], Apply: false))),
            ("enable", await SendRequiredAsync(sandbox.DataRoot, "enable", new ToggleModsParams([migratedMod.Id.ToString()], Enabled: true, Apply: false))),
            ("profile-create", await SendRequiredAsync(sandbox.DataRoot, "profile-create", new ProfileCreateParams("Blocked"))),
            ("config", await SendRequiredAsync(sandbox.DataRoot, "config", new ConfigParams(migratedMod.Id.ToString(), "c1", ["o1"]))),
            ("trust", await SendRequiredAsync(sandbox.DataRoot, "trust", new TrustModsParams([migratedMod.Id.ToString()]))),
            ("apply", await SendRequiredAsync(sandbox.DataRoot, "apply")),
            ("restore", await SendRequiredAsync(sandbox.DataRoot, "restore", new RestoreParams(Confirm: true))),
        };

        foreach (var (name, resp) in blockedCalls)
        {
            Assert.False(resp.Ok, $"Expected '{name}' to be blocked while Vortex lock is active.");
            Assert.Equal("VortexDeploymentLocked", resp.ErrorKind);
            Assert.True(resp.Data!.Value.GetProperty("isVortexLocked").GetBoolean());
        }

        // Verify CanMigrate and library were untouched.
        Assert.Single(host.Manager.State!.Mods);
        Assert.True(host.Manager.State.CanMigrate);

        // 3. Simulate Vortex Purge: remove manifest + Vortex pak and refresh -> transitions cleanly to HandPlacedDecisionRequired.
        File.Delete(vortexManifest);
        File.Delete(vortexPak);
        var refresh = await SendRequiredAsync(sandbox.DataRoot, "refresh");
        Assert.True(refresh.Ok, refresh.Error);

        var afterPurgeStatus = await SendRequiredAsync(sandbox.DataRoot, "status");
        Assert.True(afterPurgeStatus.Ok, afterPurgeStatus.Error);
        Assert.False(afterPurgeStatus.Data!.Value.GetProperty("isVortexLocked").GetBoolean());
        Assert.True(afterPurgeStatus.Data.Value.GetProperty("asksForHandPlaced").GetBoolean());
        Assert.Equal(1, afterPurgeStatus.Data.Value.GetProperty("handPlaced").GetInt32());
        Assert.True(afterPurgeStatus.Data.Value.GetProperty("canMigrate").GetBoolean());

        var stillBlockedImport = await SendRequiredAsync(sandbox.DataRoot, "import", new ImportParams([extraZip], Apply: false));
        Assert.False(stillBlockedImport.Ok);
        Assert.Equal("HandPlacedDecisionRequired", stillBlockedImport.ErrorKind);
        Assert.True(host.Manager.State!.CanMigrate);
    }

    private static async Task<ControlResponse> SendOversizedFrameAsync(string pipeName, int totalBytes, CancellationToken ct)
    {
        await using var pipe = new NamedPipeClientStream(
            ".",
            pipeName,
            PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

        await pipe.ConnectAsync(2000, ct);

        using var reader = new StreamReader(pipe, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        var readTask = reader.ReadLineAsync(ct).AsTask();

        // Write in chunks while reading concurrently so pipe kernel buffers never deadlock once the server rejects >1 MiB.
        var writeTask = Task.Run(async () =>
        {
            var chunk = new byte[4096];
            Array.Fill(chunk, (byte)'a');
            var remaining = totalBytes;
            try
            {
                while (remaining > 0)
                {
                    var count = Math.Min(chunk.Length, remaining);
                    await pipe.WriteAsync(chunk.AsMemory(0, count), ct);
                    remaining -= count;
                }
                await pipe.WriteAsync(new byte[] { (byte)'\n' }, ct);
                await pipe.FlushAsync(ct);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                // Expected once the server detects > MaxFrameBytes, writes the FrameTooLarge response, and closes the pipe.
            }
        }, ct);

        var line = await readTask;
        await writeTask;
        Assert.False(string.IsNullOrWhiteSpace(line), "Expected FrameTooLarge JSON response line from control pipe server.");

        var response = JsonSerializer.Deserialize<ControlResponse>(line!, ControlProtocol.Json);
        Assert.NotNull(response);
        return response!;
    }

    private static async Task<ControlResponse> SendRawFrameAsync(string pipeName, string rawFrame, CancellationToken ct)
    {
        await using var pipe = new NamedPipeClientStream(
            ".",
            pipeName,
            PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

        await pipe.ConnectAsync(2000, ct);
        var payload = Encoding.UTF8.GetBytes(rawFrame);
        await pipe.WriteAsync(payload, ct);
        await pipe.FlushAsync(ct);

        using var reader = new StreamReader(pipe, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        var line = await reader.ReadLineAsync(ct);
        Assert.False(string.IsNullOrWhiteSpace(line), "Expected JSON response line from control pipe server.");

        var response = JsonSerializer.Deserialize<ControlResponse>(line!, ControlProtocol.Json);
        Assert.NotNull(response);
        return response!;
    }
}
