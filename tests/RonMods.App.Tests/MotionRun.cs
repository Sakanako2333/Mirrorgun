using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using RonMods.App.Demo;
using RonMods.Ui;

namespace RonMods.App.Tests;

/// <summary>"--motion &lt;folder&gt;": pictures of a little tour with their times (film.txt, for ffmpeg -f concat), to be made into a film.</summary>
internal static class MotionRun
{
    public static int Run(string folder)
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(Headless));
        session.Dispatch(async () => { await Tour(folder); return true; }, CancellationToken.None).GetAwaiter().GetResult();
        return 0;
    }

    private static async Task Tour(string folder)
    {
        Directory.CreateDirectory(folder);
        Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
        Motion.IsOn = true;
        var window = new MainWindow(new DemoManager(DemoOptions.Instant), new DemoDialogs(), new DemoPageOpener()) { Width = 1000, Height = 640 };
        window.Show();
        await Headless.WaitFor(() => window.Model.State is not null, "start");
        await MotionTests.RestAsync();
        var (clock, mouse) = (System.Diagnostics.Stopwatch.StartNew(), new Point(500, 500));
        var film = new List<(TimeSpan Time, WriteableBitmap Picture, Point Mouse)>();

        // Animations go by the real time, so the pictures are kept with theirs and written afterwards.
        async Task Film(int frames)
        {
            for (var end = clock.Elapsed + TimeSpan.FromSeconds(frames / 60.0); clock.Elapsed < end;)
            {
                await Headless.Settle();
                var picture = window.CaptureRenderedFrame()!;
                // No more than a screen shows
                if (film.Count > 0 && clock.Elapsed - film[^1].Time < TimeSpan.FromSeconds(1 / 60.0)) { picture.Dispose(); await Task.Delay(1); continue; }
                film.Add((clock.Elapsed, picture, mouse));
            }
        }
        async Task Go(Point to, int frames = 22)
        {
            var (from, begin, length) = (mouse, clock.Elapsed, frames / 60.0);
            for (double t = 0; t < 1;)
            {
                t = Math.Min(1, (clock.Elapsed - begin).TotalSeconds / length);
                mouse = from + (to - from) * (1 - Math.Pow(1 - t, 3));
                window.MouseMove(mouse);
                await Film(1);
            }
        }
        async Task Click(int after) { window.MouseDown(mouse, MouseButton.Left); await Film(3); window.MouseUp(mouse, MouseButton.Left); await Film(after); }
        Point On(string name) { var c = window.Find<Control>(name)!; return c.TranslatePoint(new Point(c.Bounds.Width / 2, c.Bounds.Height / 2), window)!.Value; }

        await Go(Gallery.OnName(window, 3)); await Go(Gallery.OnName(window, 7), 14);
        await Go(Gallery.OnName(window, 4).WithX(114)); await Click(26);
        await Go(Gallery.OnName(window, 5)); await Click(30);
        window.KeyPress(Key.Down, RawInputModifiers.Alt, PhysicalKey.ArrowDown, null); await Film(22);
        window.KeyPress(Key.Down, RawInputModifiers.Alt, PhysicalKey.ArrowDown, null); await Film(22);
        window.KeyPress(Key.Home, RawInputModifiers.Alt, PhysicalKey.Home, null); await Film(34);
        await Go(On("NoticesButton")); await Click(30); await Click(14);
        await Go(On("GroupsButton"), 30); await Click(34);
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null); await Film(6);
        await Go(On("SettingsButton"), 30); await Film(26);
        await Go(On("LaunchButton"), 30); await Film(20);
        Motion.IsOn = false;
        await using (var list = new StreamWriter(Path.Combine(folder, "film.txt")))
            foreach (var (n, (time, picture, at)) in film.Index())
            {
                // The headless platform draws no mouse.
                using var drawn = new RenderTargetBitmap(picture.PixelSize);
                using (var context = drawn.CreateDrawingContext())
                {
                    context.DrawImage(picture, new Rect(0, 0, 1000, 640));
                    context.DrawEllipse(new Avalonia.Media.SolidColorBrush(Avalonia.Media.Colors.White, 0.35), new Avalonia.Media.Pen(Avalonia.Media.Brushes.White, 1.5), at, 8, 8);
                }
                drawn.Save(Path.Combine(folder, $"{n:0000}.png"), PngBitmapEncoderOptions.Default);
                picture.Dispose();
                var until = n + 1 < film.Count ? film[n + 1].Time : time + TimeSpan.FromSeconds(1);
                await list.WriteLineAsync(FormattableString.Invariant($"file '{n:0000}.png'\nduration {(until - time).TotalSeconds:0.0000}"));
            }
        window.Model.Dispose();
        window.Hide();
    }
}
