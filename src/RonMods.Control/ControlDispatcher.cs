using System.Text.Json;
using RonMods.Contracts;

namespace RonMods.Control;

/// <summary>
/// Dispatches structured control requests to an <see cref="IModManager"/> instance.
/// Shared by both the GUI named-pipe server and the standalone CLI fallback.
/// </summary>
public sealed class ControlDispatcher
{
    private readonly IModManager _manager;
    private readonly string _dataRoot;
    private readonly Func<string> _versionProvider;
    // Serializes all non-ping commands across concurrent pipe clients so multi-step operations
    // (read-modify-write ordering, import checks, and trailing apply) never interleave.
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ControlDispatcher(IModManager manager, string dataRoot, string mode, Func<string>? versionProvider = null)
    {
        ArgumentNullException.ThrowIfNull(manager);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(mode);

        _manager = manager;
        _dataRoot = Path.GetFullPath(dataRoot);
        Mode = mode;
        _versionProvider = versionProvider ?? (() => typeof(ControlDispatcher).Assembly.GetName().Version?.ToString(3) ?? "dev");
    }

    public string Mode { get; }

    public async Task<ControlResponse> DispatchAsync(ControlRequest request, CancellationToken ct)
    {
        var id = request?.Id ?? string.Empty;
        if (request is null || string.IsNullOrWhiteSpace(request.Command))
            return Fail(id, "Command is required.", "InvalidRequest");

        var command = request.Command.Trim().ToLowerInvariant();
        if (command == "ping")
        {
            try
            {
                return Ok(id, HandlePing());
            }
            catch (Exception ex)
            {
                return Fail(id, ex.Message, ex.GetType().Name);
            }
        }

        var entered = false;
        try
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            entered = true;

            object? data = command switch
            {
                "status" => HandleStatus(),
                "list" => HandleList(request.Params),
                "profiles" => HandleProfiles(),
                "profile-switch" => await HandleProfileSwitchAsync(request.Params, ct).ConfigureAwait(false),
                "profile-create" => await HandleProfileCreateAsync(request.Params, ct).ConfigureAwait(false),
                "import" => await HandleImportAsync(request.Params, ct).ConfigureAwait(false),
                "enable" => await HandleToggleAsync(request.Params, enabled: true, command, ct).ConfigureAwait(false),
                "disable" => await HandleToggleAsync(request.Params, enabled: false, command, ct).ConfigureAwait(false),
                "order-move" => await HandleOrderMoveAsync(request.Params, ct).ConfigureAwait(false),
                "order-set" => await HandleOrderSetAsync(request.Params, ct).ConfigureAwait(false),
                "config" => await HandleConfigAsync(request.Params, ct).ConfigureAwait(false),
                "trust" => await HandleTrustAsync(request.Params, ct).ConfigureAwait(false),
                "remove" => await HandleRemoveAsync(request.Params, ct).ConfigureAwait(false),
                "preview" => HandlePreview(),
                "apply" => await HandleApplyAsync(ct).ConfigureAwait(false),
                "refresh" => await HandleRefreshAsync(request.Params, ct).ConfigureAwait(false),
                "conflicts" => HandleConflicts(),
                "health" => await HandleHealthAsync(ct).ConfigureAwait(false),
                "launch" => await HandleLaunchAsync(request.Params, ct).ConfigureAwait(false),
                "restore" => await HandleRestoreAsync(request.Params, ct).ConfigureAwait(false),
                _ => throw new StructuredControlException("UnknownCommand", $"Unknown control command '{request.Command}'."),
            };

            return Ok(id, data);
        }
        catch (PartialApplyFailedException ex)
        {
            var inner = ex.Inner;
            var (error, errorKind) = inner is OperationCanceledException
                ? ("Operation was cancelled.", nameof(OperationCanceledException))
                : (inner.Message, inner.GetType().Name);
            return new ControlResponse(id, false, Mode, ex.PartialData, error, errorKind);
        }
        catch (StructuredControlException ex)
        {
            return new ControlResponse(id, false, Mode, ex.Details, ex.Message, ex.ErrorKind);
        }
        catch (ModsLeftOutException ex)
        {
            var details = ToElement(new { mods = ex.Mods, tools = ex.Tools, kept = ex.Kept });
            return new ControlResponse(id, false, Mode, details, FormatModsLeftOut(ex), nameof(ModsLeftOutException));
        }
        catch (LaunchCancelledException)
        {
            return Fail(id, "Changes were applied, but game launch was cancelled.", nameof(LaunchCancelledException));
        }
        catch (Exception ex) when (ex is ManagerException or ImportChoiceException or PlanChangedException
            or InvalidOperationException or ArgumentException or JsonException or NotSupportedException or DeploymentException)
        {
            return Fail(id, ex.Message, ex.GetType().Name);
        }
        catch (OperationCanceledException)
        {
            return Fail(id, "Operation was cancelled.", nameof(OperationCanceledException));
        }
        catch (Exception ex)
        {
            return Fail(id, ex.Message, ex.GetType().Name);
        }
        finally
        {
            if (entered)
                _gate.Release();
        }
    }

    // ---- Command handlers -----------------------------------------------------------------------------------

    private object HandlePing()
    {
        var state = _manager.State;
        return new
        {
            protocolVersion = ControlProtocol.ProtocolVersion,
            appVersion = _versionProvider(),
            pid = Environment.ProcessId,
            mode = Mode,
            dataRoot = _dataRoot,
            gameRoot = state?.Game?.RootPath,
            libraryRoot = state?.LibraryRoot,
            ready = state is not null,
        };
    }

    private object HandleStatus() => BuildStatus(RequireState());

    private object HandleList(JsonElement? rawParams)
    {
        var p = DeserializeOptional(rawParams, () => new ListParams());
        var state = RequireState();

        IEnumerable<ModRow> rows = state.Mods;
        if (p.EnabledOnly) rows = rows.Where(r => r.Enabled);
        if (p.PendingOnly) rows = rows.Where(r => !r.Applied);
        if (!string.IsNullOrWhiteSpace(p.Filter))
        {
            var q = p.Filter.Trim();
            rows = rows.Where(r =>
                r.Mod.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                || r.Mod.FolderName.Contains(q, StringComparison.OrdinalIgnoreCase)
                || r.Mod.Id.ToString().Contains(q, StringComparison.OrdinalIgnoreCase)
                || r.Mod.Tags.Any(t => t.Contains(q, StringComparison.OrdinalIgnoreCase))
                || (r.Mod.Notes?.Contains(q, StringComparison.OrdinalIgnoreCase) == true));
        }

        var items = rows.Select(BuildModRowDto).ToArray();
        return new
        {
            activeProfile = new { id = state.ActiveProfile.Id, name = state.ActiveProfile.Name },
            total = state.Mods.Count,
            count = items.Length,
            mods = items,
        };
    }

    private object HandleProfiles()
    {
        var state = RequireState();
        return new
        {
            activeProfileId = state.ActiveProfile.Id,
            activeProfileName = state.ActiveProfile.Name,
            profiles = state.Profiles.Select(p => new
            {
                id = p.Id,
                name = p.Name,
                active = p.Id == state.ActiveProfile.Id,
                modsCount = p.Order.Count,
                enabledCount = p.Enabled.Count,
            }).ToArray(),
        };
    }

    private async Task<object> HandleProfileSwitchAsync(JsonElement? rawParams, CancellationToken ct)
    {
        var p = DeserializeRequired<ProfileSwitchParams>(rawParams, "profile-switch");
        var state = RequireState();
        RequireNotLocked(state, "profile-switch");
        var target = ResolveProfile(state.Profiles, p.Profile);

        await _manager.SwitchProfileAsync(target.Id).ConfigureAwait(false);
        return await FinishWithOptionalApplyAsync(
            p.Apply,
            (applied, applyFailed, updated) => new
            {
                activeProfile = new { id = updated.ActiveProfile.Id, name = updated.ActiveProfile.Name, enabledCount = updated.ActiveProfile.Enabled.Count },
                applied,
                applyFailed = applyFailed ? (bool?)true : null,
                pendingChanges = updated.PendingChanges,
                needsApply = updated.Preview.NeedsApply,
                notices = updated.Notices,
                operationNotices = updated.OperationNotices,
            },
            ct).ConfigureAwait(false);
    }

    private async Task<object> HandleProfileCreateAsync(JsonElement? rawParams, CancellationToken ct)
    {
        var p = DeserializeRequired<ProfileCreateParams>(rawParams, "profile-create");
        if (string.IsNullOrWhiteSpace(p.Name))
            throw new ArgumentException("Profile name cannot be empty.");

        var state = RequireState();
        RequireNotLocked(state, "profile-create");
        var created = await _manager.CreateProfileAsync(p.Name, p.CopyCurrent).ConfigureAwait(false);
        if (p.SwitchTo)
        {
            ct.ThrowIfCancellationRequested();
            await _manager.SwitchProfileAsync(created.Id).ConfigureAwait(false);
        }

        var updated = RequireState();
        return new
        {
            profile = new { id = created.Id, name = created.Name, enabledCount = created.Enabled.Count },
            activeProfileId = updated.ActiveProfile.Id,
            switched = p.SwitchTo,
            pendingChanges = updated.PendingChanges,
        };
    }

    private async Task<object> HandleImportAsync(JsonElement? rawParams, CancellationToken ct)
    {
        var p = DeserializeRequired<ImportParams>(rawParams, "import");
        if (p.Paths is null || p.Paths.Count == 0)
            throw new ArgumentException("At least one import path is required.");

        var normalizedPaths = new string[p.Paths.Count];
        for (var i = 0; i < p.Paths.Count; i++)
        {
            var raw = p.Paths[i];
            if (string.IsNullOrWhiteSpace(raw))
                throw new ArgumentException("Import path cannot be empty.");
            var full = Path.GetFullPath(raw.Trim());
            if (!File.Exists(full) && !Directory.Exists(full))
                throw new ArgumentException($"Import path does not exist: '{full}'.");
            normalizedPaths[i] = full;
        }

        var mode = string.IsNullOrWhiteSpace(p.Mode) ? "auto" : p.Mode.Trim().ToLowerInvariant();
        if (mode is not ("auto" or "new" or "update" or "patch"))
            throw new ArgumentException($"Invalid import mode '{p.Mode}'. Expected one of: auto, new, update, patch.");

        var hasReplace = !string.IsNullOrWhiteSpace(p.ReplaceMod);
        var hasPatchOf = !string.IsNullOrWhiteSpace(p.PatchOf);
        if (hasReplace && hasPatchOf)
            throw new ArgumentException("Cannot specify both 'replaceMod' and 'patchOf'.");
        if (mode == "auto")
        {
            if (hasReplace) mode = "update";
            else if (hasPatchOf) mode = "patch";
        }
        else if (mode == "new" && (hasReplace || hasPatchOf))
            throw new ArgumentException("'replaceMod' and 'patchOf' cannot be used with mode 'new'.");
        else if (mode == "update" && hasPatchOf)
            throw new ArgumentException("'patchOf' cannot be used with mode 'update'.");
        else if (mode == "patch" && hasReplace)
            throw new ArgumentException("'replaceMod' cannot be used with mode 'patch'.");

        var state = RequireState();
        if (!p.DryRun)
            RequireNotLocked(state, "import");
        await using var session = await _manager.BeginImportAsync(normalizedPaths, ct).ConfigureAwait(false);
        await session.FindExistingAsync(ct).ConfigureAwait(false);

        var analysis = session.Analysis;
        var isToolOnly = analysis.IsLoaderOnly || analysis.IsBankLoaderOnly || analysis.IsReShadeOnly;
        var allMods = state.Mods.Select(r => r.Mod).ToList();

        if (isToolOnly && (mode is "update" or "patch" || hasReplace || hasPatchOf))
        {
            var toolKind = analysis.IsLoaderOnly ? "UE4SS"
                : analysis.IsBankLoaderOnly ? "ronbank"
                : "ReShade";
            throw new StructuredControlException(
                "InvalidArguments",
                $"Archive contains only the {toolKind} tool and cannot be imported with mode '{mode}', 'replaceMod', or 'patchOf'. Use mode 'auto' or 'new' instead.");
        }

        var hasGameDll = analysis.Files.Any(f =>
            f.Kind == FileKind.GameDll || (f.AskedPlace is { } place && !GameConfigPaths.Fits(place)));

        if (p.DryRun)
        {
            ModPackage? dryRunReplaceTarget = null;
            if (!isToolOnly && mode == "update")
            {
                if (hasReplace)
                    dryRunReplaceTarget = ResolveMod(allMods, p.ReplaceMod);
                else if (session.ExistingMod is { } matched)
                    dryRunReplaceTarget = matched;
            }
            if (!isToolOnly && mode == "patch" && hasPatchOf)
                _ = ResolveMod(allMods, p.PatchOf);

            var dryRunVariants = dryRunReplaceTarget is not null
                ? session.VariantsFor(dryRunReplaceTarget)
                : analysis.Variants;
            var dryRunIsPatch = !isToolOnly && (mode == "patch"
                || (mode == "auto" && session.ExistingMod is not null && session.Relation == ExistingRelation.PatchedByThis)
                || dryRunReplaceTarget is { FollowsLanguage: true });
            if (dryRunIsPatch && session.PatchVariants.Count > 0)
                dryRunVariants = session.PatchVariants;

            return new
            {
                dryRun = true,
                paths = normalizedPaths,
                suggestedName = analysis.SuggestedName,
                suggestedVersion = analysis.SuggestedVersion,
                nexusModId = analysis.Source.NexusModId,
                existingMod = session.ExistingMod is { } ex ? ModSummary(ex) : null,
                relation = session.ExistingMod is not null ? session.Relation.ToString() : null,
                updateCandidates = session.UpdateCandidates.Select(ModSummary).ToArray(),
                patchCandidates = session.PatchCandidates.Select(ModSummary).ToArray(),
                patchFor = session.PatchFor.ToDictionary(
                    kv => kv.Key,
                    kv => new { modId = kv.Value.Mod.Id, modName = kv.Value.Mod.Name, enabled = kv.Value.Enabled }),
                files = analysis.Files.Select(f => new
                {
                    sourcePath = f.SourcePath,
                    size = f.Size,
                    kind = f.Kind.ToString(),
                    target = f.Target?.ToString(),
                    askedPlace = f.AskedPlace?.ToString(),
                    refused = f.Refused is { } r ? new { reason = r.Reason.ToString(), onlyAPart = r.OnlyAPart } : null,
                    looksOriginal = f.LooksOriginal,
                }).ToArray(),
                variants = dryRunVariants.Select(v => new
                {
                    id = v.Id,
                    title = v.Title,
                    mode = v.Mode.ToString(),
                    looksExclusive = v.LooksExclusive,
                    options = v.Options.Select(o => new
                    {
                        id = o.Id,
                        title = o.Title,
                        selectedByDefault = o.SelectedByDefault,
                        language = o.Language,
                        followsLanguage = o.FollowsLanguage,
                        filesCount = o.SourcePaths.Count,
                    }).ToArray(),
                }).ToArray(),
                voiceQuestions = analysis.VoiceQuestions.Select(q => new
                {
                    id = q.Id,
                    sourceFolder = q.SourceFolder,
                    suggestions = q.Suggestions,
                    @default = q.Default,
                    filesCount = q.SourcePaths.Count,
                }).ToArray(),
                issues = analysis.Issues.Select(i => new
                {
                    severity = i.Severity.ToString(),
                    code = i.Code.ToString(),
                    message = i.Message,
                    paths = i.Paths,
                }).ToArray(),
                needsUserInput = dryRunVariants.Count > 0 || analysis.VoiceQuestions.Count > 0,
                isLoaderOnly = analysis.IsLoaderOnly,
                isBankLoaderOnly = analysis.IsBankLoaderOnly,
                isReShadeOnly = analysis.IsReShadeOnly,
                canUseBundledLoader = session.CanUseBundledLoader,
                hasGameDll,
                ronbank = session.Ronbank is { } rb ? new { version = rb.Version, isKnown = rb.IsKnown } : null,
                reShade = session.ReShade is { } rs ? new { version = rs.Version, isKnown = rs.IsKnown } : null,
            };
        }

        Guid? replaceModId = null;
        ModPackage? replaceTarget = null;
        bool? asPatch = null;
        Guid? patchOf = null;
        var patchOfOnly = false;
        IReadOnlyCollection<string> addedFilesToDelete = [];
        var detectedAsPatch = false;

        if (!isToolOnly)
        {
            switch (mode)
            {
                case "new":
                    replaceModId = null;
                    if (session.ExistingMod is not null && session.Relation == ExistingRelation.PatchedByThis)
                        asPatch = false;
                    break;

                case "update":
                    if (!string.IsNullOrWhiteSpace(p.ReplaceMod))
                        replaceTarget = ResolveMod(allMods, p.ReplaceMod);
                    else if (session.ExistingMod is { } matched)
                        replaceTarget = matched;
                    else
                        throw new InvalidOperationException("No existing mod matched for update. Specify 'replaceMod' or import with mode 'new'.");

                    replaceModId = replaceTarget.Id;
                    var addedFiles = await _manager.ListAddedFilesAsync(replaceTarget.Id, ct).ConfigureAwait(false);
                    if (addedFiles.Count > 0 && !p.ConfirmDeleteAdded)
                    {
                        throw new StructuredControlException(
                            "AddedFilesConfirmationRequired",
                            $"Mod '{replaceTarget.Name}' has {addedFiles.Count} user-added file(s) in its library folder that would be deleted on update: {string.Join(", ", addedFiles)}. Re-run with confirmDeleteAdded=true to proceed.",
                            ToElement(new { modId = replaceTarget.Id, modName = replaceTarget.Name, addedFiles }));
                    }
                    if (addedFiles.Count > 0)
                        addedFilesToDelete = addedFiles;
                    break;

                case "patch":
                    asPatch = true;
                    if (!string.IsNullOrWhiteSpace(p.PatchOf))
                    {
                        patchOf = ResolveMod(allMods, p.PatchOf).Id;
                        patchOfOnly = true;
                    }
                    else if (session.ExistingMod is { } exPatch && session.Relation == ExistingRelation.PatchedByThis)
                    {
                        patchOf = exPatch.Id;
                    }
                    break;

                case "auto":
                    if (session.ExistingMod is { } existing && session.Relation == ExistingRelation.SameMod)
                    {
                        throw new StructuredControlException(
                            "AmbiguousExistingMod",
                            $"Existing mod '{existing.Name}' ({existing.Id}) matches this archive. Specify mode 'update' (--as update) to replace it or mode 'new' (--as new) to import alongside it.",
                            ToElement(new
                            {
                                existingMod = ModSummary(existing),
                                relation = session.Relation.ToString(),
                                suggestedName = analysis.SuggestedName,
                                updateCandidates = session.UpdateCandidates.Select(ModSummary).ToArray(),
                            }));
                    }
                    if (session.ExistingMod is { } patched && session.Relation == ExistingRelation.PatchedByThis)
                    {
                        asPatch = true;
                        patchOf = patched.Id;
                        detectedAsPatch = true;
                    }
                    break;
            }
        }

        // Compute effective analysis variants (mirroring ModManager.Import.cs for updates and patches).
        var effectiveAnalysis = analysis;
        if (replaceTarget is not null)
            effectiveAnalysis = effectiveAnalysis with { Variants = session.VariantsFor(replaceTarget) };
        var isPatchImport = asPatch == true || replaceTarget is { FollowsLanguage: true };
        if (isPatchImport && session.PatchVariants.Count > 0)
            effectiveAnalysis = effectiveAnalysis with { Variants = session.PatchVariants };

        var defaults = ImportChoices.Defaults(effectiveAnalysis);

        var chosenName = !string.IsNullOrWhiteSpace(p.Name)
            ? p.Name.Trim()
            : replaceTarget is not null && !string.IsNullOrWhiteSpace(session.NameAfterUpdate(replaceTarget))
                ? session.NameAfterUpdate(replaceTarget)
                : defaults.Name;

        var selectedOptions = new Dictionary<string, IReadOnlySet<string>>(defaults.SelectedOptions, StringComparer.Ordinal);
        if (p.Options is not null)
        {
            foreach (var (rawGroupId, rawOptionIds) in p.Options)
            {
                var group = effectiveAnalysis.Variants.FirstOrDefault(v => v.Id.Equals(rawGroupId, StringComparison.OrdinalIgnoreCase));
                if (group is null)
                {
                    var available = string.Join(", ", effectiveAnalysis.Variants.Select(v => v.Id));
                    throw new ArgumentException($"Unknown variant group '{rawGroupId}'. Available groups: [{available}].");
                }

                var resolvedSet = new HashSet<string>(StringComparer.Ordinal);
                if (rawOptionIds is not null)
                {
                    foreach (var rawOptionId in rawOptionIds)
                    {
                        var option = group.Options.FirstOrDefault(o => o.Id.Equals(rawOptionId, StringComparison.OrdinalIgnoreCase));
                        if (option is null)
                        {
                            var available = string.Join(", ", group.Options.Select(o => o.Id));
                            throw new ArgumentException($"Unknown option '{rawOptionId}' in variant group '{group.Id}'. Available options: [{available}].");
                        }
                        resolvedSet.Add(option.Id);
                    }
                }
                selectedOptions[group.Id] = resolvedSet;
            }
        }

        var voiceFolders = new Dictionary<string, string>(defaults.VoiceFolders, StringComparer.Ordinal);
        if (p.Voices is not null)
        {
            foreach (var (rawQuestionId, rawFolder) in p.Voices)
            {
                var question = effectiveAnalysis.VoiceQuestions.FirstOrDefault(q => q.Id.Equals(rawQuestionId, StringComparison.OrdinalIgnoreCase));
                if (question is null)
                {
                    var available = string.Join(", ", effectiveAnalysis.VoiceQuestions.Select(q => q.Id));
                    throw new ArgumentException($"Unknown voice question '{rawQuestionId}'. Available voice questions: [{available}].");
                }
                if (string.IsNullOrWhiteSpace(rawFolder))
                    voiceFolders.Remove(question.Id);
                else
                    voiceFolders[question.Id] = rawFolder.Trim();
            }
        }

        // Security invariant #4: never silently trust native DLLs or adopt a bundled loader unless explicitly requested.
        var choices = new ImportChoices(chosenName, selectedOptions, voiceFolders)
        {
            ImportDisabled = p.Disabled,
            UseBundledLoader = p.UseBundledLoader,
            TrustGameDll = p.TrustDll,
            TrustBankLoader = p.TrustBankLoader,
            TrustReShade = p.TrustReShade,
            AsPatch = asPatch,
            PatchOf = patchOf,
            PatchOfOnly = patchOfOnly,
            AddedFilesToDelete = addedFilesToDelete,
        };

        var imported = await _manager.CommitImportAsync(session, choices, replaceModId, null, ct).ConfigureAwait(false);
        return await FinishWithOptionalApplyAsync(
            p.Apply,
            (applied, applyFailed, updated) =>
            {
                var row = updated.Mods.FirstOrDefault(r => r.Mod.Id == imported.Id);
                var modApplied = p.Apply
                    ? (!applyFailed && applied && (row?.Applied ?? true))
                    : (row?.Applied ?? false);
                return new
                {
                    id = imported.Id,
                    name = imported.Name,
                    folder = imported.FolderName,
                    version = imported.Version,
                    mode = isToolOnly ? "tool" : replaceModId is not null ? "update" : (detectedAsPatch || asPatch == true) ? "patch" : "new",
                    isTool = isToolOnly,
                    replacedModId = replaceModId,
                    isPatch = imported.Source.IsPatch,
                    detectedAsPatch,
                    enabled = row?.Enabled ?? false,
                    applied = modApplied,
                    applyFailed = applyFailed ? (bool?)true : null,
                    needsTrust = imported.NeedsTrust,
                    asksFirst = imported.AsksFirst,
                    hasGameDll = imported.HasGameDll,
                    keptLoader = session.KeptLoader is not null,
                    pendingChanges = updated.PendingChanges,
                    needsApply = updated.Preview.NeedsApply,
                    notices = updated.Notices,
                    operationNotices = updated.OperationNotices,
                };
            },
            ct).ConfigureAwait(false);
    }

    private async Task<object> HandleToggleAsync(JsonElement? rawParams, bool enabled, string command, CancellationToken ct)
    {
        var p = DeserializeRequired<ToggleModsParams>(rawParams, command);
        if (p.Mods is null || p.Mods.Count == 0)
            throw new ArgumentException("At least one mod identifier is required.");

        var state = RequireState();
        RequireNotLocked(state, command);
        var allMods = state.Mods.Select(r => r.Mod).ToList();
        var resolved = ResolveDistinctMods(allMods, p.Mods);
        var ids = resolved.Select(m => m.Id).ToArray();

        await _manager.SetEnabledAsync(ids, enabled).ConfigureAwait(false);
        return await FinishWithOptionalApplyAsync(
            p.Apply,
            (applied, applyFailed, updated) =>
            {
                var items = resolved.Select(m =>
                {
                    var row = updated.Mods.FirstOrDefault(r => r.Mod.Id == m.Id);
                    return new
                    {
                        id = m.Id,
                        name = m.Name,
                        folder = m.FolderName,
                        enabled = row?.Enabled ?? enabled,
                        applied = !applyFailed && (row?.Applied ?? false),
                    };
                }).ToArray();

                // On apply failure use 'changedMods' instead of 'mods' so error renderers expecting
                // string-array 'mods' (ModsLeftOutException) do not misread mod objects as strings.
                if (applyFailed)
                {
                    return (object)new
                    {
                        enabled,
                        changedMods = items,
                        applied = false,
                        applyFailed = true,
                        pendingChanges = updated.PendingChanges,
                        needsApply = updated.Preview.NeedsApply,
                        notices = updated.Notices,
                        operationNotices = updated.OperationNotices,
                    };
                }

                return new
                {
                    enabled,
                    mods = items,
                    applied,
                    pendingChanges = updated.PendingChanges,
                    needsApply = updated.Preview.NeedsApply,
                    notices = updated.Notices,
                    operationNotices = updated.OperationNotices,
                };
            },
            ct).ConfigureAwait(false);
    }

    private async Task<object> HandleOrderMoveAsync(JsonElement? rawParams, CancellationToken ct)
    {
        var p = DeserializeRequired<OrderMoveParams>(rawParams, "order-move");
        var placementCount = (p.Highest ? 1 : 0)
            + (p.Lowest ? 1 : 0)
            + (!string.IsNullOrWhiteSpace(p.HigherThan) ? 1 : 0)
            + (!string.IsNullOrWhiteSpace(p.LowerThan) ? 1 : 0);
        if (placementCount != 1)
            throw new ArgumentException("Specify exactly one placement option: highest, lowest, higherThan, or lowerThan.");

        var state = RequireState();
        RequireNotLocked(state, "order-move");
        var allMods = state.Mods.Select(r => r.Mod).ToList();
        var mod = ResolveMod(allMods, p.Mod);

        // ActiveProfile.Order is lowest priority first: index 0 = lowest priority, index Count-1 = highest priority.
        var order = state.ActiveProfile.Order.ToList();
        if (!order.Remove(mod.Id))
            throw new InvalidOperationException($"Mod '{mod.Name}' ({mod.Id}) was not found in active profile order.");

        if (p.Highest)
        {
            order.Add(mod.Id);
        }
        else if (p.Lowest)
        {
            order.Insert(0, mod.Id);
        }
        else if (!string.IsNullOrWhiteSpace(p.HigherThan))
        {
            var anchor = ResolveMod(allMods, p.HigherThan);
            if (anchor.Id == mod.Id)
                throw new ArgumentException("Cannot position a mod relative to itself.");
            var anchorIndex = order.IndexOf(anchor.Id);
            if (anchorIndex < 0)
                throw new InvalidOperationException($"Target mod '{anchor.Name}' ({anchor.Id}) was not found in active profile order.");
            order.Insert(anchorIndex + 1, mod.Id);
        }
        else
        {
            var anchor = ResolveMod(allMods, p.LowerThan!);
            if (anchor.Id == mod.Id)
                throw new ArgumentException("Cannot position a mod relative to itself.");
            var anchorIndex = order.IndexOf(anchor.Id);
            if (anchorIndex < 0)
                throw new InvalidOperationException($"Target mod '{anchor.Name}' ({anchor.Id}) was not found in active profile order.");
            order.Insert(anchorIndex, mod.Id);
        }

        await _manager.SetOrderAsync(order).ConfigureAwait(false);
        return await FinishWithOptionalApplyAsync(
            p.Apply,
            (applied, applyFailed, updated) =>
            {
                var movedRow = updated.Mods.FirstOrDefault(r => r.Mod.Id == mod.Id);
                return new
                {
                    mod = new { id = mod.Id, name = mod.Name, folder = mod.FolderName, order = movedRow?.Order ?? 0 },
                    order = updated.Mods.Select(r => new { order = r.Order, id = r.Mod.Id, name = r.Mod.Name, folder = r.Mod.FolderName, enabled = r.Enabled }).ToArray(),
                    applied,
                    applyFailed = applyFailed ? (bool?)true : null,
                    pendingChanges = updated.PendingChanges,
                    needsApply = updated.Preview.NeedsApply,
                    notices = updated.Notices,
                    operationNotices = updated.OperationNotices,
                };
            },
            ct).ConfigureAwait(false);
    }

    private async Task<object> HandleOrderSetAsync(JsonElement? rawParams, CancellationToken ct)
    {
        var p = DeserializeRequired<OrderSetParams>(rawParams, "order-set");
        var state = RequireState();
        RequireNotLocked(state, "order-set");
        var allMods = state.Mods.Select(r => r.Mod).ToList();

        var requested = p.Mods ?? [];
        var seen = new HashSet<Guid>();
        var orderedIds = new List<Guid>(requested.Count);
        foreach (var query in requested)
        {
            var mod = ResolveMod(allMods, query);
            if (!seen.Add(mod.Id))
                throw new ArgumentException($"Duplicate mod in order list: '{mod.Name}' ({mod.Id}).");
            orderedIds.Add(mod.Id);
        }

        if (orderedIds.Count != allMods.Count)
        {
            var missing = allMods.Where(m => !seen.Contains(m.Id)).ToList();
            var sample = string.Join(", ", missing.Take(5).Select(m => $"'{m.Name}' ({m.FolderName})"));
            var suffix = missing.Count > 5 ? $", ... (+{missing.Count - 5} more)" : string.Empty;
            throw new ArgumentException($"order-set requires all {allMods.Count} mods in the library (lowest priority first). Missing {missing.Count} mod(s): {sample}{suffix}.");
        }

        await _manager.SetOrderAsync(orderedIds).ConfigureAwait(false);
        return await FinishWithOptionalApplyAsync(
            p.Apply,
            (applied, applyFailed, updated) => new
            {
                order = updated.Mods.Select(r => new { order = r.Order, id = r.Mod.Id, name = r.Mod.Name, folder = r.Mod.FolderName, enabled = r.Enabled }).ToArray(),
                applied,
                applyFailed = applyFailed ? (bool?)true : null,
                pendingChanges = updated.PendingChanges,
                needsApply = updated.Preview.NeedsApply,
                notices = updated.Notices,
                operationNotices = updated.OperationNotices,
            },
            ct).ConfigureAwait(false);
    }

    private async Task<object> HandleConfigAsync(JsonElement? rawParams, CancellationToken ct)
    {
        var p = DeserializeRequired<ConfigParams>(rawParams, "config");
        if (string.IsNullOrWhiteSpace(p.ChoiceId))
            throw new ArgumentException("choiceId is required.");

        var state = RequireState();
        RequireNotLocked(state, "config");
        var mod = ResolveMod(state.Mods.Select(r => r.Mod).ToList(), p.Mod);
        var optionIds = p.OptionIds ?? [];

        await _manager.ChooseConfigAsync(mod.Id, p.ChoiceId.Trim(), optionIds).ConfigureAwait(false);
        return await FinishWithOptionalApplyAsync(
            p.Apply,
            (applied, applyFailed, updated) =>
            {
                var row = updated.Mods.FirstOrDefault(r => r.Mod.Id == mod.Id);
                return new
                {
                    mod = row is not null ? BuildModRowDto(row) : null,
                    applied,
                    applyFailed = applyFailed ? (bool?)true : null,
                    pendingChanges = updated.PendingChanges,
                    needsApply = updated.Preview.NeedsApply,
                    notices = updated.Notices,
                    operationNotices = updated.OperationNotices,
                };
            },
            ct).ConfigureAwait(false);
    }

    private async Task<object> HandleTrustAsync(JsonElement? rawParams, CancellationToken ct)
    {
        var p = DeserializeRequired<TrustModsParams>(rawParams, "trust");
        if (p.Mods is null || p.Mods.Count == 0)
            throw new ArgumentException("At least one mod identifier is required.");

        var state = RequireState();
        RequireNotLocked(state, "trust");
        var resolved = ResolveDistinctMods(state.Mods.Select(r => r.Mod).ToList(), p.Mods);
        var ids = resolved.Select(m => m.Id).ToArray();

        await _manager.TrustAsync(ids).ConfigureAwait(false);
        if (p.Enable)
        {
            ct.ThrowIfCancellationRequested();
            await _manager.SetEnabledAsync(ids, true).ConfigureAwait(false);
        }
        return await FinishWithOptionalApplyAsync(
            p.Apply,
            (applied, applyFailed, updated) =>
            {
                var items = resolved.Select(m =>
                {
                    var row = updated.Mods.FirstOrDefault(r => r.Mod.Id == m.Id);
                    return new
                    {
                        id = m.Id,
                        name = m.Name,
                        folder = m.FolderName,
                        needsTrust = row?.Mod.NeedsTrust ?? false,
                        enabled = row?.Enabled ?? false,
                        applied = !applyFailed && (row?.Applied ?? false),
                    };
                }).ToArray();

                if (applyFailed)
                {
                    return (object)new
                    {
                        changedMods = items,
                        applied = false,
                        applyFailed = true,
                        pendingChanges = updated.PendingChanges,
                        needsApply = updated.Preview.NeedsApply,
                        notices = updated.Notices,
                        operationNotices = updated.OperationNotices,
                    };
                }

                return new
                {
                    mods = items,
                    applied,
                    pendingChanges = updated.PendingChanges,
                    needsApply = updated.Preview.NeedsApply,
                    notices = updated.Notices,
                    operationNotices = updated.OperationNotices,
                };
            },
            ct).ConfigureAwait(false);
    }

    private async Task<object> HandleRemoveAsync(JsonElement? rawParams, CancellationToken ct)
    {
        var p = DeserializeRequired<RemoveModParams>(rawParams, "remove");
        var state = RequireState();
        RequireNotLocked(state, "remove");
        var mod = ResolveMod(state.Mods.Select(r => r.Mod).ToList(), p.Mod);

        // Security invariant #1: never blindly delete user-added files in the library folder.
        var added = await _manager.ListAddedFilesAsync(mod.Id, ct).ConfigureAwait(false);
        if (added.Count > 0 && !p.ConfirmDeleteAdded)
        {
            throw new StructuredControlException(
                "AddedFilesConfirmationRequired",
                $"Mod '{mod.Name}' has {added.Count} user-added file(s) in its library folder that would be permanently deleted: {string.Join(", ", added)}. Re-run with confirmDeleteAdded=true to proceed.",
                ToElement(new { modId = mod.Id, modName = mod.Name, addedFiles = added }));
        }

        await _manager.RemoveModAsync(mod.Id, added, ct).ConfigureAwait(false);
        return await FinishWithOptionalApplyAsync(
            p.Apply,
            (applied, applyFailed, updated) => new
            {
                removed = new { id = mod.Id, name = mod.Name, folder = mod.FolderName },
                deletedAddedFiles = added,
                applied,
                applyFailed = applyFailed ? (bool?)true : null,
                pendingChanges = updated.PendingChanges,
                needsApply = updated.Preview.NeedsApply,
                notices = updated.Notices,
                operationNotices = updated.OperationNotices,
            },
            ct).ConfigureAwait(false);
    }

    private object HandlePreview()
    {
        var state = RequireState();
        var preview = state.Preview;
        return new
        {
            hasChanges = preview.HasChanges,
            needsApply = preview.NeedsApply,
            unrecorded = preview.Unrecorded,
            nextPreset = preview.NextPreset,
            comparisonFailed = state.ComparisonFailed,
            steps = preview.Steps.Select(s => new
            {
                action = s.Action.ToString(),
                target = s.Target.ToString(),
                root = s.Target.Root.ToString(),
                relativePath = s.Target.RelativePath,
                modId = s.ModId,
                modName = s.ModName,
                size = s.Size,
                backsUpOriginal = s.BacksUpOriginal,
            }).ToArray(),
            drifted = preview.Drifted.Select(d => new
            {
                target = d.Target.ToString(),
                kind = d.Kind.ToString(),
                modName = d.ModName,
                fixedByApply = d.FixedByApply,
            }).ToArray(),
            playerFiles = preview.PlayerFiles.Select(f => new
            {
                action = f.Action.ToString(),
                folder = f.Folder,
                path = f.Path,
            }).ToArray(),
            skipped = preview.Skipped.Select(s => new
            {
                target = s.Target.ToString(),
                modId = s.ModId,
                reason = s.Reason,
            }).ToArray(),
        };
    }

    private async Task<object> HandleApplyAsync(CancellationToken ct)
    {
        var state = RequireState();
        RequireNotLocked(state, "apply");
        await _manager.ApplyAsync(null, ct).ConfigureAwait(false);
        var updated = RequireState();
        return new
        {
            pendingChanges = updated.PendingChanges,
            needsApply = updated.Preview.NeedsApply,
            comparisonFailed = updated.ComparisonFailed,
            keptInGame = updated.KeptInGame,
            notices = updated.Notices,
            operationNotices = updated.OperationNotices,
            status = BuildStatus(updated),
        };
    }

    // Refresh is intentionally allowed while locked (matching GUI RefreshCommand):
    // players need it to re-scan the game folder after purging Vortex or clearing hand-placed files.
    private async Task<object> HandleRefreshAsync(JsonElement? rawParams, CancellationToken ct)
    {
        var p = DeserializeOptional(rawParams, () => new RefreshParams());
        await _manager.RefreshAsync(ct).ConfigureAwait(false);
        if (p.WaitConflicts)
            await _manager.ComparingAsync().WaitAsync(ct).ConfigureAwait(false);
        return BuildStatus(RequireState());
    }

    private object HandleConflicts()
    {
        var state = RequireState();
        var worthwhile = state.Conflicts.Worthwhile();
        return new
        {
            comparing = state.Conflicts.Comparing,
            worthwhileCount = worthwhile.Count,
            totalCount = state.Conflicts.Conflicts.Count,
            conflicts = worthwhile.Select(c => new
            {
                kind = c.Kind.ToString(),
                decidedByFileName = c.DecidedByFileName,
                patchLost = c.PatchLost,
                isSame = c.IsSame,
                participants = c.Participants.Select(p => new
                {
                    modId = p.ModId,
                    displayName = p.DisplayName,
                    filePath = p.FilePath,
                }).ToArray(),
                itemsCount = c.Items.Count,
                items = c.Items,
            }).ToArray(),
            unreadable = state.Conflicts.Unreadable.Select(u => new
            {
                filePath = u.FilePath,
                status = u.Status.ToString(),
                error = u.Error,
            }).ToArray(),
            partlyKnown = state.Conflicts.PartlyKnown.Select(u => new
            {
                filePath = u.FilePath,
                status = u.Status.ToString(),
            }).ToArray(),
            byMod = state.Mods
                .Where(r => r.Enabled && (r.OverriddenBy.Count > 0 || r.Overrides.Count > 0 || r.SameAs.Count > 0
                    || r.PatchedBy.Count > 0 || r.Patches.Count > 0 || r.CoveredByPatched.Count > 0))
                .Select(r => new
                {
                    id = r.Mod.Id,
                    name = r.Mod.Name,
                    folder = r.Mod.FolderName,
                    order = r.Order,
                    overriddenBy = r.OverriddenBy,
                    overrides = r.Overrides,
                    sameAs = r.SameAs,
                    patchedBy = r.PatchedBy,
                    patches = r.Patches,
                    coveredByPatched = r.CoveredByPatched,
                }).ToArray(),
        };
    }

    private async Task<object> HandleHealthAsync(CancellationToken ct)
    {
        RequireState();
        var report = await _manager.CheckHealthAsync(ct).ConfigureAwait(false);
        return new
        {
            at = report.At,
            suspects = report.Suspects.Select(s => new
            {
                modId = s.ModId,
                name = s.Name,
                confidence = s.Confidence.ToString(),
                problem = s.Problem,
                evidence = s.Evidence,
                advice = s.Advice,
                lines = s.Lines,
            }).ToArray(),
            items = report.Items.Select(i => new
            {
                area = i.Area.ToString(),
                level = i.Level.ToString(),
                message = i.Message,
                details = i.Details,
                modId = i.ModId,
            }).ToArray(),
            forSharing = report.ForSharing,
        };
    }

    private async Task<object> HandleLaunchAsync(JsonElement? rawParams, CancellationToken ct)
    {
        var p = DeserializeOptional(rawParams, () => new LaunchParams());
        var state = RequireState();
        if (!p.NoApply)
            RequireNotLocked(state, "launch");
        if (p.NoApply)
            await _manager.LaunchAsync(ct).ConfigureAwait(false);
        else
            await _manager.ApplyAndLaunchAsync(null, ct).ConfigureAwait(false);

        var updated = RequireState();
        return new
        {
            launched = true,
            applied = !p.NoApply,
            pendingChanges = updated.PendingChanges,
            notices = updated.Notices,
            operationNotices = updated.OperationNotices,
        };
    }

    private async Task<object> HandleRestoreAsync(JsonElement? rawParams, CancellationToken ct)
    {
        var p = DeserializeOptional(rawParams, () => new RestoreParams());
        var state = RequireState();
        RequireNotLocked(state, "restore");
        if (!p.Confirm)
        {
            throw new StructuredControlException(
                "ConfirmationRequired",
                "Restore removes all managed mods from the game folder. Re-run with confirm=true to proceed.");
        }

        await _manager.RestoreAllAsync(null, ct).ConfigureAwait(false);
        var updated = RequireState();
        return new
        {
            restored = true,
            activeProfile = new { id = updated.ActiveProfile.Id, name = updated.ActiveProfile.Name },
            pendingChanges = updated.PendingChanges,
            keptInGame = updated.KeptInGame,
            notices = updated.Notices,
            operationNotices = updated.OperationNotices,
        };
    }

    // ---- Projection helpers ---------------------------------------------------------------------------------

    private object BuildStatus(ManagerState state) => new
    {
        game = state.Game is { } g
            ? new { rootPath = g.RootPath, localAppDataPath = g.LocalAppDataPath, buildId = g.BuildId, lastUpdated = g.LastUpdated }
            : null,
        libraryRoot = state.LibraryRoot,
        activeProfile = new { id = state.ActiveProfile.Id, name = state.ActiveProfile.Name, enabledCount = state.ActiveProfile.Enabled.Count },
        profilesCount = state.Profiles.Count,
        modsTotal = state.Mods.Count,
        modsEnabled = state.Mods.Count(m => m.Enabled),
        pendingChanges = state.PendingChanges,
        needsApply = state.Preview.NeedsApply,
        comparisonFailed = state.ComparisonFailed,
        unreachableGameFolder = state.UnreachableGameFolder,
        isGameRunning = _manager.IsGameRunning,
        handPlaced = state.HandPlaced,
        asksForHandPlaced = IsAskingForHandPlaced(state),
        isVortexLocked = IsVortexLocked(state),
        canMigrate = state.Game is not null && state.CanMigrate,
        ue4ss = new
        {
            owner = state.Ue4ss.Game.Owner.ToString(),
            layout = state.Ue4ss.Game.Layout?.ToString(),
            gameVersion = state.Ue4ss.Game.Version,
            problem = state.Ue4ss.Game.Problem.ToString(),
            usable = state.Ue4ss.Game.Usable,
            bpModLoader = state.Ue4ss.Game.BpModLoader.ToString(),
            hasLoaderInLibrary = state.Ue4ss.Loader is not null,
            loaderVersion = state.Ue4ss.Loader?.Version,
            neededBy = state.Ue4ss.NeededBy,
            lacksFiles = state.Ue4ss.LacksFiles,
            canTakeOver = state.Ue4ss.CanTakeOver,
        },
        ronbank = new
        {
            game = state.Ronbank.Game.ToString(),
            hasLoaderInLibrary = state.Ronbank.Loader is not null,
            loaderVersion = state.Ronbank.Loader?.Version,
            neededBy = state.Ronbank.NeededBy,
            isMissing = state.Ronbank.IsMissing,
            isBlocked = state.Ronbank.IsBlocked,
        },
        reShade = new
        {
            game = state.ReShade.Game.ToString(),
            hasCoreInLibrary = state.ReShade.Core is not null,
            coreVersion = state.ReShade.Core?.Version,
            neededBy = state.ReShade.NeededBy,
            preset = state.ReShade.Preset,
            lacksStandard = state.ReShade.LacksStandard,
            isMissing = state.ReShade.IsMissing,
            isBlocked = state.ReShade.IsBlocked,
        },
        conflictsCount = state.Conflicts.Worthwhile().Count,
        comparing = state.Conflicts.Comparing,
        notices = state.Notices,
        operationNotices = state.OperationNotices,
    };

    private static object BuildModRowDto(ModRow r) => new
    {
        id = r.Mod.Id,
        name = r.Mod.Name,
        folder = r.Mod.FolderName,
        version = r.Mod.Version,
        enabled = r.Enabled,
        order = r.Order,
        applied = r.Applied,
        blocked = r.Blocked is { } b ? new { reason = b.Reason.ToString(), message = b.Message, fileGone = b.FileGone } : null,
        nexusModId = r.Mod.Source.NexusModId,
        parts = r.Mod.InstallFiles.Select(f => f.Part.ToString()).Distinct(StringComparer.Ordinal).ToArray(),
        tags = r.Mod.Tags,
        overriddenBy = r.OverriddenBy,
        overrides = r.Overrides,
        sameAs = r.SameAs,
        patchedBy = r.PatchedBy,
        patches = r.Patches,
        coveredByPatched = r.CoveredByPatched,
        needsTrust = r.Mod.NeedsTrust,
        asksFirst = r.Mod.AsksFirst,
        choices = r.Mod.Choices.Select(c => new
        {
            id = c.Id,
            title = c.Title,
            mode = c.Mode.ToString(),
            looksExclusive = c.LooksExclusive,
            options = c.Options.Select(o => new
            {
                id = o.Id,
                title = o.Title,
                picked = o.Picked,
                filesCount = o.Files.Count,
            }).ToArray(),
        }).ToArray(),
        voices = r.Mod.Voices.Select(v => new
        {
            id = v.Id,
            sourceFolder = v.SourceFolder,
            folder = v.Folder,
            suggestions = v.Suggestions,
            filesCount = v.Files.Count,
        }).ToArray(),
    };

    private static object ModSummary(ModPackage mod) => new
    {
        id = mod.Id,
        name = mod.Name,
        folder = mod.FolderName,
        version = mod.Version,
        nexusModId = mod.Source.NexusModId,
    };

    // ---- Resolution & deserialization helpers ---------------------------------------------------------------

    private ManagerState RequireState() =>
        _manager.State ?? throw new InvalidOperationException("Mod manager is not ready yet. Wait for startup to finish and try again.");

    // Mirrors MainViewModel.Vortex.cs and MainViewModel.Migration.cs so CLI/pipe write guards
    // match the GUI lock screen (LockPage) without diverging.
    private static bool IsVortexLocked(ManagerState state) =>
        state.Game is not null && VortexRecords.Lock(VortexRecords.In(state.Environment), state.Settings);

    private static bool IsGameUnavailableForHandPlacedCheck(ManagerState state) =>
        state.Game is null
        || state.UnreachableGameFolder is not null
        || state.ComparisonFailed
        || state.HandPlacedIncomplete
        || !Directory.Exists(state.Game.RootPath)
        || !Directory.Exists(Path.Combine(state.Game.RootPath, GameFolders.Paks.Replace('/', Path.DirectorySeparatorChar)));

    /// <summary>
    /// True when a migration hand-placed decision is pending and cannot be bypassed.
    /// Fails closed when the game folder cannot be read/compared (so <c>HandPlaced == 0</c> cannot be proven),
    /// while remaining false when the game is readable and confirmed to contain zero hand-placed mods.
    /// </summary>
    private static bool IsAskingForHandPlaced(ManagerState state) =>
        state.CanMigrate
        && !IsVortexLocked(state)
        && state.Settings.AsksForHandPlaced
        && (IsGameUnavailableForHandPlacedCheck(state) || state.HandPlaced > 0);

    private static void RequireNotLocked(ManagerState state, string action)
    {
        if (IsVortexLocked(state))
        {
            throw new StructuredControlException(
                "VortexDeploymentLocked",
                $"Cannot run '{action}' while Vortex-deployed files are still present in the game folder. " +
                "Purge deployment in Vortex (or dismiss the lock in the Mirrorgun GUI) first (status.isVortexLocked=true).",
                ToElement(new
                {
                    isVortexLocked = true,
                    handPlaced = state.HandPlaced,
                    asksForHandPlaced = false,
                    canMigrate = state.CanMigrate,
                    action,
                }));
        }

        if (!IsAskingForHandPlaced(state))
            return;

        var unavailable = IsGameUnavailableForHandPlacedCheck(state);
        var message = unavailable
            ? $"Cannot run '{action}' while a hand-placed mod migration decision is pending and the game folder cannot be inspected. " +
              "Restore game folder access and open the Mirrorgun GUI to settle migration first (status.asksForHandPlaced=true)."
            : $"Cannot run '{action}' while {state.HandPlaced} hand-placed mod(s) are awaiting a decision in Mirrorgun. " +
              "Open the Mirrorgun GUI to take over or decline the hand-placed mods first (status.asksForHandPlaced=true).";

        throw new StructuredControlException(
            "HandPlacedDecisionRequired",
            message,
            ToElement(new
            {
                isVortexLocked = false,
                handPlaced = state.HandPlaced,
                asksForHandPlaced = true,
                gameUnavailable = unavailable ? (bool?)true : null,
                canMigrate = state.CanMigrate,
                action,
            }));
    }

    private static ModPackage ResolveMod(IReadOnlyList<ModPackage> mods, string? query)
    {
        var trimmed = query?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
            throw new ArgumentException("Mod identifier cannot be empty.");

        if (Guid.TryParse(trimmed, out var id))
        {
            var byId = mods.FirstOrDefault(m => m.Id == id);
            return byId ?? throw new ArgumentException($"Mod not found with id '{trimmed}'.");
        }

        var matches = mods
            .Where(m => m.FolderName.Equals(trimmed, StringComparison.OrdinalIgnoreCase)
                || m.Name.Equals(trimmed, StringComparison.OrdinalIgnoreCase))
            .DistinctBy(m => m.Id)
            .ToList();

        if (matches.Count == 1)
            return matches[0];

        if (matches.Count == 0)
            throw new ArgumentException($"Mod not found: '{trimmed}'.");

        var candidates = string.Join(", ", matches.Select(m => $"'{m.Name}' (folder: {m.FolderName}, id: {m.Id})"));
        throw new ArgumentException($"Ambiguous mod identifier '{trimmed}'. Candidates: {candidates}. Use the mod id to disambiguate.");
    }

    private static List<ModPackage> ResolveDistinctMods(IReadOnlyList<ModPackage> mods, IReadOnlyList<string> queries)
    {
        var seen = new HashSet<Guid>();
        var result = new List<ModPackage>(queries.Count);
        foreach (var query in queries)
        {
            var mod = ResolveMod(mods, query);
            if (seen.Add(mod.Id))
                result.Add(mod);
        }
        return result;
    }

    private static Profile ResolveProfile(IReadOnlyList<Profile> profiles, string? query)
    {
        var trimmed = query?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
            throw new ArgumentException("Profile identifier cannot be empty.");

        if (Guid.TryParse(trimmed, out var id))
        {
            var byId = profiles.FirstOrDefault(p => p.Id == id);
            return byId ?? throw new ArgumentException($"Profile not found with id '{trimmed}'.");
        }

        var matches = profiles
            .Where(p => p.Name.Trim().Equals(trimmed, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (matches.Count == 1)
            return matches[0];

        if (matches.Count == 0)
            throw new ArgumentException($"Profile not found: '{trimmed}'.");

        var candidates = string.Join(", ", matches.Select(p => $"'{p.Name}' ({p.Id})"));
        throw new ArgumentException($"Ambiguous profile identifier '{trimmed}'. Candidates: {candidates}. Use the profile id to disambiguate.");
    }

    private static T DeserializeRequired<T>(JsonElement? element, string command) where T : class
    {
        if (element is null || element.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            throw new ArgumentException($"Command '{command}' requires a JSON params object.");
        return element.Value.Deserialize<T>(ControlProtocol.Json)
            ?? throw new ArgumentException($"Command '{command}' received invalid params.");
    }

    private static T DeserializeOptional<T>(JsonElement? element, Func<T> fallback) where T : class
    {
        if (element is null || element.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return fallback();
        return element.Value.Deserialize<T>(ControlProtocol.Json) ?? fallback();
    }

    private ControlResponse Ok(string id, object? data) =>
        new(id, true, Mode, data is null ? null : ToElement(data));

    private ControlResponse Fail(string id, string error, string errorKind) =>
        new(id, false, Mode, null, error, errorKind);

    private static JsonElement ToElement(object value) =>
        JsonSerializer.SerializeToElement(value, ControlProtocol.Json);

    private static string FormatModsLeftOut(ModsLeftOutException ex)
    {
        var parts = ex.Kept.Concat(ex.Mods).Concat(ex.Tools).Where(s => !string.IsNullOrWhiteSpace(s)).ToArray();
        return parts.Length > 0
            ? "Changes were applied with items left out and game launch was paused: " + string.Join(" | ", parts)
            : "Changes were applied with mods or tools left out, so game launch was paused.";
    }

    private async Task<object> FinishWithOptionalApplyAsync(
        bool shouldApply,
        Func<bool, bool, ManagerState, object> buildPayload,
        CancellationToken ct)
    {
        if (!shouldApply)
            return buildPayload(false, false, RequireState());

        try
        {
            await _manager.ApplyAsync(null, ct).ConfigureAwait(false);
            return buildPayload(true, false, RequireState());
        }
        catch (Exception ex)
        {
            JsonElement? partialData = null;
            if (_manager.State is { } current)
                partialData = ToElement(buildPayload(false, true, current));
            throw new PartialApplyFailedException(ex, partialData);
        }
    }

    private sealed class StructuredControlException(string errorKind, string message, JsonElement? details = null) : Exception(message)
    {
        public string ErrorKind { get; } = errorKind;
        public JsonElement? Details { get; } = details;
    }

    private sealed class PartialApplyFailedException(Exception inner, JsonElement? partialData) : Exception(inner.Message, inner)
    {
        public Exception Inner { get; } = inner;
        public JsonElement? PartialData { get; } = partialData;
    }
}
