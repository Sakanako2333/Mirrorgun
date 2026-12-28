using System.ComponentModel;
using System.Diagnostics;
using System.Security;
using System.Text.Json;
using RonMods.Contracts;

namespace RonMods.Nexus;

/// <summary>
/// Registers this program for nxm links, and remembers who had them before: that program gets the links of all other games,
/// and everything back when the player turns this off. Vortex deletes its own entry when its option is turned off, but only its
/// own, so this has to be turned on before that.
/// </summary>
public sealed class NexusLinks : INexusLinks
{
    public const string Argument = "--nxm";
    private const int MaxLength = 8192;

    /// <param name="Command">What we registered.</param>
    /// <param name="Previous">The player's own choice before that.</param>
    private sealed record Memory(string Command, string? Previous);

    private readonly string _file, _program;
    private readonly IProtocolKeys _keys;
    private readonly Func<string, IReadOnlyList<string>, bool> _start;
    private readonly Func<string, bool> _exists;

    /// <param name="program">This program; it has to stay where it is.</param>
    public NexusLinks(string dataRoot, string program)
        : this(dataRoot, program, OperatingSystem.IsWindows() ? new RegistryProtocolKeys("nxm") : new NoProtocolKeys(), Start, File.Exists) { }

    internal NexusLinks(string dataRoot, string program, IProtocolKeys keys, Func<string, IReadOnlyList<string>, bool> start, Func<string, bool> exists) =>
        (_file, _program, _keys, _start, _exists) = (Path.Combine(dataRoot, "nexus-links.json"), program, keys, start, exists);

    private string OwnCommand => $"\"{_program}\" {Argument} \"%1\"";

    public bool IsOn => Read() is { } memory && _keys.UserCommand == memory.Command;

    public void TurnOn() => Guard(() =>
    {
        var now = _keys.UserCommand;
        // Another copy of this program is no other program: what it replaced is remembered already.
        var previous = IsOurs(now) ? Read()?.Previous : now;
        // First the memory: when the second step fails, nothing was taken from anybody.
        Write(new Memory(OwnCommand, previous));
        _keys.Write(OwnCommand);
    });

    public void TurnOff() => Guard(() =>
    {
        if (Read() is not { } memory) return;
        if (_keys.UserCommand == memory.Command)
        {
            if (Usable(memory.Previous) is not null) _keys.Write(memory.Previous!);
            else _keys.Delete();
        }
        File.Delete(_file);
    });

    /// <summary>
    /// For a build that cannot use the links: gives them back when they lead to this program, or to one that is gone. A testing build
    /// in another folder keeps them.
    /// </summary>
    public void GiveUpOwn()
    {
        if (Read() is not { } memory || OpenCommand.Parse(memory.Command)?.Program is not { } program) return;
        if (string.Equals(program, _program, StringComparison.OrdinalIgnoreCase) || !_exists(program)) TurnOff();
    }

    /// <summary>
    /// Once at every start. True when another program took the links since the last time; that is told once, and they are never
    /// taken back without being asked, or two programs would do so in turns.
    /// </summary>
    public bool CheckAtStart()
    {
        try
        {
            if (Read() is not { } memory) return false;
            if (_keys.UserCommand != memory.Command)
            {
                File.Delete(_file);
                return true;
            }
            // The folder of the program was moved. A second copy elsewhere changes nothing as long as the first is there.
            if (memory.Command != OwnCommand && OpenCommand.Parse(memory.Command) is { } old && !_exists(old.Program))
            {
                Write(memory with { Command = OwnCommand });
                _keys.Write(OwnCommand);
            }
            return false;
        }
        catch (Exception e) when (IsExpected(e)) { return false; }
    }

    /// <summary>For links that are not ours: hands them to the program that had them before. False when there is none.</summary>
    public bool PassOn(string link)
    {
        if (!link.StartsWith("nxm:", StringComparison.OrdinalIgnoreCase) || link.Length > MaxLength || link.Any(c => c == '"' || char.IsWhiteSpace(c) || char.IsControl(c))) return false;
        try { return (Usable(Read()?.Previous) ?? Usable(_keys.MachineCommand)) is { } other && _start(other.Program, other.For(link)); }
        catch (Exception e) when (IsExpected(e)) { return false; }
    }

    /// <summary>Null as well for ourselves, or a link would come back to us for ever.</summary>
    private OpenCommand? Usable(string? command) => !IsOurs(command) && OpenCommand.Parse(command) is { } parsed && _exists(parsed.Program) ? parsed : null;

    private bool IsOurs(string? command) => OpenCommand.Parse(command)?.Program is { } program && (string.Equals(program, _program, StringComparison.OrdinalIgnoreCase)
        || program[(program.LastIndexOfAny(['\\', '/']) + 1)..].StartsWith("Mirrorgun", StringComparison.OrdinalIgnoreCase));

    private static bool Start(string program, IReadOnlyList<string> arguments)
    {
        var info = new ProcessStartInfo(program) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(program) ?? string.Empty };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        using var process = Process.Start(info);
        return process is not null;
    }

    private Memory? Read()
    {
        try { return File.Exists(_file) && JsonSerializer.Deserialize<Memory>(File.ReadAllText(_file)) is { Command.Length: > 0 } memory ? memory : null; }
        catch (Exception e) when (e is JsonException || IsExpected(e)) { return null; }
    }

    private void Write(Memory memory)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        File.WriteAllText(_file, JsonSerializer.Serialize(memory));
    }

    private static void Guard(Action change)
    {
        try { change(); }
        catch (Exception e) when (IsExpected(e)) { throw new ManagerException(Trf($"Windows 没有接受这个设置：{e.Message}"), e); }
    }

    private static bool IsExpected(Exception e) => e is IOException or UnauthorizedAccessException or SecurityException or Win32Exception or InvalidOperationException or PlatformNotSupportedException;
}
