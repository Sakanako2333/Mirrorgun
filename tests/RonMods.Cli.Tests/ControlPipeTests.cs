using System.IO.Pipes;
using System.Text;
using System.Text.Json;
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
