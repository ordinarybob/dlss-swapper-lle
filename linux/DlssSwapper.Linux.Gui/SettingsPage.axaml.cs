using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Platform.Storage;
using DlssSwapper.Linux.Cli.Core;
using DlssSwapper.Linux.Cli.Platform;
using DlssSwapper.Shared;
using ResponsiveGridLayout = DlssSwapper.Linux.Cli.Core.ResponsiveGridLayout;

namespace DlssSwapper.Linux.Gui;

public sealed partial class SettingsPage : UserControl
{
    public event Action<bool>? Finished;
    public event Action? Changed;
    private bool _liveSettings;
    private bool _savingLive;
    private Window DialogOwner => TopLevel.GetTopLevel(this) as Window
        ?? throw new InvalidOperationException("Settings must be attached to a window.");
    private IStorageProvider StorageProvider => DialogOwner.StorageProvider;
    private Avalonia.Input.Platform.IClipboard? Clipboard => DialogOwner.Clipboard;
    private Avalonia.Platform.Storage.ILauncher Launcher => DialogOwner.Launcher;
    private PersistentLibrary? _library;
    private readonly CheckBox _hddMode;
    private readonly NumericUpDown _gridCardSize;
    private readonly TextBox _mediaWikiEndpoint;
    private readonly TextBox _mediaWikiHost;
    private readonly TextBox _customPatterns;
    private readonly TextBox _additionalSteamRoots;
    private readonly TextBlock _validation;
    private readonly Func<CancellationToken, Task<string>>? _checkForUpdates;
    private readonly Func<CancellationToken, Task<string>>? _syncSteamPresets;

    public bool WasReset { get; private set; }
    public bool DiscoverySettingsChanged { get; private set; }

    public bool ConsumeDiscoverySettingsChanged()
    {
        var changed = DiscoverySettingsChanged;
        DiscoverySettingsChanged = false;
        return changed;
    }

    public SettingsPage()
    {
        AvaloniaXamlLoader.Load(this);
        _hddMode = FindRequired<CheckBox>("HddModeCheckBox");
        _gridCardSize = FindRequired<NumericUpDown>("GridCardSizeInput");
        _mediaWikiEndpoint = FindRequired<TextBox>("MediaWikiEndpointTextBox");
        _mediaWikiHost = FindRequired<TextBox>("MediaWikiHostTextBox");
        _customPatterns = FindRequired<TextBox>("CustomPatternsTextBox");
        _additionalSteamRoots = FindRequired<TextBox>("AdditionalSteamRootsTextBox");
        _validation = FindRequired<TextBlock>("ValidationTextBlock");
        _hddMode.IsCheckedChanged += (_, _) => { ResetScanArtwork(); FindRequired<NumericUpDown>("BatchConcurrencyInput").Value = 15; FindRequired<NumericUpDown>("UiBatchInput").Value = 550; };
    }

    public SettingsPage(PersistentLibrary library, Func<string>? diagnostics = null,
        Func<CancellationToken, Task<string>>? checkForUpdates = null,
        Func<CancellationToken, Task<string>>? syncSteamPresets = null)
        : this()
    {
        _library = library ?? throw new ArgumentNullException(nameof(library));
        _diagnostics = diagnostics;
        _checkForUpdates = checkForUpdates;
        _syncSteamPresets = syncSteamPresets;
        FindRequired<TextBlock>("BuildIdentityText").Text = DiagnosticsReport.BuildIdentity();
        LoadLibrarySelection();
        LoadThemeSelection();
        var languages = FindRequired<ComboBox>("LanguageComboBox");
        languages.ItemsSource = Translations.Languages.Select(code => System.Globalization.CultureInfo.GetCultureInfo(code).NativeName).ToArray();
        languages.SelectedIndex = Array.IndexOf(Translations.Languages.ToArray(), library.State.Language);
        if (languages.SelectedIndex < 0) languages.SelectedIndex = 7;

        _hddMode.IsChecked = library.GetHddModeSnapshot();
        var performance = library.GetPerformanceSnapshot();
        FindRequired<NumericUpDown>("ScanConcurrencyInput").Value = performance.ScanConcurrency;
        FindRequired<NumericUpDown>("ArtworkConcurrencyInput").Value = performance.ArtworkConcurrency;
        FindRequired<NumericUpDown>("BatchConcurrencyInput").Value = Math.Clamp(library.State.BatchSwapConcurrency, 1, 26);
        FindRequired<NumericUpDown>("UiBatchInput").Value = library.State.UiCollectionBatchSize;
        FindRequired<CheckBox>("AllowDebugCheckBox").IsChecked = library.State.AllowDebugDlls;
        FindRequired<CheckBox>("AllowUntrustedCheckBox").IsChecked = library.State.AllowUntrustedDlls;
        FindRequired<CheckBox>("OnlyDownloadedCheckBox").IsChecked = library.State.OnlyShowDownloadedDlls;
        _gridCardSize.Value = library.State.CardSize;
        _mediaWikiEndpoint.Text = library.State.MediaWikiApiEndpoint;
        _mediaWikiHost.Text = library.State.MediaWikiImageHost;
        FindRequired<TextBox>("BuiltInPatternsTextBox").Text = string.Join(
            Environment.NewLine,
            FastScanPatternIndex.BuiltInPatterns.Select(DisplayPattern));
        _customPatterns.Text = string.Join(
            Environment.NewLine,
            library.GetCustomScanPatternsSnapshot().Select(DisplayPattern));
        FindRequired<TextBox>("IgnoredPathsTextBox").Text = string.Join(Environment.NewLine, library.GetIgnoredPathsSnapshot());
        var logLevel = FindRequired<ComboBox>("ApplicationLogLevelComboBox");
        logLevel.ItemsSource = Enum.GetNames<ApplicationLogLevel>();
        logLevel.ItemTemplate = new FuncDataTemplate<string>((level, _) => new TextBlock
        {
            [!TextBlock.TextProperty] = new DynamicResourceExtension("SettingsPage_Logging_" + level)
        });
        logLevel.SelectedItem = Enum.TryParse<ApplicationLogLevel>(library.State.ApplicationLoggingLevel, out var savedLevel)
            && Enum.IsDefined(savedLevel) ? savedLevel.ToString() : "Error";
        _additionalSteamRoots.Text = string.Join(
            Environment.NewLine,
            library.State.AdditionalSteamRoots);
        FindRequired<TextBox>("ProviderPrefixesTextBox").Text = string.Join(Environment.NewLine, library.State.ProviderWinePrefixes);
        FindRequired<TextBox>("LegendaryDirectoriesTextBox").Text = string.Join(Environment.NewLine, library.State.LegendaryConfigDirectories);
        FindRequired<TextBox>("HeroicExecutableTextBox").Text = library.State.HeroicExecutable;
        FindRequired<TextBox>("HeroicDirectoriesTextBox").Text = string.Join(Environment.NewLine, library.State.HeroicConfigDirectories);
        FindRequired<TextBox>("LutrisDirectoriesTextBox").Text = string.Join(Environment.NewLine, library.State.LutrisDirectories);
        FindRequired<TextBox>("BottlesDirectoriesTextBox").Text = string.Join(Environment.NewLine, library.State.BottlesDirectories);
        LoadGlobalDlssPresets(library.State.GlobalDlssPresets);
        FindRequired<CheckBox>("CheckForUpdatesCheckBox").IsChecked = library.State.CheckForUpdates;
        FindRequired<TextBlock>("StateLocationTextBlock").Text =
            LanguageAppearance.Format("Linux_SettingsWindow_173", "Configuration: {0}", library.StateDirectory);
    }

    private void LoadGlobalDlssPresets(DlssPresetSelection? globalPresets)
    {
        (string ControlName, DlssPresetFamily Family)[] definitions =
        [
            ("GlobalPresetSrComboBox", DlssPresetFamily.SuperResolution),
            ("GlobalPresetRrComboBox", DlssPresetFamily.RayReconstruction),
            ("GlobalPresetFgComboBox", DlssPresetFamily.FrameGeneration),
        ];
        foreach (var (controlName, family) in definitions)
        {
            var combo = FindRequired<ComboBox>(controlName);
            var choices = DlssPresetUi.CreateGlobalChoices(family);
            combo.ItemsSource = choices;
            var value = DlssPresetUi.GetValue(globalPresets, family);
            combo.SelectedIndex = string.Equals(value, "default", StringComparison.OrdinalIgnoreCase)
                ? 0
                : DlssPresetUi.FindChoiceIndex(choices, value);
        }
    }

    private async void SyncSteamPresets_Click(object? sender, RoutedEventArgs e)
    {
        var status = FindRequired<TextBlock>("SteamPresetSyncStatusText");
        if (_library is null)
        {
            status.Text = LanguageAppearance.Get("Linux_SettingsWindow_171", "The persistent library is unavailable.");
            return;
        }

        var button = FindRequired<Button>("SyncSteamPresetsButton");
        button.IsEnabled = false;
        status.Text = "Syncing DLSS presets to Steam Launch Options…";
        try
        {
            if (_syncSteamPresets is not null)
            {
                status.Text = await _syncSteamPresets(CancellationToken.None);
            }
            else
            {
                var state = _library.State;
                var result = await Task.Run(() =>
                {
                    var discovery = new SteamDiscovery().Discover(new SteamDiscoveryOptions
                    {
                        AdditionalRoots = state.AdditionalSteamRoots,
                    });
                    return SteamLaunchOptionsSync.Sync(state, discovery.Games, dryRun: false);
                });
                status.Text = MainWindow.FormatSteamLaunchSyncSummary(result);
            }
        }
        catch (InvalidOperationException error)
        {
            status.Text = error.Message;
        }
        catch (Exception error)
        {
            AppLog.Write(ApplicationLogLevel.Warning, "Steam launch options sync failed: " + error.Message);
            status.Text = $"Could not sync Steam Launch Options: {error.Message}";
        }
        finally
        {
            button.IsEnabled = true;
        }
    }

    private async void CheckForUpdates_Click(object? sender, RoutedEventArgs e)
    {
        var button = FindRequired<Button>("CheckForUpdatesButton");
        var status = FindRequired<TextBlock>("UpdateCheckStatusText");
        button.IsEnabled = false;
        status.Text = "Checking for updates…";
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            if (_checkForUpdates is not null)
            {
                status.Text = await _checkForUpdates(timeout.Token);
            }
            else
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd("DLSS-Swapper-LLE");
                var update = await LleUpdateChecker.CheckForUpdateAsync(
                    http,
                    MainWindow.GetCurrentAppVersion(),
                    timeout.Token);
                status.Text = update is not null
                    ? $"Update available: {update.TagName} ({update.ReleasePageUri})"
                    : "You are running the latest version.";
            }
        }
        catch (Exception error)
        {
            AppLog.Write(ApplicationLogLevel.Warning, "Update check failed: " + error.Message);
            status.Text = $"Could not check for updates: {error.Message}";
        }
        finally
        {
            button.IsEnabled = true;
        }
    }

    private void ResetArtworkSource_Click(object? sender, RoutedEventArgs e)
    {
        _mediaWikiEndpoint.Text = LinuxLibraryState.DefaultMediaWikiApiEndpoint;
        _mediaWikiHost.Text = LinuxLibraryState.DefaultMediaWikiImageHost;
        _validation.Text = string.Empty;
        SaveLive(allowHidden: true);
    }

    private void ResetPerformanceDefaults_Click(object? sender, RoutedEventArgs e)
    {
        var defaults = new LinuxLibraryState();
        defaults.ResetPerformanceDefaults();
        FindRequired<NumericUpDown>("ScanConcurrencyInput").Value = defaults.ScanConcurrency;
        FindRequired<NumericUpDown>("ArtworkConcurrencyInput").Value = defaults.ArtworkConcurrency;
        FindRequired<NumericUpDown>("UiBatchInput").Value = defaults.UiCollectionBatchSize;
        FindRequired<NumericUpDown>("BatchConcurrencyInput").Value = defaults.BatchSwapConcurrency;
        SaveLive(allowHidden: true);
    }
    private void ResetScanArtwork()
    {
        var defaults = _hddMode.IsChecked == true ? PerformanceLimits.Hdd : PerformanceLimits.Standard;
        FindRequired<NumericUpDown>("ScanConcurrencyInput").Value = defaults.ScanConcurrency;
        FindRequired<NumericUpDown>("ArtworkConcurrencyInput").Value = defaults.ArtworkConcurrency;
    }

    private async void ResetLocalData_Click(object? sender, RoutedEventArgs e)
    {
        if (_library is null)
        {
            _validation.Text = LanguageAppearance.Get("Linux_SettingsWindow_171", "The persistent library is unavailable.");
            return;
        }

        var confirmed = await new ConfirmationDialog(
            LanguageAppearance.Get("Linux_GuiRemainingResetTitle", "Reset Linux local data"),
            LanguageAppearance.Get("Linux_GuiRemainingResetPrompt", "Remove this user's LLE Linux settings, learned paths, game preferences, history, downloaded DLL cache, and application artwork cache?"),
            LanguageAppearance.Get("Linux_GuiRemainingResetWarning", "SteamLibrary-adjacent artwork is preserved. This cannot be undone."))
            .ShowDialog<bool>(DialogOwner);
        if (!confirmed)
        {
            return;
        }

        try
        {
            _library.ResetLocalData();
            WasReset = true;
            Finished?.Invoke(true);
        }
        catch (Exception exception)
        { AppLog.Write(ApplicationLogLevel.Error, exception.Message);
            _validation.Text = LanguageAppearance.Format("Linux_SettingsWindow_172", "Reset failed: {0}", exception.Message);
        }
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Finished?.Invoke(false);

    private async void Proxy_Click(object? sender, RoutedEventArgs e)
    {
        if (_library is not null) await new ProxySettingsWindow(_library).ShowDialog(DialogOwner);
    }

    private void Save_Click(object? sender, RoutedEventArgs e)
    {
        if (_library is null)
        {
            _validation.Text = LanguageAppearance.Get("Linux_SettingsWindow_171", "The persistent library is unavailable.");
            return;
        }

        if (!LibraryStateStore.TryValidateArtworkSource(
            _mediaWikiEndpoint.Text,
            _mediaWikiHost.Text,
            out var endpoint,
            out var host,
            out var error))
        {
            _validation.Text = error switch
            {
                "Enter an absolute HTTPS MediaWiki API URL without credentials, a query, or a fragment." =>
                    LanguageAppearance.Get("Linux_SettingsApiInvalid", error),
                "Enter one DNS host name for cover images, without a scheme or path." =>
                    LanguageAppearance.Get("Linux_SettingsImageHostInvalid", error),
                _ => error
            };
            return;
        }

        try
        {
        var additionalSteamRoots = ParseLines(_additionalSteamRoots.Text);
        if (additionalSteamRoots.Any(path => !System.IO.Path.IsPathFullyQualified(path)))
            throw new System.IO.IOException(LanguageAppearance.Get("Linux_SettingsSteamRootsInvalid", "Additional Steam folders must be absolute paths, one per line."));
        var prefixes = ParseLines(FindRequired<TextBox>("ProviderPrefixesTextBox").Text);
        var ignoredPaths = GameViewPolicy.NormalizeIgnoredPaths(ParseLines(FindRequired<TextBox>("IgnoredPathsTextBox").Text));
        var customScanPatterns = ParseLines(_customPatterns.Text);
        var directories = ParseLines(FindRequired<TextBox>("LegendaryDirectoriesTextBox").Text);
        var heroicDirectories = ParseLines(FindRequired<TextBox>("HeroicDirectoriesTextBox").Text);
        var lutrisDirectories = ParseLines(FindRequired<TextBox>("LutrisDirectoriesTextBox").Text);
        var bottlesDirectories = ParseLines(FindRequired<TextBox>("BottlesDirectoriesTextBox").Text);
        if (heroicDirectories.Any(path => !System.IO.Path.IsPathFullyQualified(path) || new System.IO.DirectoryInfo(path).Name != "heroic"))
            throw new System.IO.IOException(LanguageAppearance.Get("Linux_SettingsHeroicFoldersInvalid", "Heroic folders must be absolute paths ending in heroic."));
        var heroicExecutable = FindRequired<TextBox>("HeroicExecutableTextBox").Text?.Trim();
        if (!string.IsNullOrEmpty(heroicExecutable) && !System.IO.Path.IsPathFullyQualified(heroicExecutable))
            throw new System.IO.IOException(LanguageAppearance.Get("Linux_SettingsHeroicExeInvalid", "The Heroic executable path must be absolute, or blank to use PATH."));
        if (prefixes.Concat(directories).Concat(lutrisDirectories).Concat(bottlesDirectories).Any(path => !System.IO.Path.IsPathFullyQualified(path)))
            throw new System.IO.IOException(LanguageAppearance.Get("Linux_SettingsProviderFoldersInvalid", "Provider folders must be absolute paths, one per line. Missing or disconnected folders can remain saved."));
        var discoveryChanged = false;
        _library.UpdateState(state =>
        {
            discoveryChanged =
                !state.AdditionalSteamRoots.SequenceEqual(additionalSteamRoots, PathComparers.FileSystemPath)
                || !state.ProviderWinePrefixes.SequenceEqual(prefixes, PathComparers.FileSystemPath)
                || !state.LegendaryConfigDirectories.SequenceEqual(directories, PathComparers.FileSystemPath)
                || !state.HeroicConfigDirectories.SequenceEqual(heroicDirectories, PathComparers.FileSystemPath)
                || !state.LutrisDirectories.SequenceEqual(lutrisDirectories, PathComparers.FileSystemPath)
                || !state.BottlesDirectories.SequenceEqual(bottlesDirectories, PathComparers.FileSystemPath)
                || !state.CustomScanPatterns.SequenceEqual(customScanPatterns, StringComparer.Ordinal)
                || !state.IgnoredPaths.SequenceEqual(ignoredPaths, PathComparers.FileSystemPath);
            state.HddMode = _hddMode.IsChecked == true;
            state.Language = Translations.Languages[Math.Max(0, FindRequired<ComboBox>("LanguageComboBox").SelectedIndex)];
            state.HasSelectedStorageProfile = true;
            state.BatchSwapConcurrency = (int)(FindRequired<NumericUpDown>("BatchConcurrencyInput").Value ?? 15);
            state.UiCollectionBatchSize = (int)(FindRequired<NumericUpDown>("UiBatchInput").Value ?? 550);
            state.ScanConcurrency = (int)(FindRequired<NumericUpDown>("ScanConcurrencyInput").Value ?? state.Performance.ScanConcurrency);
            state.ArtworkConcurrency = (int)(FindRequired<NumericUpDown>("ArtworkConcurrencyInput").Value ?? state.Performance.ArtworkConcurrency);
            state.AllowDebugDlls = FindRequired<CheckBox>("AllowDebugCheckBox").IsChecked == true;
            state.AllowUntrustedDlls = FindRequired<CheckBox>("AllowUntrustedCheckBox").IsChecked == true;
            state.OnlyShowDownloadedDlls = FindRequired<CheckBox>("OnlyDownloadedCheckBox").IsChecked == true;
            state.CardSize = Decimal.ToInt32(
                _gridCardSize.Value ?? ResponsiveGridLayout.DefaultCardSize);
            state.MediaWikiApiEndpoint = endpoint;
            state.MediaWikiImageHost = host;
            state.CustomScanPatterns = customScanPatterns.ToList();
            state.IgnoredPaths = ignoredPaths;
            state.ApplicationLoggingLevel = FindRequired<ComboBox>("ApplicationLogLevelComboBox").SelectedItem as string ?? "Error";
            state.AdditionalSteamRoots = additionalSteamRoots.ToList();
            state.ProviderWinePrefixes = prefixes.ToList();
            state.LegendaryConfigDirectories = directories.ToList();
            state.HeroicConfigDirectories = heroicDirectories.ToList();
            state.LutrisDirectories = lutrisDirectories.ToList();
            state.BottlesDirectories = bottlesDirectories.ToList();
            state.HeroicExecutable = string.IsNullOrEmpty(heroicExecutable) ? null : heroicExecutable;
            state.CheckForUpdates = FindRequired<CheckBox>("CheckForUpdatesCheckBox").IsChecked == true;
            var globalPresets = state.GlobalDlssPresets?.Clone() ?? new DlssPresetSelection();
            globalPresets.SuperResolution = (FindRequired<ComboBox>("GlobalPresetSrComboBox").SelectedItem as DlssPresetChoice)?.Value;
            globalPresets.RayReconstruction = (FindRequired<ComboBox>("GlobalPresetRrComboBox").SelectedItem as DlssPresetChoice)?.Value;
            globalPresets.FrameGeneration = (FindRequired<ComboBox>("GlobalPresetFgComboBox").SelectedItem as DlssPresetChoice)?.Value;
            state.GlobalDlssPresets = globalPresets;
        });
        if (discoveryChanged)
        {
            DiscoverySettingsChanged = true;
        }
        if (!string.Equals(LanguageAppearance.Current?.Language, _library.State.Language, StringComparison.OrdinalIgnoreCase))
            LanguageAppearance.Apply(_library.State.Language);
        AppLog.ChangeLevel(_library.State.ApplicationLoggingLevel);
        _validation.Text = string.Empty;
        if (_liveSettings) Changed?.Invoke(); else Finished?.Invoke(true);
        }
        catch (Exception ex) { AppLog.Write(ApplicationLogLevel.Error, ex.Message); _validation.Text = LanguageAppearance.Format("Linux_SettingsWindow_170", "Could not save settings: {0}", ex.Message); }
    }

    private T FindRequired<T>(string name) where T : Control =>
        this.FindControl<T>(name)
        ?? throw new InvalidOperationException($"Required settings control '{name}' is missing.");

    private async void AddIgnoredPath_Click(object? sender, RoutedEventArgs e) =>
        await AddIgnoredPathsAsync(async () =>
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = true });
            return folders.Select(folder => folder.TryGetLocalPath()
                ?? throw new IOException(LanguageAppearance.Get("Linux_GuiRemainingLocalFolder", "Choose a local folder."))).ToArray();
        });

    internal async Task AddIgnoredPathsAsync(Func<Task<IReadOnlyList<string>>> pickFolders)
    {
        try
        {
            var paths = await pickFolders();
            if (paths.Count == 0)
            {
                return;
            }
            var input = FindRequired<TextBox>("IgnoredPathsTextBox");
            input.Text = string.Join(Environment.NewLine, ParseLines(input.Text)
                .Concat(paths)
                .Distinct(PathComparers.FileSystemPath));
            SaveLive(allowHidden: true);
        }
        catch (Exception error) { AppLog.Write(ApplicationLogLevel.Error, error.Message); _validation.Text = error.Message; }
    }

    private static string[] ParseLines(string? value) =>
        (value ?? string.Empty)
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => !string.IsNullOrWhiteSpace(line))
            .ToArray();

    private static string DisplayPattern(string pattern) =>
        pattern.Length == 0 ? LanguageAppearance.Get("Linux_GuiRemainingFolderRoot", "(game folder root)") : pattern;
}
