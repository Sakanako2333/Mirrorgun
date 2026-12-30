using System.Text.RegularExpressions;

namespace RonMods.App.Tests;

public sealed class SandboxStartTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("mirrorgun-sandbox-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void A_build_to_try_things_with_never_touches_the_real_data()
    {
        var program = Path.Combine(_folder, SandboxStart.ProgramName);
        // Without its folder it does not start at all.
        Assert.Null(SandboxStart.Variables(program));
        Directory.CreateDirectory(Path.Combine(_folder, SandboxStart.FolderName));
        Assert.Null(SandboxStart.Variables(program));
        File.WriteAllText(Path.Combine(_folder, SandboxStart.FolderName, SandboxStart.MarkerName), "");

        var variables = SandboxStart.Variables(program)!;
        Assert.Equal(["RONMODS_DATA", "RONMODS_GAME", "RONMODS_LIBRARY", "RONMODS_LOCALAPPDATA", "RONMODS_SANDBOX", "RONMODS_VORTEXDATA"], variables.Keys.Order(StringComparer.Ordinal));
        var root = Path.Combine(_folder, SandboxStart.FolderName);
        Assert.Equal(root, variables["RONMODS_SANDBOX"]);
        Assert.All(variables.Where(v => v.Key != "RONMODS_SANDBOX"), v => Assert.StartsWith(root + Path.DirectorySeparatorChar, v.Value, StringComparison.Ordinal));
    }

    [Theory, InlineData("Mirrorgun.exe"), InlineData("Mirrorgun.old.exe"), InlineData("Mirrorgun-test.exe"), InlineData("dotnet")]
    public void Every_other_program_starts_as_ever(string name) => Assert.Empty(SandboxStart.Variables(Path.Combine(_folder, name))!);

    /// <summary>The ordinary one changes its answer when the wheel turns above it, see <see cref="RonMods.Ui.ChoiceBox"/>.</summary>
    [Fact]
    public void No_window_has_an_ordinary_combo_box()
    {
        var source = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(ThisFile())!, "..", "..", "src"));
        // Some builds leave the real path out.
        if (!Directory.Exists(source)) Assert.Skip($"The sources are not at {source}.");
        var files = Directory.GetFiles(source, "*.axaml", SearchOption.AllDirectories);
        Assert.NotEmpty(files);
        Assert.Empty(files.Where(f => Regex.IsMatch(File.ReadAllText(f), @"<ComboBox[\s>]")).Select(Path.GetFileName));
    }

    private static string ThisFile([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;
}
