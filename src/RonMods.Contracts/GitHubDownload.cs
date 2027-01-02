namespace RonMods.Contracts;

/// <summary>How GitHub downloads (UE4SS, ronbank, ReShade shaders, program updates) pick between GitHub and mirrors.</summary>
public enum GitHubMirrorMode
{
    /// <summary>Try GitHub directly first; fall back to mirrors when direct fails.</summary>
    Auto,
    /// <summary>Try mirrors first; fall back to GitHub directly when mirrors fail.</summary>
    MirrorFirst,
    /// <summary>Only use GitHub directly; never contact any mirror.</summary>
    DirectOnly,
}

/// <summary>Live preference for GitHub file downloads and signed program updates.</summary>
/// <param name="Mode">Fallback order between GitHub and mirrors.</param>
/// <param name="CustomMirror">Optional normalized HTTPS mirror prefix (e.g. "https://mirror.example.com/").</param>
public sealed record GitHubMirrorOptions(GitHubMirrorMode Mode = GitHubMirrorMode.Auto, string? CustomMirror = null)
{
    public static readonly GitHubMirrorOptions Default = new();
}

/// <summary>One candidate route for fetching a GitHub URL. Null prefix means direct access.</summary>
public sealed record GitHubRoute(string? MirrorPrefix)
{
    public bool IsMirror => MirrorPrefix is not null;

    /// <summary>Applies this route to a GitHub HTTPS URL. Non-mirror routes return <paramref name="original"/> unchanged.</summary>
    public Uri Apply(Uri original) => MirrorPrefix is null ? original : new Uri(MirrorPrefix + original.AbsoluteUri);
}

/// <summary>
/// Pure URL validation and route ordering for GitHub mirror fallback. Never opens network connections.
/// Only rewrites exact https://github.com/... URLs (never api.github.com, reshade.me, Nexus, or custom test hosts).
/// Every downloaded file is still verified against SHA-256 or the author's ECDSA P-256 signature by the caller.
/// </summary>
public static class GitHubMirrors
{
    public const string MirrorFirstCode = "mirror";
    public const string DirectOnlyCode = "direct";
    public const int MaxMirrorUrlLength = 256;

    /// <summary>Mainstream prefix-style HTTPS GitHub proxies tried after any custom mirror (or as fallback after direct).</summary>
    public static IReadOnlyList<string> BuiltIn { get; } =
    [
        "https://gh-proxy.com/",
        "https://gh-proxy.org/",
    ];

    public static GitHubMirrorMode ParseMode(string? code) => code?.Trim().ToLowerInvariant() switch
    {
        MirrorFirstCode => GitHubMirrorMode.MirrorFirst,
        DirectOnlyCode => GitHubMirrorMode.DirectOnly,
        _ => GitHubMirrorMode.Auto,
    };

    /// <summary>Null for the default (<see cref="GitHubMirrorMode.Auto"/>) so settings files omit it.</summary>
    public static string? ToCode(GitHubMirrorMode mode) => mode switch
    {
        GitHubMirrorMode.MirrorFirst => MirrorFirstCode,
        GitHubMirrorMode.DirectOnly => DirectOnlyCode,
        _ => null,
    };

    public static GitHubMirrorOptions FromSettings(AppSettings? settings)
    {
        if (settings is null) return GitHubMirrorOptions.Default;
        var mode = ParseMode(settings.GitHubMirrorMode);
        var custom = TryNormalizeMirror(settings.GitHubMirrorUrl, out var normalized, out _) ? normalized : null;
        return new GitHubMirrorOptions(mode, custom);
    }

    /// <summary>True only for https://github.com/... download URLs that may safely use a GitHub file proxy.</summary>
    public static bool CanUseMirror(Uri address) =>
        address.IsAbsoluteUri
        && string.Equals(address.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
        && string.Equals(address.Host, "github.com", StringComparison.OrdinalIgnoreCase)
        && address.IsDefaultPort;

    /// <summary>
    /// Validates and normalizes a user-supplied custom mirror prefix (e.g. "https://mirror.example.com/").
    /// Blank input is valid and yields a null normalized URL.
    /// </summary>
    public static bool TryNormalizeMirror(string? input, out string? normalized, out string? error)
    {
        normalized = null;
        error = null;
        if (string.IsNullOrWhiteSpace(input)) return true;

        var trimmed = input.Trim();
        if (trimmed.Length > MaxMirrorUrlLength)
        {
            error = Tr("镜像地址太长了，请检查是否填写了完整文件链接。");
            return false;
        }
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            error = Tr("镜像地址格式不对，请填写以 https:// 开头的网址，例如 https://gh-proxy.com/。");
            return false;
        }
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            error = Tr("镜像地址必须以 https:// 开头。");
            return false;
        }
        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            error = Tr("镜像地址不能包含用户名或密码。");
            return false;
        }
        if (!string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
        {
            error = Tr("镜像地址不能包含查询参数或 # 片段，请只填写前缀网址。");
            return false;
        }
        if (string.IsNullOrWhiteSpace(uri.Host) || uri.HostNameType == UriHostNameType.Unknown || uri.Port <= 0)
        {
            error = Tr("镜像地址里的域名无效，请检查后重试。");
            return false;
        }
        if (string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase)
            || string.Equals(uri.Host, "api.github.com", StringComparison.OrdinalIgnoreCase))
        {
            error = Tr("不需要把 GitHub 本身填成镜像，想直连请把线路改成“仅 GitHub 直连”。");
            return false;
        }

        // Preserve host, non-default port, and any base path prefix, always ending with '/'.
        var left = uri.GetLeftPart(UriPartial.Path);
        normalized = left.EndsWith('/') ? left : left + "/";
        return true;
    }

    /// <summary>
    /// Computes the ordered list of routes to attempt for <paramref name="original"/>.
    /// Non-GitHub URLs (reshade.me, api.github.com, local test servers, RONMODS_UPDATE_URL overrides) always get direct only.
    /// </summary>
    public static IReadOnlyList<GitHubRoute> Plan(Uri original, GitHubMirrorOptions? options, IReadOnlyList<string>? builtIn = null)
    {
        var direct = new GitHubRoute(null);
        if (!CanUseMirror(original)) return [direct];

        var effective = options ?? GitHubMirrorOptions.Default;
        if (effective.Mode == GitHubMirrorMode.DirectOnly) return [direct];

        var mirrors = new List<GitHubRoute>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddMirror(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return;
            if (!TryNormalizeMirror(raw, out var prefix, out _) || prefix is null) return;
            if (seen.Add(prefix)) mirrors.Add(new GitHubRoute(prefix));
        }

        AddMirror(effective.CustomMirror);
        foreach (var entry in builtIn ?? BuiltIn) AddMirror(entry);

        if (mirrors.Count == 0) return [direct];
        return effective.Mode == GitHubMirrorMode.MirrorFirst
            ? [.. mirrors, direct]
            : [direct, .. mirrors];
    }
}
