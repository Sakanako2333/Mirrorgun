using RonMods.Contracts;

namespace RonMods.Manager.Tests;

/// <summary>Mods that were installed two days ago, and a game that ran for the last time one hour ago.</summary>
public abstract class HealthTestBase : TestBase
{
    protected const string Win64 = GameFolders.Binaries + "/";
    protected const string Mods = @"D:\Game\ReadyOrNot\Binaries\Win64\ue4ss\Mods\";
    protected const string Exe = "ReadyOrNotSteam-Win64-Shipping";
    protected static readonly DateTimeOffset Now = DateTimeOffset.Now;
    protected static readonly DateTimeOffset LastRun = Now.AddHours(-1);

    protected ModPackage Mod(string name, double daysAgo, params (string, string)[] files)
    {
        var mod = W.Store.Seed(name, true, files);
        mod = mod with { ImportedAt = Now.AddDays(-daysAgo) };
        W.Store.UpdateMod(mod);
        return mod;
    }

    protected ModPackage Script(string name, double daysAgo = 2) => Mod(name, daysAgo, ($"Mods/{name}/Scripts/main.lua", "x"), ($"Mods/{name}/enabled.txt", ""));
    protected ModPackage Native(string name, double daysAgo = 2) => Mod(name, daysAgo, ($"Mods/{name}/dlls/main.dll", "x"), ($"Mods/{name}/enabled.txt", ""));
    protected ModPackage Pak(string name, double daysAgo = 2) => Mod(name, daysAgo, (name + ".pak", "X/" + name));

    protected void HasUe4ss() => W.Inspector.ByOthers = new Ue4ssState(Ue4ssOwner.ByHand, Ue4ssLayout.New, "4.0.0", Ue4ssProblem.None) { BpModLoader = BpModLoaderState.On };

    protected string Put(string relative, string content = "x")
    {
        var path = Path.Combine(W.Game.RootPath, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    protected static Ue4ssLog Ue4ss(string[] started, params Ue4ssError[] errors) => new(LastRun, "4.0.0", started, errors);
    protected static Ue4ssError Lua(string folder, string message) => new(folder, $@"[Lua] Error: {Mods}{folder}\Scripts\main.lua:12: {message}");
    protected static GameCrash Crash(double hoursAgo, string message = "Unhandled Exception: EXCEPTION_ACCESS_VIOLATION", int? after = 600, string place = "A", params string[] stack) =>
        new(Now.AddHours(-hoursAgo), message, after, stack.Length == 0 ? [Exe, Exe, Exe, "KERNEL32"] : stack, place, false);

    protected void Logs(Ue4ssLog? ue4ss = null, RonbankLog? ronbank = null, params GameCrash[] crashes) => W.Logs.Value = new GameLogs(ue4ss, ronbank, crashes);

    protected async Task<HealthReport> Check(bool apply = true)
    {
        await Start();
        if (apply) await Apply();
        var report = await M.CheckHealthAsync(Ct);
        // Holds for every report.
        Assert.Equal(Enum.GetValues<HealthArea>(), report.Items.Select(i => i.Area).Distinct());
        Assert.Equal(report.Items.OrderBy(i => i.Area).ThenByDescending(i => i.Level), report.Items);
        Assert.InRange(report.ForSharing.Length, 100, 30_000);
        Assert.InRange(report.Suspects.Count(s => s.Confidence == SuspectConfidence.Possible), 0, 3);
        // The window puts these labels in front itself, and the list can be shown in both directions.
        var texts = report.Items.Select(i => i.Message).Concat(report.Suspects.SelectMany(s => new[] { s.Problem, s.Evidence, s.Advice })).ToArray();
        Assert.All(texts, t => Assert.DoesNotMatch("^(问题|注意|依据|建议)[：:]|靠[上下]", t));
        Assert.DoesNotMatch("靠[上下]|后面的生效", report.ForSharing);
        return report;
    }

    protected static HealthItem One(HealthReport report, string part) => Assert.Single(report.Items, i => i.Message.Contains(part));
    protected static void None(HealthReport report, string part) => Assert.DoesNotContain(report.Items, i => i.Message.Contains(part));
}
