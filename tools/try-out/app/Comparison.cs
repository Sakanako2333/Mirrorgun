using System.Text;

namespace RonMods.SandboxTool;

internal enum Verdict { Fine, Note, Wrong }

/// <param name="Files">Below the sandbox; empty when their number says enough.</param>
internal sealed record Finding(Verdict Verdict, string Text, IReadOnlyList<string> Files)
{
    public string Mark => Verdict switch { Verdict.Fine => "✓", Verdict.Note => "i", _ => "✕" };
    public string FileText => string.Join('\n', Files.Select(f => f.StartsWith(Box.Game, StringComparison.Ordinal) ? f[Box.Game.Length..] : f)).Replace('/', '\\');
    public bool HasFiles => Files.Count > 0;
    public bool IsWrong => Verdict == Verdict.Wrong;
}

/// <summary>Whether the files are where they have to be after what the player did. Works on the files themselves and on the log, not on what Mirrorgun believes.</summary>
internal sealed record Comparison(IReadOnlyList<Finding> Findings)
{
    public bool IsFine => Findings.All(f => f.Verdict != Verdict.Wrong);
    public string Title => IsFine ? "表现正常" : $"有 {Findings.Count(f => f.IsWrong)} 处不正常";

    public override string ToString()
    {
        var text = new StringBuilder(Title).Append('\n');
        foreach (var f in Findings) text.Append(f.Mark).Append(' ').Append(f.Text).Append('\n').Append(f.HasFiles ? "    " + f.FileText.Replace("\n", "\n    ") + "\n" : "");
        return text.ToString();
    }

    /// <param name="held">The pak this program holds itself; it is there, but perhaps not even this program can read it.</param>
    public static Comparison Of(Box box, string? held = null)
    {
        var rows = box.Rows;
        var story = Story.Of(box);
        var library = All(box.At("ModLibrary"));
        var findings = new List<Finding>();
        List<string> saves = [], originals = [], replaced = [], taken = [], noTick = [], notStored = [], lost = [], unseen = [], cleared = [], again = [], purged = [], locked = [];
        var hasVortex = box.HasVortex;
        foreach (var row in rows)
        {
            var file = box.At(row.Path);
            var now = row.Path == held ? row.Hash : File.Exists(file) ? Box.Fingerprint(file) : null;
            if (now == row.Hash) continue;
            var kept = library.Contains(row.Hash);
            var path = row.Path.StartsWith(Box.Game, StringComparison.Ordinal) ? row.Path[Box.Game.Length..] : row.Path;
            var agreed = story.Agreed.Contains(path);
            var list = row.Kind switch
            {
                "save" => saves,
                "game" => kept && (!story.IsRestored || story.IsAppliedSince) ? replaced : originals,
                "vortex" => !hasVortex || agreed ? purged : unseen,
                "mod" when kept => taken,
                "mod" when agreed => !Story.Has(story.Ticked, path) ? noTick : Story.Has(story.Failed, path) ? notStored : lost,
                "tool" when agreed => now is null ? cleared : again,
                _ => kept ? replaced : unseen,
            };
            list.Add(row.Path);
        }
        void Say(Verdict verdict, List<string> files, string text, bool names = true) { if (files.Count > 0) findings.Add(new(verdict, text, names ? files : [])); }

        Say(Verdict.Wrong, saves, "存档、个人设置或 Vortex 的下载被改了，它们不该动：");
        if (saves.Count == 0) findings.Add(new(Verdict.Fine, "存档和个人设置都没有变。", []));
        Say(Verdict.Wrong, originals, "原版游戏的文件变了或者不见了，也没有备份或没有放回：");
        if (originals.Count == 0) findings.Add(new(Verdict.Fine, replaced.Count == 0 ? "原版游戏的文件都没有变。" : "原版游戏的文件没有丢。", []));
        Say(Verdict.Note, replaced, "被 Mod 替换了，原来的在 Mod 库里有备份：");
        Say(Verdict.Wrong, lost, "你勾选了要接管，但没有存进 Mod 库就从游戏里删掉了：");
        Say(Verdict.Wrong, unseen, "没有让你确认，就从游戏里不见了或者变了：");
        Say(Verdict.Fine, taken, $"接管的 Mod 已经离开原来的位置，{taken.Count} 个文件在 Mod 库里都有完整的一份。", names: false);
        Say(Verdict.Note, noTick, "你没有勾选、后来确认删掉的。按规则就是会删：");
        Say(Verdict.Note, notStored, "你勾选了，但 Mirrorgun 说过没能存进去，之后你选了不要它：");
        Say(Verdict.Fine, cleared, $"工具、语音这些不属于原版的 {cleared.Count} 个文件，在你确认后删掉了。", names: false);
        Say(Verdict.Fine, again, $"有 {again.Count} 个文件在还原时删掉，之后又装了新的，例如重新下载的 UE4SS。", names: false);
        Say(Verdict.Fine, purged, $"Vortex 部署的 {purged.Count} 个文件已经清除。", names: false);

        if (story.IsRestored && !story.IsAppliedSince)
        {
            var own = rows.Where(r => r.Kind == "game").Select(r => r.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var more = Directory.EnumerateFiles(box.GameRoot, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(box.Root, f).Replace('\\', '/')).Where(f => !own.Contains(f)).Order(StringComparer.Ordinal).ToList();
            locked = [.. more.Where(f => f == held)];
            more = [.. more.Except(locked)];
            Say(Verdict.Note, locked, "还被占用着，所以没有删掉。Mirrorgun 应该说明了这一点；松开后再还原一次：");
            Say(Verdict.Wrong, more, "已经还原过，但这些不属于原版的还在游戏里：");
            if (more.Count + locked.Count == 0) findings.Add(new(Verdict.Fine, "已经还原：游戏里只剩原版的文件。", []));
        }
        else if (!story.IsRestored) findings.Add(new(Verdict.Note, "还没有还原成原版。", []));
        return new([.. findings.OrderByDescending(f => f.Verdict == Verdict.Wrong)]);
    }

    /// <summary>What is only on its way into the library (staging) is not in it yet. An open Mirrorgun keeps its locks to itself.</summary>
    private static HashSet<string> All(string library)
    {
        if (!Directory.Exists(library)) return [];
        var staging = Path.Combine(library, "staging") + Path.DirectorySeparatorChar;
        return [.. Directory.EnumerateFiles(library, "*", SearchOption.AllDirectories)
            .Where(f => !f.StartsWith(staging, StringComparison.OrdinalIgnoreCase) && !f.EndsWith(".lock", StringComparison.OrdinalIgnoreCase)).Select(Box.Fingerprint)];
    }
}
