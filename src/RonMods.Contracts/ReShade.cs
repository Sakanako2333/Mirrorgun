namespace RonMods.Contracts;

/// <summary>
/// ReShade (https://reshade.me, BSD-3-Clause): a dxgi.dll beside the game's exe that draws effects over the picture. A preset
/// (.ini) says which effects are on; the effects are shader files (.fx, .fxh) with textures. Without ReShade these files do nothing.
/// Everything known about its files is here. Checked against the source of 6.9.1.
/// </summary>
public static class ReShadePaths
{
    /// <summary>The installer is never run: a zip with the dlls is attached to its end.</summary>
    public const string DownloadName = "ReShade_Setup_6.9.1.exe";
    public const string DownloadUrl = "https://reshade.me/downloads/" + DownloadName;
    public const string DownloadPage = "https://reshade.me/#download";

    /// <summary>The 64 bit dll in the installer; in the game it gets the name <see cref="DllName"/>.</summary>
    public const string DllInSetup = "ReShade64.dll";
    public const string DllName = "dxgi.dll";
    public const string SettingsName = "ReShade.ini";
    public const string Dll = GameFolders.Binaries + "/" + DllName;
    public const string Settings = GameFolders.Binaries + "/" + SettingsName;
    /// <summary>Written at every start of the game. Leaves together with our copy.</summary>
    public const string Log = GameFolders.Binaries + "/ReShade.log";

    /// <summary>Presets have a folder of their own: the keys for the next and previous preset go through the folder of the current one.</summary>
    public const string PresetsName = "reshade-presets";
    public const string Presets = GameFolders.Binaries + "/" + PresetsName;
    public const string ShaderRoot = GameFolders.Binaries + "/reshade-shaders";
    public const string Shaders = ShaderRoot + "/Shaders";
    public const string Textures = ShaderRoot + "/Textures";

    /// <summary>ASCII text inside every build of the dll. It only says what a file claims to be.</summary>
    public const string ContentMark = "crosire's ReShade";

    /// <summary>The real dll has 5.4 MB.</summary>
    public const long MaxDllSize = 32L << 20;

    /// <summary>Presets have some 10 KB. Anything bigger is not read.</summary>
    public const long MaxPresetSize = 2L << 20;

    /// <summary>
    /// The builds that were looked at; the first is the one that is downloaded. Always the normal build: the one "with full add-on
    /// support" is meant for single player only.
    /// </summary>
    public static IReadOnlyList<ReShadeRelease> KnownReleases { get; } =
    [
        new("6.9.1", "6a8c5eef0e68edc7cbc97d5bb215a765345bf02d945d2fd16d7807f77cc4a5a5", "383354d97bab8378bcc132e2e214010f7220f45021903108754bc4dac01b8eca"),
    ];

    /// <summary>
    /// "Standard effects", which the installer always adds: nearly every shader includes ReShade.fxh, and many authors do not bring it
    /// because everybody has it. Fetched from their repository, at the state that was looked at, together with ReShade. Some of them do
    /// not say how they are licensed, so only ReShade.fxh (CC0), the one that matters most, is part of this program as well.
    /// </summary>
    public const string StandardCommit = "fd0022170615ce0d8162d219bff07232fa6dd84f";
    public const string StandardUrl = "https://github.com/crosire/reshade-shaders/archive/" + StandardCommit + ".zip";
    public const string StandardMainFile = "ReShade.fxh";

    public static IReadOnlyList<ReShadeStandardFile> StandardFiles { get; } =
    [
        new("Shaders/Blending.fxh", 18872, "1eab08b853014fd6aaaae6783c5052de2ec2a74792c149635e4ed44a58660ba3"),
        new("Shaders/Daltonize.fx", 2556, "ab6006e886db0f1fdb9845b892debe774eda9ec498182373aa6ade601d258d3f"),
        new("Shaders/Deband.fx", 9551, "8959ca995090bc89762cc0bf4ba3bb1ffcffdf143e9e0ddaf84f0e004b53dd29"),
        new("Shaders/DisplayDepth.fx", 10368, "b67944bb8a5c6c8127813d332f1fb271222f7aa2c365927b4cbac42bebf749c9"),
        new("Shaders/DisplayDepth_L10N.fxh", 17519, "f7d896885ecdb3f4953e069a09c16381ceb0c3a87d12025c3496d6986e67507d"),
        new("Shaders/DrawText.fxh", 9359, "b79cc4dfb3e98bcf4c06193d00ea7631d74f467f73a4deeeee13e71336d3e680"),
        new("Shaders/LUT.fx", 2714, "e3179c023a599d1ebe0c73fa00084a64d0be66f4e5b43a45c1bb25c3c9df0363"),
        new("Shaders/Macros.fxh", 21411, "78d8974469b0e7bb2fdd5c6a98ee6304d03a614ffd2bc2a66985a54ff5f9b3a0"),
        new("Shaders/ReShade.fxh", 4250, "6dabfbbaf968c3871905d2ea17f96572ff7b1cec01310b5d0e5252b66b30174f"),
        new("Shaders/ReShadeUI.fxh", 9930, "78adf672df47460297eb9fe6dd238d2aafa24510b52b84feb1a745dff70eb901"),
        new("Shaders/TriDither.fxh", 3475, "d6f780996889c0ea2efebde26b515c4acc1ad4310e06affc3d5d42e2f325c42d"),
        new("Shaders/UIMask.fx", 8169, "6d4956102ec8813ed6229b6f3124c4be289d154135b79eea4c28994888c3e9e3"),
        new("Textures/FontAtlas.png", 14853, "11a711a8167d1c1606892e6fa6f661a477e749d6cbdb1ff700ac381842066ec3"),
        new("Textures/lut.png", 273, "c81d61b0c7caa5cb8ff77b10183f2a00ffc5b4601ef328f7b9368e625fa9a214"),
    ];

    /// <summary>May one of <see cref="StandardFiles"/> go there? They lie in our copy of ReShade as <see cref="FileKind.ReShadeShader"/>.</summary>
    public static bool FitsStandard(InstallTarget target) => target.Root == TargetRoot.Game && StandardFiles.Any(f => Same(target.RelativePath, ShaderRoot + "/" + f.Path));

    /// <summary>
    /// ReShade.ini for a new copy. What the installer writes for a game with Unreal Engine (depth is reversed), without the
    /// tutorial, and effects that the preset does not use are not compiled: some mods bring a thousand.
    /// </summary>
    public const string DefaultSettings = """
        [GENERAL]
        EffectSearchPaths=.\reshade-shaders\Shaders\**
        PreprocessorDefinitions=RESHADE_DEPTH_LINEARIZATION_FAR_PLANE=1000.0,RESHADE_DEPTH_INPUT_IS_UPSIDE_DOWN=0,RESHADE_DEPTH_INPUT_IS_REVERSED=1,RESHADE_DEPTH_INPUT_IS_LOGARITHMIC=0
        PresetPath=.\reshade-presets\ReShadePreset.ini
        SkipLoadingDisabledEffects=1
        TextureSearchPaths=.\reshade-shaders\Textures\**

        [INPUT]
        GamepadNavigation=0
        KeyOverlay=36,0,0,0

        [OVERLAY]
        TutorialProgress=4

        """;

    /// <summary>May a file of <see cref="FileKind.ReShadeCore"/> go there? Must hold for everything that is written.</summary>
    public static bool Fits(InstallTarget target) => target.Root == TargetRoot.Game && (Same(target.RelativePath, Dll) || Same(target.RelativePath, Settings));

    /// <summary>The same for the files of a mod: a preset lies directly in <see cref="Presets"/>, shaders and textures below their folders.</summary>
    public static bool FitsMod(FileKind kind, InstallTarget target)
    {
        if (target.Root != TargetRoot.Game) return false;
        var path = target.RelativePath;
        return kind switch
        {
            FileKind.ReShadePreset => Below(path, Presets) && path.IndexOf('/', Presets.Length + 1) < 0 && path.EndsWith(".ini", StringComparison.OrdinalIgnoreCase),
            FileKind.ReShadeShader => (Below(path, Shaders) || Below(path, Textures)) && !RunnableFiles.Is(path),
            _ => false,
        };
    }

    private static bool Below(string path, string folder) => path.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase);
    private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
}

/// <param name="DllSha256">Of <see cref="ReShadePaths.DllInSetup"/>, lower case.</param>
/// <param name="SetupSha256">Of the installer, lower case.</param>
public sealed record ReShadeRelease(string Version, string DllSha256, string SetupSha256);

/// <param name="Path">Below <see cref="ReShadePaths.ShaderRoot"/>.</param>
/// <param name="Sha256">Lower case.</param>
public sealed record ReShadeStandardFile(string Path, long Size, string Sha256);

/// <summary>The parts of a preset that matter here. Pure logic.</summary>
/// <param name="Effects">File names (no folder) of the effects that are switched on, e.g. "SMAA.fx"; each once.</param>
public sealed record ReShadePreset(IReadOnlyList<string> Effects)
{
    /// <summary>
    /// Null when the text is no preset. ReShade itself decides the same way: a preset has "Techniques" before the first section.
    /// ReShade.ini and the settings of games have not.
    /// </summary>
    public static ReShadePreset? Read(string text)
    {
        string? techniques = null;
        var sections = new List<string>();
        var inSection = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim(' ', '\t', '\r', '\uFEFF');
            if (line.Length == 0 || line[0] is ';' or '/' or '#') continue;
            if (line[0] == '[')
            {
                inSection = true;
                sections.Add(line.Trim('[', ']', ' ', '\t'));
            }
            else if (!inSection && line.IndexOf('=') is > 0 and var at && line[..at].TrimEnd().Equals("Techniques", StringComparison.Ordinal))
                techniques = line[(at + 1)..].Trim();
        }
        if (techniques is null) return null;
        var names = techniques.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        // Presets from before ReShade 5 name the technique only. Its file is not known then, but the ones with settings are listed.
        var files = names.Where(n => n.Contains('@')).Select(n => n[(n.LastIndexOf('@') + 1)..]);
        if (names.Any(n => !n.Contains('@'))) files = files.Concat(sections.Where(s => names.Contains(Path.GetFileNameWithoutExtension(s), StringComparer.OrdinalIgnoreCase)));
        return new ReShadePreset([.. files.Where(f => f.EndsWith(".fx", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".addonfx", StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase)]);
    }
}

/// <summary>Chooses the preset in ReShade.ini. Pure logic; every other line stays as it is.</summary>
public static class ReShadeSettings
{
    // ReShade keeps sections it does not know when it saves the file.
    private const string OurSection = "MIRRORGUN";
    private const string OurKey = "Preset";

    /// <param name="preset">File name in <see cref="ReShadePaths.Presets"/>, of the enabled preset with the highest priority.</param>
    /// <param name="currentExists">Is the preset the settings name now still there? Gets the value of PresetPath.</param>
    /// <returns>
    /// Null when nothing has to change. The player may pick another preset in the game: that stays until the one with the highest
    /// priority is another one than last time, or until the picked one is gone.
    /// </returns>
    public static string? WithPreset(string text, string preset, Func<string, bool> currentExists)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
        var current = Value(lines, "GENERAL", "PresetPath");
        var last = Value(lines, OurSection, OurKey);
        if (string.Equals(last, preset.Trim(), StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(current) && currentExists(current)) return null;
        Set(lines, "GENERAL", "PresetPath", $@".\{ReShadePaths.PresetsName}\{preset.Replace(",", ",,")}");
        Set(lines, OurSection, OurKey, preset);
        return string.Join("\r\n", lines);
    }

    /// <summary>
    /// Is the preset that <see cref="WithPreset"/> chose the only difference? Then the player changed nothing. False as soon as
    /// ReShade has written the file itself: it sorts the lines and adds what is missing.
    /// </summary>
    /// <param name="original">The settings as they were installed.</param>
    public static bool OnlyPresetChosen(string text, string original)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
        if (Value(lines, OurSection, OurKey) is not { Length: > 0 } preset) return false;
        // Any other path is one the player picked.
        if (Value(lines, "GENERAL", "PresetPath") != $@".\{ReShadePaths.PresetsName}\{preset.Replace(",", ",,")}") return false;
        return WithoutPreset(lines).SequenceEqual(WithoutPreset(original.Split('\n')));
    }

    private static List<string> WithoutPreset(IEnumerable<string> lines)
    {
        var rest = new List<string>();
        var section = "";
        foreach (var raw in lines)
        {
            var line = raw.Trim(' ', '\t', '\r', '\uFEFF');
            if (line.StartsWith('[')) section = line.Trim('[', ']', ' ', '\t');
            if (line.Length == 0 || section == OurSection || (section == "GENERAL" && line.Split('=')[0].TrimEnd() == "PresetPath")) continue;
            rest.Add(line);
        }
        return rest;
    }

    private static string? Value(List<string> lines, string section, string key) => Find(lines, section, key) is { Line: >= 0 } at ? lines[at.Line][(lines[at.Line].IndexOf('=') + 1)..].Trim() : null;

    private static void Set(List<string> lines, string section, string key, string value)
    {
        var (line, end) = Find(lines, section, key);
        if (line >= 0) lines[line] = $"{key}={value}";
        else if (end >= 0) lines.Insert(end, $"{key}={value}");
        else
        {
            while (lines.Count > 0 && lines[^1].Trim().Length == 0) lines.RemoveAt(lines.Count - 1);
            lines.AddRange(["", $"[{section}]", $"{key}={value}", ""]);
        }
    }

    /// <returns>Line of the key, or -1; the place after the section's heading, or -1 when there is none.</returns>
    private static (int Line, int End) Find(List<string> lines, string section, string key)
    {
        var heading = -1;
        var inside = false;
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i].Trim(' ', '\t', '\r', '\uFEFF');
            if (line.StartsWith('['))
            {
                inside = line.Trim('[', ']', ' ', '\t').Equals(section, StringComparison.Ordinal);
                if (inside && heading < 0) heading = i + 1;
            }
            else if (inside && line.IndexOf('=') is > 0 and var at && line[..at].TrimEnd().Equals(key, StringComparison.Ordinal)) return (i, heading);
        }
        return (-1, heading);
    }
}

/// <summary>What ReShade's place beside the game's exe has.</summary>
public enum ReShadeFound
{
    None,
    /// <summary>Our copy, by the engine's records.</summary>
    Managed,
    /// <summary>ReShade, put in by its installer or another manager, also as d3d11.dll or d3d12.dll. Used as it is, never replaced, removed or set up.</summary>
    ByHand,
    /// <summary>dxgi.dll is of another tool (OptiScaler, ...), or cannot be read. Never touched.</summary>
    OtherTool,
}

/// <param name="Game">What is in the game folder now.</param>
/// <param name="Core">Our copy in the library, <see cref="IModStore.ReShade"/>; null when there is none.</param>
/// <param name="NeededBy">Number of enabled mods with <see cref="ModPackage.NeedsReShade"/>.</param>
/// <param name="Preset">File name of the enabled preset with the highest priority: the one that is chosen on apply. Null when no enabled mod has one.</param>
public sealed record ReShadeStatus(ReShadeFound Game, ModPackage? Core, int NeededBy, string? Preset)
{
    public static readonly ReShadeStatus None = new(ReShadeFound.None, null, 0, null);

    /// <summary>
    /// Our copy came from the installer alone, or GitHub could not be reached: without all of <see cref="ReShadePaths.StandardFiles"/>
    /// some effects do not work. Downloading ReShade puts it right.
    /// </summary>
    public bool LacksStandard => Core is not null && Game is ReShadeFound.None or ReShadeFound.Managed && Core!.InstallFiles.Count(f => f.Kind == FileKind.ReShadeShader && ReShadePaths.FitsStandard(f.Target!)) < ReShadePaths.StandardFiles.Count;

    /// <summary>
    /// Shader packages that enabled presets need and that are neither in the library nor in the game. One click fetches them, together
    /// with ReShade when that is missing as well.
    /// </summary>
    public IReadOnlyList<ReShadePackage> Fetchable { get; init; } = [];

    /// <summary>The effects do nothing until the player gets ReShade: the moment for the download button. Also when part of it is missing.</summary>
    public bool IsMissing => NeededBy > 0 && ((Game == ReShadeFound.None && Core is null) || LacksStandard);

    /// <summary>The effects do nothing because another tool has the place.</summary>
    public bool IsBlocked => NeededBy > 0 && Game == ReShadeFound.OtherTool;
}

/// <summary>What is known about a ReShade in an archive, from the content of its dll.</summary>
/// <param name="Version">Of a known release; null when nobody looked at this build.</param>
public sealed record ReShadeCheck(string? Version)
{
    public bool IsKnown => Version is not null;
}

/// <summary>Gets ReShade out of its installer, without running it.</summary>
public interface IReShadeSetup
{
    /// <summary>Downloads the known release from reshade.me, when the player asks for it.</summary>
    /// <returns>A zip in <paramref name="folder"/> with nothing but <see cref="ReShadePaths.DllInSetup"/>, checked to be exactly the known one.</returns>
    /// <exception cref="ManagerException">Not reachable or not the right file; Chinese, says what else can be done.</exception>
    Task<string> FetchAsync(string folder, IProgress<OperationProgress>? progress, CancellationToken ct);

    /// <summary>Downloads <see cref="ReShadePaths.StandardFiles"/> from their repository.</summary>
    /// <returns>A folder with exactly these files, each checked.</returns>
    /// <exception cref="ManagerException">As for <see cref="FetchAsync"/>.</exception>
    Task<string> FetchStandardAsync(string folder, IProgress<OperationProgress>? progress, CancellationToken ct) => throw new NotSupportedException();

    /// <summary>Downloads one shader package from its author's repository.</summary>
    /// <returns>A folder with exactly the files of the list, at <see cref="ReShadePackageFile.Path"/>, each checked.</returns>
    /// <exception cref="ManagerException">As for <see cref="FetchAsync"/>.</exception>
    Task<string> FetchPackageAsync(ReShadePackage package, string folder, IProgress<OperationProgress>? progress, CancellationToken ct) => throw new NotSupportedException();

    /// <summary>The same for an installer the player dropped in, of any version: the manager checks the dll.</summary>
    /// <returns>Null when the file is no installer of ReShade.</returns>
    string? Unpack(string setup, string folder);
}
