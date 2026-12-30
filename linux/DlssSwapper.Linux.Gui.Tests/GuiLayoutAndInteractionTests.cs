using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DlssSwapper.Linux.Cli.Core;
using DlssSwapper.Linux.Cli.Platform;
using DlssSwapper.Linux.Gui;
using DlssSwapper.Linux.Gui.ViewModels;
using Xunit;

namespace DlssSwapper.Linux.Gui.Tests;

[Collection("Avalonia")]
public sealed class GuiLayoutAndInteractionTests(AvaloniaHeadlessFixture fixture)
{
    [Fact]
    public void MainWindow_NavRailToolbarSelectionStripFooterAndCardSizeSync() => fixture.Run(root =>
    {
        LanguageAppearance.Apply("en-US");
        var stateDir = System.IO.Path.Combine(root, "layout-main-state");
        var gameDir = Directory.CreateDirectory(System.IO.Path.Combine(root, "FixtureGame")).FullName;
        File.WriteAllBytes(System.IO.Path.Combine(gameDir, "nvngx_dlss.dll"), StreamlineMutationDialogTests.DllBytes("layout"));

        var library = new PersistentLibrary(new LibraryStateStore(stateDir));
        library.UpdateState(state =>
        {
            state.HasSelectedStorageProfile = true;
            state.HasCompletedInitialDeepScan = true;
            state.GridView = true;
            state.CardSize = 5;
        });
        library.AddManualGames([gameDir]);

        var window = new MainWindow(new MainWindowServices(
            () => new(DllCatalog.Empty(), new PersistentLibrary(new LibraryStateStore(stateDir)), null),
            _ => Task.FromResult(new SteamDiscoveryResult([], [])),
            (_, _) => new([], []),
            () => null));
        try
        {
            window.Show();
            var vm = (MainWindowViewModel)window.DataContext!;
            WaitUntil(() => !vm.IsLoadingLibrary && !vm.IsBusy && !vm.IsPublishingView);
            TestUi.Flush();

            var navRail = window.FindControl<Border>("NavigationRail")!;
            var gamesHost = window.FindControl<Grid>("GamesPageHost")!;
            var gamesInner = gamesHost.Children.OfType<Grid>().Single();
            var libraryHost = window.FindControl<ContentControl>("LibraryPageHost")!;
            var settingsHost = window.FindControl<ContentControl>("SettingsPageHost")!;
            var toolbar = window.FindControl<StackPanel>("GameToolbar")!;
            var batchButton = window.FindControl<Button>("BatchModeButton")!;
            var cardSizeCombo = window.FindControl<ComboBox>("GridCardSizeInput")!;
            var footerStatus = window.FindControl<TextBlock>("GamesFooterStatusText")!;
            var libNav = window.FindControl<Button>("LibraryNavigationButton")!;
            var setNav = window.FindControl<Button>("SettingsNavigationButton")!;

            // Batch button must NOT render a dropdown chevron and must toggle commandActive class.
            Assert.DoesNotContain(batchButton.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>(), p => p.Classes.Contains("commandChevron"));
            Assert.DoesNotContain(batchButton.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "⌄");
            Assert.DoesNotContain("commandActive", batchButton.Classes);
            batchButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            TestUi.Flush();
            Assert.True(vm.IsBatchMode);
            Assert.Contains("commandActive", batchButton.Classes);

            // Footer status bar remains populated when idle.
            Assert.False(string.IsNullOrWhiteSpace(footerStatus.Text));
            Assert.True(footerStatus.IsEffectivelyVisible);

            // Nav buttons remain enabled while IsBusy is true (unless HasStartupError).
            vm.IsBusy = true;
            TestUi.Flush();
            Assert.True(libNav.IsEnabled);
            Assert.True(setNav.IsEnabled);
            vm.IsBusy = false;
            TestUi.Flush();

            var commands = toolbar.Children.OfType<Button>().ToArray();
            Assert.Equal(7, commands.Length);
            Assert.True(cardSizeCombo.Bounds.Width >= 72, $"GridCardSizeInput too narrow: {cardSizeCombo.Bounds.Width}");

            // Check layout geometry across widths 620..1920.
            foreach (var width in new[] { 620d, 720d, 800d, 1280d, 1920d })
            {
                window.Width = width;
                window.Height = 900;
                TestUi.Flush();

                var navRect = Bounds(navRail, window);
                var gamesInnerRect = Bounds(gamesInner, window);
                Assert.True(navRect.Right <= gamesInnerRect.Left + 0.5, $"Nav rail overlaps Games content at width {width}: {navRect} vs {gamesInnerRect}");
                Assert.True(navRect.Right <= libraryHost.Margin.Left + 0.5, $"Nav rail overlaps Library host margin at width {width}");
                Assert.True(navRect.Right <= settingsHost.Margin.Left + 0.5, $"Nav rail overlaps Settings host margin at width {width}");

                foreach (var button in commands)
                {
                    var r = Bounds(button, window);
                    Assert.True(r.Width >= 60 && r.X >= 0 && r.Right <= window.ClientSize.Width + 1 && r.Bottom <= window.ClientSize.Height + 1,
                        $"Toolbar button clipped/undersized at width {width}: {AutomationProperties.GetName(button)} {r}");
                }

                var selectionStrip = window.FindControl<Grid>("SelectionStrip")!;
                var selectionHost = window.FindControl<Border>("SelectionCommandsHost")!;
                var stripParent = selectionStrip.GetVisualParent() as Border;
                Assert.NotNull(stripParent);
                Assert.True(stripParent!.BorderThickness.Bottom >= 1, "SelectionStrip should be framed by its parent divider border.");
                Assert.False(Bounds(cardSizeCombo, window).Intersects(Bounds(selectionHost, window)),
                    $"Card size selector overlaps batch commands at width {width}");
            }

            // Changing CardSize on MainWindow must sync into cached SettingsPage without reverting.
            setNav.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            TestUi.Flush();
            var settingsPage = Assert.IsType<SettingsPage>(settingsHost.Content);
            Assert.Equal(5, settingsPage.FindControl<NumericUpDown>("GridCardSizeInput")!.Value);

            window.FindControl<Button>("GamesNavigationButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            TestUi.Flush();
            cardSizeCombo.SelectedItem = 8;
            TestUi.Flush();
            Assert.Equal(8, vm.GridCardSize);

            setNav.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            TestUi.Flush();
            Assert.Equal(8, settingsPage.FindControl<NumericUpDown>("GridCardSizeInput")!.Value);

            settingsPage.FindControl<CheckBox>("AllowDebugCheckBox")!.IsChecked = true;
            TestUi.Flush();
            Assert.Equal(8, new PersistentLibrary(new LibraryStateStore(stateDir)).State.CardSize);
        }
        finally
        {
            window.Close();
            TestUi.Flush();
        }
    });

    [Fact]
    public void LibraryPage_WrapsFamilyTabsAndReleaseCardsWithoutHorizontalOverflow() => fixture.Run(root =>
    {
        LanguageAppearance.Apply("en-US");
        var page = new LibraryPage(DllCatalog.Empty(), null, new DownloadCache(cacheRoot: System.IO.Path.Combine(root, "lib-cache")));
        var host = new Window { Content = page, Width = 620, Height = 700 };
        host.Show();
        try
        {
            var entries = Enumerable.Range(1, 12)
                .Select(i => new DllLibraryEntryViewModel(
                    new DllCatalogEntry(DllType.Dlss, $"310.{i}.0", (ulong)i, $"{i:x32}", "", null, 1024, 0, true, false),
                    isCached: i <= 3))
                .ToArray();
            var entryList = page.FindControl<ListBox>("EntryListBox")!;
            var familyList = page.FindControl<ListBox>("FamilyComboBox")!;
            entryList.ItemsSource = entries;

            foreach (var width in new[] { 620d, 800d, 1280d })
            {
                host.Width = width;
                TestUi.Flush();

                foreach (var name in new[] { "ImportButton", "ExportAllButton", "DownloadLatestButton", "RefreshButton" })
                {
                    var btn = page.FindControl<Button>(name)!;
                    var rect = Bounds(btn, page);
                    Assert.True(rect.Width >= 60 && rect.X >= 0 && rect.Right <= page.Bounds.Width + 1,
                        $"Library button clipped/undersized at width {width}: {name} {rect}");
                }

                // Family tabs wrap cleanly and expose ALL 11 families including Streamline SDK.
                Assert.IsType<WrapPanel>(familyList.ItemsPanelRoot);
                Assert.Equal(ScrollBarVisibility.Disabled, ScrollViewer.GetHorizontalScrollBarVisibility(familyList));
                var familyItems = familyList.GetVisualDescendants().OfType<ListBoxItem>().Where(i => i.IsEffectivelyVisible).ToArray();
                Assert.Equal(11, familyItems.Length);
                foreach (var item in familyItems)
                {
                    var rect = Bounds(item, familyList);
                    Assert.True(rect.X >= -0.5 && rect.Right <= familyList.Bounds.Width + 1,
                        $"Family tab '{item.DataContext}' overflows at width {width}: {rect} vs {familyList.Bounds.Width}");
                }

                // Release cards use WrapPanel with zero padding ListBoxItem chrome and zero overlap.
                Assert.IsType<WrapPanel>(entryList.ItemsPanelRoot);
                Assert.Equal(ScrollBarVisibility.Disabled, ScrollViewer.GetHorizontalScrollBarVisibility(entryList));
                var cardItems = entryList.GetVisualDescendants().OfType<ListBoxItem>().Where(i => i.IsEffectivelyVisible).ToArray();
                Assert.True(cardItems.Length == 12);
                Assert.Equal(default, cardItems[0].Padding);
                var distinctYs = cardItems.Select(i => Math.Round(Bounds(i, entryList).Y)).Distinct().Count();
                Assert.True(distinctYs >= 2, $"Expected wrapped rows at width {width}, got {distinctYs} row(s).");
                for (var i = 0; i < cardItems.Length; i++)
                {
                    for (var j = i + 1; j < cardItems.Length; j++)
                    {
                        var inter = Bounds(cardItems[i], entryList).Intersect(Bounds(cardItems[j], entryList));
                        Assert.False(inter.Width > 1 && inter.Height > 1, $"Library cards overlap at width {width}: {i} vs {j}");
                    }
                }
            }
        }
        finally
        {
            host.Close();
            TestUi.Flush();
        }
    });

    [Fact]
    public void SettingsPage_AndDialogs_HaveClearanceProperSizingAndLiveFeedback() => fixture.RunWithOwner((owner, root) =>
    {
        LanguageAppearance.Apply("en-US");
        var store = new LibraryStateStore(System.IO.Path.Combine(root, "settings-layout-state"));
        var library = new PersistentLibrary(store);

        // 1. SettingsPage checks.
        var page = new SettingsPage(library);
        page.EnableImmediateSettings();
        var host = new Window { Content = page, Width = 800, Height = 820 };
        host.Show();
        try
        {
            TestUi.Flush();
            foreach (var name in new[] { "ScanConcurrencyInput", "ArtworkConcurrencyInput", "UiBatchInput", "BatchConcurrencyInput", "GridCardSizeInput" })
            {
                var input = page.FindControl<NumericUpDown>(name)!;
                Assert.True(input.Width >= 150, $"{name} too narrow: {input.Width}");
            }

            var sections = page.FindControl<StackPanel>("SettingsSections")!;
            Assert.True(sections.Margin.Right >= 14, $"SettingsSections lacks scrollbar clearance: {sections.Margin}");

            var builtInExpander = page.GetVisualDescendants().OfType<Expander>()
                .First(e => Equals(e.Header, "Built-in patterns"));
            Assert.Equal(Avalonia.Layout.HorizontalAlignment.Stretch, builtInExpander.HorizontalAlignment);

            page.FindControl<NumericUpDown>("ScanConcurrencyInput")!.Value = 5;
            TestUi.Flush();
            page.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Reset performance defaults"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            TestUi.Flush();
            Assert.Equal(15, new PersistentLibrary(new LibraryStateStore(store.StateDirectory)).State.Performance.ScanConcurrency);
        }
        finally
        {
            host.Close();
            TestUi.Flush();
        }

        // 2. GameDetailsWindow checks.
        var game = new GameRowViewModel(new SelectedGame("Details Layout Fixture", root, null));
        GameDetailsWindow? details = null;
        details = new GameDetailsWindow(
            game,
            manual: false,
            saveTitle: _ => { },
            action: action =>
            {
                if (action == GameDetailsAction.Favorite)
                {
                    game.ApplyPreference(new GamePreferenceState { IsFavorite = !game.IsFavorite });
                }
                return Task.CompletedTask;
            },
            chooseVersion: _ => Task.CompletedTask);
        var detailsClosed = details.ShowDialog(owner);
        try
        {
            TestUi.Flush();
            var scroll = details.GetVisualDescendants().OfType<ScrollViewer>().First(sv => sv.Content is StackPanel);
            Assert.True(((StackPanel)scroll.Content!).Margin.Right >= 14, "GameDetailsWindow fields lack scrollbar clearance.");

            var favoriteBtn = details.GetVisualDescendants().OfType<Button>()
                .Single(b => Equals(b.Tag, GameDetailsAction.Favorite));
            Assert.DoesNotContain("commandActive", favoriteBtn.Classes);
            favoriteBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            TestUi.Flush();
            Assert.Contains("commandActive", favoriteBtn.Classes);

            details.ShowStatus("Visible action feedback");
            TestUi.Flush();
            var statusBlock = details.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "Visible action feedback");
            Assert.True(statusBlock.IsEffectivelyVisible);
            Assert.True(statusBlock.GetVisualAncestors().OfType<ScrollViewer>().Count() == 1);
            Assert.NotSame(scroll, statusBlock.GetVisualAncestors().OfType<ScrollViewer>().Single());
        }
        finally
        {
            details.Close();
            TestUi.Flush();
            Assert.True(detailsClosed.IsCompleted);
        }

        // 3. DllRestoreWindow button spacing check.
        var restore = new DllRestoreWindow(new SelectedGame("Restore Layout Fixture", root, null));
        var restoreClosed = restore.ShowDialog(owner);
        try
        {
            TestUi.Flush();
            var restoreBtn = restore.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Restore selected families"));
            var closeBtn = restore.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Close"));
            WaitUntil(() => closeBtn.IsEnabled);
            var gap = Bounds(closeBtn, restore).X - Bounds(restoreBtn, restore).Right;
            Assert.True(gap >= 6, $"DllRestoreWindow buttons glued/overlapping (gap={gap}).");
        }
        finally
        {
            restore.Close();
            WaitUntil(() => restoreClosed.IsCompleted);
            Assert.True(restoreClosed.IsCompleted);
        }

        // 4. GameTagsWindow & BatchTagWindow right clearance checks.
        var tags = new GameTagsWindow("Tag Layout", ["RPG"], ["Action", "RPG"]);
        var tagsClosed = tags.ShowDialog<IReadOnlyList<string>?>(owner);
        try
        {
            TestUi.Flush();
            var tagsPanel = tags.GetVisualDescendants().OfType<StackPanel>().Single(p => p.Name == "ExistingTagsPanel");
            Assert.True(tagsPanel.Margin.Right >= 14, "GameTagsWindow panel lacks scrollbar clearance.");
        }
        finally
        {
            tags.Close();
            TestUi.Flush();
            Assert.True(tagsClosed.IsCompleted);
        }

        var batchTags = new BatchTagWindow(2, ["Action", "RPG"], ["RPG"]);
        var batchTagsClosed = batchTags.ShowDialog<BatchTagResult?>(owner);
        try
        {
            TestUi.Flush();
            var addPanel = batchTags.GetVisualDescendants().OfType<StackPanel>().Single(p => p.Name == "AddExistingTagsPanel");
            var removePanel = batchTags.GetVisualDescendants().OfType<StackPanel>().Single(p => p.Name == "RemoveTagsPanel");
            Assert.True(addPanel.Margin.Right >= 14, "BatchTagWindow add panel lacks scrollbar clearance.");
            Assert.True(removePanel.Margin.Right >= 14, "BatchTagWindow remove panel lacks scrollbar clearance.");
        }
        finally
        {
            batchTags.Close();
            TestUi.Flush();
            Assert.True(batchTagsClosed.IsCompleted);
        }
    });

    private static Rect Bounds(Control control, Visual parent) =>
        new(control.TranslatePoint(default, parent)!.Value, control.Bounds.Size);

    private static void WaitUntil(Func<bool> condition)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && timer.Elapsed < TimeSpan.FromSeconds(10))
        {
            TestUi.Flush();
            Thread.Sleep(1);
        }

        Assert.True(condition(), "Timed out waiting for headless Avalonia condition.");
    }
}
