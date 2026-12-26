using System.Diagnostics;
using RonMods.Contracts;

namespace RonMods.Updates;

/// <summary>What the start of the program found out about updates.</summary>
/// <param name="Exit">Another version has been started; this process has nothing left to do.</param>
public sealed record UpdateStart(ProgramRelease? Installed, string? TakenBack, bool Exit)
{
    public static readonly UpdateStart Nothing = new(null, null, false);
}

/// <summary>
/// Puts the waiting version in the place of the running one. Windows lets a running program be renamed but not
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

    /// <summary>Called before anything else at every start.</summary>
    public UpdateStart OnStart(string[] args)
    {
        // First start of a new version: the old process is still waiting for the word.
        if (args is [HelloArgument, var hello, ..])
        {
            HelloFile = hello;
            var info = _folder.ReadReady();
            return new UpdateStart(info is not null && info.Number == _current ? info.ToRelease() : new ProgramRelease(_current.ToString(3), ""), null, false);
        }
        TidyUp();
        var memory = _folder.Memory;
        if (memory is { Failed: { } failed, FailedShown: false })
        {
            _folder.Memory = memory with { FailedShown = true };
            return new UpdateStart(null, failed, false);
        }
        return Install() ? UpdateStart.Nothing with { Exit = true } : _folder.Memory is { Failed: { } now, FailedShown: false } after ? Shown(after, now) : UpdateStart.Nothing;
    }

    private UpdateStart Shown(UpdateMemory memory, string failed)
    {
        _folder.Memory = memory with { FailedShown = true };
        return new UpdateStart(null, failed, false);
    }

    internal string? HelloFile { get; private set; }

    /// <summary>The window is open: tells the old version that it may go.</summary>
    public void SayHello()
    {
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
        if (_folder.ReadReady() is { } ready && ready.Number <= _current) _folder.ClearReady();
    }

    /// <returns>True when the new version runs and this process should end.</returns>
    public bool Install()
    {
        if (_folder.ReadReady() is not { } info || info.Number <= _current || _folder.Memory.Failed == info.Version) return false;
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
            // Nothing has changed; tried again at the next start.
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
        for (var n = 0; n < 20; n++)
        {
            try
            {
                if (File.Exists(Old)) File.Move(Old, Program, overwrite: true);
                break;
            }
            // Windows lets go of a killed program's file a moment late.
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(250); }
        }
        _folder.Memory = _folder.Memory with { Failed = info.Version, FailedShown = false };
        _folder.ClearReady();
    }

    private static void TryDelete(string file)
    {
        try { File.Delete(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* next time */ }
    }
}
