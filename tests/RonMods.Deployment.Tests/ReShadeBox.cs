using RonMods.Contracts;

namespace RonMods.Deployment.Tests;

/// <summary>
/// A sandbox with ReShade in the library and a mod with a preset, a shader and a texture. What the player wrote contains "PLAYER".
/// All contents are short, because <see cref="ScriptBox.Contents"/> passes over long files.
/// </summary>
internal sealed class ReShadeBox : IDisposable
{
    public RonbankBox Bank { get; } = new();
    public ScriptBox Scripts => Bank.Scripts;
    public Sandbox Box => Bank.Box;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static readonly Guid LookId = Sandbox.IdOf("Look");

    public string Dll => Box.G(ReShadePaths.Dll);
    public string Ini => Box.G(ReShadePaths.Settings);
    public string Log => Box.G(ReShadePaths.Log);
    public string Preset(string name = "Look.ini") => Box.G($"{ReShadePaths.Presets}/{name}");
    public string Shader => Box.G(ShaderPath);
    public const string ShaderPath = ReShadePaths.Shaders + "/sub/A.fx";
    public string Store => Scripts.Stored("reshade-loader");
    public string StoredIni => Path.Combine(Store, "ReShade.ini");
    public string StoredPreset(string name = "Look.ini") => Path.Combine(Store, "reshade-presets", name);
    public string StoredLog => Path.Combine(Store, "_日志", "ReShade.log");

    /// <summary>Same content on every call, without touching the library files again.</summary>
    private DesiredFile File(Guid id, string mod, string folder, FileKind kind, string target, string content)
    {
        var source = Path.Combine(Box.Library, folder, target[(GameFolders.Binaries.Length + 1)..].Replace('/', Path.DirectorySeparatorChar));
        if (!System.IO.File.Exists(source)) Sandbox.Outside(source, content);
        return new DesiredFile(id, mod, source, InstallTarget.Create(TargetRoot.Game, target), kind, new FileInfo(source).Length);
    }

    public DesiredFile[] Core(string version = "1") =>
    [
        File(IModStore.ReShadeId, "ReShade", $"reshade/{version}", FileKind.ReShadeCore, ReShadePaths.Dll, DllText(version)),
        File(IModStore.ReShadeId, "ReShade", $"reshade/{version}", FileKind.ReShadeCore, ReShadePaths.Settings, IniText(version)),
    ];

    /// <summary>The shader that nearly all others need comes with ReShade.</summary>
    public DesiredFile Standard(string version = "1") => File(IModStore.ReShadeId, "ReShade", $"reshade/{version}", FileKind.ReShadeShader, StandardPath, "MOD standard");
    public const string StandardPath = ReShadePaths.Shaders + "/ReShade.fxh";

    public DesiredFile Package() => File(IModStore.ReShadeId, "ReShade", "reshade/packages", FileKind.ReShadeShader, PackagePath, "MOD package");
    public const string PackagePath = ReShadePaths.Shaders + "/SweetFX/CAS.fx";

    public static string DllText(string version = "1") => $"MOD {ReShadePaths.ContentMark} {version}";
    public static string IniText(string version = "1") => $"[GENERAL]\r\nPresetPath=.\\reshade-presets\\ReShadePreset.ini\r\nMod={version}\r\n";
    public static string PresetText(string version = "1") => $"Techniques=A@A.fx\nMOD look {version}";

    /// <summary>The texture is the same in every version, "only" is a second preset that just version 1 has.</summary>
    public DesiredFile[] Look(string version = "1")
    {
        List<DesiredFile> files =
        [
            LookFile(version, FileKind.ReShadePreset, $"{ReShadePaths.Presets}/Look.ini", PresetText(version)),
            LookFile(version, FileKind.ReShadeShader, ShaderPath, $"MOD shader {version}"),
            LookFile(version, FileKind.ReShadeShader, ReShadePaths.Textures + "/a.png", "MOD texture"),
        ];
        if (version == "1") files.Add(LookFile(version, FileKind.ReShadePreset, $"{ReShadePaths.Presets}/Only.ini", "Techniques=\nMOD only"));
        return [.. files];
    }

    public DesiredFile LookFile(string version, FileKind kind, string target, string content) => File(LookId, "Look", $"mods/Look-{version}", kind, target, content);

    public DesiredFile Sound() => Bank.Sound();

    public Task<DeploymentResult> Apply(params DesiredFile[] files) => Box.Engine().ApplyAsync(files, null, Ct);
    public Task<DeploymentResult> Restore() => Box.Engine().RestoreAllAsync(null, Ct);
    public Task<DeploymentResult> Remove(Guid id) => Box.Engine().RemoveModAsync(id, null, Ct);

    /// <summary>Takes ReShade and the preset mod out in one of the three possible ways. The sound mod stays, except after a restore.</summary>
    public async Task<DeploymentResult> Leave(string how)
    {
        if (how == "apply") return await Apply(Sound());
        if (how == "restore") return await Restore();
        var first = await Remove(IModStore.ReShadeId);
        var second = await Remove(LookId);
        return second with { Warnings = [.. first.Warnings, .. second.Warnings] };
    }

    public void Dispose() => Bank.Dispose();
}
