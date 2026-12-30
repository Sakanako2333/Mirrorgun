using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace RonMods.SandboxTool;

internal sealed partial class PresetRow(Preset preset, SandboxViewModel owner) : ObservableObject
{
    public Preset Preset => preset;
    public string Name => preset.Name;
    public string About => preset.About;
    [ObservableProperty] private bool _isCurrent;
    [RelayCommand] private Task Choose() => owner.ChooseAsync(this);
}

internal sealed partial class SandboxViewModel : ObservableObject, IDisposable
{
    private readonly Box _box;
    private readonly Func<Stream?> _scenes;
    private readonly Action _start;
    private FileStream? _hold;
    private PresetRow? _asked;

    public SandboxViewModel(Box box, Func<Stream?> scenes, Action start)
    {
        (_box, _scenes, _start) = (box, scenes, start);
        Presets = [.. Preset.All.Select(p => new PresetRow(p, this))];
        // The one that held it before is gone with its window.
        if (box.Preset is { Hold: not Hold.None }) TryHold();
        Refresh();
    }

    public IReadOnlyList<PresetRow> Presets { get; }
    public string Folder => _box.Root;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasPreset), nameof(StepsTitle), nameof(Steps))] private Preset? _current;
    public bool HasPreset => Current is not null;
    public string StepsTitle => Current is null ? "先选一个场景" : "怎么试：" + Current.Name;
    public string Steps => Current?.Steps ?? "点左边的一个场景，沙箱会准备好一个模拟的游戏，并打开 Mirrorgun。\n操作完回到这个窗口，点“比对”，看表现是否正常。";

    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanWork))] private bool _isBusy;
    public bool CanWork => !IsBusy;
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private string _message = string.Empty;
    /// <summary>What choosing a scene would throw away.</summary>
    [ObservableProperty] private string _question = string.Empty;
    [ObservableProperty] private bool _hasVortex;
    [ObservableProperty] private string _holdText = string.Empty;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasResult))] private Comparison? _result;
    public bool HasResult => Result is not null;

    /// <summary>Called again and again while the window is open: Mirrorgun is closed, or cleared something, without telling.</summary>
    public void Refresh()
    {
        if (IsBusy) return;
        Current = _box.Preset;
        IsRunning = _box.IsRunning;
        HasVortex = Current is not null && _box.HasVortex;
        HoldText = Current?.Hold is null or Hold.None || !File.Exists(_box.At(Box.HeldPak)) ? string.Empty : _hold is null ? "重新占用 CleanHUD" : "松开 CleanHUD";
        foreach (var row in Presets) row.IsCurrent = row.Preset == Current;
    }

    internal async Task ChooseAsync(PresetRow row)
    {
        if (IsBusy) return;
        Message = string.Empty;
        _asked = row;
        if (Current is null) await ResetAsync();
        else Question = $"换成“{row.Name}”会清掉现在这次的游戏、Mod 库和复制出来的文件，从头开始。";
    }

    [RelayCommand] private void Keep() => Question = string.Empty;

    [RelayCommand]
    private Task ResetAsync() => WorkAsync("正在准备场景…", () =>
    {
        using var scenes = _scenes() ?? throw new IOException("这个程序里没有场景。请用 tools/try-out.sh 打包。");
        if (_box.IsRunning) throw new IOException("请先关掉 Mirrorgun，再换场景或重来。");
        Release();
        _box.Reset(_asked!.Preset, scenes);
        if (_asked.Preset.Hold != Hold.None) _hold = _box.HoldPak(_asked.Preset.Hold);
        _start();
        return "场景已经准备好，Mirrorgun 正在打开。";
    }, () => Result = null);

    [RelayCommand]
    private void Open()
    {
        if (_box.IsRunning) { Message = "Mirrorgun 已经开着了。"; return; }
        try { _start(); Message = "Mirrorgun 正在打开。"; }
        catch (Exception e) when (Expected(e)) { Message = e.Message; }
    }

    [RelayCommand]
    private Task Compare() => WorkAsync("正在比对…", () =>
    {
        var result = Comparison.Of(_box, _hold is null ? null : Box.HeldPak);
        return result;
    }, result => { Result = result; return string.Empty; });

    [RelayCommand]
    private Task Purge() => WorkAsync("正在清除…", () => { _box.PurgeVortex(); return "已经像 Vortex 那样清除部署。回到 Mirrorgun，它应该会自动进入下一步。"; });

    [RelayCommand]
    private void ToggleHold()
    {
        if (_hold is not null) { Release(); Message = "已经松开 CleanHUD。"; }
        else Message = TryHold() ? "又占用了 CleanHUD。" : "没能占用 CleanHUD，可能 Mirrorgun 正在用它。";
        Refresh();
    }

    public bool IsHolding => _hold is not null;
    public string GameFolder => _box.GameRoot;

    private bool TryHold()
    {
        try { _hold = _box.HoldPak(_box.Preset!.Hold); return true; }
        catch (Exception e) when (Expected(e)) { return false; }
    }

    private void Release()
    {
        _hold?.Dispose();
        _hold = null;
    }

    private Task WorkAsync(string doing, Func<string> work, Action? after = null) => WorkAsync(doing, work, text => { after?.Invoke(); return text; });

    private async Task WorkAsync<T>(string doing, Func<T> work, Func<T, string> after)
    {
        if (IsBusy) return;
        (IsBusy, Question, Message) = (true, string.Empty, doing);
        try { Message = after(await Task.Run(work)); }
        catch (Exception e) when (Expected(e)) { Message = e.Message; }
        IsBusy = false;
        Refresh();
    }

    private static bool Expected(Exception e) => e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidDataException;

    public void Dispose() => Release();
}
