using System.Diagnostics;
using RonMods.Contracts;

namespace RonMods.Updates;

/// <summary>What the start of the program found out about updates.</summary>
public sealed record UpdateStart(ProgramRelease? Installed, string? TakenBack)
{
    public static readonly UpdateStart Nothing = new(null, null);
}

/// <summary>
/// Puts the waiting version in the place of the running one, when the player asked for it. Windows lets a running program be renamed but not
/// overwritten: Mirrorgun.exe becomes Mirrorgun.old.exe, the new one takes its name and is started. When it does not
/// say within half a minute that its window is open, everything is put back and the old one goes on.
/// The process that installs is always the old version, so a broken new one cannot get in the way of its own removal.
/// </summary>
public sealed class ProgramSwap
{
    /// <summary>Followed by the file the new version creates once its window is open.</summary>
    public const string HelloArgument = "--updated";
    private const string OldName = "Mirrorgun.old.exe", NewName = "Mirrorgun.new.exe";

    private readonly UpdateFolder _folder;
    private readonly string _root, _programFolder;
    private readonly Version _current;
    private readonly Func<string, string, Process?> _start;
    private readonly TimeSpan _patience;

    public ProgramSwap(string dataRoot, string programFolder)
        : this(dataRoot, programFolder, ReleaseInfo.PublicKey, ProgramUpdates.OwnVersion, Start, TimeSpan.FromSeconds(30)) { }

    internal ProgramSwap(string dataRoot, string programFolder, string publicKey, Version current, Func<string, string, Process?> start, TimeSpan patience)
    {
        _root = Path.Combine(dataRoot, "update");
        _folder = new UpdateFolder(_root, publicKey);
        (_programFolder, _current, _start, _patience) = (programFolder, current, start, patience);
    }

    private string Program => Path.Combine(_programFolder, UpdateFolder.ProgramName);
    private string Old => Path.Combine(_programFolder, OldName);
    private string New => Path.Combine(_programFolder, NewName);

    private static Process? Start(string program, string hello)
    {
        var info = new ProcessStartInfo(program) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(program)! };
        info.ArgumentList.Add(HelloArgument);
        info.ArgumentList.Add(hello);
        return Process.Start(info);
    }

    /// <summary>Called before anything else at every start. A version that waits goes on waiting until the player says so.</summary>
    public UpdateStart OnStart(string[] args)
    {
        // First start of a new version: the old process is still waiting for the word.
        if (args is [HelloArgument, var hello, ..])
        {
            HelloFile = hello;
            var info = _folder.ReadReady() is { } mine && mine.Number == _current ? mine : _folder.ReadOldReady();
            return new UpdateStart(info is not null && info.Number == _current ? info.ToRelease() : new ProgramRelease(_current.ToString(3), ""), null);
        }
        if (_folder.Memory is { RollBack: true, Failed: var version })
        {
            // The new version did open after all, or the player starts the old one that was left beside it.
            if (version == _current.ToString(3)) { _provesItself = true; return UpdateStart.Nothing; }
            if (!PutBack(1)) return new UpdateStart(null, version);
            _folder.Memory = _folder.Memory with { RollBack = false };
        }
        TidyUp();
        if (_folder.Memory is not { Failed: { } failed, FailedShown: false } memory) return UpdateStart.Nothing;
        _folder.Memory = memory with { FailedShown = true };
        return new UpdateStart(null, failed);
    }

    internal string? HelloFile { get; private set; }

    private bool _provesItself;

    /// <summary>The window is open: tells the old version that it may go.</summary>
    public void SayHello()
    {
        if (_provesItself)
        {
            _provesItself = false;
            _folder.Memory = _folder.Memory with { RollBack = false, Failed = null };
        }
        if (HelloFile is not { } file) return;
        HelloFile = null;
        try { File.WriteAllText(file, _current.ToString(3)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* the old one takes over again */ }
    }

    private void TidyUp()
    {
        TryDelete(New);
        if (File.Exists(Program)) TryDelete(Old);
        else if (File.Exists(Old))
        {
            // The power went out between the two renames, and the player started the old one by hand.
            try { File.Copy(Old, Program); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* next time */ }
        }
        // One that did not start is still there when it could not be deleted then, or the program ended before that.
        if (_folder.ReadReady() is { } ready && (ready.Number <= _current || ready.Version == _folder.Memory.Failed)) _folder.ClearReady();
        if (_folder.ReadOldReady() is { } old && old.Number <= _current) _folder.ClearOldReady();
        _folder.ClearAbandoned();
    }

    /// <summary>What to start when <see cref="Install"/> did not work out: normally the old program under its own name again.</summary>
    public string Usable => _folder.Memory.RollBack && File.Exists(Old) ? Old : Program;

    /// <param name="version">The one the player agreed to; another window may have fetched a different one since.</param>
    /// <returns>True when the new version runs and this process should end.</returns>
    public bool Install(string? version = null)
    {
        if (_folder.ReadReady() is not { } info || info.Number <= _current || (version is not null && info.Version != version) || _folder.Memory.Failed == info.Version) return false;
        var hello = Path.Combine(_root, $"hello-{Guid.NewGuid():N}");
        try
        {
            File.Copy(_folder.ReadyProgram, New, overwrite: true);
            // What will run is what was checked, not what was lying there before the copy.
            if (!UpdateFolder.IsProgram(New, info)) { TryDelete(New); return false; }
            TryDelete(Old);
            File.Move(Program, Old);
            try { File.Move(New, Program); }
            catch { File.Move(Old, Program); throw; }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Nothing has changed; the version goes on waiting.
            TryDelete(New);
            return false;
        }

        Process? started = null;
        try
        {
            started = _start(Program, hello);
            var waited = Stopwatch.StartNew();
            while (started is not null && waited.Elapsed < _patience)
            {
                if (File.Exists(hello)) return true;
                if (started.HasExited) break;
                Thread.Sleep(100);
            }
            if (File.Exists(hello)) return true;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { /* it cannot be started */ }
        finally { TryDelete(hello); }

        TakeBack(started, info);
        return false;
    }

    private void TakeBack(Process? started, ReleaseInfo info)
    {
        try
        {
            if (started is { HasExited: false }) { started.Kill(entireProcessTree: true); started.WaitForExit(5000); }
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { /* gone already */ }
        // Fifteen seconds. When something still holds the file then, the next start goes on with it; the old program is kept until that.
        var back = PutBack(60);
        _folder.Memory = _folder.Memory with { Failed = info.Version, FailedShown = false, RollBack = !back };
        _folder.ClearReady();
    }

    private bool PutBack(int tries)
    {
        for (var n = 0; n < tries; n++)
        {
            try
            {
                if (File.Exists(Old)) File.Move(Old, Program, overwrite: true);
                return true;
            }
            // Windows lets go of a killed program's file a moment late, and virus scanners like to look at new ones.
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { if (n + 1 < tries) Thread.Sleep(_patience > TimeSpan.FromSeconds(5) ? 250 : 5); }
        }
        return false;
    }

    private static void TryDelete(string file)
    {
        try { File.Delete(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* next time */ }
    }
}
