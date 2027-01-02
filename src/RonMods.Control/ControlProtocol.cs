using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RonMods.Control;

/// <summary>
/// Wire contract shared by the GUI control pipe server and the standalone CLI.
/// All messages are single-line UTF-8 JSON frames terminated by '\n'.
/// </summary>
public static class ControlProtocol
{
    public const int ProtocolVersion = 1;
    public const int MaxFrameBytes = 1024 * 1024; // 1 MiB ceiling against malformed/oversized frames

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    public static readonly JsonSerializerOptions IndentedJson = new(Json)
    {
        WriteIndented = true,
    };

    /// <summary>
    /// Computes the per-dataRoot named pipe identifier, matching LinkInbox's sandbox isolation rule
    /// so tests and sandboxes never collide with the user's real Mirrorgun instance.
    /// </summary>
    public static string PipeNameFor(string dataRoot) =>
        "Mirrorgun-ctl-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataRoot)).ToUpperInvariant())))[..16];
}

public sealed record ControlRequest(
    string Id,
    string Command,
    JsonElement? Params = null);

public sealed record ControlResponse(
    string Id,
    bool Ok,
    string Mode,
    JsonElement? Data = null,
    string? Error = null,
    string? ErrorKind = null);

// ---- Parameter DTOs --------------------------------------------------------------------------------------

public sealed record ListParams(
    bool EnabledOnly = false,
    bool PendingOnly = false,
    string? Filter = null);

public sealed record ImportParams(
    IReadOnlyList<string> Paths,
    string? Name = null,
    string Mode = "auto", // auto | new | update | patch
    string? ReplaceMod = null,
    string? PatchOf = null,
    bool Disabled = false,
    bool Apply = false,
    bool DryRun = false,
    bool TrustDll = false,
    bool TrustBankLoader = false,
    bool TrustReShade = false,
    bool UseBundledLoader = false,
    IReadOnlyDictionary<string, IReadOnlyList<string>>? Options = null,
    IReadOnlyDictionary<string, string>? Voices = null,
    bool ConfirmDeleteAdded = false);

public sealed record ToggleModsParams(
    IReadOnlyList<string> Mods,
    bool Enabled,
    bool Apply = false);

public sealed record OrderMoveParams(
    string Mod,
    string? HigherThan = null,
    string? LowerThan = null,
    bool Highest = false,
    bool Lowest = false,
    bool Apply = false);

public sealed record OrderSetParams(
    IReadOnlyList<string> Mods,
    bool Apply = false);

public sealed record RemoveModParams(
    string Mod,
    bool ConfirmDeleteAdded = false,
    bool Apply = false);

public sealed record ProfileSwitchParams(
    string Profile,
    bool Apply = false);

public sealed record ProfileCreateParams(
    string Name,
    bool CopyCurrent = false,
    bool SwitchTo = true);

public sealed record ConfigParams(
    string Mod,
    string ChoiceId,
    IReadOnlyList<string> OptionIds,
    bool Apply = false);

public sealed record TrustModsParams(
    IReadOnlyList<string> Mods,
    bool Enable = false,
    bool Apply = false);

public sealed record RefreshParams(
    bool WaitConflicts = false);

public sealed record LaunchParams(
    bool NoApply = false);

public sealed record RestoreParams(
    bool Confirm = false);
