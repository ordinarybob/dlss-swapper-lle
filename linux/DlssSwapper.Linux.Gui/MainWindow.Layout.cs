using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;

namespace DlssSwapper.Linux.Gui;

public sealed partial class MainWindow
{
    private bool _loadingFilter;

    private void UpdateHeaderLayout()
    {
        var narrow = ClientSize.Width < 720;
        var toolbar = this.FindControl<StackPanel>("GameToolbar")!;
        Grid.SetRow(toolbar, narrow ? 2 : 0);
        Grid.SetRowSpan(toolbar, narrow ? 1 : 2);
        Grid.SetColumn(toolbar, narrow ? 0 : 1);
        Grid.SetColumnSpan(toolbar, narrow ? 2 : 1);
        Grid.SetColumnSpan(this.FindControl<Grid>("GameSearchHost")!, narrow ? 2 : 1);
        var strip = this.FindControl<Grid>("SelectionStrip")!;
        strip.RowDefinitions = new RowDefinitions("Auto,Auto");
        var actions = this.FindControl<Border>("SelectionCommandsHost")!;
        var stacked = ClientSize.Width < 940;
        Grid.SetRow(actions, stacked ? 1 : 0);
        Grid.SetColumn(actions, stacked ? 0 : 1);
        Grid.SetColumnSpan(actions, stacked ? 2 : 1);
        actions.Margin = stacked ? new Thickness(0, 6, 0, 0) : new Thickness(8, 0, 0, 0);
    }

    private void FilterFlyout_Opening(object? sender, EventArgs e)
    {
        _loadingFilter = true;
        try
        {
            this.FindControl<CheckBox>("HideNonSwappableCheckBox")!.IsChecked = _library?.State.HideNonSwappableGames ?? true;
            this.FindControl<CheckBox>("ShowHiddenCheckBox")!.IsChecked = _includeHidden;
            this.FindControl<CheckBox>("GroupLibrariesCheckBox")!.IsChecked = _library?.State.GroupGameLibrariesTogether ?? true;
            this.FindControl<CheckBox>("OnlyOutdatedCheckBox")!.IsChecked = _filterOnlyOutdated;
            this.FindControl<CheckBox>("OnlyModifiedCheckBox")!.IsChecked = _filterOnlyModified;
            this.FindControl<CheckBox>("FilterDlssCheckBox")!.IsChecked = _filterFamilies.Contains("dlss");
            this.FindControl<CheckBox>("FilterDlssFgCheckBox")!.IsChecked = _filterFamilies.Contains("dlss_g");
            this.FindControl<CheckBox>("FilterDlssRrCheckBox")!.IsChecked = _filterFamilies.Contains("dlss_d");
            this.FindControl<CheckBox>("FilterFsr31CheckBox")!.IsChecked = _filterFamilies.Contains("fsr31");
            this.FindControl<CheckBox>("FilterXeSsCheckBox")!.IsChecked = _filterFamilies.Contains("xess");
            this.FindControl<CheckBox>("FilterStreamlineCheckBox")!.IsChecked = _filterFamilies.Contains("streamline");
            RefreshTagFilterCheckBoxesCore();
        }
        finally { _loadingFilter = false; }
    }

    internal void RefreshTagFilterCheckBoxes()
    {
        _loadingFilter = true;
        try { RefreshTagFilterCheckBoxesCore(); }
        finally { _loadingFilter = false; }
    }

    private void RefreshTagFilterCheckBoxesCore()
    {
        var panel = this.FindControl<StackPanel>("TagFilterPanel");
        if (panel is null) return;
        panel.Children.Clear();

        var untaggedBox = new CheckBox
        {
            Name = "FilterUntaggedCheckBox",
            Content = "Untagged",
            IsChecked = _filterIncludeUntagged,
        };
        untaggedBox.IsCheckedChanged += (_, _) =>
        {
            if (_loadingFilter || !_opened) return;
            _filterIncludeUntagged = untaggedBox.IsChecked == true;
            ApplyGameView();
        };
        panel.Children.Add(untaggedBox);

        var distinctTags = _library?.GetAllDistinctTags() ?? Array.Empty<string>();
        var allTags = new SortedSet<string>(distinctTags, StringComparer.OrdinalIgnoreCase);
        foreach (var selected in _filterSelectedTags)
        {
            allTags.Add(selected);
        }

        foreach (var tag in allTags)
        {
            var capturedTag = tag;
            var tagBox = new CheckBox
            {
                Content = capturedTag,
                Tag = capturedTag,
                IsChecked = _filterSelectedTags.Contains(capturedTag),
            };
            tagBox.IsCheckedChanged += (_, _) =>
            {
                if (_loadingFilter || !_opened) return;
                if (tagBox.IsChecked == true)
                {
                    _filterSelectedTags.Add(capturedTag);
                }
                else
                {
                    _filterSelectedTags.Remove(capturedTag);
                }
                ApplyGameView();
            };
            panel.Children.Add(tagBox);
        }
    }

    private void TriageFilter_Changed(object? sender, RoutedEventArgs e)
    {
        if (_loadingFilter || !_opened) return;
        _filterOnlyOutdated = this.FindControl<CheckBox>("OnlyOutdatedCheckBox")?.IsChecked == true;
        _filterOnlyModified = this.FindControl<CheckBox>("OnlyModifiedCheckBox")?.IsChecked == true;
        _filterFamilies.Clear();
        (string ControlName, string FamilyKey)[] familyControls =
        [
            ("FilterDlssCheckBox", "dlss"),
            ("FilterDlssFgCheckBox", "dlss_g"),
            ("FilterDlssRrCheckBox", "dlss_d"),
            ("FilterFsr31CheckBox", "fsr31"),
            ("FilterXeSsCheckBox", "xess"),
            ("FilterStreamlineCheckBox", "streamline"),
        ];
        foreach (var (controlName, familyKey) in familyControls)
        {
            if (this.FindControl<CheckBox>(controlName)?.IsChecked == true)
            {
                _filterFamilies.Add(familyKey);
            }
        }
        ApplyGameView();
    }

    private void ClearFilters_Click(object? sender, RoutedEventArgs e)
    {
        _loadingFilter = true;
        try
        {
            _filterOnlyOutdated = false;
            _filterOnlyModified = false;
            _filterFamilies.Clear();
            _filterSelectedTags.Clear();
            _filterIncludeUntagged = false;
            if (this.FindControl<CheckBox>("OnlyOutdatedCheckBox") is { } outdated) outdated.IsChecked = false;
            if (this.FindControl<CheckBox>("OnlyModifiedCheckBox") is { } modified) modified.IsChecked = false;
            if (this.FindControl<CheckBox>("FilterDlssCheckBox") is { } dlss) dlss.IsChecked = false;
            if (this.FindControl<CheckBox>("FilterDlssFgCheckBox") is { } dlssFg) dlssFg.IsChecked = false;
            if (this.FindControl<CheckBox>("FilterDlssRrCheckBox") is { } dlssRr) dlssRr.IsChecked = false;
            if (this.FindControl<CheckBox>("FilterFsr31CheckBox") is { } fsr) fsr.IsChecked = false;
            if (this.FindControl<CheckBox>("FilterXeSsCheckBox") is { } xess) xess.IsChecked = false;
            if (this.FindControl<CheckBox>("FilterStreamlineCheckBox") is { } sl) sl.IsChecked = false;
            RefreshTagFilterCheckBoxesCore();
        }
        finally { _loadingFilter = false; }
        ApplyGameView();
    }

    private void FilterOptions_Changed(object? sender, RoutedEventArgs e)
    {
        if (_loadingFilter || _library is null || !_opened) return;
        try
        {
            _library.UpdateState(state =>
            {
                state.HideNonSwappableGames = this.FindControl<CheckBox>("HideNonSwappableCheckBox")!.IsChecked == true;
                state.ShowHiddenGames = this.FindControl<CheckBox>("ShowHiddenCheckBox")!.IsChecked == true;
                state.GroupGameLibrariesTogether = this.FindControl<CheckBox>("GroupLibrariesCheckBox")!.IsChecked == true;
            });
            _includeHidden = _library.State.ShowHiddenGames;
            ApplyGameView();
        }
        catch (Exception error) { _viewModel.StatusText = error.Message; FilterFlyout_Opening(null, EventArgs.Empty); }
    }

    private async void RestoreAllExcluded_Click(object? sender, RoutedEventArgs e)
    {
        if (_viewModel.IsBusy || !TryGetLibrary(out var library)) return;
        try
        {
            if (!await new ConfirmationDialog(
                LanguageAppearance.Get("GamesPage_Refresh_RestoreExcluded_Title", "Restore excluded launcher games?"),
                LanguageAppearance.Get("GamesPage_Refresh_RestoreExcluded_Description", "Restore previously excluded launcher games and refresh the library. Manually removed games must be added again."),
                "").ShowDialog<bool>(this)) return;
            library.UpdateState(state => { state.ExcludedSteamAppIds.Clear(); state.ExcludedProviderGames.Clear(); });
            await RefreshLibraryAsync(runInitialDeepScan: false);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception error) { ReportActionError("Could not restore excluded games", error); }
    }
}
