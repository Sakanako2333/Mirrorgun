using RonMods.Contracts;

namespace RonMods.Manager;

public sealed partial class ModManager
{
    public Task ChooseConfigAsync(Guid modId, string choiceId, IReadOnlyCollection<string> optionIds) => Enqueue(Tr("切换配置"), op =>
    {
        var stored = FindMod(modId);
        var profile = Normalize(store.ActiveProfile, store.Mods);
        var now = stored.With(profile.Choices.GetValueOrDefault(modId));
        if (now.Voices.FirstOrDefault(v => v.Id == choiceId) is { } voices)
        {
            ChooseCharacter(op, stored, profile, now, voices, optionIds);
            return;
        }
        var choice = now.Choices.FirstOrDefault(c => c.Id == choiceId);
        var wanted = optionIds.ToHashSet();
        if (choice is null || wanted.Any(id => choice.Options.All(o => o.Id != id)))
            throw new ManagerException(Trf($"“{stored.Name}”刚刚更新过，这个选项已经不在了。什么都没有改动，请重新选一次。"));
        if (choice.Mode == SelectionMode.ExactlyOne && wanted.Count != 1) throw new ManagerException(Tr("这里只能选一个。什么都没有改动。"));
        if (wanted.SetEquals(choice.Picked)) return;

        // All answers, so that this profile keeps them whatever the others do.
        var picks = ModChoices.Picks(now, choiceId, wanted);
        var next = stored.With(picks);
        // Voices are picked first, and then the character for them.
        if (!next.InstallFiles.Any() && !next.WaitsForPlace && !VoiceGroups.Waiting(next).Any())
            throw new ManagerException(Tr("至少要留一项，不然这个 mod 里就没有要装的文件了。什么都没有改动。不想用它时，停用它就可以。"));
        if (ModChoices.Clash(next) is var (one, other))
            throw new ManagerException(Trf($"{one.LibraryPath} 和 {other.LibraryPath} 会装到游戏里的同一个位置，不能一起用。什么都没有改动，请只留一个。"));
        if (next.NeedsTrust && !now.NeedsTrust)
            throw new ManagerException(Trf($"“{stored.Name}”的这个选项带有 dll，还没有确认信任它的来源。什么都没有改动。"));
        // Nobody looks at the files that are not in use, so one that is gone comes to light here.
        if (!LibraryMissing && next.InstallFiles.FirstOrDefault(f => !File.Exists(store.GetSourcePath(next, f))) is { } gone)
            throw new ManagerException(Trf($"mod 库里少了这个配置的文件 {Path.GetFileName(gone.LibraryPath)}，可能被杀毒软件隔离了。什么都没有改动。请找到原来的压缩包，重新导入一次。"));

        SavePicks(op, profile, modId, picks);
    });

    private void SavePicks(Op op, Profile profile, Guid modId, IReadOnlyDictionary<string, IReadOnlySet<string>> picks)
    {
        op.Mutated = true;
        store.SaveProfile(profile with { Choices = new Dictionary<Guid, IReadOnlyDictionary<string, IReadOnlySet<string>>>(profile.Choices) { [modId] = picks } });
    }

    /// <param name="folder">One name, or none to leave the voices out. That is allowed for the only thing in a mod as well: so it is after an import without an answer.</param>
    private void ChooseCharacter(Op op, ModPackage stored, Profile profile, ModPackage now, VoiceGroup voices, IReadOnlyCollection<string> folder)
    {
        string? character = null;
        if (folder.Count > 0)
            character = VoiceGroups.CleanFolder(folder.First()) is { } name ? analyzer.CharacterFolder(name)
                : throw new ManagerException(Trf($"“{folder.First().Trim()}”不能用作角色文件夹的名字。请只填文件夹名，不要带路径或特殊符号。"));
        if (character == voices.Folder) return;
        var picks = ModChoices.Picks(now, voices.Id, character is null ? new HashSet<string>() : new HashSet<string> { character });
        var next = stored.With(picks);
        if (ModChoices.Clash(next) is var (one, other))
            throw new ManagerException(Trf($"{one.LibraryPath} 和 {other.LibraryPath} 会装到游戏里的同一个位置，不能一起用。什么都没有改动，请只留一个。"));
        if (!LibraryMissing && voices.Files.FirstOrDefault(p => next.InstallFiles.FirstOrDefault(f => f.LibraryPath == p) is { } file && !File.Exists(store.GetSourcePath(next, file))) is { } gone)
            throw new ManagerException(Trf($"mod 库里少了这个配置的文件 {Path.GetFileName(gone)}，可能被杀毒软件隔离了。什么都没有改动。请找到原来的压缩包，重新导入一次。"));
        SavePicks(op, profile, stored.Id, picks);
    }

    /// <summary>
    /// After an update: the active profile has what was picked in the window, which is also the answer for whoever has none. The other
    /// profiles keep theirs as far as the new version still has them.
    /// </summary>
    private void CarryChoices(Op op, ModPackage before, ModPackage after)
    {
        ModPackage AsIn(Profile profile) => before.With(profile.Choices.GetValueOrDefault(before.Id));
        IReadOnlyList<ModChoice> AnswersOf(Profile profile) => AsIn(profile).Choices;
        var voicesShown = AsIn(store.ActiveProfile).Voices;
        var active = store.ActiveProfile.Id;
        var shown = AnswersOf(store.ActiveProfile);
        var lost = new List<string>();
        foreach (var profile in store.Profiles.ToArray())
        {
            var answers = new Dictionary<string, IReadOnlySet<string>>();
            var isLost = false;
            if (profile.Id != active && before.Choices.Count + before.Voices.Count > 0)
            {
                var mine = AnswersOf(profile);
                var voices = AsIn(profile).Voices;
                var goOn = ChoiceMatch.Continued(voices, after.Voices.Select(v => (v.Id, v.SourceFolder, v.Files)));
                foreach (var (id, had) in goOn) answers[id] = had.Picked;
                var known = before.Choices.Count == 0;
                foreach (var choice in after.Choices)
                {
                    var (picked, wasThere) = ChoiceMatch.Carry(mine, choice);
                    known |= wasThere;
                    if (picked is not null) answers[choice.Id] = picked;
                    else isLost |= wasThere;
                }
                isLost |= !known || (after.Voices.Count > 0 && voices.Any(v => !goOn.Values.Contains(v)));
                // Answers that fit one by one can still clash in the new version.
                var next = after.With(answers);
                if ((!next.InstallFiles.Any() && !VoiceGroups.Waiting(next).Any()) || ModChoices.Clash(next) is not null)
                {
                    answers.Clear();
                    isLost = true;
                }
                // Whoever had the same as the active profile goes on with the same as it.
                isLost &= !(mine.Zip(shown).All(c => c.First.Picked.SetEquals(c.Second.Picked)) && voices.Zip(voicesShown).All(v => v.First.Folder == v.Second.Folder));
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
