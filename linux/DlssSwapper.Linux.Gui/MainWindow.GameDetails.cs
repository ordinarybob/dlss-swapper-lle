using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DlssSwapper.Linux.Cli.Core;
using DlssSwapper.Linux.Cli.Platform;
using DlssSwapper.Linux.Gui.ViewModels;

namespace DlssSwapper.Linux.Gui;

public sealed partial class MainWindow
{
    private GameDetailsWindow? _gameDetails;
    private GameRowViewModel? _pressedGameRow;
    private DllType? _detailsFamily;
    private Window GameDialogOwner => _gameDetails ?? (Window)this;

    private void GameItem_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _pressedGameRow = null;
        if (!e.GetCurrentPoint(sender as Control).Properties.IsLeftButtonPressed) return;
        if (e.Source is Control source && (source is ToggleButton || source.GetVisualAncestors().Any(control => control is ToggleButton))) return;
        if (sender is Control { DataContext: GameRowViewModel row })
        {
            _pressedGameRow = row;
        }
    }

    private async void GameItem_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        var pressedRow = _pressedGameRow;
        _pressedGameRow = null;
        if (e.InitialPressMouseButton != MouseButton.Left || e.Handled) return;
        if (e.Source is Control source && (source is ToggleButton || source.GetVisualAncestors().Any(control => control is ToggleButton))) return;
        if (sender is Control { DataContext: GameRowViewModel row } control)
        {
            if (pressedRow is not null)
            {
                var localPoint = e.GetPosition(control);
                var localBounds = new Avalonia.Rect(control.Bounds.Size);
                if (!ReferenceEquals(pressedRow, row) || !localBounds.Contains(localPoint))
                {
                    return;
                }
            }
            e.Handled = true;
            try { await ActivateGameAsync(row); }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
            catch (Exception error) { ReportActionError($"Could not open {row.Name}", error); }
        }
    }

    private async void GameItem_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.Key is not (Key.Enter or Key.Space) || e.Source is ToggleButton) return;
        if (sender is Control { DataContext: GameRowViewModel row })
        {
            e.Handled = true;
            try { await ActivateGameAsync(row); }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
            catch (Exception error) { ReportActionError($"Could not open {row.Name}", error); }
        }
    }

    internal async Task ActivateGameAsync(GameRowViewModel row)
    {
        if (!_viewModel.CanInteract || _gameDetails is not null || !TryGetLibrary(out var library)) return;
        if (_viewModel.IsBatchMode) { row.IsSelected = !row.IsSelected; return; }
        var sender = new MenuItem { Tag = row };
        var manual = library.State.ManualGames.Any(game => PathComparer.Equals(game.RootPath, row.RootPath));
        var presetKey = DlssPresetUi.NormalizeGameKey(row.RootPath);
        _gameDetails = new GameDetailsWindow(row, manual, title =>
        {
            row.SetTitle(ManualGameTitle.Save(library, row.RootPath, title));
            ApplyGameView();
        }, async action =>
        {
            var previousStatus = _viewModel.StatusText;
            switch (action)
            {
                case GameDetailsAction.Launch: await GameLaunchAsync(sender); break;
                case GameDetailsAction.LaunchSetup: await GameLaunchSetupAsync(sender); break;
                case GameDetailsAction.Notes: await GameNotesAsync(sender); break;
                case GameDetailsAction.History: await GameHistoryAsync(sender); break;
                case GameDetailsAction.Favorite: GameFavorite_Click(sender, new RoutedEventArgs()); break;
                case GameDetailsAction.Reload: await GameReloadAsync(sender); break;
                case GameDetailsAction.Hide: GameHide_Click(sender, new RoutedEventArgs()); break;
                case GameDetailsAction.Cover: await GameCustomCoverAsync(sender); break;
                case GameDetailsAction.UpdateLatest: await GameUpdateLatestAsync(sender); break;
                case GameDetailsAction.Streamline: await OpenStreamlineAsync(sender); break;
                case GameDetailsAction.Restore: await GameRestoreDllsAsync(sender); break;
                case GameDetailsAction.ScanDetails: await new OperationReportWindow(row.Name, row.ScanDetail, true).ShowDialog(GameDialogOwner); break;
                case GameDetailsAction.Remove: await GameRemoveAsync(sender); break;
                case GameDetailsAction.EditTags: await GameEditTagsAsync(sender); break;
            }
            if (_gameDetails is not null && !string.Equals(_viewModel.StatusText, previousStatus, StringComparison.Ordinal))
            {
                _gameDetails.ShowStatus(_viewModel.StatusText);
            }
        }, async family =>
        {
            _detailsFamily = family;
            var previousStatus = _viewModel.StatusText;
            try { await GameDllVersionsAsync(sender); }
            finally { _detailsFamily = null; }
            if (_gameDetails is not null && !string.Equals(_viewModel.StatusText, previousStatus, StringComparison.Ordinal))
            {
                _gameDetails.ShowStatus(_viewModel.StatusText);
            }
        },
        gamePresets: library.State.GameDlssPresets.GetValueOrDefault(presetKey),
        globalPresets: library.State.GlobalDlssPresets,
        savePresets: updated => library.UpdateState(state =>
        {
            if (updated.IsEmpty && !(updated.AdditionalData?.Count > 0))
            {
                state.GameDlssPresets.Remove(presetKey);
            }
            else
            {
                state.GameDlssPresets[presetKey] = updated.Clone();
            }
        }),
        syncSteamLaunchOptions: string.IsNullOrWhiteSpace(row.Game.SteamAppId)
            ? null
            : () => SyncSteamLaunchOptionsForGameAsync(library, row));
        try { await _gameDetails.ShowDialog(this); }
        finally { _gameDetails = null; }
    }

    private async Task<string> SyncSteamLaunchOptionsForGameAsync(
        PersistentLibrary library,
        GameRowViewModel row)
    {
        var appId = row.Game.SteamAppId;
        if (string.IsNullOrWhiteSpace(appId))
        {
            return "This game does not have a Steam App ID.";
        }

        try
        {
            var steamGames = _lastSteamGames.ToList();
            if (!steamGames.Any(game => string.Equals(game.AppId, appId, StringComparison.OrdinalIgnoreCase)))
            {
                steamGames.Add(new SteamGame(appId, row.Name, row.RootPath, row.RootPath, string.Empty));
            }

            var state = library.State;
            var result = await Task.Run(() => SteamLaunchOptionsSync.Sync(
                state,
                steamGames,
                dryRun: false,
                singleAppId: appId));
            var summary = FormatSteamLaunchSyncSummary(result);
            _viewModel.StatusText = summary;
            return summary;
        }
        catch (InvalidOperationException error)
        {
            _viewModel.StatusText = error.Message;
            return error.Message;
        }
    }

    internal static string FormatSteamLaunchSyncSummary(SteamLaunchSyncResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.FilesExamined == 0 && result.Warnings.Count > 0)
        {
            return string.Join(" ", result.Warnings);
        }

        var message = result.AppsUpdated == 0
            ? $"Steam Launch Options are already up to date ({result.FilesExamined} file{DialogUi.Plural(result.FilesExamined)} checked)."
            : $"Synced Steam Launch Options: updated {result.AppsUpdated} app{DialogUi.Plural(result.AppsUpdated)} across {result.FilesModified} file{DialogUi.Plural(result.FilesModified)}.";
        if (result.Warnings.Count > 0)
        {
            message += " " + string.Join(" ", result.Warnings);
        }

        return message;
    }
}
