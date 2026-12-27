using RonMods.Contracts;

namespace RonMods.Manager.Tests;

/// <summary><see cref="ReShadePreset"/> and <see cref="ReShadeSettings"/> of the contracts.</summary>
public class ReShadeTextTests
{
    // ---- presets ----

    [Fact]
    public void The_effects_that_are_on_are_named_by_their_file()
    {
        var preset = ReShadePreset.Read("\uFEFFPreprocessorDefinitions=A=1\r\nTechniques=SMAA@SMAA.fx, Tint@Tint.fx,TintTwo@tint.FX,Add@My.addonfx,Odd@readme.txt\r\nTechniqueSorting=Off@Off.fx\r\n\r\n[SMAA.fx]\r\nx=1\r\n");
        Assert.Equal(["SMAA.fx", "Tint.fx", "My.addonfx"], preset!.Effects);
        Assert.Empty(ReShadePreset.Read("Techniques=\n")!.Effects);
    }

    [Fact]
    public void An_old_preset_names_only_techniques_and_those_with_settings_are_known()
    {
        Assert.Equal(["SMAA.fx"], ReShadePreset.Read("Techniques=SMAA,Unknown\n[SMAA.fx]\na=1\n[Other.fx]\nb=2\n")!.Effects);
        Assert.Equal(["New.fx", "Old.fx"], ReShadePreset.Read("Techniques=Old,New@New.fx\n[Old.fx]\na=1\n")!.Effects.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("")]
    [InlineData("[GENERAL]\nPresetPath=.\\a.ini\nTechniques=A@A.fx")]
    [InlineData("; Techniques=A@A.fx\n[/Script/Engine.Engine]\nx=1")]
    [InlineData("TechniqueSorting=A@A.fx")]
    [InlineData("Techniques")]
    public void Other_settings_are_no_preset(string text) => Assert.Null(ReShadePreset.Read(text));

    // ---- which preset is chosen ----

    private const string Night = @".\reshade-presets\Night.ini";

    private static string? With(string text, string preset, params string[] existing) => ReShadeSettings.WithPreset(text, preset, existing.Contains);
    private static string[] Lines(string? text) => text!.Split("\r\n");

    [Fact]
    public void New_settings_get_the_preset_and_nothing_else_changes()
    {
        var before = ReShadePaths.DefaultSettings;
        var after = With(before, "Night.ini", @".\reshade-presets\ReShadePreset.ini")!;
        Assert.Contains("PresetPath=" + Night, Lines(after));
        Assert.Contains("[MIRRORGUN]\r\nPreset=Night.ini", after);
        Assert.Equal(before.ReplaceLineEndings("\n").Split('\n').Where(l => l.Length > 0 && !l.StartsWith("PresetPath")),
            Lines(after).Where(l => l.Length > 0 && !l.StartsWith("PresetPath") && l is not ("[MIRRORGUN]" or "Preset=Night.ini")));
        Assert.Null(With(after, "Night.ini", Night));
        Assert.Null(With(after, "night.INI", Night));
    }

    [Fact]
    public void What_the_player_picked_stays_until_it_is_gone_or_another_mod_leads()
    {
        const string own = @".\reshade-presets\My own.ini";
        var picked = With(ReShadePaths.DefaultSettings, "Night.ini")!.Replace("PresetPath=" + Night, "PresetPath=" + own);
        Assert.Null(With(picked, "Night.ini", own, Night));
        Assert.Contains("PresetPath=" + Night, Lines(With(picked, "Night.ini", Night)));
        var other = With(picked, "Day.ini", own, Night)!;
        Assert.Contains(@"PresetPath=.\reshade-presets\Day.ini", Lines(other));
        Assert.Single(Lines(other), l => l.StartsWith("Preset="));
    }

    [Fact]
    public void Missing_parts_are_added_and_commas_doubled()
    {
        Assert.Equal(["[GENERAL]", @"PresetPath=.\reshade-presets\a,,b.ini", "x=1", "", "[MIRRORGUN]", "Preset=a,b.ini", ""], Lines(With("[GENERAL]\nx=1\n", "a,b.ini")));
        var empty = With("", "Night.ini")!;
        Assert.Null(With(empty, "Night.ini", Night));
        // A name with a comma is recognised again as well.
        Assert.Null(With(With("", "a,b.ini")!, "a,b.ini", @".\reshade-presets\a,,b.ini"));
        // A key of another section is not the one.
        Assert.Contains("[OTHER]\r\nPresetPath=x", With("[OTHER]\nPresetPath=x\n[GENERAL]\nPresetPath=y", "Night.ini"));
    }

    [Fact]
    public void Our_own_paths_fit_the_rules()
    {
        InstallTarget At(string path) => InstallTarget.Create(TargetRoot.Game, path);
        Assert.True(ReShadePaths.FitsMod(FileKind.ReShadePreset, At(ReShadePaths.Presets + "/夜 1.INI")));
        Assert.False(ReShadePaths.FitsMod(FileKind.ReShadePreset, At(ReShadePaths.Presets + "/a/b.ini")));
        Assert.False(ReShadePaths.FitsMod(FileKind.ReShadePreset, At(ReShadePaths.Settings)));
        Assert.True(ReShadePaths.FitsMod(FileKind.ReShadeShader, At(ReShadePaths.Shaders + "/a/b.fxh")));
        Assert.False(ReShadePaths.FitsMod(FileKind.ReShadeShader, At(ReShadePaths.ShaderRoot + "/b.fx")));
        Assert.False(ReShadePaths.FitsMod(FileKind.Pak, At(ReShadePaths.Shaders + "/b.fx")));
        Assert.True(ReShadePaths.Fits(At(ReShadePaths.Dll.ToUpperInvariant())));
        Assert.False(ReShadePaths.Fits(At(GameFolders.Binaries + "/d3d11.dll")));
    }
}
