using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RonMods.Contracts;
using RonMods.Dialogs.Shell;

namespace RonMods.Dialogs.TakeOver;

/// <summary>
/// First which of the things in the game are to be taken over, then which of them are one mod. Two pages, because a tick means something else on
/// each. Nothing is changed before the window is closed with an answer.
/// </summary>
public sealed partial class TakeOverViewModel : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChoosing), nameof(StepText), nameof(PrimaryText))]
    private bool _isBinding;
    [ObservableProperty] private string _search = string.Empty;
    [ObservableProperty] private KindFilter _filter;
    /// <summary>Why the last click did nothing.</summary>
    [ObservableProperty] private string _hint = string.Empty;

    /// <summary>In the order of the first page; what was bound stands where its first part stood.</summary>
    private List<BindRow> _rows = [];

    public TakeOverViewModel(TakeOverPlan plan)
    {
        Choices = [.. plan.Mods.Where(m => m.SameAs is null).OrderBy(m => m.Kind == HandPlacedKind.Script ? 0 : 1).ThenBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase).Select(m => new ChoiceRow(m, Recount))];
        Filters = [new(Tr("全部"), null), new(Tr("只看脚本"), HandPlacedKind.Script), new(Tr("只看 pak"), HandPlacedKind.Pak)];
        _filter = Filters[0];
        var there = plan.Mods.Where(m => m.SameAs is not null).ToList();
        var remarks = new List<NoticeViewModel>
        {
            new(Tone.Warning, Tr("注意："), Tr("接下来会把游戏还原成原版：没有勾选的、不能接管的，都会从游戏里删掉，找不回来。删之前会再列出来让你确认。接管进来的 Mod 是停用的，先后顺序要重新排。"), []),
        };
        if (plan.Others.Count > 0)
            remarks.Add(new ListOf(Tone.Warning, Tr("不能接管："), Tr("这些也不属于原版游戏，但分不清属于哪个 Mod，还原时会删掉。想留着的话，先自己复制到别的地方。"), [.. plan.Others.Select(e => Format.TargetPath(TargetRoot.Game, e.Path) + (e.Path.EndsWith('/') && e.Files > 1 ? Trf($"（{e.Files} 个文件）") : string.Empty))], Trf($"看是哪些（{plan.Others.Sum(e => e.Files)} 个文件）")));
        if (there.Count > 0)
            remarks.Add(new ListOf(Tone.Info, Tr("已经有了："), Tr("这些和 Mod 库里的内容完全相同，不用再选。"), [.. there.Select(m => m.Name)], Trf($"看是哪 {there.Count} 个")));
        if (plan.Unread.Count > 0)
            remarks.Add(new(Tone.Warning, Tr("没有看到："), Tr("这些打不开、太深，或者是指向别处的链接，所以没有列出来。"), [.. plan.Unread.Select(p => Format.TargetPath(TargetRoot.Game, p))], 100));
        Remarks = remarks;
        Recount();
    }

    /// <summary>Null = cancelled.</summary>
    public event Action<IReadOnlyList<TakeOverMod>?>? CloseRequested;

    // ---- first page ----

    public IReadOnlyList<ChoiceRow> Choices { get; }
    public IReadOnlyList<NoticeViewModel> Remarks { get; }
    public bool IsChoosing => !IsBinding;
    public string StepText => IsBinding ? Tr("第 2 步，共 2 步") : Tr("第 1 步，共 2 步");
    public string CountText { get; private set; } = string.Empty;

    private IEnumerable<HandPlacedMod> Chosen => Choices.Where(c => c.IsChosen).Select(c => c.Mod);

    [RelayCommand] private void SelectAll() => TickAll(true);
    [RelayCommand] private void SelectNone() => TickAll(false);

    private void TickAll(bool chosen)
    {
        foreach (var choice in Choices) choice.IsChosen = chosen;
    }

    private void Recount()
    {
        if (Choices is null) return;
        var chosen = Chosen.ToList();
        CountText = Trf($"已选 {chosen.Count}/{Choices.Count} 个，{Format.Size(chosen.Sum(m => m.Size))}");
        Hint = string.Empty;
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(PrimaryText));
    }

    // ---- second page ----

    public IReadOnlyList<KindFilter> Filters { get; }
    public IReadOnlyList<BindRow> Rows { get; private set; } = [];
    public bool FindsNothing => Rows.Count == 0 && _rows.Count > 0;
    public IReadOnlyList<LikelyRow> Likely { get; private set; } = [];
    public bool HasLikely => Likely.Count > 0;
    public string Summary { get; private set; } = string.Empty;

    partial void OnSearchChanged(string value) => Show();
    partial void OnFilterChanged(KindFilter value) => Show();

    [RelayCommand]
    private void Bind()
    {
        var picked = _rows.Where(r => r.IsPicked).ToList();
        if (picked.Count < 2)
        {
            Hint = Tr("请至少勾选两项，再绑定。");
            return;
        }
        if (TakeOverMod.Clash(picked.SelectMany(r => r.Parts)) is { } twice)
        {
            Hint = Trf($"勾选的里面有两个 {twice}，在游戏里会放到同一个位置，不能绑在一起。");
            return;
        }
        BindRows(picked);
    }

    internal void BindRows(IReadOnlyList<BindRow> picked)
    {
        var at = _rows.IndexOf(picked[0]);
        // A name the player gave stays. Otherwise the folder of a script says best what it is.
        var name = picked.FirstOrDefault(r => r.IsBound)?.Name ?? (picked.FirstOrDefault(r => r.Parts[0].Kind == HandPlacedKind.Script) ?? picked[0]).Name;
        _rows[at] = new BindRow([.. picked.SelectMany(r => r.Parts)], name, this);
        _rows.RemoveAll(picked.Contains);
        foreach (var row in _rows) row.IsPicked = false;
        Show();
    }

    internal void Unbind(BindRow row)
    {
        var at = _rows.IndexOf(row);
        _rows.RemoveAt(at);
        _rows.InsertRange(at, row.Parts.Select(p => new BindRow([p], p.Name, this)));
        Show();
    }

    internal void Show()
    {
        Hint = string.Empty;
        var text = Search.Trim();
        Rows = [.. _rows.Where(r => (Filter.Kind is not { } kind || r.Parts.Any(p => p.Kind == kind))
            && (r.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase) || r.Parts.Any(p => p.Place.Contains(text, StringComparison.CurrentCultureIgnoreCase))))];
        var single = _rows.Where(r => !r.IsBound).ToDictionary(r => r.Parts[0]);
        Likely = [.. LikelyPairs.Find([.. single.Keys]).Where(g => TakeOverMod.Clash(g) is null).Select(g => new LikelyRow([.. g.Select(m => single[m])], this))];
        Summary = Trf($"接管后会多出 {_rows.Count} 个 Mod。");
        foreach (var property in new[] { nameof(Rows), nameof(FindsNothing), nameof(Likely), nameof(HasLikely), nameof(Summary) }) OnPropertyChanged(property);
    }

    // ---- buttons ----

    private bool AsksToBind => Chosen.Skip(1).Any();
    public string PrimaryText => IsBinding || (Chosen.Any() && !AsksToBind) ? Tr("开始接管") : Tr("下一步");

    [RelayCommand]
    private void Next()
    {
        if (!IsBinding)
        {
            if (!Chosen.Any())
            {
                Hint = Tr("请先勾选要接管的。");
                return;
            }
            // What was bound before a step back stays bound, as long as all of it is still chosen.
            var chosen = Chosen.ToList();
            var bound = _rows.Where(r => r.IsBound && r.Parts.All(chosen.Contains)).ToDictionary(r => r.Parts[0]);
            var inside = bound.Values.SelectMany(r => r.Parts).ToHashSet();
            _rows = [.. chosen.Where(m => bound.ContainsKey(m) || !inside.Contains(m)).Select(m => bound.GetValueOrDefault(m) ?? new BindRow([m], m.Name, this))];
            Show();
            if (AsksToBind)
            {
                IsBinding = true;
                return;
            }
        }
        if (_rows.FirstOrDefault(r => string.IsNullOrWhiteSpace(r.Name)) is not null)
        {
            Hint = Tr("有 Mod 的名称是空的，请先填上。");
            return;
        }
        CloseRequested?.Invoke([.. _rows.Select(r => new TakeOverMod(r.Name.Trim(), r.Parts))]);
    }

    [RelayCommand]
    private void Back()
    {
        Hint = string.Empty;
        IsBinding = false;
    }

    [RelayCommand] private void Cancel() => CloseRequested?.Invoke(null);

    /// <summary>None of them is wanted. The restore still asks before it deletes anything.</summary>
    [RelayCommand] private void Skip() => CloseRequested?.Invoke([]);
}

public sealed record KindFilter(string Text, HandPlacedKind? Kind);

/// <summary>What is said about one thing in the game on both pages.</summary>
internal static class Describe
{
    private const int MostFiles = 40;

    /// <summary>For a tip: a script can have hundreds.</summary>
    public static string Files(IReadOnlyList<HandPlacedMod> parts)
    {
        var files = parts.SelectMany(p => p.Files).Select(f => Format.TargetPath(TargetRoot.Game, f.Path)).ToList();
        return string.Join('\n', files.Take(MostFiles)) + (files.Count > MostFiles ? "\n" + Trf($"……共 {files.Count} 个文件") : string.Empty);
    }

    public static string Kind(HandPlacedKind kind) => kind == HandPlacedKind.Script ? Tr("脚本") : "pak";
    public static string Place(HandPlacedMod mod) => mod.Place.Replace('/', '\\') switch
    {
        // Nearly all of them are there, and what matters is at the end.
        var place when place.StartsWith(@"ReadyOrNot\Content\", StringComparison.OrdinalIgnoreCase) => place[@"ReadyOrNot\Content\".Length..],
        var place when place.StartsWith(@"ReadyOrNot\Binaries\", StringComparison.OrdinalIgnoreCase) => place[@"ReadyOrNot\Binaries\".Length..],
        var place => place,
    };
}

public sealed partial class ChoiceRow(HandPlacedMod mod, Action changed) : ObservableObject
{
    [ObservableProperty] private bool _isChosen;
    partial void OnIsChosenChanged(bool value) => changed();

    public HandPlacedMod Mod => mod;
    public string Name => mod.Name;
    public string Place => Describe.Place(mod);
    public string Detail => $"{Describe.Kind(mod.Kind)} · {Format.Size(mod.Size)}";
    public string Remark => mod.IsOff ? Tr("已停用") : string.Empty;
    public string AllFiles => Describe.Files([mod]);
    public bool HasRemark => Remark.Length > 0;
}

public sealed partial class BindRow(IReadOnlyList<HandPlacedMod> parts, string name, TakeOverViewModel owner) : ObservableObject
{
    private const int MostPlaces = 6;

    [ObservableProperty] private bool _isPicked;
    [ObservableProperty] private string _name = name;

    public IReadOnlyList<HandPlacedMod> Parts => parts;
    public bool IsBound => parts.Count > 1;
    public string Detail => $"{string.Join(" + ", parts.Select(p => Describe.Kind(p.Kind)).Distinct())} · {Format.Size(parts.Sum(p => p.Size))}";
    public string Places => string.Join('\n', parts.Take(MostPlaces).Select(Describe.Place)) + (parts.Count > MostPlaces ? "\n" + Trf($"……共 {parts.Count} 项") : string.Empty);
    public string AllFiles => Describe.Files(parts);
    /// <summary>Whoever binds something that is off to something that is on may not expect it to run.</summary>
    public string Remark => !parts.Any(p => p.IsOff) ? string.Empty : IsBound ? Tr("里面有已停用的，启用这个 Mod 后也会一起生效。") : Tr("已停用");
    public bool HasRemark => Remark.Length > 0;

    [RelayCommand] private void Unbind() => owner.Unbind(this);
}

public sealed partial class LikelyRow(IReadOnlyList<BindRow> rows, TakeOverViewModel owner)
{
    public string Text { get; } = string.Join(Tr("、"), rows.Select(r => r.Name));
    [RelayCommand] private void Bind() => owner.BindRows(rows);
}
