namespace RonMods.Contracts;

/// <summary>
/// ronbank (Nexus 9485, MIT, https://github.com/nhorowitz570/RONBANK): a dsound.dll beside the game's exe. The game only
/// loads the banks on its own list; ronbank then loads every bank below ModBanks. Without it such
/// a sound is just missing, nothing breaks. Everything known about its files is here.
/// </summary>
public static class RonbankPaths
{
    /// <summary>The file to get; players look for exactly this name.</summary>
    public const string DownloadName = "ronbank-loader-0.1.0.zip";
    public const string DownloadUrl = "https://github.com/nhorowitz570/RONBANK/releases/download/v0.1.0/" + DownloadName;
    public const string DownloadPage = "https://github.com/nhorowitz570/RONBANK/releases/tag/v0.1.0";

    public const string DllName = "dsound.dll";
    public const string SettingsName = "ronbank.ini";
    public const string Dll = GameFolders.Binaries + "/" + DllName;
    public const string Settings = GameFolders.Binaries + "/" + SettingsName;
    /// <summary>Written by ronbank at every start of the game. Leaves together with our copy.</summary>
    public const string Log = GameFolders.Binaries + "/ronbank.log";
    public const string ModBanks = GameFolders.Fmod + "/ModBanks";

    /// <summary>
    /// ASCII text inside every build of the loader. Other tools use the name dsound.dll too. It only says what a file
    /// claims to be; it is no proof that the file is harmless.
    /// </summary>
    public const string ContentMark = "ronbank loader";

    /// <summary>The real dll has 0.3 MB. Anything much bigger is something else and not worth reading.</summary>
    public const long MaxDllSize = 8L << 20;

    /// <summary>
    /// The builds that were looked at; the first is the one that is downloaded. A dll that is not in the list needs the player's
    /// explicit yes. 1.0.0 is on Nexus only: the source on GitHub is older, so the dll itself was compared with that of 0.1.0.
    /// </summary>
    public static IReadOnlyList<RonbankRelease> KnownReleases { get; } =
    [
        new("0.1.0", "740fe835c31b6808976e70e121120f4908916a7e840fbd749bd7eabf5fd02a5d", "5ef1ed744709877865abd8b865d5d6c886ede892d60cf34305560381f0710ea6"),
        new("1.0.0", "07f01d903d8d18baee3076d4df399a96662fd64e4c243c23d0552a468e673a1d", "4b74345b977dbeb7602bb3950482b27a55916b32088cebc1d72746378be94d37"),
    ];

    /// <summary>May a file of <see cref="FileKind.BankLoader"/> go there? Must hold for everything that is written.</summary>
    public static bool Fits(InstallTarget target) => target.Root == TargetRoot.Game && (Same(target.RelativePath, Dll) || Same(target.RelativePath, Settings));

    /// <summary>
    /// A bank that only plays with ronbank. It would also load unknown names directly in FMOD/Desktop, but those do not count:
    /// the game's own list grows with every new map, and old mods replace banks the game no longer has.
    /// </summary>
    public static bool NeedsLoader(InstallTarget target) => target.Root == TargetRoot.Game
        && target.RelativePath.EndsWith(".bank", StringComparison.OrdinalIgnoreCase) && target.RelativePath.StartsWith(ModBanks + "/", StringComparison.OrdinalIgnoreCase);

    private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
}

/// <param name="DllSha256">Lower case.</param>
/// <param name="ZipSha256">Of the zip it was published in, lower case.</param>
public sealed record RonbankRelease(string Version, string DllSha256, string ZipSha256);

/// <summary>What the dsound.dll beside the game's exe is.</summary>
public enum RonbankFound
{
    None,
    /// <summary>Our copy, by the engine's records.</summary>
    Managed,
    /// <summary>ronbank, put in by hand or by another manager. Used as it is, never replaced or removed.</summary>
    ByHand,
    /// <summary>Another tool that uses the same name, or a file that cannot be read. Never touched.</summary>
    OtherTool,
}

/// <param name="Game">What is in the game folder now.</param>
/// <param name="Loader">Our copy in the library, <see cref="IModStore.BankLoader"/>; null when there is none.</param>
/// <param name="NeededBy">Number of enabled mods with <see cref="ModPackage.NeedsRonbank"/>.</param>
public sealed record RonbankStatus(RonbankFound Game, ModPackage? Loader, int NeededBy)
{
    public static readonly RonbankStatus None = new(RonbankFound.None, null, 0);

    /// <summary>Sounds stay silent until the player gets ronbank: the moment for the download button.</summary>
    public bool IsMissing => NeededBy > 0 && Game == RonbankFound.None && Loader is null;

    /// <summary>Sounds stay silent because another tool has the place.</summary>
    public bool IsBlocked => NeededBy > 0 && Game == RonbankFound.OtherTool;
}

/// <summary>What is known about a ronbank in an archive, from the content of its dll.</summary>
/// <param name="Version">Of a known release; null when nobody looked at this build.</param>
public sealed record RonbankCheck(string? Version)
{
    public bool IsKnown => Version is not null;
}

/// <summary>Gets the known release of ronbank, when the player asks for it.</summary>
public interface IRonbankDownload
{
    /// <returns>The zip in <paramref name="folder"/>, checked to be exactly the known release.</returns>
    /// <exception cref="ManagerException">Not reachable or not the right file; Chinese, says what else can be done.</exception>
    Task<string> FetchAsync(string folder, IProgress<OperationProgress>? progress, CancellationToken ct);
}
