using RonMods.Contracts;
using RonMods.Game;

namespace RonMods.App.Tests;

/// <summary>
/// "--look": starts the shipped composition on whatever game it finds and writes what it sees to the log. Imports and
/// applies nothing. RONMODS_DATA and RONMODS_LIBRARY have to be set, so that it leaves no trace in the player's own data.
/// </summary>
internal static class LookRun
{
    public static async Task<int> RunAsync()
    {
        if (Environment.GetEnvironmentVariable("RONMODS_DATA") is null || Environment.GetEnvironmentVariable("RONMODS_LIBRARY") is null)
        {
            Console.Error.WriteLine("RONMODS_DATA and RONMODS_LIBRARY are not set");
            return 2;
        }
        var paths = new AppPaths();
        var log = ActivityLog.Open(paths.DataRoot);
        var manager = LogProxy<IModManager>.Wrap(Composition.CreateManager(paths), log);
        await manager.StartAsync(CancellationToken.None);
        var plan = await manager.PlanFullResetAsync(CancellationToken.None);
        log.Write($"还原成原版会移走：{string.Join("\n  ", plan.ForeignFiles)}\n不会动：{string.Join("\n  ", plan.LeftAlone)}\n改过的游戏文件：{string.Join("、", plan.ModifiedGameFiles)}");
        Console.WriteLine(log.Folder);
        return 0;
    }
}
