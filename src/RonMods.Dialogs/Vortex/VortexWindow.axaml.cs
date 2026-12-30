using Avalonia.Controls;
using Avalonia.Platform.Storage;
using RonMods.Dialogs.Shell;

namespace RonMods.Dialogs.Vortex;

public sealed partial class VortexWindow : DialogWindow
{
    public VortexWindow() => InitializeComponent();

    public VortexWindow(VortexViewModel model) : this()
    {
        DataContext = model;
        model.CloseRequested += archives => Close(archives);
        model.PickFolder = PickFolderAsync;
    }

    /// <summary>On a small screen the list is what has to stay in sight.</summary>
    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        RemarksScroll.MaxHeight = Math.Clamp(e.NewSize.Height - 400, 48, 200);
    }

    protected override Control? InitialFocus => SelectAllButton.IsEffectivelyVisible ? SelectAllButton : FolderButton;

    protected override void OnEscape() => Close(null);

    private async Task<string?> PickFolderAsync(string? startFolder)
    {
        var start = string.IsNullOrEmpty(startFolder) ? null : await StorageProvider.TryGetFolderFromPathAsync(startFolder);
        var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = Tr("选择 Vortex 的下载文件夹"), SuggestedStartLocation = start, AllowMultiple = false });
        return picked.Count == 0 ? null : picked[0].TryGetLocalPath();
    }
}
