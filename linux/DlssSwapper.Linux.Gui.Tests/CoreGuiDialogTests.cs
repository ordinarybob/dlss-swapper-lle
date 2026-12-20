using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DlssSwapper.Linux.Cli.Core;
using DlssSwapper.Linux.Gui;
using DlssSwapper.Linux.Gui.ViewModels;
using Xunit;

namespace DlssSwapper.Linux.Gui.Tests;

[Collection("Avalonia")]
public sealed class CoreGuiDialogTests(AvaloniaHeadlessFixture fixture)
{
    [Fact]
    public void GameRowViewModel_ReplacesStaleCacheLabelsOnFreshScan() => fixture.Run(root =>
    {
        var gameRoot = Path.Combine(root, "Folder name");
        Directory.CreateDirectory(gameRoot);
        var cachedScan = new ScanResult(new("Cached fixture", gameRoot, null),
            [new(DllType.Dlss, Path.Combine(gameRoot, "nvngx_dlss.dll"), "nvngx_dlss.dll", "", "2.0")], [])
            { CachedAtUtc = DateTimeOffset.UtcNow };
        var cachedRow = new GameRowViewModel(cachedScan.Game);
        cachedRow.SetScanResult(cachedScan);
        Assert.True(cachedRow.ScanSummary.StartsWith("Last known") && cachedRow.CardDllVersion.Contains("last known")
            && cachedRow.ScanDetail.Contains("not verified this session"), "Cached results were presented as freshly scanned");
        cachedRow.SetScanResult(cachedScan with { CachedAtUtc = null });
        Assert.True(!cachedRow.ScanSummary.Contains("Last known") && !cachedRow.CardDllVersion.Contains("last known")
            && !cachedRow.ScanDetail.Contains("not verified this session"), "Fresh scan retained stale-cache labels");
    });

    [Fact]
    public void ManualGameImportDialog_SupportsCancelFailedSaveAndSave() => fixture.RunWithOwner((owner, root) =>
    {
        var library = CreateLibrary(root);
        var gameRoot = Path.Combine(root, "Folder name");
        Directory.CreateDirectory(gameRoot);

        var dialog = new ManualGameImportDialog(library, gameRoot, () => []);
        var result = dialog.ShowDialog<ManualGameState?>(owner);
        dialog.Width = dialog.MinWidth;
        dialog.Height = dialog.MinHeight;
        CheckActionsVisible(dialog);
        var fields = dialog.GetVisualDescendants().OfType<TextBox>().ToArray();
        Assert.True(fields.Single(field => !field.IsReadOnly).Text == "Folder name", "Name was not prepopulated");
        Assert.True(fields.Single(field => field.IsReadOnly).Text == gameRoot, "Read-only installation path missing");
        fields.Single(field => !field.IsReadOnly).Text = "Edited title";
        dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Pump(result);
        Assert.True(result.Result is null && library.State.ManualGames.Count == 0, "Cancel saved a draft game");

        dialog = new ManualGameImportDialog(library, gameRoot, () => []);
        result = dialog.ShowDialog<ManualGameState?>(owner);
        dialog.Width = dialog.MinWidth;
        dialog.Height = dialog.MinHeight;
        dialog.GetVisualDescendants().OfType<TextBox>().Single(field => !field.IsReadOnly).Text = "Edited title";
        using (var held = new FileStream(Path.Combine(library.StateDirectory, ".state.write.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Click(dialog, "Add game");
            Dispatcher.UIThread.RunJobs();
            Assert.True(!result.IsCompleted && library.State.ManualGames.Count == 0, "Failed save closed dialog or registered game");
            Assert.True(dialog.GetVisualDescendants().OfType<TextBox>().Single(field => !field.IsReadOnly).Text == "Edited title", "Failed save lost edited name");
            Assert.True(dialog.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text?.Contains("Could not add game:") == true), "Save error not displayed");
            CheckActionsVisible(dialog);
        }
        dialog.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Add game")).Focus();
        dialog.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        if (dialog.IsVisible) dialog.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Pump(result);
        Assert.True(result.Result?.Name == "Edited title", "Save did not return imported game");
        Assert.True(new PersistentLibrary(new LibraryStateStore(library.StateDirectory)).State.ManualGames.Single().Name == "Edited title", "Save did not persist title");
    });

    [Fact]
    public void SettingsWindow_LibraryToggleReorderAndLockFailurePersistImmediately() => fixture.RunWithOwner((owner, root) =>
    {
        var library = CreateLibrary(root);
        var gameRoot = Path.Combine(root, "Folder name");
        Directory.CreateDirectory(gameRoot);
        library.AddManualGames([gameRoot]);

        var settings = new SettingsWindow(library);
        var settingsResult = settings.ShowDialog<bool>(owner);
        CheckBox ManualToggle() => settings.GetVisualDescendants().OfType<CheckBox>().Single(control => Equals(control.Content, "Manually Added"));
        ManualToggle().IsChecked = false;
        Assert.True(!LibrarySelection.Enabled(library.State, "Manually Added") && library.State.ManualGames.Count == 1,
            "Toggle did not disable while preserving game");
        var row = ManualToggle().GetVisualAncestors().OfType<Grid>().First();
        row.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Move up"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(LibrarySelection.Read(library.State)[^2].Id == "Manually Added", "Move-up action did not persist order");
        using (var held = new FileStream(Path.Combine(library.StateDirectory, ".state.write.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            ManualToggle().IsChecked = true;
            Assert.True(ManualToggle().IsChecked == false && !LibrarySelection.Enabled(library.State, "Manually Added"),
                "Failed selector save left wrong checkbox state");
        }
        Click(settings, "Cancel");
        Pump(settingsResult);
        Assert.True(settings.LibrarySelectionChanged && !LibrarySelection.Enabled(new PersistentLibrary(new LibraryStateStore(library.StateDirectory)).State, "Manually Added"),
            "Cancel discarded immediate selector changes");
    });

    [Fact]
    public void SettingsWindow_DownloadedOnlyAndConcurrencyCancelSaveReloadAndLockFailure() => fixture.RunWithOwner((owner, root) =>
    {
        var library = CreateLibrary(root);

        var settings = new SettingsWindow(library);
        var settingsResult = settings.ShowDialog<bool>(owner);
        settings.FindControl<CheckBox>("OnlyDownloadedCheckBox")!.IsChecked = true;
        settings.FindControl<NumericUpDown>("ScanConcurrencyInput")!.Value = 7;
        settings.FindControl<NumericUpDown>("ArtworkConcurrencyInput")!.Value = 9;
        settings.FindControl<NumericUpDown>("BatchConcurrencyInput")!.Value = 3;
        settings.FindControl<NumericUpDown>("UiBatchInput")!.Value = 30;
        Click(settings, "Cancel");
        Pump(settingsResult);
        Assert.True(library.State.UiCollectionBatchSize == 550, "Cancel saved UI batch limit");
        Assert.True(library.State.BatchSwapConcurrency == 15, "Cancel saved batch concurrency");
        Assert.True(!library.State.OnlyShowDownloadedDlls, "Cancelled settings saved downloaded-only preference");
        Assert.True(library.State.ScanConcurrency is null && library.State.ArtworkConcurrency is null, "Cancelled settings saved concurrency overrides");

        settings = new SettingsWindow(library);
        settingsResult = settings.ShowDialog<bool>(owner);
        settings.FindControl<CheckBox>("OnlyDownloadedCheckBox")!.IsChecked = true;
        settings.FindControl<CheckBox>("HddModeCheckBox")!.IsChecked = true;
        Assert.True(settings.FindControl<NumericUpDown>("UiBatchInput")!.Value == 550, "Storage profile did not reset UI batch limit");
        Assert.True(settings.FindControl<NumericUpDown>("BatchConcurrencyInput")!.Value == 15, "HDD profile changed the batch default");
        Assert.True(settings.FindControl<NumericUpDown>("ScanConcurrencyInput")!.Value == 2 && settings.FindControl<NumericUpDown>("ArtworkConcurrencyInput")!.Value == 1, "HDD defaults not applied");
        settings.FindControl<CheckBox>("HddModeCheckBox")!.IsChecked = false;
        settings.FindControl<NumericUpDown>("ScanConcurrencyInput")!.Value = 7;
        Click(settings, "Reset performance defaults");
        Assert.True(settings.FindControl<NumericUpDown>("ScanConcurrencyInput")!.Value == 15 && settings.FindControl<NumericUpDown>("ArtworkConcurrencyInput")!.Value == 38, "Standard defaults not restored");
        settings.FindControl<NumericUpDown>("ScanConcurrencyInput")!.Value = 7;
        settings.FindControl<NumericUpDown>("ArtworkConcurrencyInput")!.Value = 9;
        settings.FindControl<NumericUpDown>("BatchConcurrencyInput")!.Value = 3;
        settings.FindControl<NumericUpDown>("UiBatchInput")!.Value = 30;
        Click(settings, "Save");
        Pump(settingsResult);
        Assert.True(new PersistentLibrary(new LibraryStateStore(library.StateDirectory)).State.UiCollectionBatchSize == 30, "UI batch limit did not persist");
        Assert.True(new PersistentLibrary(new LibraryStateStore(library.StateDirectory)).State.BatchSwapConcurrency == 3, "Batch concurrency did not persist");
        Assert.True(settingsResult.Result && new PersistentLibrary(new LibraryStateStore(library.StateDirectory)).State.OnlyShowDownloadedDlls, "Downloaded-only preference did not persist");

        settings = new SettingsWindow(library);
        settingsResult = settings.ShowDialog<bool>(owner);
        settings.FindControl<NumericUpDown>("UiBatchInput")!.Value = 80;
        using (var held = new FileStream(Path.Combine(library.StateDirectory, ".state.write.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Click(settings, "Save");
            Dispatcher.UIThread.RunJobs();
            Assert.True(!settingsResult.IsCompleted && library.State.UiCollectionBatchSize == 30, "Failed UI batch save closed settings or changed committed value");
            Assert.True(settings.FindControl<NumericUpDown>("UiBatchInput")!.Value == 80, "Failed save discarded edited batch limit");
        }
        Click(settings, "Cancel");
        Pump(settingsResult);
        var savedPerformance = new PersistentLibrary(new LibraryStateStore(library.StateDirectory)).State.Performance;
        Assert.True(savedPerformance.ScanConcurrency == 7 && savedPerformance.ArtworkConcurrency == 9, "Concurrency overrides did not persist");
        Assert.True(library.State.HasSelectedStorageProfile, "Saving performance settings did not mark the storage profile selected");
        Assert.True(new LinuxLibraryState { ScanConcurrency = -5, ArtworkConcurrency = 100 }.Performance == new PerformanceLimits(1, 64), "Concurrency bounds not enforced");
    });

    private static PersistentLibrary CreateLibrary(string root)
    {
        var library = new PersistentLibrary(new LibraryStateStore(Path.Combine(root, "state")));
        library.UpdateState(_ => { });
        return library;
    }

    private static void Click(Window window, string text) => window.GetVisualDescendants().OfType<Button>()
        .Single(button => Equals(button.Content, text)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void CheckActionsVisible(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        var error = window.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(text => text.Text?.StartsWith("Could not add game:") == true);
        if (error is not null)
        {
            var cover = window.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Add cover (optional)"));
            var coverOrigin = cover.TranslatePoint(default, window)!.Value;
            var errorOrigin = error.TranslatePoint(default, window)!.Value;
            Assert.True(coverOrigin.Y + cover.Bounds.Height <= errorOrigin.Y, "Cover overlaps save error at minimum dialog size");
        }
        foreach (var button in window.GetVisualDescendants().OfType<Button>().Where(button => button.Content is string text && text is "Add game" or "Cancel"))
        {
            var origin = button.TranslatePoint(default, window) ?? throw new InvalidOperationException("Action is detached");
            Assert.True(button.Bounds.Width > 0 && button.Bounds.Height > 0 && origin.X >= 0 && origin.Y >= 0
                && origin.X + button.Bounds.Width <= window.ClientSize.Width + 1
                && origin.Y + button.Bounds.Height <= window.ClientSize.Height + 1, "Action is clipped at minimum dialog size");
        }
    }

    private static void Pump(Task task)
    {
        var timeout = System.Diagnostics.Stopwatch.StartNew();
        while (!task.IsCompleted && timeout.Elapsed < TimeSpan.FromSeconds(5))
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(1);
        }
        Assert.True(task.IsCompleted, "Dialog did not complete");
        task.GetAwaiter().GetResult();
    }
}
