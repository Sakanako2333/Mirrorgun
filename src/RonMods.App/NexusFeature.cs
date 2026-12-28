using RonMods.Contracts;
using RonMods.Nexus;

namespace RonMods.App;

/// <summary>
/// "Mod Manager Download". Nexus lets a published program do this only after it has been registered there, so ordinary builds
/// leave it out: no switch in the settings and no login. A build with -p:NexusTesting=true has both, with the personal key of
/// the person who tests it.
/// </summary>
internal sealed class NexusFeature(INexusLogins logins, NexusLinks links, LinkInbox inbox)
{
    public INexusLogins Logins { get; } = logins;
    public INexusLinks Links { get; } = links;
    public LinkInbox Inbox { get; } = inbox;

    /// <summary>Another program took the links since the last start.</summary>
    public bool LinksWereTaken { get; } = links.CheckAtStart();

    /// <summary>Before anything else at the start. True = the link is dealt with and this program ends.</summary>
    public static bool HandOver(string[] args, NexusLinks links, INexusLogins? logins, string dataRoot, Func<string, string, bool> send)
    {
        if (LinkIn(args) is not { } link) return false;
        // Whatever this program cannot use still belongs to somebody.
        if ((logins is null || NexusDownloads.Parse(link) is null) && links.PassOn(link)) return true;
        return logins is not null && send(dataRoot, link);
    }

    public static string? LinkIn(string[] args) => args is [NexusLinks.Argument, { Length: > 0 } link, ..] ? link : null;

    /// <summary>Null in ordinary builds.</summary>
    public static INexusLogins? FindLogins()
    {
#if NEXUS_TESTING
        return new TesterLogins();
#else
        return null;
#endif
    }

#if NEXUS_TESTING
    /// <summary>The variable is also read from the settings of the user: a browser that is open already does not pass on new ones.</summary>
    private sealed class TesterLogins : INexusLogins
    {
        private const string Name = "MIRRORGUN_NEXUS_KEY";
        public Task<NexusLogin?> GetAsync(CancellationToken ct) => Task.FromResult(
            (Environment.GetEnvironmentVariable(Name) ?? Environment.GetEnvironmentVariable(Name, EnvironmentVariableTarget.User))?.Trim() is { Length: > 0 } key ? new NexusLogin(key, true, null) : null);
    }
#endif
}
