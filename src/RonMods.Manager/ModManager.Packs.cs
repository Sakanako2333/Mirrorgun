using RonMods.Contracts;

namespace RonMods.Manager;

public sealed partial class ModManager
{
    public bool IsPack(string path)
    {
        try
        {
            return !string.IsNullOrWhiteSpace(path) && packs.IsPack(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Asked for every dropped path. Opening the file afterwards reports what is wrong with it.
            return false;
        }
    }

    public Task<PackPreview> ReadPackAsync(string path, CancellationToken ct) => Enqueue(Tr("读取分组文件"), ct, async _ =>
    {
        RequireLibrary();
        var contents = await packs.ReadAsync(path, ct).ConfigureAwait(false);
        var library = Library();
        var enabled = store.ActiveProfile.Enabled;
        var rows = new List<PackModPreview>();
        for (var i = 0; i < contents.Mods.Count; i++)
        {
            var mod = contents.Mods[i];
            var candidates = SameSizes(mod, library);
            ModPackage? same = null;
            if (candidates.Count > 0)
            {
                // The contract gives no hashes for a pack, so the few mods that may match are unpacked and compared.
                var staging = store.CreateStagingFolder();
                try
                {
                    await packs.ExtractModAsync(path, i, staging, null, ct).ConfigureAwait(false);
                    same = await FindSame(mod, staging, candidates, ct).ConfigureAwait(false);
                }
                finally
                {
                    DeleteLeftovers(staging);
                }
            }
            var other = same is null ? OtherVersion(mod, library) : null;
            rows.Add(new PackModPreview(mod,
                same is not null ? PackModStatus.AlreadyInLibrary : other is not null ? PackModStatus.OtherVersionInLibrary : PackModStatus.New,
                (same ?? other)?.Name) { NeedsTrust = mod.HasCode && (same is null || !enabled.Contains(same.Id)) });
        }
        return new PackPreview(path, contents, rows);
    }, publish: false);

    public Task<PackImportResult> ImportPackAsync(PackPreview pack, string groupName, bool enable, bool trustCode, IProgress<OperationProgress>? progress, CancellationToken ct) =>
        Enqueue(Tr("导入分组"), ct, async op =>
        {
            // Control characters can come from a pack made by hand; the group store would refuse them after all the copying.
            var wanted = new string((groupName ?? string.Empty).Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
            if (wanted.Length == 0) throw new ManagerException(Tr("分组名称不能为空，没有导入任何内容。"));
            RequireLibrary();
            RequireGroups();
            var contents = await packs.ReadAsync(pack.FilePath, ct).ConfigureAwait(false);
            if (!SameList(contents, pack.Contents))
                throw new ManagerException(Tr("这个分组文件在打开之后被改动过，没有导入任何内容。请重新打开它再试。"));

            var before = Library();
            var added = new List<ModPackage>();
            var members = new List<ModPackage>();
            var reused = new HashSet<Guid>();
            var reusedCount = 0;
            // By place in the pack: what each of its mods is here, new or not.
            var here = new List<Guid>();
            ModGroup? created = null;
            try
            {
                long done = 0;
                for (var i = 0; i < contents.Mods.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var mod = contents.Mods[i];
                    var staging = store.CreateStagingFolder();
                    var handedOver = false;
                    try
                    {
                        await packs.ExtractModAsync(pack.FilePath, i, staging, progress is null ? null : new Shifted(progress, done, contents.TotalSize), ct).ConfigureAwait(false);
                        // Decided again, because the library may have changed since the preview.
                        if (await FindSame(mod, staging, SameSizes(mod, before), ct).ConfigureAwait(false) is { } same)
                        {
                            reusedCount++;
                            if (reused.Add(same.Id)) members.Add(same);
                            here.Add(same.Id);
                        }
                        else
                        {
                            CheckExtracted(staging, mod.Files);
                            ct.ThrowIfCancellationRequested();
                            op.Mutated = true;
                            ModFile[] all = [.. mod.Files.Any(f => f.AskedPlace is not null) ? new ModPackage(Guid.Empty, mod.Name, string.Empty, null, mod.Source, default, mod.Files, null).WithDlls(false).Files : mod.Files, .. mod.Refused, .. mod.Settings.Select(s => Ue4ssSettings.AsModFile(s.Path, s.Content.Length, s.Layout))];
                            // The character comes with the pack; here it can be another one all the same.
                            var voices = FindVoices(new ModPackage(Guid.Empty, mod.Name, string.Empty, mod.Version, mod.Source, default, all, null), f => f.InLibrary);
                            var package = store.AddMod(staging, mod.Name, mod.Version, mod.Source with { Untrusted = !trustCode && mod.Files.Any(f => f.Kind == FileKind.GameDll) }, all, enable: false, voices: voices);
                            handedOver = true;
                            added.Add(package);
                            members.Add(package);
                            here.Add(package.Id);
                            if (!string.IsNullOrWhiteSpace(mod.Notes))
                            {
                                store.UpdateMod(package with { Notes = mod.Notes });
                                // As the store has it now; undoing needs exactly that.
                                added[^1] = store.Mods.First(m => m.Id == package.Id);
                            }
                        }
                    }
                    finally
                    {
                        if (!handedOver) DeleteLeftovers(staging);
                    }
                    done += mod.Files.Sum(f => f.Size);
                }
                ct.ThrowIfCancellationRequested();
                // Only now, because the mod can come after its patch. What was here before keeps what it was.
                for (var i = 0; i < here.Count; i++)
                    if ((contents.Mods[i].PatchOf is not null || contents.Mods[i].AlsoPatchOf.Count > 0) && added.FindIndex(m => m.Id == here[i]) is >= 0 and var at)
                    {
                        var now = store.Mods.First(m => m.Id == here[i]);
                        store.UpdateMod(now with { Source = now.Source with 
                        {
                            PatchOf = contents.Mods[i].PatchOf is { } original && here[original] != here[i] ? here[original] : null,
                            AlsoPatchOf = [.. contents.Mods[i].AlsoPatchOf.Select(m => here[m]).Where(id => id != here[i]).Distinct()],
                            PatchOfOnly = contents.Mods[i].PatchOfOnly,
                        } });
                        added[at] = store.Mods.First(m => m.Id == here[i]);
                    }

                var warnings = new List<string>();
                var taken = groups.Groups.SelectMany(g => g.ModIds.Select(id => (id, Group: g))).ToDictionary(x => x.id, x => x.Group);
                var free = members.Where(m => !taken.ContainsKey(m.Id)).Select(m => m.Id).ToArray();
                var homes = members.Where(m => taken.ContainsKey(m.Id)).Select(m => taken[m.Id]).DistinctBy(g => g.Id).ToArray();
                ModGroup result;
                if (free.Length == 0 && homes.Length == 1)
                {
                    result = homes[0];
                    warnings.Add(Trf($"这些 Mod 都已经在分组“{result.Name}”里，所以没有新建分组。"));
                }
                else
                {
                    foreach (var mod in members.Where(m => taken.ContainsKey(m.Id)))
                        warnings.Add(Trf($"“{mod.Name}”已经在分组“{taken[mod.Id].Name}”里，仍然留在那里，没有放进新的分组。"));
                    result = created = groups.Create(FreeGroupName(wanted), free);
                    if (result.Name != wanted) warnings.Add(Trf($"已经有一个叫“{wanted}”的分组，新的分组命名为“{result.Name}”。"));
                }

                if (members.Where(m => m.AsksFirst).Select(m => $"“{m.Name}”").ToArray() is { Length: > 0 } asking)
                    warnings.Add(Trf($"{string.Join(Tr("、"), asking)}还没有启用：里面有要先问你的文件，启用时会问。"));

                var profile = Normalize(store.ActiveProfile, store.Mods);
                var ids = members.Select(m => m.Id).ToArray();
                if (!profile.Order.Where(ids.Contains).SequenceEqual(ids))
                    warnings.Add(Tr("库里原有的 Mod 保持原来的加载顺序，所以这一组的顺序和分享者的不完全一样。如果有冲突，可以在列表里调整顺序。"));
                // The last write, so that a failure never leaves mods switched on that were off before.
                // Code from somebody else runs only when the user said so. Being in the library does not say so: it may be
                // there from an import without trust. What is on already stays on.
                var on = members.Where(m => (trustCode || !m.HasCode) && !m.AsksFirst).Select(m => m.Id).ToArray();
                if (enable && !profile.Enabled.IsSupersetOf(on))
                {
                    op.Mutated = true;
                    if (trustCode) Trust(reused);
                    store.SaveProfile(profile with { Enabled = profile.Enabled.Union(on).ToHashSet() });
                }
                return new PackImportResult(result, added.Count, reusedCount, warnings);
            }
            catch (Exception ex)
            {
                UndoPackImport(op, ex, added, created);
                throw;
            }
        });

    private void UndoPackImport(Op op, Exception cause, List<ModPackage> added, ModGroup? created)
    {
        // After "another window changed the files" the stores refuse every write until they have been read again.
        if (cause is IOException && !Reload(op.Notices)) return;
        if (created is not null)
        {
            try
            {
                if (groups.Groups.Any(g => g.Id == created.Id)) groups.Delete(created.Id);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                op.Notices.Add(Trf($"导入没有完成，但新建的分组“{created.Name}”没能自动删除，请手动删除它：{ex.Message}"));
            }
        }
        var left = new List<string>();
        var updated = new List<string>();
        foreach (var mod in Enumerable.Reverse(added))
        {
            if (store.Mods.All(m => m.Id != mod.Id)) continue;
            try
            {
                if (!store.RemoveModIfUnchanged(mod) && store.Mods.Any(m => m.Id == mod.Id)) updated.Add($"“{mod.Name}”");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                left.Add($"“{mod.Name}”");
            }
        }
        if (updated.Count > 0) op.Notices.Add(Trf($"导入没有完成。这些 Mod 刚加入库就在另一个窗口里被改过，所以留在库里没有删除：{string.Join(Tr("、"), updated)}。不需要的话可以手动删除。"));
        if (left.Count > 0) op.Notices.Add(Trf($"导入没有完成，但这些已经加入库的 Mod 没能自动删除：{string.Join(Tr("、"), left)}。它们没有启用，可以手动删除。"));
    }

    /// <summary>"Name (2)" and so on. Never longer than a name that was fine before, because the store limits the length.</summary>
    private string FreeGroupName(string wanted)
    {
        var used = groups.Groups.Select(g => g.Name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var name = wanted;
        for (var i = 2; used.Contains(name); i++)
        {
            var suffix = $" ({i})";
            var room = Math.Max(wanted.Length, 50) - suffix.Length;
            var stem = wanted.Length <= room ? wanted : wanted[..(char.IsHighSurrogate(wanted[room - 1]) ? room - 1 : room)].TrimEnd();
            name = stem + suffix;
        }
        return name;
    }

    // ---- comparing with the library ----

    private static IEnumerable<ModFile> Installable(IEnumerable<ModFile> files) => files.Where(f => f.Selected && f.Target is not null && f.Kind.CanDeploy());

    /// <summary>Null when two files want the same target; such a mod is never taken for another one.</summary>
    private static Dictionary<InstallTarget, ModFile>? ByTarget(IEnumerable<ModFile> files)
    {
        var map = new Dictionary<InstallTarget, ModFile>();
        foreach (var file in Installable(files))
            if (!map.TryAdd(file.Target!, file)) return null;
        return map.Count == 0 ? null : map;
    }

    /// <summary>A pack has a dll without a place at the place the player will be asked about.</summary>
    private static IReadOnlyList<ModFile> AsInPack(ModPackage mod) => mod.WaitsForPlace ? mod.WithDlls(true).Files : mod.Files;

    private static List<ModPackage> SameSizes(PackMod mod, IReadOnlyList<ModPackage> library)
    {
        if (ByTarget(mod.Files) is not { } wanted) return [];
        // Without its scripts it only looks like a pack mod that never had any.
        return library.Where(m => m.Ue4ss is not { NeedsReimport: true } && ByTarget(AsInPack(m)) is { } have && have.Count == wanted.Count
            && wanted.All(w => have.TryGetValue(w.Key, out var file) && file.Size == w.Value.Size)).ToList();
    }

    private async Task<ModPackage?> FindSame(PackMod mod, string extracted, List<ModPackage> candidates, CancellationToken ct)
    {
        if (candidates.Count == 0) return null;
        var wanted = ByTarget(mod.Files)!;
        var hashes = new Dictionary<InstallTarget, string?>();
        foreach (var candidate in candidates)
        {
            var have = ByTarget(AsInPack(candidate))!;
            var same = true;
            foreach (var (target, file) in wanted)
            {
                if (!hashes.TryGetValue(target, out var hash))
                    hashes[target] = hash = await HashFile(Path.Combine(extracted, file.LibraryPath.Replace('/', Path.DirectorySeparatorChar)), ct).ConfigureAwait(false);
                same = hash is not null && hash == await HashFile(store.GetSourcePath(candidate, have[target]), ct).ConfigureAwait(false);
                if (!same) break;
            }
            if (same && HasSettings(candidate, mod.Settings)) return candidate;
        }
        return null;
    }

    /// <summary>A copy without the settings would run in another way than the friend's. A pack that says nothing about settings may be from an older program.</summary>
    private bool HasSettings(ModPackage mod, IReadOnlyList<PackSettings> wanted) => wanted.All(s => mod.Files.Any(f =>
        f.SettingsFor == s.Layout && f.Size == s.Content.Length && store.GetSourcePath(mod, f) is var path && File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(s.Content)));

    private static ModPackage? OtherVersion(PackMod mod, IReadOnlyList<ModPackage> library)
    {
        bool SameName(ModPackage m) => string.Equals(m.Name.Trim(), mod.Name.Trim(), StringComparison.OrdinalIgnoreCase);
        return library.Where(m => SameName(m) || (mod.Source.NexusModId is { } id && m.Source.NexusModId == id))
            .OrderByDescending(SameName).ThenByDescending(m => m.ImportedAt).FirstOrDefault();
    }

    private static bool SameList(PackContents a, PackContents b) =>
        a.Mods.Count == b.Mods.Count && a.Mods.Zip(b.Mods).All(p => p.First.Name == p.Second.Name && p.First.Files.SequenceEqual(p.Second.Files) && p.First.Hashes.SequenceEqual(p.Second.Hashes, StringComparer.OrdinalIgnoreCase) && p.First.Refused.SequenceEqual(p.Second.Refused) && p.First.Settings.SequenceEqual(p.Second.Settings));

    /// <summary>Each mod is unpacked with its own counter; the user sees one for the whole pack.</summary>
    private sealed class Shifted(IProgress<OperationProgress> inner, long before, long total) : IProgress<OperationProgress>
    {
        public void Report(OperationProgress value) => inner.Report(new OperationProgress(value.Message, before + value.Done, total));
    }
}
