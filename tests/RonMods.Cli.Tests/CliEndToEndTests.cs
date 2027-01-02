using System.Text;
using System.Text.Json;
using RonMods.Cli;

namespace RonMods.Cli.Tests;

[Collection("Sandbox")]
public sealed class CliEndToEndTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task HeadlessCli_FullWorkflow_WorksEndToEnd()
    {
        using var sandbox = new CliSandboxFixture();
        var zipA = sandbox.CreatePakModZip("WorkflowMod-5001-1-0.zip", "pakchunk99-Mods_Workflow_P.pak");

        // 1. status --json
        var statusRun = await sandbox.RunCliAsync(["--mode", "headless", "status", "--json"], Ct);
        Assert.Equal(0, statusRun.ExitCode);
        var statusResp = statusRun.ParseJsonResponse();
        Assert.True(statusResp.Ok, statusResp.Error);
        Assert.Equal("headless", statusResp.Mode);
        Assert.Equal(sandbox.GameRoot, statusResp.Data!.Value.GetProperty("game").GetProperty("rootPath").GetString(), ignoreCase: true);
        Assert.Equal(0, statusResp.Data.Value.GetProperty("modsTotal").GetInt32());
        var defaultProfileId = statusResp.Data.Value.GetProperty("activeProfile").GetProperty("id").GetString()!;

        // 2. import --dry-run --json (must not modify library or game folder)
        var dryRun = await sandbox.RunCliAsync(["--mode", "headless", "import", zipA, "--dry-run", "--json"], Ct);
        Assert.Equal(0, dryRun.ExitCode);
        var dryResp = dryRun.ParseJsonResponse();
        Assert.True(dryResp.Ok, dryResp.Error);
        Assert.True(dryResp.Data!.Value.GetProperty("dryRun").GetBoolean());
        Assert.False(string.IsNullOrWhiteSpace(dryResp.Data.Value.GetProperty("suggestedName").GetString()));
        Assert.Empty(sandbox.ListDeployedPaks());

        var listAfterDry = await sandbox.RunCliAsync(["--mode", "headless", "list", "--json"], Ct);
        Assert.Equal(0, listAfterDry.ExitCode);
        Assert.Equal(0, listAfterDry.ParseJsonResponse().Data!.Value.GetProperty("total").GetInt32());

        // 3. import --apply --json
        var importRun = await sandbox.RunCliAsync(["--mode", "headless", "import", zipA, "--apply", "--json"], Ct);
        Assert.Equal(0, importRun.ExitCode);
        var importResp = importRun.ParseJsonResponse();
        Assert.True(importResp.Ok, importResp.Error);
        var modId = importResp.Data!.Value.GetProperty("id").GetString()!;
        Assert.True(importResp.Data.Value.GetProperty("enabled").GetBoolean());
        Assert.True(importResp.Data.Value.GetProperty("applied").GetBoolean());
        Assert.Single(sandbox.ListDeployedPaks(), p => p.PakFileName.Equals("pakchunk99-Mods_Workflow_P.pak", StringComparison.OrdinalIgnoreCase));

        // 4. list --json
        var listRun = await sandbox.RunCliAsync(["--mode", "headless", "list", "--json"], Ct);
        Assert.Equal(0, listRun.ExitCode);
        var listResp = listRun.ParseJsonResponse();
        Assert.True(listResp.Ok, listResp.Error);
        Assert.Equal(1, listResp.Data!.Value.GetProperty("total").GetInt32());
        var listedMod = Assert.Single(listResp.Data.Value.GetProperty("mods").EnumerateArray());
        Assert.Equal(modId, listedMod.GetProperty("id").GetString());
        Assert.True(listedMod.GetProperty("enabled").GetBoolean());
        Assert.True(listedMod.GetProperty("applied").GetBoolean());

        // 5. disable --apply (human-readable mode)
        var disableRun = await sandbox.RunCliAsync(["--mode", "headless", "disable", modId, "--apply"], Ct);
        Assert.Equal(0, disableRun.ExitCode);
        Assert.Contains("disable", disableRun.Stdout, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(sandbox.ListDeployedPaks());

        // 6. enable --apply (human-readable mode)
        var enableRun = await sandbox.RunCliAsync(["--mode", "headless", "enable", modId, "--apply"], Ct);
        Assert.Equal(0, enableRun.ExitCode);
        Assert.Contains("enable", enableRun.Stdout, StringComparison.OrdinalIgnoreCase);
        Assert.Single(sandbox.ListDeployedPaks(), p => p.PakFileName.Equals("pakchunk99-Mods_Workflow_P.pak", StringComparison.OrdinalIgnoreCase));

        // 7. profiles (human-readable mode)
        var profilesRun = await sandbox.RunCliAsync(["--mode", "headless", "profiles"], Ct);
        Assert.Equal(0, profilesRun.ExitCode);
        Assert.Contains("Profiles", profilesRun.Stdout, StringComparison.OrdinalIgnoreCase);

        // 8. profile create "TestP" --copy
        var createProfileRun = await sandbox.RunCliAsync(["--mode", "headless", "profile", "create", "TestP", "--copy"], Ct);
        Assert.Equal(0, createProfileRun.ExitCode);
        Assert.Contains("TestP", createProfileRun.Stdout, StringComparison.Ordinal);

        var profilesJson = (await sandbox.RunCliAsync(["--mode", "headless", "profiles", "--json"], Ct)).ParseJsonResponse();
        Assert.Equal("TestP", profilesJson.Data!.Value.GetProperty("activeProfileName").GetString());
        Assert.Equal(2, profilesJson.Data.Value.GetProperty("profiles").GetArrayLength());

        // 9. profile switch back to initial profile
        var switchRun = await sandbox.RunCliAsync(["--mode", "headless", "profile", "switch", defaultProfileId], Ct);
        Assert.Equal(0, switchRun.ExitCode);
        Assert.Contains("Switched", switchRun.Stdout, StringComparison.OrdinalIgnoreCase);

        var afterSwitch = (await sandbox.RunCliAsync(["--mode", "headless", "profiles", "--json"], Ct)).ParseJsonResponse();
        Assert.Equal(defaultProfileId, afterSwitch.Data!.Value.GetProperty("activeProfileId").GetString());

        // 10. health --json
        var healthRun = await sandbox.RunCliAsync(["--mode", "headless", "health", "--json"], Ct);
        Assert.Equal(0, healthRun.ExitCode);
        var healthResp = healthRun.ParseJsonResponse();
        Assert.True(healthResp.Ok, healthResp.Error);
        Assert.Equal(JsonValueKind.Array, healthResp.Data!.Value.GetProperty("items").ValueKind);
        Assert.False(string.IsNullOrWhiteSpace(healthResp.Data.Value.GetProperty("forSharing").GetString()));

        // 11. restore --confirm --json
        var restoreRun = await sandbox.RunCliAsync(["--mode", "headless", "restore", "--confirm", "--json"], Ct);
        Assert.Equal(0, restoreRun.ExitCode);
        var restoreResp = restoreRun.ParseJsonResponse();
        Assert.True(restoreResp.Ok, restoreResp.Error);
        Assert.True(restoreResp.Data!.Value.GetProperty("restored").GetBoolean());
        Assert.Empty(sandbox.ListDeployedPaks());
    }

    [Fact]
    public async Task PipeModeCli_ExternalProcess_HotReloadsHostManager()
    {
        using var sandbox = new CliSandboxFixture();
        using var host = await sandbox.StartPipeHostAsync(Ct);

        var zip = sandbox.CreatePakModZip("LiveReloadMod-5100-1-0.zip", "pakchunk99-Mods_LiveReload_P.pak");

        // Verify ping over auto mode hits gui-pipe.
        var pingRun = await sandbox.RunCliAsync(["--mode", "auto", "--data-root", sandbox.DataRoot, "ping", "--json"], Ct);
        Assert.Equal(0, pingRun.ExitCode);
        var pingResp = pingRun.ParseJsonResponse();
        Assert.True(pingResp.Ok, pingResp.Error);
        Assert.Equal("gui-pipe", pingResp.Mode);

        // External CLI process imports and applies via the live pipe.
        var eventsBefore = host.StateChangedCount;
        var importRun = await sandbox.RunCliAsync(
            ["--mode", "auto", "--data-root", sandbox.DataRoot, "import", zip, "--apply", "--json"],
            Ct);

        Assert.Equal(0, importRun.ExitCode);
        var importResp = importRun.ParseJsonResponse();
        Assert.True(importResp.Ok, importResp.Error);
        Assert.Equal("gui-pipe", importResp.Mode);
        Assert.True(importResp.Data!.Value.GetProperty("applied").GetBoolean());
        var importedId = importResp.Data.Value.GetProperty("id").GetGuid();

        // Host in-memory manager state must be hot-reloaded immediately without restart.
        Assert.True(host.StateChangedCount > eventsBefore, "Expected host manager StateChanged to fire on external CLI pipe import.");
        var hostRow = Assert.Single(host.Manager.State!.Mods, r => r.Mod.Id == importedId);
        Assert.True(hostRow.Enabled);
        Assert.True(hostRow.Applied);
        Assert.Equal(0, host.Manager.State.PendingChanges);
        Assert.Single(sandbox.ListDeployedPaks(), p => p.PakFileName.Equals("pakchunk99-Mods_LiveReload_P.pak", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task DuplicateImport_AutoRejectsAmbiguous_ExplicitUpdateSucceeds()
    {
        using var sandbox = new CliSandboxFixture();
        var zipV1 = sandbox.CreatePakModZip("AlphaOptics-4001-1-0.zip", "pakchunk99-Mods_AlphaV1_P.pak", payloadTag: "alpha-v1");
        var zipV2 = sandbox.CreatePakModZip("AlphaOptics-4001-2-0.zip", "pakchunk99-Mods_AlphaV2_P.pak", payloadTag: "alpha-v2");

        // Initial import v1.
        var firstRun = await sandbox.RunCliAsync(["--mode", "headless", "import", zipV1, "--apply", "--json"], Ct);
        Assert.Equal(0, firstRun.ExitCode);
        var firstResp = firstRun.ParseJsonResponse();
        Assert.True(firstResp.Ok, firstResp.Error);
        var firstId = firstResp.Data!.Value.GetProperty("id").GetGuid();

        // Re-importing with --as auto must reject blindly overwriting existing mod.
        var autoDupRun = await sandbox.RunCliAsync(["--mode", "headless", "import", zipV2, "--as", "auto", "--json"], Ct);
        Assert.NotEqual(0, autoDupRun.ExitCode);
        var autoDupResp = autoDupRun.ParseJsonResponse();
        Assert.False(autoDupResp.Ok);
        Assert.Equal("AmbiguousExistingMod", autoDupResp.ErrorKind);
        Assert.Equal(firstId, autoDupResp.Data!.Value.GetProperty("existingMod").GetProperty("id").GetGuid());

        // V1 must still be intact and deployed.
        var paksAfterReject = sandbox.ListDeployedPaks();
        var stillV1 = Assert.Single(paksAfterReject);
        Assert.Equal("pakchunk99-Mods_AlphaV1_P.pak", stillV1.PakFileName, ignoreCase: true);

        // Explicit --as update succeeds and replaces v1 in place.
        var updateRun = await sandbox.RunCliAsync(["--mode", "headless", "import", zipV2, "--as", "update", "--apply", "--json"], Ct);
        Assert.Equal(0, updateRun.ExitCode);
        var updateResp = updateRun.ParseJsonResponse();
        Assert.True(updateResp.Ok, updateResp.Error);
        Assert.Equal("update", updateResp.Data!.Value.GetProperty("mode").GetString());
        Assert.Equal(firstId, updateResp.Data.Value.GetProperty("id").GetGuid());
        Assert.Equal(firstId, updateResp.Data.Value.GetProperty("replacedModId").GetGuid());
        Assert.True(updateResp.Data.Value.GetProperty("applied").GetBoolean());

        var listResp = (await sandbox.RunCliAsync(["--mode", "headless", "list", "--json"], Ct)).ParseJsonResponse();
        Assert.Equal(1, listResp.Data!.Value.GetProperty("total").GetInt32());

        var paksAfterUpdate = sandbox.ListDeployedPaks();
        var nowV2 = Assert.Single(paksAfterUpdate);
        Assert.Equal("pakchunk99-Mods_AlphaV2_P.pak", nowV2.PakFileName, ignoreCase: true);
    }

    [Fact]
    public async Task RedLine4_UntrustedGameDll_IsNotSilentlyTrustedOrDeployed()
    {
        using var sandbox = new CliSandboxFixture();
        var dllZip = sandbox.CreateUntrustedDllModZip("NativeHook-6001-1-0.zip", includeCompanionPak: true);
        var deployedDllPath = Path.Combine(sandbox.Win64Dir, "version.dll");

        // Import WITHOUT --trust-dll: must remain untrusted and disabled, never writing version.dll to game dir.
        var importRun = await sandbox.RunCliAsync(["--mode", "headless", "import", dllZip, "--apply", "--json"], Ct);
        Assert.Equal(0, importRun.ExitCode);
        var importResp = importRun.ParseJsonResponse();
        Assert.True(importResp.Ok, importResp.Error);

        var data = importResp.Data!.Value;
        var modId = data.GetProperty("id").GetString()!;
        Assert.True(data.GetProperty("hasGameDll").GetBoolean());
        Assert.True(data.GetProperty("needsTrust").GetBoolean());
        Assert.False(data.GetProperty("enabled").GetBoolean());
        Assert.False(File.Exists(deployedDllPath), "Untrusted version.dll must never be deployed into the game directory.");
        Assert.Empty(sandbox.ListDeployedPaks());

        // Attempting to enable without explicit trust must fail and still never deploy version.dll.
        var enableRun = await sandbox.RunCliAsync(["--mode", "headless", "enable", modId, "--apply", "--json"], Ct);
        Assert.NotEqual(0, enableRun.ExitCode);
        var enableResp = enableRun.ParseJsonResponse();
        Assert.False(enableResp.Ok);
        Assert.False(File.Exists(deployedDllPath), "Refused enable of untrusted DLL mod must not deploy version.dll.");

        // Explicit trust + enable + apply proves the archive is a valid GameDll mod gated solely by trust.
        var trustRun = await sandbox.RunCliAsync(["--mode", "headless", "trust", modId, "--enable", "--apply", "--json"], Ct);
        Assert.Equal(0, trustRun.ExitCode);
        var trustResp = trustRun.ParseJsonResponse();
        Assert.True(trustResp.Ok, trustResp.Error);
        Assert.True(File.Exists(deployedDllPath), "Expected version.dll to deploy only after explicit trust + enable + apply.");
    }

    [Fact]
    public async Task RedLine4_BundledUe4ss_IsNotSilentlyAdopted()
    {
        using var sandbox = new CliSandboxFixture();
        var bundledZip = sandbox.CreateBundledUe4ssModZip("BundledUe4ssPak-6002-1-0.zip", "pakchunk99-Mods_Bundled_P.pak");

        // Confirm archive genuinely offers an adoptable bundled UE4SS loader.
        var dryRun = await sandbox.RunCliAsync(["--mode", "headless", "import", bundledZip, "--dry-run", "--json"], Ct);
        Assert.Equal(0, dryRun.ExitCode);
        var dryResp = dryRun.ParseJsonResponse();
        Assert.True(dryResp.Ok, dryResp.Error);
        Assert.True(dryResp.Data!.Value.GetProperty("canUseBundledLoader").GetBoolean());

        // Import WITHOUT --use-bundled-loader: must NOT silently adopt or store UE4SS.
        var importRun = await sandbox.RunCliAsync(["--mode", "headless", "import", bundledZip, "--apply", "--json"], Ct);
        Assert.Equal(0, importRun.ExitCode);
        var importResp = importRun.ParseJsonResponse();
        Assert.True(importResp.Ok, importResp.Error);
        Assert.False(importResp.Data!.Value.GetProperty("keptLoader").GetBoolean());

        // Verify library loader slot and game Win64 directory contain no UE4SS files.
        var statusResp = (await sandbox.RunCliAsync(["--mode", "headless", "status", "--json"], Ct)).ParseJsonResponse();
        var ue4ss = statusResp.Data!.Value.GetProperty("ue4ss");
        Assert.False(ue4ss.GetProperty("hasLoaderInLibrary").GetBoolean());
        Assert.Equal("None", ue4ss.GetProperty("owner").GetString());
        Assert.False(Directory.Exists(Path.Combine(sandbox.LibraryRoot, "ue4ss")));
        Assert.False(File.Exists(Path.Combine(sandbox.Win64Dir, "dwmapi.dll")));
        Assert.False(File.Exists(Path.Combine(sandbox.Win64Dir, "ue4ss", "UE4SS.dll")));

        // The pak payload itself was imported and deployed normally.
        Assert.Single(sandbox.ListDeployedPaks(), p => p.PakFileName.Equals("pakchunk99-Mods_Bundled_P.pak", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task RedLine3_PathTraversalZip_IsBlockedWithZeroEscape()
    {
        using var sandbox = new CliSandboxFixture();
        var pureEvilZip = sandbox.CreatePathTraversalZip(
            "PureTraversal-6003-1-0.zip",
            ["../../evil.pak", "..\\..\\evil_win.pak"],
            subFolder: "nested");

        var parentOfSandbox = Directory.GetParent(sandbox.Root)!.FullName;

        // 1. Pure path-traversal zip must fail import with structured error and write nothing anywhere.
        var badRun = await sandbox.RunCliAsync(["--mode", "headless", "import", pureEvilZip, "--json"], Ct);
        Assert.NotEqual(0, badRun.ExitCode);
        var badResp = badRun.ParseJsonResponse();
        Assert.False(badResp.Ok);
        Assert.False(string.IsNullOrWhiteSpace(badResp.ErrorKind));
        Assert.False(string.IsNullOrWhiteSpace(badResp.Error));

        var listAfterBad = (await sandbox.RunCliAsync(["--mode", "headless", "list", "--json"], Ct)).ParseJsonResponse();
        Assert.Equal(0, listAfterBad.Data!.Value.GetProperty("total").GetInt32());

        AssertNoEscapedFiles(sandbox.Root, parentOfSandbox, "evil.pak", "evil_win.pak");

        // 2. Mixed zip (valid pak + traversal entry) reports UnsafePathRejected and never extracts traversal payload.
        var mixedZip = sandbox.CreatePathTraversalZip(
            "MixedTraversal-6004-1-0.zip",
            ["../../evil_mixed.pak"],
            subFolder: "nested",
            benignPakName: "pakchunk99-Mods_SafePart_P.pak");

        var dryRun = await sandbox.RunCliAsync(["--mode", "headless", "import", mixedZip, "--dry-run", "--json"], Ct);
        Assert.Equal(0, dryRun.ExitCode);
        var dryResp = dryRun.ParseJsonResponse();
        Assert.True(dryResp.Ok, dryResp.Error);
        var issues = dryResp.Data!.Value.GetProperty("issues").EnumerateArray().ToArray();
        Assert.Contains(issues, i => string.Equals(i.GetProperty("code").GetString(), "UnsafePathRejected", StringComparison.Ordinal));

        var mixedImport = await sandbox.RunCliAsync(["--mode", "headless", "import", mixedZip, "--apply", "--json"], Ct);
        Assert.Equal(0, mixedImport.ExitCode);
        Assert.True(mixedImport.ParseJsonResponse().Ok);
        AssertNoEscapedFiles(sandbox.Root, parentOfSandbox, "evil_mixed.pak");
        Assert.Single(sandbox.ListDeployedPaks(), p => p.PakFileName.Equals("pakchunk99-Mods_SafePart_P.pak", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task RedLine1_CliRemoveWithAddedFile_BlocksUntilConfirmDeleteAdded()
    {
        using var sandbox = new CliSandboxFixture();
        var zip = sandbox.CreatePakModZip("KeepUserFile-6005-1-0.zip", "pakchunk99-Mods_KeepUser_P.pak");

        var importResp = (await sandbox.RunCliAsync(["--mode", "headless", "import", zip, "--apply", "--json"], Ct)).ParseJsonResponse();
        Assert.True(importResp.Ok, importResp.Error);
        var modId = importResp.Data!.Value.GetProperty("id").GetString()!;
        var modFolder = importResp.Data.Value.GetProperty("folder").GetString()!;

        var notePath = Path.Combine(sandbox.ModLibraryFolder(modFolder), "user_note.txt");
        await File.WriteAllTextAsync(notePath, "do not delete silently", Encoding.UTF8, Ct);

        // Without --confirm-delete-added, remove must fail and preserve both mod and user_note.txt.
        var blockedRun = await sandbox.RunCliAsync(["--mode", "headless", "remove", modId, "--json"], Ct);
        Assert.NotEqual(0, blockedRun.ExitCode);
        var blockedResp = blockedRun.ParseJsonResponse();
        Assert.False(blockedResp.Ok);
        Assert.Equal("AddedFilesConfirmationRequired", blockedResp.ErrorKind);
        Assert.Contains("user_note.txt", blockedResp.Error ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(notePath));

        var listStillPresent = (await sandbox.RunCliAsync(["--mode", "headless", "list", "--json"], Ct)).ParseJsonResponse();
        Assert.Equal(1, listStillPresent.Data!.Value.GetProperty("total").GetInt32());

        // With --confirm-delete-added, remove succeeds and cleans up mod + file + game deployment.
        var confirmRun = await sandbox.RunCliAsync(["--mode", "headless", "remove", modId, "--confirm-delete-added", "--apply", "--json"], Ct);
        Assert.Equal(0, confirmRun.ExitCode);
        Assert.True(confirmRun.ParseJsonResponse().Ok);
        Assert.False(File.Exists(notePath));
        Assert.False(Directory.Exists(sandbox.ModLibraryFolder(modFolder)));
        Assert.Empty(sandbox.ListDeployedPaks());
    }

    [Fact]
    public async Task CliGuards_RestoreWithoutConfirm_AmbiguousTargets_AndVariantSelection()
    {
        using var sandbox = new CliSandboxFixture();
        var zip1 = sandbox.CreatePakModZip("GuardA-7001-1-0.zip", "pakchunk99-Mods_GuardA_P.pak");
        var zip2 = sandbox.CreatePakModZip("GuardB-7002-1-0.zip", "pakchunk99-Mods_GuardB_P.pak");
        var variantZip = sandbox.CreateMultiVariantZip("BombVest-7003-1-0.zip");

        var imp1 = (await sandbox.RunCliAsync(["--mode", "headless", "import", zip1, "--name", "SharedTitle", "--apply", "--json"], Ct)).ParseJsonResponse();
        Assert.True(imp1.Ok, imp1.Error);

        // 1. restore without --confirm must be rejected by CLI guard with zero side effects.
        var restoreNoConfirm = await sandbox.RunCliAsync(["--mode", "headless", "restore", "--json"], Ct);
        Assert.NotEqual(0, restoreNoConfirm.ExitCode);
        var restoreNoConfirmResp = restoreNoConfirm.ParseJsonResponse();
        Assert.False(restoreNoConfirmResp.Ok);
        Assert.Equal("ConfirmationRequired", restoreNoConfirmResp.ErrorKind);
        Assert.Single(sandbox.ListDeployedPaks(), p => p.PakFileName.Equals("pakchunk99-Mods_GuardA_P.pak", StringComparison.OrdinalIgnoreCase));

        // 2. Nonexistent mod targets for order move / remove / enable must fail cleanly with zero side effects.
        foreach (var badArgs in new string[][]
        {
            ["--mode", "headless", "order", "move", "MissingMod", "--highest", "--json"],
            ["--mode", "headless", "remove", "MissingMod", "--json"],
            ["--mode", "headless", "enable", "MissingMod", "--json"],
        })
        {
            var run = await sandbox.RunCliAsync(badArgs, Ct);
            Assert.NotEqual(0, run.ExitCode);
            Assert.False(run.ParseJsonResponse().Ok);
        }

        // 3. Ambiguous mod name across two mods must fail cleanly with zero side effects.
        var imp2 = (await sandbox.RunCliAsync(["--mode", "headless", "import", zip2, "--as", "new", "--name", "SharedTitle", "--apply", "--json"], Ct)).ParseJsonResponse();
        Assert.True(imp2.Ok, imp2.Error);
        var deployedBeforeAmbig = sandbox.ListDeployedPaks().Select(p => p.FullPath).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
        Assert.Equal(2, deployedBeforeAmbig.Length);

        foreach (var ambigArgs in new string[][]
        {
            ["--mode", "headless", "order", "move", "SharedTitle", "--highest", "--json"],
            ["--mode", "headless", "remove", "SharedTitle", "--json"],
            ["--mode", "headless", "enable", "SharedTitle", "--json"],
        })
        {
            var run = await sandbox.RunCliAsync(ambigArgs, Ct);
            Assert.NotEqual(0, run.ExitCode);
            var resp = run.ParseJsonResponse();
            Assert.False(resp.Ok);
            Assert.Contains("Ambiguous", resp.Error ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        }

        var deployedAfterAmbig = sandbox.ListDeployedPaks().Select(p => p.FullPath).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
        Assert.Equal(deployedBeforeAmbig, deployedAfterAmbig);

        // 4. Multi-variant zip dry-run exposes variants and --option selects the chosen variant cleanly.
        var varDry = await sandbox.RunCliAsync(["--mode", "headless", "import", variantZip, "--dry-run", "--json"], Ct);
        Assert.Equal(0, varDry.ExitCode);
        var varDryResp = varDry.ParseJsonResponse();
        Assert.True(varDryResp.Ok, varDryResp.Error);
        var group = Assert.Single(varDryResp.Data!.Value.GetProperty("variants").EnumerateArray());
        var groupId = group.GetProperty("id").GetString()!;
        var options = group.GetProperty("options").EnumerateArray().ToArray();
        Assert.Equal(2, options.Length);
        var secondOptId = options[1].GetProperty("id").GetString()!;

        var varImport = await sandbox.RunCliAsync(
            ["--mode", "headless", "import", variantZip, "--option", $"{groupId}={secondOptId}", "--apply", "--json"],
            Ct);
        Assert.Equal(0, varImport.ExitCode);
        var varImportResp = varImport.ParseJsonResponse();
        Assert.True(varImportResp.Ok, varImportResp.Error);
        Assert.True(varImportResp.Data!.Value.GetProperty("applied").GetBoolean());
        var variantModId = varImportResp.Data.Value.GetProperty("id").GetString()!;
        Assert.Contains(sandbox.ListDeployedPaks(), p => p.PakFileName.Equals("pakchunk99-Mods_Vest_P.pak", StringComparison.OrdinalIgnoreCase));

        // 5. Switch variant choice after import via `config` command using persisted choice/option ids from `list --json`.
        var listed = (await sandbox.RunCliAsync(["--mode", "headless", "list", "--filter", variantModId, "--json"], Ct)).ParseJsonResponse();
        var listedVariantMod = Assert.Single(listed.Data!.Value.GetProperty("mods").EnumerateArray());
        var persistedChoice = Assert.Single(listedVariantMod.GetProperty("choices").EnumerateArray());
        var persistedChoiceId = persistedChoice.GetProperty("id").GetString()!;
        var persistedOptions = persistedChoice.GetProperty("options").EnumerateArray().ToArray();
        Assert.Equal(2, persistedOptions.Length);
        var unpickedOptionId = Assert.Single(persistedOptions, o => !o.GetProperty("picked").GetBoolean()).GetProperty("id").GetString()!;

        var configRun = await sandbox.RunCliAsync(
            ["--mode", "headless", "config", variantModId, persistedChoiceId, unpickedOptionId, "--apply", "--json"],
            Ct);
        Assert.Equal(0, configRun.ExitCode);
        var configResp = configRun.ParseJsonResponse();
        Assert.True(configResp.Ok, configResp.Error);
        Assert.True(configResp.Data!.Value.GetProperty("applied").GetBoolean());
        var updatedChoice = Assert.Single(configResp.Data.Value.GetProperty("mod").GetProperty("choices").EnumerateArray());
        var nowPicked = Assert.Single(updatedChoice.GetProperty("options").EnumerateArray(), o => o.GetProperty("picked").GetBoolean());
        Assert.Equal(unpickedOptionId, nowPicked.GetProperty("id").GetString());
    }

    [Fact]
    public async Task LoosePakImport_OrderSet_Conflicts_AndPipeOnlyFailureWithoutServer()
    {
        using var sandbox = new CliSandboxFixture();
        const string sharedHudAsset = "ReadyOrNot/Content/ReadyOrNot/UI/HUD/W_HUD.uasset";
        var loosePakA = sandbox.CreateLoosePak("pakchunk99-Mods_HudOne_P.pak", [sharedHudAsset], payloadTag: "hud-one");
        var loosePakB = sandbox.CreateLoosePak("pakchunk99-Mods_HudTwo_P.pak", [sharedHudAsset], payloadTag: "hud-two");

        // --mode pipe without a running server must fail with PipeNotRunning and never fall back to headless.
        var noPipeRun = await sandbox.RunCliAsync(["--mode", "pipe", "status", "--json"], Ct);
        Assert.NotEqual(0, noPipeRun.ExitCode);
        var noPipeResp = noPipeRun.ParseJsonResponse();
        Assert.False(noPipeResp.Ok);
        Assert.Equal("PipeNotRunning", noPipeResp.ErrorKind);

        // Import two loose .pak files without applying first.
        var impA = (await sandbox.RunCliAsync(["--mode", "headless", "import", loosePakA, "--json"], Ct)).ParseJsonResponse();
        var impB = (await sandbox.RunCliAsync(["--mode", "headless", "import", loosePakB, "--json"], Ct)).ParseJsonResponse();
        Assert.True(impA.Ok, impA.Error);
        Assert.True(impB.Ok, impB.Error);
        var idA = impA.Data!.Value.GetProperty("id").GetString()!;
        var idB = impB.Data!.Value.GetProperty("id").GetString()!;

        // preview --json reports pending deployment steps before apply.
        var previewResp = (await sandbox.RunCliAsync(["--mode", "headless", "preview", "--json"], Ct)).ParseJsonResponse();
        Assert.True(previewResp.Ok, previewResp.Error);
        Assert.True(previewResp.Data!.Value.GetProperty("needsApply").GetBoolean());
        Assert.Equal(2, previewResp.Data.Value.GetProperty("steps").GetArrayLength());

        // order set <B> <A> --apply => B is lower priority than A (prefix B < prefix A).
        var orderSetRun = await sandbox.RunCliAsync(["--mode", "headless", "order", "set", idB, idA, "--apply", "--json"], Ct);
        Assert.Equal(0, orderSetRun.ExitCode);
        var orderSetResp = orderSetRun.ParseJsonResponse();
        Assert.True(orderSetResp.Ok, orderSetResp.Error);
        Assert.True(orderSetResp.Data!.Value.GetProperty("applied").GetBoolean());

        var deployed = sandbox.ListDeployedPaks();
        Assert.Equal(2, deployed.Count);
        var pakA = Assert.Single(deployed, p => p.PakFileName.Equals("pakchunk99-Mods_HudOne_P.pak", StringComparison.OrdinalIgnoreCase));
        var pakB = Assert.Single(deployed, p => p.PakFileName.Equals("pakchunk99-Mods_HudTwo_P.pak", StringComparison.OrdinalIgnoreCase));
        Assert.True(pakB.Slot < pakA.Slot, $"Expected order set <B> <A> to yield prefix B ({pakB.Slot:D4}) < A ({pakA.Slot:D4}).");

        // refresh --wait-conflicts detects the shared W_HUD.uasset conflict between the two valid v11 paks.
        var refreshRun = await sandbox.RunCliAsync(["--mode", "headless", "refresh", "--wait-conflicts", "--json"], Ct);
        Assert.Equal(0, refreshRun.ExitCode);
        var refreshResp = refreshRun.ParseJsonResponse();
        Assert.True(refreshResp.Ok, refreshResp.Error);
        Assert.True(refreshResp.Data!.Value.GetProperty("conflictsCount").GetInt32() >= 1);
    }

    [Fact]
    public async Task RedLine1_ImportUpdateWithAddedFile_BlocksUntilConfirmDeleteAdded()
    {
        using var sandbox = new CliSandboxFixture();
        var zipV1 = sandbox.CreatePakModZip("UpdateProtected-8001-1-0.zip", "pakchunk99-Mods_UpdV1_P.pak", payloadTag: "upd-v1");
        var zipV2 = sandbox.CreatePakModZip("UpdateProtected-8001-2-0.zip", "pakchunk99-Mods_UpdV2_P.pak", payloadTag: "upd-v2");

        var firstRun = await sandbox.RunCliAsync(["--mode", "headless", "import", zipV1, "--apply", "--json"], Ct);
        Assert.Equal(0, firstRun.ExitCode);
        var firstResp = firstRun.ParseJsonResponse();
        Assert.True(firstResp.Ok, firstResp.Error);
        var modId = firstResp.Data!.Value.GetProperty("id").GetGuid();
        var modFolder = firstResp.Data.Value.GetProperty("folder").GetString()!;

        var keepPath = Path.Combine(sandbox.ModLibraryFolder(modFolder), "user_keep.txt");
        await File.WriteAllTextAsync(keepPath, "user custom config backup", Encoding.UTF8, Ct);

        // Update without --confirm-delete-added must be rejected and preserve both v1 mod and user_keep.txt.
        var blockedRun = await sandbox.RunCliAsync(["--mode", "headless", "import", zipV2, "--as", "update", "--json"], Ct);
        Assert.NotEqual(0, blockedRun.ExitCode);
        var blockedResp = blockedRun.ParseJsonResponse();
        Assert.False(blockedResp.Ok);
        Assert.Equal("AddedFilesConfirmationRequired", blockedResp.ErrorKind);
        Assert.Contains("user_keep.txt", blockedResp.Error ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        var addedFiles = blockedResp.Data!.Value.GetProperty("addedFiles").EnumerateArray().Select(e => e.GetString()).ToArray();
        Assert.Contains(addedFiles, f => string.Equals(f, "user_keep.txt", StringComparison.OrdinalIgnoreCase));

        Assert.True(File.Exists(keepPath), "Blocked update must not delete user_keep.txt.");
        var deployedStillV1 = Assert.Single(sandbox.ListDeployedPaks());
        Assert.Equal("pakchunk99-Mods_UpdV1_P.pak", deployedStillV1.PakFileName, ignoreCase: true);

        // Explicit --confirm-delete-added allows update to succeed and deploys v2.
        var confirmRun = await sandbox.RunCliAsync(
            ["--mode", "headless", "import", zipV2, "--as", "update", "--confirm-delete-added", "--apply", "--json"],
            Ct);
        Assert.Equal(0, confirmRun.ExitCode);
        var confirmResp = confirmRun.ParseJsonResponse();
        Assert.True(confirmResp.Ok, confirmResp.Error);
        Assert.Equal("update", confirmResp.Data!.Value.GetProperty("mode").GetString());
        Assert.Equal(modId, confirmResp.Data.Value.GetProperty("id").GetGuid());
        Assert.True(confirmResp.Data.Value.GetProperty("applied").GetBoolean());

        Assert.False(File.Exists(keepPath));
        var deployedNowV2 = Assert.Single(sandbox.ListDeployedPaks());
        Assert.Equal("pakchunk99-Mods_UpdV2_P.pak", deployedNowV2.PakFileName, ignoreCase: true);
    }

    [Fact]
    public async Task RedLine4_UnknownRonbankAndReShade_AreNotSilentlyTrusted()
    {
        using var sandbox = new CliSandboxFixture();
        var ronbankZip = sandbox.CreateUnknownRonbankZip("ronbank-loader-9.9.9-unknown.zip");
        var reShadeZip = sandbox.CreateUnknownReShadeZip("ReShade-9.9.9-unknown.zip");

        // 1. Unknown ronbank: verify dry-run identifies it as an unknown bank loader tool.
        var rbDryRun = await sandbox.RunCliAsync(["--mode", "headless", "import", ronbankZip, "--dry-run", "--json"], Ct);
        Assert.Equal(0, rbDryRun.ExitCode);
        var rbDryResp = rbDryRun.ParseJsonResponse();
        Assert.True(rbDryResp.Ok, rbDryResp.Error);
        Assert.True(rbDryResp.Data!.Value.GetProperty("isBankLoaderOnly").GetBoolean());
        Assert.False(rbDryResp.Data.Value.GetProperty("ronbank").GetProperty("isKnown").GetBoolean());

        // Importing unknown ronbank WITHOUT --trust-bank-loader must be refused and write nothing into library.
        var rbImportRun = await sandbox.RunCliAsync(["--mode", "headless", "import", ronbankZip, "--json"], Ct);
        Assert.NotEqual(0, rbImportRun.ExitCode);
        var rbImportResp = rbImportRun.ParseJsonResponse();
        Assert.False(rbImportResp.Ok);
        Assert.False(Directory.Exists(Path.Combine(sandbox.LibraryRoot, "ronbank")));

        // 2. Unknown ReShade: verify dry-run identifies it as an unknown 64-bit ReShade tool.
        var rsDryRun = await sandbox.RunCliAsync(["--mode", "headless", "import", reShadeZip, "--dry-run", "--json"], Ct);
        Assert.Equal(0, rsDryRun.ExitCode);
        var rsDryResp = rsDryRun.ParseJsonResponse();
        Assert.True(rsDryResp.Ok, rsDryResp.Error);
        Assert.True(rsDryResp.Data!.Value.GetProperty("isReShadeOnly").GetBoolean());
        Assert.False(rsDryResp.Data.Value.GetProperty("reShade").GetProperty("isKnown").GetBoolean());

        // Importing unknown ReShade WITHOUT --trust-reshade must be refused and write nothing into library.
        var rsImportRun = await sandbox.RunCliAsync(["--mode", "headless", "import", reShadeZip, "--json"], Ct);
        Assert.NotEqual(0, rsImportRun.ExitCode);
        var rsImportResp = rsImportRun.ParseJsonResponse();
        Assert.False(rsImportResp.Ok);
        Assert.False(Directory.Exists(Path.Combine(sandbox.LibraryRoot, "reshade")));

        // Confirm status reports neither loader in library and zero mods added.
        var statusResp = (await sandbox.RunCliAsync(["--mode", "headless", "status", "--json"], Ct)).ParseJsonResponse();
        Assert.True(statusResp.Ok, statusResp.Error);
        Assert.False(statusResp.Data!.Value.GetProperty("ronbank").GetProperty("hasLoaderInLibrary").GetBoolean());
        Assert.False(statusResp.Data.Value.GetProperty("reShade").GetProperty("hasCoreInLibrary").GetBoolean());
        Assert.Equal(0, statusResp.Data.Value.GetProperty("modsTotal").GetInt32());
    }

    [Fact]
    public async Task ToolOnlyArgConflicts_AndTimeoutBounds_ReturnInvalidArguments()
    {
        using var sandbox = new CliSandboxFixture();
        var modZip = sandbox.CreatePakModZip("BaseMod-8101-1-0.zip", "pakchunk99-Mods_Base_P.pak");
        var ue4ssOnlyZip = sandbox.CreateUe4ssOnlyZip("UE4SS_v4.0.0-test.zip");

        // Import an existing base mod so --replace / --patch-of refer to a real mod.
        var baseImport = (await sandbox.RunCliAsync(["--mode", "headless", "import", modZip, "--json"], Ct)).ParseJsonResponse();
        Assert.True(baseImport.Ok, baseImport.Error);
        var baseModId = baseImport.Data!.Value.GetProperty("id").GetString()!;

        // Confirm ue4ssOnlyZip is recognized as pure tool archive.
        var toolDry = (await sandbox.RunCliAsync(["--mode", "headless", "import", ue4ssOnlyZip, "--dry-run", "--json"], Ct)).ParseJsonResponse();
        Assert.True(toolDry.Ok, toolDry.Error);
        Assert.True(toolDry.Data!.Value.GetProperty("isLoaderOnly").GetBoolean());

        // 1. Pure UE4SS archive with --as update --replace <mod> must fail with InvalidArguments.
        var badUpdate = await sandbox.RunCliAsync(
            ["--mode", "headless", "import", ue4ssOnlyZip, "--as", "update", "--replace", baseModId, "--json"],
            Ct);
        Assert.NotEqual(0, badUpdate.ExitCode);
        var badUpdateResp = badUpdate.ParseJsonResponse();
        Assert.False(badUpdateResp.Ok);
        Assert.Equal("InvalidArguments", badUpdateResp.ErrorKind);

        // 2. Pure UE4SS archive with --as patch --patch-of <mod> must fail with InvalidArguments.
        var badPatch = await sandbox.RunCliAsync(
            ["--mode", "headless", "import", ue4ssOnlyZip, "--as", "patch", "--patch-of", baseModId, "--json"],
            Ct);
        Assert.NotEqual(0, badPatch.ExitCode);
        var badPatchResp = badPatch.ParseJsonResponse();
        Assert.False(badPatchResp.Ok);
        Assert.Equal("InvalidArguments", badPatchResp.ErrorKind);

        // Tool must not have been silently installed and base mod must remain untouched.
        var statusResp = (await sandbox.RunCliAsync(["--mode", "headless", "status", "--json"], Ct)).ParseJsonResponse();
        Assert.False(statusResp.Data!.Value.GetProperty("ue4ss").GetProperty("hasLoaderInLibrary").GetBoolean());
        Assert.Equal(1, statusResp.Data.Value.GetProperty("modsTotal").GetInt32());
        Assert.False(Directory.Exists(Path.Combine(sandbox.LibraryRoot, "ue4ss")));

        // 3. Out-of-range --timeout values must return structured InvalidArguments JSON without unhandled exceptions.
        foreach (var badTimeout in new[] { "999999", "1e100" })
        {
            var timeoutRun = await sandbox.RunCliAsync(["--timeout", badTimeout, "--json", "status"], Ct);
            Assert.Equal(2, timeoutRun.ExitCode);
            var timeoutResp = timeoutRun.ParseJsonResponse();
            Assert.False(timeoutResp.Ok);
            Assert.Equal("InvalidArguments", timeoutResp.ErrorKind);
            Assert.False(string.IsNullOrWhiteSpace(timeoutResp.Error));
            Assert.True(string.IsNullOrWhiteSpace(timeoutRun.Stderr), $"Unexpected stderr for --timeout {badTimeout}: {timeoutRun.Stderr}");
        }
    }

    [Fact]
    public void CliAppPaths_ProgramFolderInferencePriority_AndEnvRestoration()
    {
        using var sandbox = new CliSandboxFixture();

        var fakeDefaultData = Path.Combine(sandbox.Root, "FakeDefaultData");
        var realInstallDir = Path.Combine(sandbox.Root, "RealInstall");
        var realLibraryDir = Path.Combine(realInstallDir, IAppPaths.LibraryFolderName);
        var distParentDir = Path.Combine(sandbox.Root, "dist");
        var distExeDir = Path.Combine(distParentDir, "build-win-x64");
        var distCliPath = Path.Combine(distExeDir, "mirrorgun-cli.exe");

        Directory.CreateDirectory(fakeDefaultData);
        Directory.CreateDirectory(realLibraryDir);
        Directory.CreateDirectory(distExeDir);

        File.WriteAllBytes(Path.Combine(realInstallDir, "Mirrorgun.exe"), []);
        File.WriteAllBytes(Path.Combine(distParentDir, "Mirrorgun.exe"), []);
        File.WriteAllBytes(Path.Combine(distExeDir, "Mirrorgun.exe"), []);
        File.WriteAllBytes(distCliPath, []);

        // 1. Brand-new install (no library-location.json or settings.json): falls back to CLI's own directory.
        var brandNewInferred = CliAppPaths.TryInferProgramFolder(distCliPath, fakeDefaultData);
        Assert.Equal(Path.TrimEndingDirectorySeparator(Path.GetFullPath(distExeDir)), brandNewInferred, ignoreCase: true);

        // 2. Existing library-location.json pointing to <realInstall>\Library MUST win over dist\build-win-x64\Mirrorgun.exe.
        var pointerFile = Path.Combine(fakeDefaultData, "library-location.json");
        File.WriteAllText(
            pointerFile,
            JsonSerializer.Serialize(new { path = realLibraryDir }),
            new UTF8Encoding(false));

        var inferredReal = CliAppPaths.TryInferProgramFolder(distCliPath, fakeDefaultData);
        Assert.Equal(Path.TrimEndingDirectorySeparator(Path.GetFullPath(realInstallDir)), inferredReal, ignoreCase: true);
        Assert.NotEqual(Path.TrimEndingDirectorySeparator(Path.GetFullPath(distExeDir)), inferredReal, StringComparer.OrdinalIgnoreCase);

        // 3. Custom library whose parent has no Mirrorgun.exe MUST return null (never guess distExeDir or distParentDir).
        var customLibraryWithoutGui = Path.Combine(sandbox.Root, "CustomStorage", IAppPaths.LibraryFolderName);
        Directory.CreateDirectory(customLibraryWithoutGui);
        File.WriteAllText(
            pointerFile,
            JsonSerializer.Serialize(new { path = customLibraryWithoutGui }),
            new UTF8Encoding(false));

        Assert.Null(CliAppPaths.TryInferProgramFolder(distCliPath, fakeDefaultData));

        var customNamedLibrary = Path.Combine(sandbox.Root, "CustomStorage", "MyRoNMods");
        Directory.CreateDirectory(customNamedLibrary);
        File.WriteAllText(
            pointerFile,
            JsonSerializer.Serialize(new { path = customNamedLibrary }),
            new UTF8Encoding(false));

        Assert.Null(CliAppPaths.TryInferProgramFolder(distCliPath, fakeDefaultData));

        // 4. CliAppPaths.Create restores process RONMODS_DATA and RONMODS_PROGRAM on Dispose().
        using var envGuard = new EnvironmentScope(sandbox.EnvironmentVariables);

        var origData = Path.Combine(sandbox.Root, "EnvOrigData");
        var origProgram = Path.Combine(sandbox.Root, "EnvOrigProgram");
        var overrideData = Path.Combine(sandbox.Root, "EnvOverrideData");
        var overrideProgram = Path.Combine(sandbox.Root, "EnvOverrideProgram");

        Environment.SetEnvironmentVariable(CliAppPaths.DataEnvVar, origData);
        Environment.SetEnvironmentVariable(CliAppPaths.ProgramEnvVar, origProgram);

        using (var scoped = CliAppPaths.Create(overrideData, overrideProgram))
        {
            Assert.True(scoped.IsDataRootRedirected);
            Assert.Equal(overrideData, Environment.GetEnvironmentVariable(CliAppPaths.DataEnvVar), ignoreCase: true);
            Assert.Equal(overrideProgram, Environment.GetEnvironmentVariable(CliAppPaths.ProgramEnvVar), ignoreCase: true);
            Assert.Equal(overrideData, scoped.DataRoot, ignoreCase: true);
            Assert.Equal(overrideProgram, scoped.ProgramFolder, ignoreCase: true);
        }

        Assert.Equal(origData, Environment.GetEnvironmentVariable(CliAppPaths.DataEnvVar));
        Assert.Equal(origProgram, Environment.GetEnvironmentVariable(CliAppPaths.ProgramEnvVar));

        // Also verify restoring back to null when both variables were originally unset.
        Environment.SetEnvironmentVariable(CliAppPaths.DataEnvVar, null);
        Environment.SetEnvironmentVariable(CliAppPaths.ProgramEnvVar, null);

        using (var scopedFromNull = CliAppPaths.Create(overrideData, overrideProgram))
        {
            Assert.True(scopedFromNull.IsDataRootRedirected);
            Assert.Equal(overrideData, Environment.GetEnvironmentVariable(CliAppPaths.DataEnvVar), ignoreCase: true);
            Assert.Equal(overrideProgram, Environment.GetEnvironmentVariable(CliAppPaths.ProgramEnvVar), ignoreCase: true);
        }

        Assert.Null(Environment.GetEnvironmentVariable(CliAppPaths.DataEnvVar));
        Assert.Null(Environment.GetEnvironmentVariable(CliAppPaths.ProgramEnvVar));
    }

    [Fact]
    public void GuardAndPipeMessages_UseOfficialControlPipeWording_WithoutForkResidue()
    {
        using var sandbox = new CliSandboxFixture();

        var blocked = ProcessGuard.BuildBlockedResponse("guard-1", "apply", 4242, @"C:\Apps\Mirrorgun\Mirrorgun.exe");
        Assert.False(blocked.Ok);
        Assert.Equal("GuiRunningWithoutPipe", blocked.ErrorKind);
        Assert.DoesNotContain("fork", blocked.Error ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("control pipe", blocked.Error ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        using var cliPaths = CliAppPaths.Create(sandbox.DataRoot, sandbox.Root);
        var pipeMissing = Program.BuildPipeNotRunningResponse("pipe-1", cliPaths, isExplicitPipeMode: true);
        Assert.False(pipeMissing.Ok);
        Assert.Equal("PipeNotRunning", pipeMissing.ErrorKind);
        Assert.DoesNotContain("fork", pipeMissing.Error ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("control pipe", pipeMissing.Error ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ClosingPipe_AutoModeReturnsServerClosing_AndDoesNotFallBackToHeadless()
    {
        using var sandbox = new CliSandboxFixture();
        using var host = await sandbox.StartPipeHostAsync(Ct);

        host.Server.PauseAccepting();

        var closingRun = await sandbox.RunCliAsync(["--mode", "auto", "--data-root", sandbox.DataRoot, "status", "--json"], Ct);
        Assert.NotEqual(0, closingRun.ExitCode);
        var closingResp = closingRun.ParseJsonResponse();
        Assert.False(closingResp.Ok);
        Assert.Equal("gui-pipe", closingResp.Mode);
        Assert.Equal("ServerClosing", closingResp.ErrorKind);
    }

    private static void AssertNoEscapedFiles(string sandboxRoot, string parentDir, params string[] forbiddenFileNames)
    {
        var forbidden = new HashSet<string>(forbiddenFileNames, StringComparer.OrdinalIgnoreCase);

        foreach (var file in Directory.EnumerateFiles(sandboxRoot, "*", SearchOption.AllDirectories))
        {
            var name = Path.GetFileName(file);
            Assert.False(forbidden.Contains(name), $"Traversal payload '{name}' was unexpectedly written inside sandbox at '{file}'.");
        }

        foreach (var name in forbiddenFileNames)
        {
            var escaped = Path.Combine(parentDir, name);
            Assert.False(File.Exists(escaped), $"Traversal payload '{name}' escaped outside sandbox to '{escaped}'.");
        }
    }
}
