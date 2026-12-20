using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using DlssSwapper.Linux.Cli.Core;
using DlssSwapper.Linux.Cli.Platform;
using DlssSwapper.Linux.Gui;
using DlssSwapper.Linux.Gui.ViewModels;
using Xunit;

namespace DlssSwapper.Linux.Gui.Tests;

[Collection("Avalonia")]
public sealed class MainWindowBatchingTests(AvaloniaHeadlessFixture fixture)
{
    [Fact]
    public void MainWindow_BatchesFiltersSelectsSwitchesGridAndRefreshes() => fixture.Run(root =>
    {
        var library = new PersistentLibrary(new LibraryStateStore(Path.Combine(root, "large-view-state")));
        var games = Enumerable.Range(0, 200).Select(i => new SteamGame(i.ToString(), $"Game {i:000}",
            Path.Combine(root, $"cached-game-{i:000}"), root, Path.Combine(root, $"appmanifest_{i}.acf"))).ToArray();
        library.UpdateState(state =>
        {
            state.HasSelectedStorageProfile = true; state.HasCompletedInitialDeepScan = true;
            state.UiCollectionBatchSize = 10; state.GridView = false;
        });
        library.UpdateGamePreference(games[1].InstallDirectory, preference => preference.IsFavorite = true);
        DiscoverySnapshot.Save(library, new(games, []), new([], []));
        DiscoverySnapshot.SaveScans(library, games.Select(game => new ScanResult(new(game.Name, game.InstallDirectory, game.AppId),
            [new(DllType.Dlss, Path.Combine(game.InstallDirectory, "nvngx_dlss.dll"), "nvngx_dlss.dll", "", "2.0")], [])).ToArray());
        var pending = new TaskCompletionSource<SteamDiscoveryResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var window = new MainWindow(new MainWindowServices(
            () => new(DllCatalog.Empty(), new PersistentLibrary(new LibraryStateStore(library.StateDirectory)), null),
            token => pending.Task.WaitAsync(token), (_, _) => new([], []), () => null));
        try
        {
            window.Show();
            var vm = (MainWindowViewModel)window.DataContext!;
            Pump(() => vm.IsBusy && !vm.IsPublishingView);
            vm.StatusText = new string('W', 200);
            foreach (var width in new[] { 720, 800, 1100 })
            {
                window.Width = width; Dispatcher.UIThread.RunJobs();
                var header = window.FindControl<Grid>("GameHeaderStatus")!;
                var toolbar = window.FindControl<StackPanel>("GameToolbar")!;
                var progress = window.FindControl<ProgressBar>("GameHeaderProgress")!;
                var status = window.FindControl<TextBlock>("GameHeaderStatusText")!;
                var right = header.TranslatePoint(default, window)!.Value.X + header.Bounds.Width;
                Check(right <= toolbar.TranslatePoint(default, window)!.Value.X && header.ClipToBounds
                    && progress.Bounds.Width <= 20 && status.Bounds.Right <= header.Bounds.Width + 1,
                    "Busy header overlaps toolbar at width " + width);
            }
            Check(vm.Games.Count == 200 && vm.GameGroups.Sum(group => group.Items.Count) == 201,
                "Batched startup lost rows or favourite duplication");
            Check(vm.ListRows.Count > 0 && vm.GridRows.Count == 0,
                "List view should populate only ListRows.");
            var selected = vm.Games.Single(row => row.Name == "Game 001"); selected.IsSelected = true;
            var search = window.FindControl<TextBox>("SearchTextBox")!;
            search.Text = "Game 019";
            Dispatcher.UIThread.RunJobs();
            search.Text = "Game 001";
            Pump(() => !vm.IsPublishingView && vm.Games.Count == 1 && vm.Games[0].Name == "Game 001");
            Check(vm.Games[0].IsSelected && vm.SelectedCount == 1
                && vm.GameGroups.All(group => group.Items.All(row => row.Name == "Game 001")),
                "Latest filter lost selection or retained stale rendered rows");
            search.Text = "";
            Pump(() => !vm.IsPublishingView && vm.Games.Count == 200);
            Check(vm.Games.Single(row => row.Name == "Game 001").IsSelected, "Clearing filter discarded selected root");
            vm.IsGridView = true;
            Dispatcher.UIThread.RunJobs();
            Check(vm.GameGroups.Sum(group => group.Items.Count) == 201, "Grid mode changed grouped membership");
            Check(vm.GridRows.Count > 0 && vm.ListRows.Count == 0,
                "Grid view should populate only GridRows.");
            var changedDuringRefresh = false;
            vm.Games.CollectionChanged += (_, change) =>
            {
                if (!changedDuringRefresh && vm.IsBusy
                    && change.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
                {
                    changedDuringRefresh = true;
                    search.Text = "Game 019";
                }
            };
            pending.SetResult(new(games, []));
            Pump(() => !vm.IsBusy && !vm.IsPublishingView);
            Check(changedDuringRefresh && vm.Games.Count == 1 && vm.Games[0].Name == "Game 019"
                && vm.GameGroups.All(group => group.Items.All(row => row.Name == "Game 019")),
                "Refresh ignored the filter changed during row preparation");
            search.Text = "";
            Pump(() => !vm.IsPublishingView && vm.Games.Count == 200);
            Check(vm.Games.Count == 200 && vm.Games.Single(row => row.Name == "Game 001").IsSelected,
                "Refresh row preparation lost cached membership or selection");
        }
        finally { window.Close(); Dispatcher.UIThread.RunJobs(); }
        Console.WriteLine($"PASS actual MainWindow {("JSON")} 200-row batching/filter/selection/grid/refresh (not native responsiveness acceptance)");
    });

    [Fact]
    public void MainWindow_VirtualizationAndSingleActiveView_With520Games() => fixture.Run(root =>
    {
        var library = new PersistentLibrary(new LibraryStateStore(Path.Combine(root, "virtualized-520-state")));
        var games = Enumerable.Range(0, 520).Select(i => new SteamGame(i.ToString(), $"Game {i:000}",
            Path.Combine(root, $"v-game-{i:000}"), root, Path.Combine(root, $"appmanifest_{i}.acf"))).ToArray();
        library.UpdateState(state =>
        {
            state.HasSelectedStorageProfile = true;
            state.HasCompletedInitialDeepScan = true;
            state.GridView = false;
        });
        DiscoverySnapshot.Save(library, new(games, []), new([], []));
        DiscoverySnapshot.SaveScans(library, games.Select(game => new ScanResult(new(game.Name, game.InstallDirectory, game.AppId),
            [new(DllType.Dlss, Path.Combine(game.InstallDirectory, "nvngx_dlss.dll"), "nvngx_dlss.dll", "", "2.0")], [])).ToArray());

        var window = new MainWindow(new MainWindowServices(
            () => new(DllCatalog.Empty(), new PersistentLibrary(new LibraryStateStore(library.StateDirectory)), null),
            _ => Task.FromResult(new SteamDiscoveryResult(games, [])),
            (_, _) => new([], []),
            () => null));
        try
        {
            window.Show();
            var vm = (MainWindowViewModel)window.DataContext!;
            Pump(() => !vm.IsBusy && !vm.IsPublishingView && vm.Games.Count == 520);
            TestUi.Flush();

            var listViewport = window.FindControl<ListBox>("GameListViewport")!;
            var gridViewport = window.FindControl<ListBox>("GameGridViewport")!;
            var expectedCount = vm.GameGroups.Sum(group => group.Items.Count);
            Check(vm.IsListView, "Expected list view initially.");
            Check(vm.ListRows.OfType<GameRowViewModel>().Count() == expectedCount,
                "ListRows did not contain every grouped game row.");
            Check(vm.GridRows.Count == 0, "GridRows must remain empty while IsListView is true.");
            Check(listViewport.ItemsPanelRoot is VirtualizingStackPanel,
                "GameListViewport must use VirtualizingStackPanel.");

            vm.IsGridView = true;
            TestUi.Flush();
            Check(vm.IsGridView, "Expected grid view after toggle.");
            Check(vm.ListRows.Count == 0, "ListRows must be cleared while IsGridView is true.");
            Check(vm.GridRows.OfType<GameGridRowViewModel>().Sum(row => row.Items.Count) == expectedCount,
                "GridRows did not contain every grouped game row.");
            Check(gridViewport.ItemsPanelRoot is VirtualizingStackPanel,
                "GameGridViewport must use VirtualizingStackPanel.");

            vm.IsGridView = false;
            TestUi.Flush();
            Check(vm.GridRows.Count == 0 && vm.ListRows.OfType<GameRowViewModel>().Count() == expectedCount,
                "Returning to list view did not restore single-active-view exclusivity.");
        }
        finally
        {
            window.Close();
            TestUi.Flush();
        }
    });
    private static void Pump(Func<bool> condition)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && timer.Elapsed < TimeSpan.FromSeconds(20))
        { Dispatcher.UIThread.RunJobs(); Thread.Sleep(1); }
        Check(condition(), "Batched main-window view did not finish");
    }
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
}
