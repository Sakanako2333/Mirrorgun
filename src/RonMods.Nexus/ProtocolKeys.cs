using System.Runtime.Versioning;
using Microsoft.Win32;

namespace RonMods.Nexus;

/// <summary>Where Windows keeps which program opens a kind of link. Needs no administrator.</summary>
internal interface IProtocolKeys
{
    /// <summary>Command line of the player's own choice, null when there is none.</summary>
    string? UserCommand { get; }
    /// <summary>For all users of the computer; the player's own choice comes first.</summary>
    string? MachineCommand { get; }
    void Write(string command);
    void Delete();
}

[SupportedOSPlatform("windows")]
internal sealed class RegistryProtocolKeys(string scheme) : IProtocolKeys
{
    private readonly string _root = @"Software\Classes\" + scheme;
    private const string Command = @"\shell\open\command";

    public string? UserCommand => Read(Registry.CurrentUser);
    public string? MachineCommand => Read(Registry.LocalMachine);

    private string? Read(RegistryKey hive)
    {
        using var key = hive.OpenSubKey(_root + Command);
        return key?.GetValue(null) as string is { Length: > 0 } command ? command : null;
    }

    public void Write(string command)
    {
        using (var key = Registry.CurrentUser.CreateSubKey(_root))
        {
            // Windows takes the key for a kind of link only with this value; it stays empty.
            key.SetValue("URL Protocol", "");
            if (key.GetValue(null) is null) key.SetValue(null, $"URL:{scheme}");
        }
        using var open = Registry.CurrentUser.CreateSubKey(_root + Command);
        open.SetValue(null, command);
    }

    public void Delete() => Registry.CurrentUser.DeleteSubKeyTree(_root, throwOnMissingSubKey: false);
}

/// <summary>Everywhere but on Windows there is nothing to register.</summary>
internal sealed class NoProtocolKeys : IProtocolKeys
{
    public string? UserCommand => null;
    public string? MachineCommand => null;
    public void Write(string command) => throw new PlatformNotSupportedException();
    public void Delete() { }
}
