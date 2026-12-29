using System.Diagnostics.CodeAnalysis;

namespace RonMods.App.ViewModels;

/// <summary>Opens a page in the player's browser. Behind an interface so that tests and the demo never do.</summary>
public interface IPageOpener
{
    /// <returns>False when the system could not open it.</returns>
    Task<bool> OpenAsync(Uri page);

    /// <summary>Opens a text file in the editor of Windows. Only for files that the manager named, see <see cref="Contracts.IModManager.FindDocumentAsync"/>.</summary>
    /// <returns>False when that did not work.</returns>
    Task<bool> OpenTextAsync(string file) => Task.FromResult(false);
}

public static class NexusPages
{
    public const string Host = "www.nexusmods.com";

    /// <summary>
    /// Looks like something from the Nexus site. Which addresses are really usable is the manager's decision, whose
    /// message is better than a guess here; this only tells an address from any other text.
    /// </summary>
    public static bool IsNexusAddress([NotNullWhen(true)] string? text)
    {
        text = text?.Trim();
        return !string.IsNullOrEmpty(text) && text.Length <= 2048 && !text.Any(char.IsWhiteSpace)
            && Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http"
            && uri.Host.ToLowerInvariant() is "www.nexusmods.com" or "nexusmods.com";
    }

    /// <summary>The only pages this program opens by itself. For links in the guides of authors see <see cref="MainViewModel.OpenLinkCommand"/>.</summary>
    public static bool MayOpen(Uri page) =>
        page is { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true, UserInfo.Length: 0 }
        && (page.Host == Host || page.AbsoluteUri is Contracts.Ue4ssPaths.DownloadPage or Contracts.RonbankPaths.DownloadPage or Contracts.ReShadePaths.DownloadPage or ProjectPages.Releases);
}
