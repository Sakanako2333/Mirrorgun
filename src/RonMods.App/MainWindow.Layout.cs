using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using RonMods.App.ViewModels;
using RonMods.Contracts;

namespace RonMods.App;

// The list and the panel beside it. The side bar has only icons, whose menus hold the filters, groups and tags.
public sealed partial class MainWindow
{
    private void InitializeLayout()
    {
        _model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MainViewModel.IsDetailFull)) ArrangeDetail();
            if (e.PropertyName is nameof(MainViewModel.Detail)) FollowDetail();
        };
        // After everybody else: an open list, a menu or a drag takes the key first.
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Handled || e.Key != Key.Escape || !_model.IsDetailFull) return;
            _model.IsDetailFull = false;
            e.Handled = true;
        });
        _model.Columns.Changed += ArrangeForWidth;
        var start = 0.0;
        DetailLine.Started += () => start = DetailPanel.Width;
        DetailLine.Moved += by => _model.Columns.ResizeDetail(start - by, ClientSize.Width);
        DetailLine.Ended += _model.Columns.Settle;
        DetailLine.ResetWanted += () => { _model.Columns.ResizeDetail(null, ClientSize.Width); _model.Columns.Settle(); };
        ArrangeForWidth();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ClientSizeProperty && _model is not null) ArrangeForWidth();
        if (change.Property == ClientSizeProperty || change.Property == WindowStateProperty) OnSizeChanged();
    }

    private void ArrangeForWidth()
    {
        var width = ClientSize.Width;
        DetailPanel.Width = _model.Columns.DetailWidth(width);
        // In a small window the search box needs the room.
        ProfilePanel.Width = width < 1160 ? 172 : 212;
    }

    // One filter at a time, so a click on one is the end of it. With the arrow keys the list stays open.
    private void OnFilterTapped(object? sender, TappedEventArgs e) => FilterRailButton.Flyout?.Hide();

    /// <summary>
    /// The panel fills the window or stands beside the list. It is one panel that moves, so what is typed or opened in it stays.
    /// The rest of the window is hidden, not covered, so that the keyboard cannot get lost behind it.
    /// </summary>
    private void ArrangeDetail()
    {
        var full = _model.IsDetailFull;
        if (full != DetailPage.IsVisible)
        {
            DetailSide.Child = null;
            DetailPageHost.Child = null;
            if (full) DetailPageHost.Child = DetailSingle;
            else DetailSide.Child = DetailSingle;
            Sidebar.IsVisible = MainArea.IsVisible = !full;
            DetailPage.IsVisible = full;
            DetailFullButton.IsVisible = DetailCloseButton.IsVisible = !full;
            if (full) LeaveFullButton.Focus();
            else if (_model.Rows.Count > 0) FocusRow(_model.Selection.SelectedIndex, NavigationMethod.Pointer);
        }
        var reading = full && _model.Detail is { HasDocuments: true };
        DocumentReader.IsVisible = reading;
        // Beside the text the facts are as wide as they are used to; without one they have the window to themselves.
        // The columns are changed, not replaced: with new ones the grid gives the text all the width it asks for, past the edge of the window.
        DetailSingle.ColumnDefinitions[0].Width = reading ? new GridLength(380) : GridLength.Star;
        DetailSingle.ColumnDefinitions[1].Width = reading ? GridLength.Star : GridLength.Auto;
        DetailFacts.Width = full && !reading ? 760 : double.NaN;
        DetailFacts.HorizontalAlignment = full && !reading ? Avalonia.Layout.HorizontalAlignment.Left : Avalonia.Layout.HorizontalAlignment.Stretch;
        DocumentPanel.IsVisible = !full && _model.Detail is { HasDocuments: true };
    }

    private DetailViewModel? _followed;

    /// <summary>The documents are read a moment after the mod was selected.</summary>
    private void FollowDetail()
    {
        if (_followed is not null) _followed.PropertyChanged -= OnDetailChanged;
        _followed = _model.Detail;
        if (_followed is not null) _followed.PropertyChanged += OnDetailChanged;
        ArrangeDetail();
    }

    private void OnDetailChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DetailViewModel.HasDocuments)) ArrangeDetail();
        if (e.PropertyName == nameof(DetailViewModel.SelectedDocument)) DocumentScroll.Offset = default;
    }

    private void OnCloseDetail(object? sender, RoutedEventArgs e)
    {
        var index = _model.Selection.SelectedIndex;
        _model.ClearSelectionCommand.Execute(null);
        // The button is gone now; the keyboard goes on in the list.
        if (_model.Rows.Count > 0) FocusRow(index, NavigationMethod.Pointer);
    }
}
