using RonMods.Contracts;

namespace RonMods.Manager;

public sealed partial class ModManager
{
    private sealed record SessionBaseline(
        Guid ProfileId,
        IReadOnlyList<Guid> Order,
        IReadOnlySet<Guid> Enabled,
        IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, IReadOnlySet<string>>> Choices);

    private SessionBaseline? _sessionBaseline;

    private static SessionBaseline SnapshotOf(Profile profile) => new(
        profile.Id,
        [.. profile.Order],
        profile.Enabled.ToHashSet(),
        CloneChoices(profile.Choices));

    private static Dictionary<Guid, IReadOnlyDictionary<string, IReadOnlySet<string>>> CloneChoices(
        IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, IReadOnlySet<string>>> choices)
    {
        var copy = new Dictionary<Guid, IReadOnlyDictionary<string, IReadOnlySet<string>>>(choices.Count);
        foreach (var (modId, map) in choices)
        {
            var inner = new Dictionary<string, IReadOnlySet<string>>(map.Count, StringComparer.Ordinal);
            foreach (var (choiceId, picked) in map)
                inner[choiceId] = picked.ToHashSet(StringComparer.Ordinal);
            copy[modId] = inner;
        }
        return copy;
    }

    private void ClearSessionBaseline() => _sessionBaseline = null;

    private void RefreshSessionBaseline()
    {
        if (!_started) return;
        _sessionBaseline = SnapshotOf(Normalize(store.ActiveProfile, store.Mods));
    }

    private void SyncSessionBaseline(Profile active, IReadOnlyList<Profile> profiles, DeploymentPreview? preview)
    {
        if (_sessionBaseline is null
            || profiles.All(p => p.Id != _sessionBaseline.ProfileId)
            || preview is { NeedsApply: false })
        {
            _sessionBaseline = SnapshotOf(active);
        }
    }

    private bool CanDiscardPendingNow(Profile active, IReadOnlyList<Profile> profiles, IReadOnlyList<ModPackage> rawMods, bool usable, DeploymentPreview? preview)
    {
        if (!usable || preview is not { NeedsApply: true }) return false;
        if (_sessionBaseline is not { } baseline) return false;
        var target = profiles.FirstOrDefault(p => p.Id == baseline.ProfileId);
        if (target is null) return false;
        if (active.Id != baseline.ProfileId) return true;
        var restored = RestoreFromBaseline(target, baseline, rawMods);
        return !SameProfileContent(target, restored, rawMods);
    }

    public Task<DiscardPendingResult> DiscardPendingAsync() => Enqueue(Tr("取消未应用的改动"), CancellationToken.None, op =>
    {
        if (_sessionBaseline is not { } baseline)
            return Task.FromResult(new DiscardPendingResult(false, null, _state?.Preview.NeedsApply == true));

        var rawMods = store.Mods.ToArray();
        var target = store.Profiles.FirstOrDefault(p => p.Id == baseline.ProfileId);
        if (target is null)
            return Task.FromResult(new DiscardPendingResult(false, null, _state?.Preview.NeedsApply == true));

        var normalizedTarget = Normalize(target, rawMods);
        var restored = RestoreFromBaseline(normalizedTarget, baseline, rawMods);
        var switched = store.ActiveProfile.Id != target.Id;
        var profileChanged = !SameProfileContent(normalizedTarget, restored, rawMods);
        if (!switched && !profileChanged)
            return Task.FromResult(new DiscardPendingResult(false, null, _state?.Preview.NeedsApply == true));

        if (profileChanged)
        {
            op.Mutated = true;
            store.SaveProfile(restored);
        }
        if (switched)
        {
            op.Mutated = true;
            store.SetActiveProfile(target.Id);
        }
        _sorted = null;
        op.Final = StateAfter(op);
        return Task.FromResult(new DiscardPendingResult(true, switched ? target.Name : null, op.Final.Preview.NeedsApply));
    });

    private Profile RestoreFromBaseline(Profile target, SessionBaseline baseline, IReadOnlyList<ModPackage> rawMods)
    {
        var byId = rawMods.ToDictionary(m => m.Id);
        var order = new List<Guid>(rawMods.Count);
        var seen = new HashSet<Guid>();
        foreach (var id in baseline.Order)
        {
            if (byId.ContainsKey(id) && seen.Add(id)) order.Add(id);
        }
        foreach (var id in target.Order)
        {
            if (byId.ContainsKey(id) && seen.Add(id)) order.Add(id);
        }
        foreach (var mod in rawMods)
        {
            if (seen.Add(mod.Id)) order.Add(mod.Id);
        }

        var choices = new Dictionary<Guid, IReadOnlyDictionary<string, IReadOnlySet<string>>>();
        foreach (var mod in rawMods)
        {
            var currentPicks = target.Choices.GetValueOrDefault(mod.Id);
            var baselinePicks = baseline.Choices.GetValueOrDefault(mod.Id);
            var chosen = CanRestoreChoices(mod, currentPicks, baselinePicks) ? baselinePicks : currentPicks;
            if (chosen is { Count: > 0 })
            {
                var inner = new Dictionary<string, IReadOnlySet<string>>(chosen.Count, StringComparer.Ordinal);
                foreach (var (choiceId, picked) in chosen)
                    inner[choiceId] = picked.ToHashSet(StringComparer.Ordinal);
                choices[mod.Id] = inner;
            }
        }

        var enabled = new HashSet<Guid>();
        foreach (var id in baseline.Enabled)
        {
            if (!byId.TryGetValue(id, out var raw)) continue;
            var effective = raw.With(choices.GetValueOrDefault(id));
            // Never silently re-enable a mod that now requires explicit trust or settlement confirmation.
            if (!target.Enabled.Contains(id) && (effective.NeedsTrust || effective.AsksFirst)) continue;
            enabled.Add(id);
        }

        return target with { Order = order, Enabled = enabled, Choices = choices };
    }

    private bool CanRestoreChoices(ModPackage raw, IReadOnlyDictionary<string, IReadOnlySet<string>>? currentPicks, IReadOnlyDictionary<string, IReadOnlySet<string>>? baselinePicks)
    {
        if (SameChoiceMap(currentPicks, baselinePicks)) return true;

        var current = raw.With(currentPicks);
        if (baselinePicks is not null)
        {
            var choicesById = raw.Choices.ToDictionary(c => c.Id, StringComparer.Ordinal);
            var voicesById = raw.Voices.ToDictionary(v => v.Id, StringComparer.Ordinal);
            foreach (var (key, picked) in baselinePicks)
            {
                if (choicesById.TryGetValue(key, out var choice))
                {
                    if (choice.Mode == SelectionMode.ExactlyOne && picked.Count != 1) return false;
                    if (picked.Any(o => choice.Options.All(opt => opt.Id != o))) return false;
                }
                else if (voicesById.ContainsKey(key))
                {
                    if (picked.Count > 1) return false;
                }
                else
                {
                    return false;
                }
            }
        }

        var next = raw.With(baselinePicks);
        if (next.NeedsTrust && !current.NeedsTrust) return false;
        if (ModChoices.Clash(next) is not null) return false;
        if (!next.InstallFiles.Any() && !next.WaitsForPlace && !VoiceGroups.Waiting(next).Any()) return false;
        if (!LibraryMissing && next.InstallFiles.Any(f => !File.Exists(store.GetSourcePath(next, f)))) return false;
        return true;
    }

    private static bool SameProfileContent(Profile a, Profile b, IReadOnlyList<ModPackage> rawMods)
    {
        if (!a.Order.SequenceEqual(b.Order)) return false;
        if (!a.Enabled.SetEquals(b.Enabled)) return false;
        foreach (var raw in rawMods)
        {
            var mapA = a.Choices.GetValueOrDefault(raw.Id);
            var mapB = b.Choices.GetValueOrDefault(raw.Id);
            if (SameChoiceMap(mapA, mapB)) continue;
            if (!SameEffectiveChoices(raw, mapA, mapB)) return false;
        }
        return true;
    }

    private static bool SameEffectiveChoices(ModPackage raw, IReadOnlyDictionary<string, IReadOnlySet<string>>? mapA, IReadOnlyDictionary<string, IReadOnlySet<string>>? mapB)
    {
        var modA = raw.With(mapA);
        var modB = raw.With(mapB);
        if (modA.Choices.Count != modB.Choices.Count || modA.Voices.Count != modB.Voices.Count) return false;
        for (var i = 0; i < modA.Choices.Count; i++)
            if (!modA.Choices[i].Picked.SetEquals(modB.Choices[i].Picked)) return false;
        for (var i = 0; i < modA.Voices.Count; i++)
            if (!string.Equals(modA.Voices[i].Folder, modB.Voices[i].Folder, StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    private static bool SameChoiceMap(IReadOnlyDictionary<string, IReadOnlySet<string>>? a, IReadOnlyDictionary<string, IReadOnlySet<string>>? b)
    {
        var countA = a?.Count ?? 0;
        var countB = b?.Count ?? 0;
        if (countA != countB) return false;
        if (countA == 0) return true;
        foreach (var (key, setA) in a!)
        {
            if (!b!.TryGetValue(key, out var setB) || !setA.SetEquals(setB)) return false;
        }
        return true;
    }
}
