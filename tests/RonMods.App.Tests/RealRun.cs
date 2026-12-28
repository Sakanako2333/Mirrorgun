using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.VisualTree;
using RonMods.Game;

namespace RonMods.App.Tests;

/// <summary>
/// "--real &lt;downloads&gt; &lt;pictures&gt;": the shipped composition with the real dialogs, against the sandbox named by the
/// RONMODS_* variables. Drops every archive, answers each dialog with Enter, applies, restores, and compares the game.
/// </summary>
internal static class RealRun
{
    public static int Run(string downloads, string pictures)
    {
        var paths = new AppPaths();
        var game = Environment.GetEnvironmentVariable("RONMODS_GAME");
        if (game is null || Environment.GetEnvironmentVariable("RONMODS_DATA") is null) { Console.Error.WriteLine("RONMODS_* is not set"); return 2; }
        Directory.CreateDirectory(pictures);
        var ok = false;
        Headless.Run(async () => ok = await RunAsync(paths, game, downloads, pictures)).GetAwaiter().GetResult();
        return ok ? 0 : 1;
    }

    private static async Task<bool> RunAsync(AppPaths paths, string game, string downloads, string pictures)
    {
        var before = Snapshot(game, paths.GameLocalAppData);
        Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
        var window = new MainWindow(Composition.CreateManager(paths), new Dialogs.Dialogs(), new Demo.DemoPageOpener(), ActivityLog.Open(paths.DataRoot)) { Width = 1440, Height = 900 };
        window.Show();
        await Headless.WaitFor(() => window.Model.State is not null, "start");
        Shot(window, pictures, "01-start");

        await Drive(window, window.Model.ImportPathsAsync(Directory.GetFiles(downloads).Order(StringComparer.Ordinal).ToArray()), pictures, "02-import");
        Shot(window, pictures, "03-imported");
        Console.WriteLine($"mods: {window.Model.State!.Mods.Count}, steps: {window.Model.State.PendingChanges}, conflicts: {window.Model.State.Conflicts.Conflicts.Count}");
        foreach (var m in window.Model.State.Mods) Console.WriteLine($"  {(m.Enabled ? "on " : "off")} {m.Mod.Name}  {string.Join(",", m.Mod.InstallFiles.Select(f => f.Kind).Distinct())}  overridden by [{string.Join(", ", m.OverriddenBy)}]");

        if (!await SortAsync(window, pictures)) return false;

        await Drive(window, window.Model.ReviewPendingCommand.ExecuteAsync(null), pictures, "04-apply");
        Shot(window, pictures, "05-applied");
        var applied = window.Model.State.Preview.NeedsApply == false && window.Model.State.Mods.All(m => m.Applied || m.Blocked is not null);
        Console.WriteLine($"applied: {applied}; notices: {string.Join(" | ", window.Model.State.Notices)}");
        foreach (var change in Diff(before, Snapshot(game, paths.GameLocalAppData))) Console.WriteLine("  " + change);

        // To look at the game folder with the mods in it.
        if (Environment.GetEnvironmentVariable("RONMODS_KEEP") is not null)
        {
            foreach (var row in window.Model.Rows.ToList())
            {
                window.Model.Selection.Clear();
                window.Model.Selection.Select(window.Model.Rows.IndexOf(row));
                await Headless.Settle();
                Shot(window, pictures, $"06-{row.Row.Order}");
            }
            window.Close();
            return applied;
        }

        await Drive(window, window.Model.RestoreAllCommand.ExecuteAsync(null), pictures, "06-restore", confirm: true);
        var left = Diff(before, Snapshot(game, paths.GameLocalAppData));
        Console.WriteLine(left.Count == 0 ? "restored: identical" : "NOT RESTORED:\n  " + string.Join("\n  ", left));
        window.Close();
        return applied && left.Count == 0;
    }

    /// <summary>Lets the other mod of the first pair win, with the mouse and the keyboard, and looks for it in the list.</summary>
    private static async Task<bool> SortAsync(MainWindow window, string pictures)
    {
        var sorting = window.Model.SortCommand.ExecuteAsync(null);
        await Headless.WaitFor(() => window.OwnedWindows.Count > 0 || sorting.IsCompleted, "the sort window");
        if (window.OwnedWindows.LastOrDefault() is not Dialogs.Order.SortWindow { DataContext: Dialogs.Order.SortViewModel model } dialog)
        {
            Console.WriteLine("NOT SORTED: no window, although the archives have mods with the same files");
            return false;
        }
        await Headless.Settle();
        var pair = model.Pairs[0];
        var (winner, loser) = pair.FirstWins ? (pair.Second, pair.First) : (pair.First, pair.Second);
        var other = dialog.GetVisualDescendants().OfType<RadioButton>().First(b => b.IsChecked == false && b.DataContext == pair);
        var at = other.TranslatePoint(new Point(12, other.Bounds.Height / 2), dialog)!.Value;
        dialog.MouseDown(at, MouseButton.Left);
        dialog.MouseUp(at, MouseButton.Left);
        await Headless.Settle();
        Shot(dialog, pictures, "03-sort");
        dialog.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        await Drive(window, sorting, pictures, "03-sorted");
        int Place(string name) => window.Model.State!.Mods.ToList().FindIndex(m => m.Mod.Name == name);
        var sorted = Place(winner) > Place(loser) && window.Model.State!.CanUndoSort;
        Console.WriteLine($"{(sorted ? "sorted" : "NOT SORTED")}: {winner} over {loser}");
        return sorted;
    }

    /// <summary>Answers every dialog until the operation is over.</summary>
    private static async Task Drive(Window window, Task operation, string pictures, string name, bool confirm = false)
    {
        var n = 0;
        for (var i = 0; !operation.IsCompleted; i++)
        {
            if (i > 6000) throw new TimeoutException(name);
            await Headless.Settle();
            if (window.OwnedWindows.LastOrDefault() is { } dialog)
            {
                Console.WriteLine($"{name}: [{dialog.Title}] {string.Join(" / ", dialog.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(t.Text)).Select(t => t.Text).Take(9))}");
                Shot(dialog, pictures, $"{name}-{++n:00}");
                // The safe button has the focus in a destructive question, so Enter would cancel: go to the other one first.
                if (confirm) dialog.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Content is "移除")?.Focus();
                dialog.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                await Headless.Settle();
                if (window.OwnedWindows.Contains(dialog) && n > 60) throw new TimeoutException("dialog does not close: " + dialog.Title);
            }
            await Task.Delay(5);
        }
        await operation;
        await Headless.Settle();
    }

    private static void Shot(Window window, string folder, string name)
    {
        using var frame = window.CaptureRenderedFrame();
        frame?.Save(Path.Combine(folder, name + ".png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
    }

    private static Dictionary<string, string> Snapshot(params string[] roots) => roots
        .SelectMany(r => Directory.EnumerateFileSystemEntries(r, "*", SearchOption.AllDirectories))
        .ToDictionary(p => p, p => Directory.Exists(p) ? "folder" : Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p))));

    private static List<string> Diff(Dictionary<string, string> a, Dictionary<string, string> b) =>
        [.. b.Where(x => !a.ContainsKey(x.Key) && x.Value != "folder").Select(x => "+ " + Short(x.Key)),
         .. a.Where(x => !b.ContainsKey(x.Key)).Select(x => "- " + Short(x.Key)),
         .. a.Where(x => b.TryGetValue(x.Key, out var v) && v != x.Value).Select(x => "* " + Short(x.Key))];

    private static string Short(string path) => path[(path.IndexOf("ReadyOrNot", StringComparison.Ordinal) is var i and >= 0 ? i : 0)..];
}
