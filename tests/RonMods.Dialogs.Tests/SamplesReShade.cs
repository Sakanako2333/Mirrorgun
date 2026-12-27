using RonMods.Contracts;
using RonMods.Dialogs.Import;

namespace RonMods.Dialogs.Tests;

/// <summary>ReShade itself, and presets that need it.</summary>
internal static class SamplesReShade
{
    private static readonly PlannedFile Dll = new(ReShadePaths.DllInSetup, 5_395_736, FileKind.ReShadeCore, Target(ReShadePaths.Dll));

    private static InstallTarget Target(string path) => InstallTarget.Create(TargetRoot.Game, path);

    public static PackageAnalysis Setup(string version = "6.9.1") =>
        Samples.Analysis("ReShade", version, $"ReShade_Setup_{version}.exe", [Dll with { Target = null }]) with { ReShade = new BundledReShade(Dll), IsReShadeOnly = true };

    private static PlannedFile Preset(string name) => new(name, 12_000, FileKind.ReShadePreset, Target($"{ReShadePaths.Presets}/{name}"));
    private static PlannedFile Shader(string path) => new("reshade-shaders/" + path, 9_000, FileKind.ReShadeShader, Target($"{ReShadePaths.ShaderRoot}/{path}"));

    /// <summary>Presets with shaders, a ReShade of their own, and effects that are nowhere.</summary>
    public static PackageAnalysis Look() => Samples.Analysis("Cinematic Look", "2.0", "Cinematic Look-9655-2-0-1797480690.zip",
        [Preset("Cinematic Bright.ini"), Preset("Cinematic Dark.ini"), Shader("Shaders/Tonemap.fx"), Shader("Shaders/Common.fxh"), Shader("Textures/lut.png"), Dll with { SourcePath = "dxgi.dll", Target = null }],
        issues:
        [
            Samples.Issue(IssueSeverity.Info, IssueCode.NeedsReShade, "里面有画面预设，要有 ReShade 才有效果。没有的话，导入后可以在主界面点“下载 ReShade”。"),
            Samples.Issue(IssueSeverity.Info, IssueCode.BundledReShade, "压缩包里自带的 ReShade 不会使用，用的是管理器那份。"),
            Samples.Issue(IssueSeverity.Warning, IssueCode.MissingShaders, "预设用到的 8 个着色器现在没有：Clarity2.fx、LumaSharpen.fx、NightTint.fx、SoftBloom.fx、Vignette_HQ.fx 等。缺的效果不会出现，其余效果照常。"),
        ]) with { ReShade = new BundledReShade(Dll with { SourcePath = "dxgi.dll" }) };

    public static PackageAnalysis OtherProgram() => Samples.Analysis("SomeTool", null, "SomeTool.exe", [Samples.Other("SomeTool.exe", FileKind.Executable)],
        issues: [Samples.Issue(IssueSeverity.Blocking, IssueCode.NothingInstallable, "里面只有程序，这里不会安装，也不会运行。")]);

    public static ModPackage Installed(string? version = "6.9.1", bool complete = true) => Samples.Mod("ReShade", version) with
    {
        Id = IModStore.ReShadeId,
        Files = [.. (complete ? ReShadePaths.StandardFiles : []).Select(f => new ModFile("reshade-shaders/" + f.Path, FileKind.ReShadeShader, Target($"{ReShadePaths.ShaderRoot}/{f.Path}"), f.Size, true))],
    };

    public static ImportViewModel Import(bool known, string? current = null, string version = "6.9.1") =>
        new(Setup(version), reShade: new ReShadeCheck(known ? version : null), currentReShade: current is null ? null : Installed(current));

    public static DeploymentPreview Preview() => new(
    [
        new(DeployAction.Add, Target(ReShadePaths.Dll), "ReShade", 5_395_736, false) { ModId = IModStore.ReShadeId },
        new(DeployAction.Add, Target(ReShadePaths.Settings), "ReShade", 700, false) { ModId = IModStore.ReShadeId },
        new(DeployAction.Add, Target($"{ReShadePaths.Presets}/Cinematic Dark.ini"), "Cinematic Look", 12_000, false),
    ], []) { PlayerFiles = [new(PlayerFileAction.PutBack, Kept, "ReShade.ini"), new(PlayerFileAction.PutBack, Kept, $"{ReShadePaths.PresetsName}/Cinematic Dark.ini")] };

    /// <summary>The engine's folder for changed settings and presets.</summary>
    private const string Kept = "reshade-loader";

    public static FakeManager Manager(ReShadeStatus status)
    {
        var manager = new FakeManager();
        manager.State = manager.State! with
        {
            ReShade = status,
            StoredPlayerFiles = [new(Kept, @"C:\Users\Player\AppData\Local\Mirrorgun\deploy\player-files\" + Kept, ["ReShade.ini", $"{ReShadePaths.PresetsName}/Cinematic Dark.ini"], 12_700)],
        };
        return manager;
    }
}
