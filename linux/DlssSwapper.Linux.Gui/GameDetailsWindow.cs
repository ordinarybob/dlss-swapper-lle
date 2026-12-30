using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using DlssSwapper.Linux.Cli.Core;
using DlssSwapper.Linux.Gui.ViewModels;

namespace DlssSwapper.Linux.Gui;

public enum GameDetailsAction { Launch, LaunchSetup, Notes, History, Favorite, Reload, Hide, Cover, UpdateLatest, Streamline, Restore, Remove, ScanDetails, EditTags }

public sealed class GameDetailsWindow : Window
{
    private readonly GameRowViewModel _game;
    private readonly Dictionary<DllType, Button> _versions = [];
    private readonly Dictionary<DlssPresetFamily, ComboBox> _presetPickers = [];
    private readonly WrapPanel _actions = new() { Orientation = Orientation.Horizontal };
    private readonly WrapPanel _icons = new() { Orientation = Orientation.Horizontal };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Func<GameDetailsAction, Task> _action;
    private readonly Func<DllType, Task> _chooseVersion;
    private readonly Action<DlssPresetSelection>? _savePresets;
    private readonly Func<Task<string>>? _syncSteamLaunchOptionsAction;
    private readonly DlssPresetSelection _gamePresets;
    private readonly DlssPresetSelection _globalPresets;
    private readonly TextBox _tagsText;
    private readonly Button _editTags;
    private readonly TextBox _steamLaunchOptions;
    private readonly Button _copySteamLaunchOptions;
    private readonly Button? _syncSteamLaunchOptions;
    private readonly TextBox _name;
    private readonly Button _favorite;
    private readonly Button _hide;
    private bool _loadingPresets;
    private bool _busy;

    public GameDetailsWindow(GameRowViewModel game, bool manual, Action<string> saveTitle,
        Func<GameDetailsAction, Task> action, Func<DllType, Task> chooseVersion,
        DlssPresetSelection? gamePresets = null, DlssPresetSelection? globalPresets = null,
        Action<DlssPresetSelection>? savePresets = null,
        Func<Task<string>>? syncSteamLaunchOptions = null)
    {
        _game = game; _action = action; _chooseVersion = chooseVersion;
        _gamePresets = gamePresets?.Clone() ?? new DlssPresetSelection();
        _globalPresets = globalPresets?.Clone() ?? new DlssPresetSelection();
        _savePresets = savePresets;
        _syncSteamLaunchOptionsAction = syncSteamLaunchOptions;
        Title = game.Name; Width = 900; Height = 820; MinWidth = 640; MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var root = new Grid { RowDefinitions = new("*,Auto"), Margin = new Thickness(24), RowSpacing = 14 };
        var body = new Grid { ColumnDefinitions = new("180,*"), ColumnSpacing = 20 };
        var cover = new Image { Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Top };
        cover.Bind(Image.SourceProperty, new Avalonia.Data.Binding(nameof(GameRowViewModel.CoverImage)) { Source = game });
        body.Children.Add(cover);
        var fields = new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 18, 0) };
        fields.Children.Add(Label("General_Name", "Name"));
        var nameRow = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 8 };
        _name = new TextBox { Text = game.Name, IsReadOnly = !manual };
        nameRow.Children.Add(_name);
        var save = new Button { Content = L("General_Save", "Save"), IsVisible = manual, IsEnabled = false };
        Grid.SetColumn(save, 1); nameRow.Children.Add(save); fields.Children.Add(nameRow);
        _name.TextChanged += (_, _) => save.IsEnabled = !string.IsNullOrWhiteSpace(_name.Text) && _name.Text != _game.Name;
        save.Click += (_, _) =>
        {
            try { saveTitle(_name.Text!.Trim()); Title = _game.Name; save.IsEnabled = false; ShowStatus(""); }
            catch (Exception error) { ShowStatus(error.Message); }
        };
        fields.Children.Add(Label("GamePage_InstallPath", "Install path"));
        var pathRow = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 8 };
        pathRow.Children.Add(new TextBox { Text = game.RootPath, IsReadOnly = true });
        var open = new Button { Content = L("General_OpenFolder", "Open folder") };
        open.Click += (_, _) =>
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(game.RootPath) { UseShellExecute = true })?.Dispose(); }
            catch (Exception error) { ShowStatus(error.Message); }
        };
        Grid.SetColumn(open, 1); pathRow.Children.Add(open); fields.Children.Add(pathRow);
        fields.Children.Add(new TextBlock { Text = "Tags", FontWeight = FontWeight.SemiBold });
        var tagsRow = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 8 };
        _tagsText = new TextBox
        {
            Name = "GameTagsTextBox",
            IsReadOnly = true,
            PlaceholderText = "No tags",
        };
        AutomationProperties.SetName(_tagsText, "Tags");
        _editTags = new Button
        {
            Name = "EditTagsButton",
            Content = "Edit tags…",
        };
        _editTags.Click += async (_, _) => await RunAsync(() => _action(GameDetailsAction.EditTags));
        tagsRow.Children.Add(_tagsText);
        Grid.SetColumn(_editTags, 1);
        tagsRow.Children.Add(_editTags);
        fields.Children.Add(tagsRow);
        var families = new Grid { ColumnDefinitions = new("*,*"), ColumnSpacing = 16, RowSpacing = 12, Margin = new Thickness(0, 8, 0, 8) };
        for (var i = 0; i < DllTypes.All.Count; i++)
        {
            if (i % 2 == 0) families.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var family = DllTypes.All[i];
            var cell = new StackPanel { Spacing = 4 };
            cell.Children.Add(new TextBlock { Text = family.DisplayName, FontWeight = FontWeight.SemiBold });
            var button = new Button { HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Tag = family.Type };
            button.Click += async (_, _) => await RunAsync(() => _chooseVersion(family.Type));
            _versions.Add(family.Type, button); cell.Children.Add(button);
            Grid.SetRow(cell, i / 2); Grid.SetColumn(cell, i % 2); families.Children.Add(cell);
        }
        fields.Children.Add(families);
        var presetPanel = new StackPanel { Spacing = 8 };
        presetPanel.Children.Add(new TextBlock { Text = "DLSS Presets (dxvk-nvapi)", FontWeight = FontWeight.SemiBold, FontSize = 15 });
        var presetGrid = new Grid { ColumnDefinitions = new("*,*,*"), RowDefinitions = new("Auto,Auto,Auto"), ColumnSpacing = 12, RowSpacing = 6 };
        (DlssPresetFamily Family, string Label, string ControlName)[] presetDefinitions =
        [
            (DlssPresetFamily.SuperResolution, "Super Resolution", "PresetSuperResolutionComboBox"),
            (DlssPresetFamily.RayReconstruction, "Ray Reconstruction", "PresetRayReconstructionComboBox"),
            (DlssPresetFamily.FrameGeneration, "Frame Generation", "PresetFrameGenerationComboBox"),
        ];
        var presetCells = new List<Control>();
        for (var i = 0; i < presetDefinitions.Length; i++)
        {
            var definition = presetDefinitions[i];
            var cell = new StackPanel { Spacing = 4 };
            cell.Children.Add(new TextBlock { Text = definition.Label, FontSize = 12 });
            var choices = DlssPresetUi.CreatePerGameChoices(definition.Family);
            var picker = new ComboBox
            {
                Name = definition.ControlName,
                Tag = definition.Family,
                ItemsSource = choices,
                SelectedIndex = DlssPresetUi.FindChoiceIndex(choices, DlssPresetUi.GetValue(_gamePresets, definition.Family)),
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            AutomationProperties.SetName(picker, $"DLSS {definition.Label} preset");
            picker.SelectionChanged += (_, _) => OnPresetSelectionChanged(definition.Family, picker);
            _presetPickers[definition.Family] = picker;
            cell.Children.Add(picker);
            Grid.SetColumn(cell, i);
            Grid.SetRow(cell, 0);
            presetGrid.Children.Add(cell);
            presetCells.Add(cell);
        }
        presetPanel.Children.Add(presetGrid);
        _steamLaunchOptions = new TextBox
        {
            Name = "SteamLaunchOptionsTextBox",
            IsReadOnly = true,
            FontFamily = new FontFamily("Monospace"),
            PlaceholderText = "No DLSS preset override active",
        };
        AutomationProperties.SetName(_steamLaunchOptions, "Steam launch options");
        presetPanel.Children.Add(_steamLaunchOptions);
        var launchActions = new WrapPanel { Orientation = Orientation.Horizontal };
        _copySteamLaunchOptions = new Button
        {
            Name = "CopySteamLaunchOptionsButton",
            Content = "Copy Steam launch options",
            Margin = new Thickness(0, 0, 8, 4),
        };
        _copySteamLaunchOptions.Click += async (_, _) => await CopySteamLaunchOptionsAsync();
        launchActions.Children.Add(_copySteamLaunchOptions);
        if (!string.IsNullOrWhiteSpace(game.Game.SteamAppId))
        {
            _syncSteamLaunchOptions = new Button
            {
                Name = "SyncSteamLaunchOptionsButton",
                Content = "Sync to Steam Launch Options",
                Margin = new Thickness(0, 0, 8, 4),
            };
            _syncSteamLaunchOptions.Click += async (_, _) => await SyncSteamLaunchOptionsAsync();
            launchActions.Children.Add(_syncSteamLaunchOptions);
        }
        presetPanel.Children.Add(launchActions);
        presetPanel.Children.Add(new TextBlock
        {
            Text = "Wine, Proton, and provider launches started from LLE apply these presets automatically. For Steam, copy or sync the launch options above into Steam Properties (close Steam before syncing).",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Opacity = 0.85,
        });
        var presetCard = new Border { Classes = { "card" }, Margin = new Thickness(0, 4, 0, 4), Child = presetPanel };
        fields.Children.Add(presetCard);
        UpdateSteamLaunchOptionsPreview();
        var scroll = new ScrollViewer { Content = fields, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        Grid.SetColumn(scroll, 1); body.Children.Add(scroll); root.Children.Add(body);
        SizeChanged += (_, _) =>
        {
            var wide = ClientSize.Width >= 780;
            body.ColumnDefinitions[0].Width = new GridLength(wide ? 180 : 0);
            cover.IsVisible = wide;
            body.ColumnSpacing = wide ? 20 : 0;

            var widePresets = ClientSize.Width >= 820;
            presetGrid.ColumnDefinitions = widePresets ? new ColumnDefinitions("*,*,*") : new ColumnDefinitions("*");
            for (var i = 0; i < presetCells.Count; i++)
            {
                Grid.SetColumn(presetCells[i], widePresets ? i : 0);
                Grid.SetRow(presetCells[i], widePresets ? 0 : i);
            }
        };
        Add(GameDetailsAction.Launch, "GamePage_Launch", "Launch");
        if (manual || game.Game.ProviderLaunchChoices.Count > 0) Add(GameDetailsAction.LaunchSetup, "Linux_Xaml_50", "Launch setup");
        Add(GameDetailsAction.Notes, "GamePage_Notes", "Notes");
        Add(GameDetailsAction.History, "GamePage_History", "History");
        _favorite = Add(GameDetailsAction.Favorite, "GamePage_Favorite", "Favorite");
        Add(GameDetailsAction.Reload, "General_Reload", "Reload");
        _hide = Add(GameDetailsAction.Hide, "GamePage_Hide", "Hide");
        Add(GameDetailsAction.Cover, "Linux_AddCover", "Add custom cover");
        Add(GameDetailsAction.UpdateLatest, "GamesPage_Batch_UpdateDetectedDllsToLatest", "Update detected DLLs to latest");
        Add(GameDetailsAction.Streamline, "Linux_Xaml_55", "Streamline components (experimental)");
        Add(GameDetailsAction.Restore, "Linux_Xaml_53", "Restore original DLLs…");
        Add(GameDetailsAction.ScanDetails, "Linux_Xaml_52", "Scan details");
        Add(GameDetailsAction.Remove, "General_Remove", "Remove");
        var close = new Button { Content = L("General_Close", "Close"), IsCancel = true, MinWidth = 88, VerticalAlignment = VerticalAlignment.Center };
        close.Click += (_, _) => { if (!_busy) Close(); };
        var topFooterRow = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 8 };
        topFooterRow.Children.Add(_icons);
        Grid.SetColumn(close, 1);
        topFooterRow.Children.Add(close);
        var statusScroll = new ScrollViewer
        {
            Content = _status,
            MaxHeight = 64,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        };
        _status.IsVisible = false;
        var footer = new StackPanel { Spacing = 8 };
        footer.Children.Add(statusScroll);
        footer.Children.Add(topFooterRow);
        footer.Children.Add(_actions);
        Grid.SetRow(footer, 1); root.Children.Add(footer); Content = root;
        Closing += (_, e) => e.Cancel = _busy;
        Refresh();
    }

    private Button Add(GameDetailsAction action, string key, string fallback)
    {
        var button = new Button { Content = L(key, fallback), Margin = new Thickness(0, 0, 6, 4), Tag = action };
        var geometry = action switch
        {
            GameDetailsAction.Launch => "M6,3 L21,12 L6,21 Z",
            GameDetailsAction.Notes => "M4,3 H20 V21 H4 Z M8,8 H16 M8,12 H16 M8,16 H13",
            GameDetailsAction.History => "M4,6 A9,9 0 1 1 3,15 M4,2 V7 H9 M12,7 V12 L16,15",
            GameDetailsAction.Favorite => "M12,2 L15,8 L22,9 L17,14 L18,22 L12,18 L6,22 L7,14 L2,9 L9,8 Z",
            GameDetailsAction.Reload => "M20,7 V12 H15 M20,12 A8,8 0 1 0 18,17",
            GameDetailsAction.Hide => "M2,12 Q12,0 22,12 Q12,24 2,12 M12,8 A4,4 0 1 0 12,16 A4,4 0 1 0 12,8",
            GameDetailsAction.Cover => "M3,3 H21 V21 H3 Z M3,17 L9,10 L14,16 L17,12 L21,17 M16,6 L17,7",
            _ => null
        };
        if (geometry is not null)
        {
            button.Width = 40; button.MinWidth = 40; button.Height = 36; button.Padding = new Thickness(8);
            var icon = new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse(geometry), Stretch = Stretch.Uniform, Width = 20, Height = 20, StrokeThickness = 1.5 };
            icon.Bind(Avalonia.Controls.Shapes.Shape.StrokeProperty, button.GetObservable(ForegroundProperty));
            button.Content = icon;
            ToolTip.SetTip(button, L(key, fallback));
            Avalonia.Automation.AutomationProperties.SetName(button, L(key, fallback));
        }
        button.Click += async (_, _) => await RunAsync(() => _action(action));
        (geometry is not null ? _icons : _actions).Children.Add(button); return button;
    }

    internal void ShowStatus(string? message)
    {
        var text = message ?? string.Empty;
        _status.Text = text;
        _status.IsVisible = !string.IsNullOrWhiteSpace(text);
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (_busy) return;
        _busy = true; _actions.IsEnabled = false; _icons.IsEnabled = false;
        _editTags.IsEnabled = false;
        if (_syncSteamLaunchOptions is not null) _syncSteamLaunchOptions.IsEnabled = false;
        foreach (var button in _versions.Values) button.IsEnabled = false;
        foreach (var picker in _presetPickers.Values) picker.IsEnabled = false;
        try { await action(); }
        catch (Exception error) { ShowStatus(error.Message); }
        finally { _busy = false; _actions.IsEnabled = true; _icons.IsEnabled = true; Refresh(); }
    }

    private void OnPresetSelectionChanged(DlssPresetFamily family, ComboBox picker)
    {
        if (_loadingPresets || picker.SelectedItem is not DlssPresetChoice choice) return;
        var previous = DlssPresetUi.GetValue(_gamePresets, family);
        try
        {
            DlssPresetUi.SetValue(_gamePresets, family, choice.Value);
            _savePresets?.Invoke(_gamePresets.Clone());
            UpdateSteamLaunchOptionsPreview();
            ShowStatus(string.Empty);
        }
        catch (Exception error)
        {
            DlssPresetUi.SetValue(_gamePresets, family, previous);
            _loadingPresets = true;
            try
            {
                if (picker.ItemsSource is IReadOnlyList<DlssPresetChoice> choices)
                {
                    picker.SelectedIndex = DlssPresetUi.FindChoiceIndex(choices, previous);
                }
            }
            finally { _loadingPresets = false; }
            UpdateSteamLaunchOptionsPreview();
            ShowStatus($"Could not save DLSS preset: {error.Message}");
        }
    }

    private void UpdateSteamLaunchOptionsPreview()
    {
        var effective = LinuxDlssPresets.ResolveEffective(_gamePresets, _globalPresets);
        var options = LinuxDlssPresets.BuildSteamLaunchOptions(effective);
        _steamLaunchOptions.Text = options;
        _copySteamLaunchOptions.IsEnabled = !string.IsNullOrEmpty(options);
    }

    private async Task CopySteamLaunchOptionsAsync()
    {
        var text = _steamLaunchOptions.Text ?? string.Empty;
        if (string.IsNullOrEmpty(text)) return;
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null)
            {
                ShowStatus("Clipboard is unavailable.");
                return;
            }
            await clipboard.SetTextAsync(text);
            ShowStatus("Copied Steam launch options.");
        }
        catch (Exception error)
        {
            ShowStatus($"Could not copy Steam launch options: {error.Message}");
        }
    }

    private async Task SyncSteamLaunchOptionsAsync()
    {
        if (_busy) return;
        if (_syncSteamLaunchOptionsAction is null)
        {
            ShowStatus("Steam Launch Options sync is unavailable.");
            return;
        }

        await RunAsync(async () =>
        {
            ShowStatus(await _syncSteamLaunchOptionsAction());
        });
    }

    public void Refresh()
    {
        Title = _game.Name;
        _tagsText.Text = _game.HasTags ? string.Join(", ", _game.Tags) : string.Empty;
        _editTags.IsEnabled = !_busy;
        if (_syncSteamLaunchOptions is not null) _syncSteamLaunchOptions.IsEnabled = !_busy;
        ToolTip.SetTip(_favorite, _game.FavoriteActionText); ToolTip.SetTip(_hide, _game.HideActionText);
        Avalonia.Automation.AutomationProperties.SetName(_favorite, _game.FavoriteActionText);
        Avalonia.Automation.AutomationProperties.SetName(_hide, _game.HideActionText);
        _favorite.Classes.Set("commandActive", _game.IsFavorite);
        _hide.Classes.Set("commandActive", _game.IsHidden);
        if (_favorite.Content is Avalonia.Controls.Shapes.Path favIcon)
        {
            if (_game.IsFavorite)
            {
                favIcon[!Avalonia.Controls.Shapes.Shape.StrokeProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("LleFavoriteBrush");
                favIcon[!Avalonia.Controls.Shapes.Shape.FillProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("LleFavoriteBrush");
            }
            else
            {
                favIcon.Bind(Avalonia.Controls.Shapes.Shape.StrokeProperty, _favorite.GetObservable(ForegroundProperty));
                favIcon.Fill = null;
            }
        }
        foreach (var (type, button) in _versions)
        {
            var dlls = _game.ScanResult?.Dlls.Where(file => file.Type == type).ToArray() ?? [];
            button.Content = dlls.Length == 0 ? L("General_NotFound", "Not found")
                : string.Join(", ", dlls.Select(file => file.Version).Distinct()) + "  ▾";
            button.IsEnabled = !_busy && dlls.Length > 0;
            ToolTip.SetTip(button, string.Join("\n", dlls.Select(file => file.Path)));
        }
        foreach (var picker in _presetPickers.Values) picker.IsEnabled = !_busy;
    }

    internal void CloseAfterRemoval()
    {
        _busy = false;
        Close();
    }

    private static string L(string key, string fallback) => LanguageAppearance.Get(key, fallback);
    private static TextBlock Label(string key, string fallback) => new() { Text = L(key, fallback), FontWeight = FontWeight.SemiBold };
}
