using RonMods.Contracts;

namespace RonMods.Manager;

public sealed partial class ModManager
{
    public Task ChooseConfigAsync(Guid modId, string choiceId, IReadOnlyCollection<string> optionIds) => Enqueue(Tr("切换配置"), op =>
    {
        var stored = FindMod(modId);
        var profile = Normalize(store.ActiveProfile, store.Mods);
        var now = stored.With(profile.Choices.GetValueOrDefault(modId));
        var choice = now.Choices.FirstOrDefault(c => c.Id == choiceId);
        var wanted = optionIds.ToHashSet();
        if (choice is null || wanted.Any(id => choice.Options.All(o => o.Id != id)))
            throw new ManagerException(Trf($"“{stored.Name}”刚刚更新过，这个选项已经不在了。什么都没有改动，请重新选一次。"));
        if (choice.Mode == SelectionMode.ExactlyOne && wanted.Count != 1) throw new ManagerException(Tr("这里只能选一个。什么都没有改动。"));
        if (wanted.SetEquals(choice.Picked)) return;

        // All answers, so that this profile keeps them whatever the others do.
        var picks = now.Choices.ToDictionary(c => c.Id, c => c.Id == choiceId ? wanted : c.Picked);
        var next = stored.With(picks);
        if (!next.InstallFiles.Any())
            throw new ManagerException(Tr("至少要留一项，不然这个 mod 里就没有要装的文件了。什么都没有改动。不想用它时，停用它就可以。"));
        if (ModChoices.Clash(next) is var (one, other))
            throw new ManagerException(Trf($"{one.LibraryPath} 和 {other.LibraryPath} 会装到游戏里的同一个位置，不能一起用。什么都没有改动，请只留一个。"));
        // Nobody looks at the files that are not in use, so one that is gone comes to light here.
        if (!LibraryMissing && next.InstallFiles.FirstOrDefault(f => !File.Exists(store.GetSourcePath(next, f))) is { } gone)
            throw new ManagerException(Trf($"mod 库里少了这个配置的文件 {Path.GetFileName(gone.LibraryPath)}，可能被杀毒软件隔离了。什么都没有改动。请找到原来的压缩包，重新导入一次。"));

        op.Mutated = true;
        store.SaveProfile(profile with { Choices = new Dictionary<Guid, IReadOnlyDictionary<string, IReadOnlySet<string>>>(profile.Choices) { [modId] = picks } });
    });

    /// <summary>
    /// After an update: the active profile has what was picked in the window, which is also the answer for whoever has none. The other
    /// profiles keep theirs as far as the new version still has them.
    /// </summary>
    private void CarryChoices(Op op, ModPackage before, ModPackage after)
    {
        IReadOnlyList<ModChoice> AnswersOf(Profile profile) => before.With(profile.Choices.GetValueOrDefault(before.Id)).Choices;
        var active = store.ActiveProfile.Id;
        var shown = AnswersOf(store.ActiveProfile);
        var lost = new List<string>();
        foreach (var profile in store.Profiles.ToArray())
        {
            var answers = new Dictionary<string, IReadOnlySet<string>>();
            var isLost = false;
            if (profile.Id != active && before.Choices.Count > 0)
            {
                var mine = AnswersOf(profile);
                var known = false;
                foreach (var choice in after.Choices)
                {
                    var (picked, wasThere) = ChoiceMatch.Carry(mine, choice);
                    known |= wasThere;
                    if (picked is not null) answers[choice.Id] = picked;
                    else isLost |= wasThere;
                }
                isLost |= !known;
                // Answers that fit one by one can still clash in the new version.
                var next = after.With(answers);
                if (!next.InstallFiles.Any() || ModChoices.Clash(next) is not null)
                {
                    answers.Clear();
                    isLost = true;
                }
                // Whoever had the same as the active profile goes on with the same as it.
                isLost &= !mine.Zip(shown).All(c => c.First.Picked.SetEquals(c.Second.Picked));
            }
            if (isLost) lost.Add(profile.Name);
            if (answers.Count == 0 && !profile.Choices.ContainsKey(before.Id)) continue;
            var choices = new Dictionary<Guid, IReadOnlyDictionary<string, IReadOnlySet<string>>>(profile.Choices);
            if (answers.Count == 0) choices.Remove(before.Id);
            else choices[before.Id] = answers;
            try { store.SaveProfile(profile with { Choices = choices }); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The mod itself is updated. Old answers fit nothing any more, so the one from the window counts.
                if (answers.Count > 0 && !isLost) lost.Add(profile.Name);
            }
        }
        if (lost.Count > 0)
            op.Notices.Add(Trf($"“{after.Name}”更新后，这些方案里原来选的配置对不上了，改成了这次导入时选的：{string.Join(Tr("、"), lost.Select(n => $"“{n}”"))}。切换到那个方案后，可以在 mod 的详情里重新选。"));
    }
}
