using System.Text;
using RonMods.Contracts;

namespace RonMods.Deployment;

internal sealed partial class DeploymentEngine
{
    private string ReShadeSettingsPath => Path.GetFullPath(_game.Resolve(InstallTarget.Create(TargetRoot.Game, ReShadePaths.Settings)));

    /// <summary>May wait for another window as long as every other run does, so not for the thread of the window.</summary>
    public string? ChooseReShadePreset(string preset)
    {
        try
        {
            return Locked(() => ChoosePreset(preset));
        }
        catch (Exception e) when (e is DeploymentException or IOException or UnauthorizedAccessException)
        {
            return NotChosen(preset, Messages.Describe(e, ReShadeSettingsPath));
        }
    }

    /// <summary>No lock: the window asks for it with every refresh, and nothing is written.</summary>
    public bool WouldChooseReShadePreset(string preset)
    {
        try
        {
            // Settings nobody may write to would otherwise wait for an apply for ever.
            return FindChoice(preset, fresh: false) is { Change: { } change } && !_fs.MayBeInUse(change.Dll) && !_fs.MayBeInUse(change.Path);
        }
        catch (Exception e) when (e is DeploymentException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string NotChosen(string preset, string why) =>
        Trf($"没能让 ReShade 自动选用预设 {preset}：{why}。mod 的文件都已经装好，进游戏按 Home 可以自己选这个预设。");

    private sealed record SettingsChange(string Path, string Dll, byte[] Old, byte[] New);

    /// <summary>What there is to write, or why it cannot be written. Neither when nothing has to change.</summary>
    private (SettingsChange? Change, string? Problem) FindChoice(string preset, bool fresh)
    {
        if (!SafePath.TryNormalize($"{ReShadePaths.Presets}/{preset}", out var relative, out _)) return default;
        var target = InstallTarget.Create(TargetRoot.Game, relative);
        if (!ReShadePaths.FitsMod(FileKind.ReShadePreset, target)) return default;
        // ReShade would make an empty preset of that name.
        if (_fs.Stat(_game.Resolve(target)) is not { IsDirectory: false }) return default;

        var records = ReadRecords(fresh);
        var ours = records.Manifest.Entries.Where(e => e.Kind == FileKind.ReShadeCore).ToDictionary(e => InstallTarget.Create(e.Root, e.RelativePath));
        var (settings, dll) = (InstallTarget.Create(TargetRoot.Game, ReShadePaths.Settings), InstallTarget.Create(TargetRoot.Game, ReShadePaths.Dll));
        // Beside a ReShade that somebody else put in, these are that one's settings.
        if (!ours.ContainsKey(settings) || !ours.TryGetValue(dll, out var entry) || IsReplaced(records, entry, dll)) return default;
        // An interrupted run that is still to be undone may have put the settings there, and would not know them again.
        var (journal, status) = StateFiles.LoadJournal(_fs, JournalPath);
        if (status != LoadStatus.Missing && (journal is null || CommitOf(journal.TxId).State != Commit.Yes)) return (null, Tr("上次的操作中途中断了，还没有处理完"));

        var path = ReShadeSettingsPath;
        if (NewPlanner(records.Manifest, records.Status, "preview", CancellationToken.None).PathProblem(settings, path) is { } problem) return (null, Trf($"不能写入 {path}，{problem}"));
        if (_fs.ReadAll(path) is not { } old) return default;
        if (old.Contains((byte)0)) return (null, Trf($"{path} 不是普通的文字文件"));

        // ReShade reads and writes UTF-8. What an old editor saved differently must survive all the same; then one character
        // stands for one byte.
        var encoding = IsUtf8(old) ? new UTF8Encoding(false) : Encoding.Latin1;
        string FromUtf8(string text) => encoding.GetString(Encoding.UTF8.GetBytes(text));
        string ToUtf8(string text) => Encoding.UTF8.GetString(encoding.GetBytes(text));
        return ReShadeSettings.WithPreset(encoding.GetString(old), FromUtf8(preset), current => IsThere(ToUtf8(current))) is { } text
            ? (new SettingsChange(path, _game.Resolve(dll), old, encoding.GetBytes(text)), null) : default;
    }

    /// <summary>
    /// One file is replaced in one step, so there is nothing to undo and no journal: stopped before that step, the old settings
    /// are untouched, and only the half-written new ones are left (<see cref="DropUnfinishedSettings"/>).
    /// </summary>
    private string? ChoosePreset(string preset)
    {
        var (change, problem) = FindChoice(preset, fresh: true);
        if (problem is not null) return NotChosen(preset, problem);
        if (change is null) return null;
        // It has read the settings and writes them again when it ends.
        if (_fs.MayBeInUse(change.Dll))
            return Trf($"看起来游戏正在运行（{change.Dll} 正在使用，或者不允许写入），所以 ReShade 没有自动换成预设 {preset}。可以在游戏里按 Home 自己选，或者退出后再从管理器启动游戏。");

        var fresh = change.Path + StateFiles.Temp;
        try
        {
            if (_fs.Stat(fresh) is not null) _fs.Delete(fresh);
            _fs.Write(fresh, change.New);
            if (_fs.ReadAll(change.Path) is not { } now || !now.AsSpan().SequenceEqual(change.Old)) return NotChosen(preset, Trf($"{change.Path} 刚刚被别的程序改动了"));
            _fs.RenameOver(fresh, change.Path);
            return null;
        }
        finally
        {
            DropUnfinishedSettings();
        }
    }

    /// <summary>The file a PresetPath stands for. ReShade starts relative ones at its dll.</summary>
    private bool IsThere(string presetPath)
    {
        try
        {
            var folder = _game.Resolve(InstallTarget.Create(TargetRoot.Game, GameFolders.Binaries));
            var path = Path.GetFullPath(Path.Combine(folder, presetPath.Replace(",,", ",").Replace('\\', Path.DirectorySeparatorChar)));
            return _fs.Stat(path) is { IsDirectory: false };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return true; // cannot be looked at now, so nothing says that the player's choice is gone
        }
    }

    private static bool IsUtf8(byte[] data)
    {
        try
        {
            _ = new UTF8Encoding(false, throwOnInvalidBytes: true).GetCharCount(data);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    /// <summary>What a stop inside <see cref="ChoosePreset"/> left. The name is one only we use; the next run tries again when it cannot be deleted now.</summary>
    private void DropUnfinishedSettings()
    {
        var fresh = ReShadeSettingsPath + StateFiles.Temp;
        try
        {
            if (_fs.Stat(fresh) is { IsDirectory: false }) _fs.Delete(fresh);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}
