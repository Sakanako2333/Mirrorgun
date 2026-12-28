using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using System.Text;
using System.Text.Json;

namespace RonMods.App;

internal sealed record VortexMod(string Id, string Name, bool Enabled, int? NexusModId = null,
    long? NexusFileId = null, string? Version = null, string? Author = null, string? FileName = null, long? Size = null,
    string? Notes = null, bool Unlinked = false, string? Folder = null, bool Sortable = false, int? Rank = null)
{
    public Contracts.ModSource Source()
    {
        if (Unlinked) return new(FileName ?? Id, null, null, null, null);
        var parsed = Analysis.PackageAnalyzer.ReadSource(FileName ?? Id);
        if (parsed.NexusModId == null && FileName != null)
            parsed = Analysis.PackageAnalyzer.ReadSource(Id) with { OriginalFileName = FileName };
        if (NexusModId is > 0 && parsed.NexusModId != NexusModId)
            parsed = new(FileName ?? Id, null, NexusModId, null, null);
        return parsed with { NexusFileId = NexusFileId is > 0 ? NexusFileId : null, NexusVersion = Version ?? parsed.NexusVersion };
    }

    public string Status => Enabled ? Tr("已启用") : Tr("已停用");
}
internal sealed record VortexSnapshot(string Profile, string Name, VortexMod[] Mods, string? Error = null, string? Installed = null,
    int Protocol = 0, string? Staging = null);

internal sealed class VortexClient(string directory)
{
    internal static VortexClient Local() => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Mirrorgun"));

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly string Offline = Tr("请安装 Mirrorgun 扩展，启动 Vortex 并切换到 Ready or Not，然后刷新。");

    public Task<VortexSnapshot> ListAsync() => SendAsync(new { op = "list" }, 5);
    public Task<VortexSnapshot> InstallAsync(string profile, string file) =>
        SendAsync(new { op = "install", profile, file }, 600);
    public Task<VortexSnapshot> ToggleAsync(string profile, VortexMod mod) =>
        SendAsync(new { op = "toggle", profile, id = mod.Id, enabled = !mod.Enabled }, 60);

    internal string CatalogPath => Path.Combine(directory, "vortex-library.json");
    public Task<VortexSnapshot> EditAsync(string profile, string op, string id, object? value = null) =>
        SendAsync(new { profile, op, id, value }, op == "remove" ? 600 : 30);
    public Task<VortexSnapshot> OrderAsync(string profile, string[] previous, string[] ids) =>
        SendAsync(new { profile, op = "order", previous, ids }, 30);

    private async Task<VortexSnapshot> SendAsync(object request, int seconds)
    {
        var endpoint = Path.Combine(directory, "vortex.pipe");
        if (!File.Exists(endpoint)) throw new IOException(Offline);
        var token = await File.ReadAllTextAsync(endpoint);
        if (token.Length != 96 || !token.All(char.IsAsciiHexDigit)) throw new IOException(Offline);

        using var pipe = new NamedPipeClientStream(".", "Mirrorgun-" + token[..32], PipeDirection.InOut,
            PipeOptions.Asynchronous | (OperatingSystem.IsWindows() ? PipeOptions.None : PipeOptions.CurrentUserOnly),
            TokenImpersonationLevel.Identification);
        try { await pipe.ConnectAsync(1200); }
        catch (TimeoutException) { throw new IOException(Offline); }

        if (OperatingSystem.IsWindows()) VerifyServer(pipe.SafePipeHandle);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        try
        {
            await pipe.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { secret = token[32..], request }, Json) + "\n"), timeout.Token);
            using var reader = new StreamReader(pipe);
            var line = await reader.ReadLineAsync(timeout.Token) ?? throw new EndOfStreamException();
            var result = JsonSerializer.Deserialize<VortexSnapshot>(line, Json);
            if (result?.Error is { } error) throw new IOException(error);
            if (result?.Mods is null || string.IsNullOrEmpty(result.Profile)) throw new InvalidDataException();
            return result;
        }
        catch (OperationCanceledException)
        {
            throw new IOException(Tr("等待超时，操作可能仍在进行。请先在 Vortex 中确认结果。"));
        }
    }

    // An elevated Vortex can create a pipe owned by Administrators. Compare the
    // server process user, not the default security descriptor's owner.
    [SupportedOSPlatform("windows")]
    private static void VerifyServer(SafePipeHandle pipe)
    {
        const uint queryLimitedInformation = 0x1000, tokenQuery = 8;
        if (!GetNamedPipeServerProcessId(pipe, out var pid)) throw new UnauthorizedAccessException(Offline);
        using var process = OpenProcess(queryLimitedInformation, false, pid);
        if (process.IsInvalid || !OpenProcessToken(process, tokenQuery, out var token))
            throw new UnauthorizedAccessException(Offline);
        using (token)
        using (var server = new WindowsIdentity(token.DangerousGetHandle()))
        using (var client = WindowsIdentity.GetCurrent())
            if (client.User is null || client.User != server.User) throw new UnauthorizedAccessException(Offline);
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint pid);
    [DllImport("kernel32.dll")]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inheritHandle, uint pid);
    [DllImport("advapi32.dll")]
    private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);
}
