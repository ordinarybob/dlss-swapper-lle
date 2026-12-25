using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DLSS_Swapper.Data;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml;
using System.Diagnostics;
using System.IO;
using Windows.System;
using DLSS_Swapper.Helpers;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using DLSS_Swapper.Data.DLSS;
using System.ComponentModel;

namespace DLSS_Swapper.UserControls;

public partial class GameControlModel : ObservableObject
{
    readonly WeakReference<Control> actionHostWeakReference;
    readonly WeakReference<GameControl>? gameControlWeakReference;

    public Game Game { get; init; }

    public bool IsManuallyAdded => Game.GameLibrary == Interfaces.GameLibrary.ManuallyAdded;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UpdateDetectedDllsToLatestCommand))]
    public partial bool IsUpdatingDetectedDlls { get; set; }

    bool CanUpdateDetectedDllsToLatest => IsUpdatingDetectedDlls == false;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GameTitleHasChanged))]
    public partial string GameTitle { get; set; }

    [ObservableProperty]
    public partial PresetOption? SelectedDlssPreset { get; set; }

    [ObservableProperty]
    public partial PresetOption? SelectedDlssDPreset { get; set; }

    [ObservableProperty]
    public partial PresetOption? SelectedDlssGPreset { get; set; }

    [ObservableProperty]
    public partial bool CanSelectDlssPreset { get; set; }

    [ObservableProperty]
    public partial bool CanSelectDlssDPreset { get; set; }

    [ObservableProperty]
    public partial bool CanSelectDlssGPreset { get; set; }

    public ObservableCollection<PresetOption> DlssPresetOptions { get; } = new ObservableCollection<PresetOption>();

    public ObservableCollection<PresetOption> DlssDPresetOptions { get; } = new ObservableCollection<PresetOption>();

    public ObservableCollection<PresetOption> DlssGPresetOptions { get; } = new ObservableCollection<PresetOption>();

    PresetOption? _previousDlssPreset;
    PresetOption? _previousDlssDPreset;
    PresetOption? _previousDlssGPreset;
    bool _isRefreshingNvapiPresets;

    public bool GameTitleHasChanged
    {
        get
        {
            if (IsManuallyAdded == false)
            {
                return false;
            }

            if (string.IsNullOrEmpty(GameTitle))
            {
                return false;
            }

            return GameTitle.Equals(Game.Title) == false;
        }
    }

    public GameControlModelTranslationProperties TranslationProperties { get; } = new GameControlModelTranslationProperties();

    public GameControlModel(GameControl gameControl, Game game)
        : this((Control)gameControl, game)
    {
    }

    public GameControlModel(Control actionHost, Game game) : base()
    {
        ArgumentNullException.ThrowIfNull(actionHost);
        ArgumentNullException.ThrowIfNull(game);
        actionHostWeakReference = new WeakReference<Control>(actionHost);
        if (actionHost is GameControl gameControl)
        {
            gameControlWeakReference = new WeakReference<GameControl>(gameControl);
        }
        Game = game;
        GameTitle = game.Title;

        LoadNvapiGamePresetsSync(game);

        if (NVAPIHelper.Instance.IsInitialized == false
            && game.CurrentDLSS is not null
            && TryGetGameControl(out _))
        {
            _ = RefreshNvapiGamePresetsWhenReadyAsync();
        }
    }

    static void ReplacePresetOptions(ObservableCollection<PresetOption> target, IEnumerable<PresetOption> options)
    {
        target.Clear();
        foreach (var option in options)
        {
            target.Add(option);
        }
    }

    void LoadNvapiGamePresetsSync(Game game)
    {
        _isRefreshingNvapiPresets = true;
        try
        {
            CanSelectDlssPreset = false;
            CanSelectDlssDPreset = false;
            CanSelectDlssGPreset = false;

            if (NVAPIHelper.Instance.IsSupported && game.CurrentDLSS is not null)
            {
                var gameProfile = NVAPIHelper.Instance.FindGameProfile(game);
                if (gameProfile is not null)
                {
                    var gameDLSSPresetResult = NVAPIHelper.Instance.GetGameDLSSPreset(game);
                    if (gameDLSSPresetResult.Success)
                    {
                        CanSelectDlssPreset = true;
                        game.DlssPreset = gameDLSSPresetResult.Result;
                        ReplacePresetOptions(DlssPresetOptions, NVAPIHelper.Instance.DlssPresetOptions);
                        SelectedDlssPreset = DlssPresetOptions.FirstOrDefault(x => x.Value == (game.DlssPreset ?? 0));

                        if (Game.CurrentDLSS_D is not null)
                        {
                            var gameDLSSDPresetResult = NVAPIHelper.Instance.GetGameDLSSDPreset(game);
                            if (gameDLSSDPresetResult.Success)
                            {
                                CanSelectDlssDPreset = true;
                                game.DlssDPreset = gameDLSSDPresetResult.Result;
                                ReplacePresetOptions(DlssDPresetOptions, NVAPIHelper.Instance.DlssDPresetOptions);
                                SelectedDlssDPreset = DlssDPresetOptions.FirstOrDefault(x => x.Value == (game.DlssDPreset ?? 0));
                            }
                        }

                        if (Game.CurrentDLSS_G is not null)
                        {
                            var gameDLSSGPresetResult = NVAPIHelper.Instance.GetGameDLSSGPreset(game);
                            if (gameDLSSGPresetResult.Success)
                            {
                                CanSelectDlssGPreset = true;
                                game.DlssGPreset = gameDLSSGPresetResult.Result;
                                ReplacePresetOptions(DlssGPresetOptions, NVAPIHelper.Instance.DlssGPresetOptions);
                                SelectedDlssGPreset = DlssGPresetOptions.FirstOrDefault(x => x.Value == (game.DlssGPreset ?? 0));
                            }
                        }
                    }
                }
            }

            if (CanSelectDlssPreset == false)
            {
                var disabledPresetOption = new PresetOption(ResourceHelper.GetString("General_NotSupported"), 0);
                ReplacePresetOptions(DlssPresetOptions, [disabledPresetOption]);
                SelectedDlssPreset = disabledPresetOption;
            }

            if (CanSelectDlssDPreset == false)
            {
                var disabledPresetOption = new PresetOption(ResourceHelper.GetString("General_NotSupported"), 0);
                ReplacePresetOptions(DlssDPresetOptions, [disabledPresetOption]);
                SelectedDlssDPreset = disabledPresetOption;
            }

            if (CanSelectDlssGPreset == false)
            {
                var disabledPresetOption = new PresetOption(ResourceHelper.GetString("General_NotSupported"), 0);
                ReplacePresetOptions(DlssGPresetOptions, [disabledPresetOption]);
                SelectedDlssGPreset = disabledPresetOption;
            }
        }
        finally
        {
            _isRefreshingNvapiPresets = false;
        }
    }

    async Task RefreshNvapiGamePresetsWhenReadyAsync()
    {
        try
        {
            await NVAPIHelper.Instance.InitializeAsync().ConfigureAwait(false);
            if (NVAPIHelper.Instance.IsSupported == false || Game.CurrentDLSS is null)
            {
                return;
            }

            var snapshot = await Task.Run(() =>
            {
                var profile = NVAPIHelper.Instance.FindGameProfile(Game);
                if (profile is null)
                {
                    return (HasProfile: false, Dlss: new NVAPIResult<uint>(false, 0), DlssD: new NVAPIResult<uint>(false, 0), DlssG: new NVAPIResult<uint>(false, 0));
                }

                var dlss = NVAPIHelper.Instance.GetGameDLSSPreset(Game);
                var dlssD = dlss.Success && Game.CurrentDLSS_D is not null
                    ? NVAPIHelper.Instance.GetGameDLSSDPreset(Game)
                    : new NVAPIResult<uint>(false, 0);
                var dlssG = dlss.Success && Game.CurrentDLSS_G is not null
                    ? NVAPIHelper.Instance.GetGameDLSSGPreset(Game)
                    : new NVAPIResult<uint>(false, 0);

                return (HasProfile: true, Dlss: dlss, DlssD: dlssD, DlssG: dlssG);
            }).ConfigureAwait(false);

            if (snapshot.HasProfile == false || snapshot.Dlss.Success == false)
            {
                return;
            }

            if (TryGetActionHost(out var actionHost))
            {
                actionHost.DispatcherQueue?.TryEnqueue(() =>
                {
                    _isRefreshingNvapiPresets = true;
                    try
                    {
                        CanSelectDlssPreset = true;
                        Game.DlssPreset = snapshot.Dlss.Result;
                        ReplacePresetOptions(DlssPresetOptions, NVAPIHelper.Instance.DlssPresetOptions);
                        SelectedDlssPreset = DlssPresetOptions.FirstOrDefault(x => x.Value == snapshot.Dlss.Result);

                        if (snapshot.DlssD.Success)
                        {
                            CanSelectDlssDPreset = true;
                            Game.DlssDPreset = snapshot.DlssD.Result;
                            ReplacePresetOptions(DlssDPresetOptions, NVAPIHelper.Instance.DlssDPresetOptions);
                            SelectedDlssDPreset = DlssDPresetOptions.FirstOrDefault(x => x.Value == snapshot.DlssD.Result);
                        }

                        if (snapshot.DlssG.Success)
                        {
                            CanSelectDlssGPreset = true;
                            Game.DlssGPreset = snapshot.DlssG.Result;
                            ReplacePresetOptions(DlssGPresetOptions, NVAPIHelper.Instance.DlssGPresetOptions);
                            SelectedDlssGPreset = DlssGPresetOptions.FirstOrDefault(x => x.Value == snapshot.DlssG.Result);
                        }
                    }
                    finally
                    {
                        _isRefreshingNvapiPresets = false;
                    }
                });
            }
        }
        catch (Exception err)
        {
            Logger.Error(err, $"Failed to refresh NVAPI presets for {Game.Title} after initialization.");
        }
    }

    bool TryGetActionHost(out Control actionHost)
    {
        if (actionHostWeakReference.TryGetTarget(out var target))
        {
            actionHost = target;
            return true;
        }

        actionHost = null!;
        return false;
    }

    bool TryGetGameControl(out GameControl gameControl)
    {
        if (gameControlWeakReference is not null
            && gameControlWeakReference.TryGetTarget(out var target))
        {
            gameControl = target;
            return true;
        }

        gameControl = null!;
        return false;
    }

    partial void OnSelectedDlssPresetChanging(PresetOption? value)
    {
        _previousDlssPreset = SelectedDlssPreset;
    }

    partial void OnSelectedDlssDPresetChanging(PresetOption? value)
    {
        _previousDlssDPreset = SelectedDlssDPreset;
    }

    partial void OnSelectedDlssGPresetChanging(PresetOption? value)
    {
        _previousDlssGPreset = SelectedDlssGPreset;
    }


    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnPropertyChanged(e);

        if (_isRefreshingNvapiPresets)
        {
            return;
        }

        if (e.PropertyName == nameof(SelectedDlssPreset))
        {
            if (CanSelectDlssPreset == true && SelectedDlssPreset is not null && SelectedDlssPreset.Value != Game.DlssPreset)
            {
                var result = NVAPIHelper.Instance.SetGameDLSSPreset(Game, SelectedDlssPreset.Value);
                if (result.Success == false)
                {
                    if (TryGetActionHost(out var actionHost))
                    {
                        actionHost.DispatcherQueue.TryEnqueue(() =>
                        {
                            SelectedDlssPreset = _previousDlssPreset;
                        });
                        _ = NVAPIHelper.Instance.DisplayNVAPIErrorAsync(actionHost.XamlRoot);
                    }
                }
            }
        }
        else if (e.PropertyName == nameof(SelectedDlssDPreset))
        {
            if (CanSelectDlssDPreset == true && SelectedDlssDPreset is not null && SelectedDlssDPreset.Value != Game.DlssDPreset)
            {
                var result = NVAPIHelper.Instance.SetGameDLSSDPreset(Game, SelectedDlssDPreset.Value);
                if (result.Success == false)
                {
                    if (TryGetActionHost(out var actionHost))
                    {
                        actionHost.DispatcherQueue.TryEnqueue(() =>
                        {
                            SelectedDlssDPreset = _previousDlssDPreset;
                        });
                        _ = NVAPIHelper.Instance.DisplayNVAPIErrorAsync(actionHost.XamlRoot);
                    }
                }
            }
        }
        else if (e.PropertyName == nameof(SelectedDlssGPreset))
        {
            if (CanSelectDlssGPreset == true && SelectedDlssGPreset is not null && SelectedDlssGPreset.Value != Game.DlssGPreset)
            {
                var result = NVAPIHelper.Instance.SetGameDLSSGPreset(Game, SelectedDlssGPreset.Value);
                if (result.Success == false)
                {
                    if (TryGetActionHost(out var actionHost))
                    {
                        actionHost.DispatcherQueue.TryEnqueue(() =>
                        {
                            SelectedDlssGPreset = _previousDlssGPreset;
                        });
                        _ = NVAPIHelper.Instance.DisplayNVAPIErrorAsync(actionHost.XamlRoot);
                    }
                }
            }
        }
    }

    [RelayCommand]
    async Task OpenInstallPathAsync()
    {
        try
        {
            if (Directory.Exists(Game.InstallPath))
            {
                FileSystemHelper.OpenFolderInExplorer(Game.InstallPath);
            }
            else
            {
                throw new Exception(ResourceHelper.GetFormattedResourceTemplate("GamePage_CouldNotFindGameInstallPathTemplate", Game.InstallPath));
            }
        }
        catch (Exception err)
        {
            Logger.Error(err);

            if (TryGetActionHost(out var actionHost))
            {
                var dialog = new EasyContentDialog(actionHost.XamlRoot)
                {
                    Title = ResourceHelper.GetString("General_Error"),
                    CloseButtonText = ResourceHelper.GetString("General_Okay"),
                    Content = err.Message,
                };
                await dialog.ShowAsync();
            }
        }
    }

    [RelayCommand]
    async Task ConfigureLaunchAsync()
    {
        if (Game is Data.ManuallyAdded.ManuallyAddedGame manual && TryGetActionHost(out var host))
            await ManualLaunchSetup.ConfigureAsync(host.XamlRoot, new[] { manual });
    }

    [RelayCommand]
    async Task LaunchAsync()
    {
        if (Game is Data.ManuallyAdded.ManuallyAddedGame && !GameManager.Instance.CanLaunchGame(Game))
        {
            await ConfigureLaunchAsync();
            // Saving a manifest is not permission to start the game.
            return;
        }
        if (GameManager.Instance.CanLaunchGame(Game))
        {
            try { await GameManager.Instance.LaunchGameAsync(Game); }
            catch (Exception ex)
            {
                if (TryGetActionHost(out var host))
                    await new EasyContentDialog(host.XamlRoot) { Title = "Could not launch game", CloseButtonText = "Okay", Content = ex.Message }.ShowAsync();
            }
        }
        else
        {
            if (TryGetActionHost(out var actionHost))
            {
                var dialog = new EasyContentDialog(actionHost.XamlRoot)
                {
                    Title = ResourceHelper.GetString("General_Error"),
                    CloseButtonText = ResourceHelper.GetString("General_Okay"),
                    DefaultButton = ContentDialogButton.Close,
                    Content = ResourceHelper.GetFormattedResourceTemplate("GamePage_CantLaunchFromLibraryTemplate", Game.GameLibrary),
                };
                await dialog.ShowAsync();
            }
        }
    }


    [RelayCommand]
    async Task ViewHistoryAsync()
    {
        if (TryGetActionHost(out var actionHost))
        {
            using var historyControl = new GameHistoryControl(Game);
            await historyControl.LoadAsync();
            var dialog = new EasyContentDialog(actionHost.XamlRoot)
            {
                Title = $"{ResourceHelper.GetFormattedResourceTemplate("GamePage_History")} - {Game.Title}",
                PrimaryButtonText = ResourceHelper.GetString("General_Close"),
                DefaultButton = ContentDialogButton.Primary,
                Content = historyControl,
            };
            dialog.Resources["ContentDialogMinWidth"] = 0d;
            dialog.Resources["ContentDialogMaxWidth"] = 800d;

            await dialog.ShowAsync();
        }
    }

    [RelayCommand]
    async Task AddCoverImageAsync()
    {
        if (Game.CoverImage == Game.ExpectedCustomCoverImage)
        {
            await Game.PromptToRemoveCustomCover();
            return;
        }

        Game.PromptToBrowseCustomCover();
    }

    [RelayCommand(CanExecute = nameof(CanUpdateDetectedDllsToLatest))]
    async Task UpdateDetectedDllsToLatestAsync()
    {
        if (TryGetActionHost(out var actionHost) == false)
        {
            return;
        }

        var selections = DllUpdateWorkflow.GetLatestSelections([Game]);
        if (selections.Count == 0)
        {
            var noActionsDialog = new EasyContentDialog(actionHost.XamlRoot)
            {
                Title = TranslationProperties.UpdateDetectedDllsText,
                CloseButtonText = ResourceHelper.GetString("General_Close"),
                DefaultButton = ContentDialogButton.Close,
                Content = ResourceHelper.GetString("GamePage_UpdateDetectedDlls_NoEligibleActions"),
            };
            await noActionsDialog.ShowAsync();
            return;
        }

        var confirmationContent = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                new TextBlock
                {
                    Text = ResourceHelper.GetFormattedResourceTemplate(
                        "GamePage_UpdateDetectedDlls_ConfirmTemplate",
                        selections.Count,
                        Game.Title),
                    TextWrapping = TextWrapping.Wrap,
                },
                new TextBlock
                {
                    Text = ResourceHelper.GetString("GamePage_UpdateDetectedDlls_PresetsUnchanged"),
                    TextWrapping = TextWrapping.Wrap,
                },
            },
        };
        var confirmationDialog = new EasyContentDialog(actionHost.XamlRoot)
        {
            Title = TranslationProperties.UpdateDetectedDllsText,
            PrimaryButtonText = ResourceHelper.GetString("General_Update"),
            CloseButtonText = ResourceHelper.GetString("General_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            Content = confirmationContent,
        };
        if (await confirmationDialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        List<BatchSwapResult> results;
        IsUpdatingDetectedDlls = true;
        actionHost.IsEnabled = false;
        try
        {
            results = await DllUpdateWorkflow.ApplyAsync([Game], selections);
        }
        finally
        {
            actionHost.IsEnabled = true;
            IsUpdatingDetectedDlls = false;
        }

        var summaryDialog = new EasyContentDialog(actionHost.XamlRoot)
        {
            Title = ResourceHelper.GetString("GamesPage_Batch_Summary_Title"),
            CloseButtonText = ResourceHelper.GetString("General_Close"),
            DefaultButton = ContentDialogButton.Close,
            Content = new BatchSwapSummaryControl(results),
        };
        await summaryDialog.ShowAsync();
    }

    [RelayCommand]
    async Task ManageStreamlineComponentsAsync()
    {
        if (TryGetActionHost(out var actionHost) == false)
        {
            return;
        }

        var dialog = new EasyContentDialog(actionHost.XamlRoot)
        {
            Title = $"Streamline components (experimental) - {Game.Title}",
            CloseButtonText = ResourceHelper.GetString("General_Close"),
            DefaultButton = ContentDialogButton.Close,
        };
        dialog.Content = new StreamlineComponentsControl(Game, dialog);
        dialog.Resources["ContentDialogMinWidth"] = 0d;
        dialog.Resources["ContentDialogMaxWidth"] = 760d;
        await dialog.ShowAsync();
    }

    [RelayCommand]
    void Close()
    {
        if (TryGetGameControl(out var gameControl))
        {
            gameControl.Hide();
        }
    }



    [RelayCommand]
    async Task ChangeRecordAsync(GameAssetType gameAssetType)
    {
        if (TryGetGameControl(out var gameControl))
        {
            var currentAssets = Game.GetGameAssetsSnapshot()
                .Where(asset => asset.AssetType == gameAssetType)
                .ToList();
            await Game.EnsureAssetHashesAsync(currentAssets);

            var dialog = new EasyContentDialog(gameControl.XamlRoot)
            {
                Title = ResourceHelper.GetFormattedResourceTemplate("GamePage_SelectDllTemplateTitle", DLLManager.Instance.GetAssetTypeName(gameAssetType)),
                PrimaryButtonText = ResourceHelper.GetString("General_Swap"),
                IsPrimaryButtonEnabled = false,
                CloseButtonText = ResourceHelper.GetString("General_Cancel"),
                DefaultButton = ContentDialogButton.Primary,
            };

            var dllPickerControl = new DLLPickerControl(gameControl, dialog, Game, gameAssetType);
            dialog.Content = dllPickerControl;
            await dialog.ShowAsync();
        }
    }


    [RelayCommand]
    async Task MultipleDLLsFoundAsync(GameAssetType gameAssetType)
    {
        if (TryGetGameControl(out var gameControl))
        {
            var dialog = new EasyContentDialog(gameControl.XamlRoot)
            {
                Title = ResourceHelper.GetFormattedResourceTemplate("GamePage_MultipleDllsFoundTemplate", DLLManager.Instance.GetAssetTypeName(gameAssetType)),
                PrimaryButtonText = ResourceHelper.GetString("General_Okay"),
                DefaultButton = ContentDialogButton.Primary,
                Content = new MultipleDLLsFoundControl(Game, gameAssetType),
            };

            await dialog.ShowAsync();
        }
    }

    [RelayCommand]
    async Task ReadyToPlayStateMoreInformationAsync()
    {
        await Launcher.LaunchUriAsync(new Uri("https://github.com/beeradmoore/dlss-swapper/wiki/Troubleshooting#game-is-not-in-a-ready-to-play-state"));
    }

    [RelayCommand]
    async Task DLSSPresetInfoAsync()
    {
        if (TryGetGameControl(out var gameControl))
        {
            var dialog = new EasyContentDialog(gameControl.XamlRoot)
            {
                Title = ResourceHelper.GetString("GamePage_DLSSPresetInfo_Title"),
                PrimaryButtonText = ResourceHelper.GetString("General_Okay"),
                SecondaryButtonText = ResourceHelper.GetString("GamePage_DLSSPresetInfo_OnScreenIndicator"),
                DefaultButton = ContentDialogButton.Primary,
                Content = ResourceHelper.GetString("GamePage_DLSSPresetInfo_Message"),
            };

            var result = await dialog.ShowAsync();
            if (result == ContentDialogResult.Secondary)
            {
                await Launcher.LaunchUriAsync(new Uri("https://github.com/beeradmoore/dlss-swapper/wiki/DLSS-Developer-Options#on-screen-indicator"));
            }
        }
    }



    async Task ShowPersistenceErrorAsync(string resourceKey)
    {
        if (TryGetActionHost(out var actionHost))
        {
            var dialog = new EasyContentDialog(actionHost.XamlRoot)
            {
                Title = ResourceHelper.GetString("General_Error"),
                Content = ResourceHelper.GetString(resourceKey),
                CloseButtonText = ResourceHelper.GetString("General_Okay"),
            };
            await dialog.ShowAsync();
        }
    }

    [RelayCommand]
    async Task EditTagsAsync()
    {
        if (TryGetActionHost(out var actionHost))
        {
            await GameTagsDialog.ShowAsync(actionHost.XamlRoot, Game);
        }
    }

    [RelayCommand]
    async Task NVAPIErrorAsync()
    {
        if (TryGetActionHost(out var actionHost))
        {
            await NVAPIHelper.Instance.DisplayNVAPIErrorAsync(actionHost.XamlRoot);
        }
    }
}
