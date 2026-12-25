using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DlssSwapper.Linux.Cli.Core;
using DlssSwapper.Linux.Cli.Platform;
using DlssSwapper.Linux.Gui;
using DlssSwapper.Linux.Gui.ViewModels;
using Xunit;

namespace DlssSwapper.Linux.Gui.Tests;

[Collection("Avalonia")]
public sealed class V103GuiFeaturesTests(AvaloniaHeadlessFixture fixture)
{
    [Fact]
    public void GameTagsAndBatchTagWindows_ValidatePersistAndUpdateGameRowViewModel() => fixture.RunWithOwner((owner, root) =>
    {
        LanguageAppearance.Apply("en-US");

        // 1. GameTagsWindow: pre-check, inline validation error, add new tags, Save, Cancel.
        var tagsWindow = new GameTagsWindow("Tag Fixture", ["RPG"], ["Action", "RPG"]);
        var tagsTask = tagsWindow.ShowDialog<IReadOnlyList<string>?>(owner);
        try
        {
            TestUi.Flush();
            var existingPanel = tagsWindow.GetVisualDescendants().OfType<StackPanel>().Single(p => p.Name == "ExistingTagsPanel");
            var checkBoxes = existingPanel.Children.OfType<CheckBox>().ToArray();
            Assert.Equal(2, checkBoxes.Length);
            Assert.True(checkBoxes.Single(c => Equals(c.Content, "RPG")).IsChecked == true);
            Assert.False(checkBoxes.Single(c => Equals(c.Content, "Action")).IsChecked == true);

            var newTagsBox = tagsWindow.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "NewTagsTextBox");
            var validation = tagsWindow.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "ValidationTextBlock");
            var saveButton = tagsWindow.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "SaveTagsButton");

            // Overlong tag stays open with inline validation error.
            newTagsBox.Text = new string('a', DlssSwapper.Shared.GameTagRules.MaxTagLength + 1);
            saveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            TestUi.Flush();
            Assert.False(tagsTask.IsCompleted);
            Assert.False(string.IsNullOrWhiteSpace(validation.Text));

            // Valid comma-separated tags save and normalize.
            newTagsBox.Text = "Co-op, Favorites";
            saveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitUntil(() => tagsTask.IsCompleted);
            Assert.Equal(new[] { "Co-op", "Favorites", "RPG" }, tagsTask.Result);
        }
        finally
        {
            if (tagsWindow.IsVisible) tagsWindow.Close();
            TestUi.Flush();
        }

        // Cancel returns null.
        var cancelWindow = new GameTagsWindow("Tag Fixture", ["RPG"], ["RPG"]);
        var cancelTask = cancelWindow.ShowDialog<IReadOnlyList<string>?>(owner);
        try
        {
            TestUi.Flush();
            cancelWindow.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "CancelTagsButton")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitUntil(() => cancelTask.IsCompleted);
            Assert.Null(cancelTask.Result);
        }
        finally
        {
            if (cancelWindow.IsVisible) cancelWindow.Close();
            TestUi.Flush();
        }

        // 2. BatchTagWindow: add + remove and clear-existing toggle.
        var batchWindow = new BatchTagWindow(2, ["Action", "RPG"], ["RPG"]);
        var batchTask = batchWindow.ShowDialog<BatchTagResult?>(owner);
        try
        {
            TestUi.Flush();
            var addPanel = batchWindow.GetVisualDescendants().OfType<StackPanel>().Single(p => p.Name == "AddExistingTagsPanel");
            addPanel.Children.OfType<CheckBox>().Single(c => Equals(c.Content, "Action")).IsChecked = true;
            batchWindow.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "AddTagsTextBox").Text = "Steam Deck";
            var removePanel = batchWindow.GetVisualDescendants().OfType<StackPanel>().Single(p => p.Name == "RemoveTagsPanel");
            removePanel.Children.OfType<CheckBox>().Single(c => Equals(c.Content, "RPG")).IsChecked = true;
            batchWindow.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ApplyBatchTagsButton")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitUntil(() => batchTask.IsCompleted);

            var result = Assert.IsType<BatchTagResult>(batchTask.Result);
            Assert.Equal(new[] { "Action", "Steam Deck" }, result.AddTags);
            Assert.Equal(new[] { "RPG" }, result.RemoveTags);
            Assert.False(result.ClearExisting);
        }
        finally
        {
            if (batchWindow.IsVisible) batchWindow.Close();
            TestUi.Flush();
        }

        var clearBatchWindow = new BatchTagWindow(2, ["Action"], ["Action"]);
        var clearBatchTask = clearBatchWindow.ShowDialog<BatchTagResult?>(owner);
        try
        {
            TestUi.Flush();
            var clearCheck = clearBatchWindow.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == "ClearExistingCheckBox");
            var removePanel = clearBatchWindow.GetVisualDescendants().OfType<StackPanel>().Single(p => p.Name == "RemoveTagsPanel");
            clearCheck.IsChecked = true;
            TestUi.Flush();
            Assert.False(removePanel.IsEnabled);
            clearBatchWindow.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ApplyBatchTagsButton")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitUntil(() => clearBatchTask.IsCompleted);
            var clearResult = Assert.IsType<BatchTagResult>(clearBatchTask.Result);
            Assert.True(clearResult.ClearExisting);
            Assert.Empty(clearResult.AddTags);
            Assert.Empty(clearResult.RemoveTags);
        }
        finally
        {
            if (clearBatchWindow.IsVisible) clearBatchWindow.Close();
            TestUi.Flush();
        }

        // 3. Persistence + GameRowViewModel tag properties and notifications.
        var stateDir = Path.Combine(root, "tags-state");
        var gameDir = Directory.CreateDirectory(Path.Combine(root, "TaggedGame")).FullName;
        var library = new PersistentLibrary(new LibraryStateStore(stateDir));
        library.SetTags(gameDir, ["RPG"]);
        var modified = library.ApplyBatchTags([gameDir], ["Action", "Steam Deck"], ["RPG"], clearExisting: false);
        Assert.Equal(1, modified);

        var row = new GameRowViewModel(new SelectedGame("TaggedGame", gameDir, null));
        var changedProps = new List<string>();
        row.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is not null) changedProps.Add(args.PropertyName);
        };
        row.ApplyPreference(library.FindGamePreference(gameDir)!);

        Assert.Equal(new[] { "Action", "Steam Deck" }, row.Tags);
        Assert.True(row.HasTags);
        Assert.Equal("Action, Steam Deck", row.TagsDisplay);
        Assert.Equal("action\tsteam deck", row.TagSortKey);
        Assert.Contains(nameof(GameRowViewModel.Tags), changedProps);
        Assert.Contains(nameof(GameRowViewModel.HasTags), changedProps);
        Assert.Contains(nameof(GameRowViewModel.TagsDisplay), changedProps);
        Assert.Contains(nameof(GameRowViewModel.TagSortKey), changedProps);
    });

    [Fact]
    public void MainWindow_SortByTag_OrdersTaggedGamesAlphabeticallyAheadOfUntaggedAndPersists() => fixture.Run(root =>
    {
        LanguageAppearance.Apply("en-US");
        var stateDir = Path.Combine(root, "sort-state");
        var untaggedDir = CreateGameWithDlss(root, "AAA Untagged", "v35");
        var rpgDir = CreateGameWithDlss(root, "Zelda RPG", "v35");
        var actionDir = CreateGameWithDlss(root, "Middle Action", "v35");

        var library = new PersistentLibrary(new LibraryStateStore(stateDir));
        library.UpdateState(state =>
        {
            state.HasSelectedStorageProfile = true;
            state.HasCompletedInitialDeepScan = true;
            state.GroupGameLibrariesTogether = false;
            state.GridView = false;
        });
        library.AddManualGames([untaggedDir, rpgDir, actionDir]);
        library.SetTags(rpgDir, ["RPG"]);
        library.SetTags(actionDir, ["Action"]);

        var window = CreateMainWindow(stateDir, DllCatalog.Empty(), []);
        try
        {
            window.Show();
            var vm = (MainWindowViewModel)window.DataContext!;
            WaitForMainWindowReady(vm);
            Assert.Equal(3, vm.Games.Count);

            // Trigger Sort -> Tag (A–Z) (Tag="3").
            var toolbar = window.FindControl<StackPanel>("GameToolbar")!;
            var sortButton = toolbar.Children.OfType<Button>().Single(b => AutomationProperties.GetName(b) == "Sort");
            var tagSortItem = ((MenuFlyout)sortButton.Flyout!).Items.OfType<MenuItem>()
                .Single(item => Equals(item.Tag?.ToString(), "3"));
            tagSortItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            WaitForMainWindowReady(vm);

            Assert.Equal(
                new[] { "Middle Action", "Zelda RPG", "AAA Untagged" },
                vm.Games.Select(row => row.Name).ToArray());

            var reloaded = new PersistentLibrary(new LibraryStateStore(stateDir)).State;
            Assert.Equal(3, reloaded.GameSortMode);
        }
        finally
        {
            window.Close();
            TestUi.Flush();
        }
    });

    [Fact]
    public void MainWindow_TriageAndTagFilters_FilterOutdatedModifiedFamilyTagsUntaggedAndClear() => fixture.Run(root =>
    {
        LanguageAppearance.Apply("en-US");
        var stateDir = Path.Combine(root, "triage-state");

        var oldDlssBytes = BuildVersionedPe64Dll("NVIDIA Deep Learning SuperSampling", "3.5.0.0");
        var newDlssBytes = BuildVersionedPe64Dll("NVIDIA Deep Learning SuperSampling", "3.8.10.0");
        var fsrBytes = BuildVersionedPe64Dll("AMD FidelityFX Super Resolution", "1.0.0.0");
        var slBytes = StreamlineMutationDialogTests.DllBytes("sl-interposer");

        var outdatedDir = Directory.CreateDirectory(Path.Combine(root, "OutdatedDlss")).FullName;
        var outdatedDllPath = Path.Combine(outdatedDir, "nvngx_dlss.dll");
        File.WriteAllBytes(outdatedDllPath, oldDlssBytes);
        File.WriteAllBytes(outdatedDllPath + ".dlsss", StreamlineMutationDialogTests.DllBytes("orig-dlss"));

        var fsrDir = Directory.CreateDirectory(Path.Combine(root, "CurrentFsr")).FullName;
        File.WriteAllBytes(Path.Combine(fsrDir, "amd_fidelityfx_dx12.dll"), fsrBytes);

        var slDir = Directory.CreateDirectory(Path.Combine(root, "StreamlineOnly")).FullName;
        File.WriteAllBytes(Path.Combine(slDir, "sl.interposer.dll"), slBytes);

        var catalog = CreateCatalog(
            root,
            dlssEntries:
            [
                ("3.8.10.0", 300080010UL, newDlssBytes),
                ("3.5.0.0", 300050000UL, oldDlssBytes),
            ],
            fsrDx12Entries:
            [
                ("1.0.0.0", 100000000UL, fsrBytes),
            ]);

        var library = new PersistentLibrary(new LibraryStateStore(stateDir));
        library.UpdateState(state =>
        {
            state.HasSelectedStorageProfile = true;
            state.HasCompletedInitialDeepScan = true;
            state.GroupGameLibrariesTogether = false;
            state.GridView = false;
        });
        library.AddManualGames([outdatedDir, fsrDir, slDir]);
        library.SetTags(outdatedDir, ["Action"]);
        library.SetTags(fsrDir, ["RPG"]);

        var window = CreateMainWindow(stateDir, catalog, []);
        try
        {
            window.Show();
            var vm = (MainWindowViewModel)window.DataContext!;
            WaitForMainWindowReady(vm);
            Assert.Equal(3, vm.Games.Count);

            var toolbar = window.FindControl<StackPanel>("GameToolbar")!;
            var filterButton = toolbar.Children.OfType<Button>().Single(b => AutomationProperties.GetName(b) == "Filter");
            filterButton.Flyout!.ShowAt(filterButton);
            TestUi.Flush();

            var onlyOutdated = window.FindControl<CheckBox>("OnlyOutdatedCheckBox")!;
            var onlyModified = window.FindControl<CheckBox>("OnlyModifiedCheckBox")!;
            var filterFsr = window.FindControl<CheckBox>("FilterFsr31CheckBox")!;
            var filterSl = window.FindControl<CheckBox>("FilterStreamlineCheckBox")!;
            var tagPanel = window.FindControl<StackPanel>("TagFilterPanel")!;
            var clearButton = window.FindControl<Button>("ClearFiltersButton")!;

            // Outdated filter -> only OutdatedDlss
            onlyOutdated.IsChecked = true;
            WaitForMainWindowReady(vm);
            Assert.Equal(new[] { "OutdatedDlss" }, vm.Games.Select(r => r.Name).ToArray());
            onlyOutdated.IsChecked = false;
            WaitForMainWindowReady(vm);

            // Modified (backups present) filter -> only OutdatedDlss
            onlyModified.IsChecked = true;
            WaitForMainWindowReady(vm);
            Assert.Equal(new[] { "OutdatedDlss" }, vm.Games.Select(r => r.Name).ToArray());
            onlyModified.IsChecked = false;
            WaitForMainWindowReady(vm);

            // Technology filter: FSR 3.1 -> only CurrentFsr
            filterFsr.IsChecked = true;
            WaitForMainWindowReady(vm);
            Assert.Equal(new[] { "CurrentFsr" }, vm.Games.Select(r => r.Name).ToArray());
            filterFsr.IsChecked = false;
            WaitForMainWindowReady(vm);

            // Technology filter: Streamline -> only StreamlineOnly
            filterSl.IsChecked = true;
            WaitForMainWindowReady(vm);
            Assert.Equal(new[] { "StreamlineOnly" }, vm.Games.Select(r => r.Name).ToArray());
            filterSl.IsChecked = false;
            WaitForMainWindowReady(vm);

            // Dynamic tag filter: RPG -> only CurrentFsr
            var rpgCheck = tagPanel.Children.OfType<CheckBox>().Single(c => Equals(c.Content, "RPG"));
            var untaggedCheck = tagPanel.Children.OfType<CheckBox>().Single(c => Equals(c.Content, "Untagged"));
            rpgCheck.IsChecked = true;
            WaitForMainWindowReady(vm);
            Assert.Equal(new[] { "CurrentFsr" }, vm.Games.Select(r => r.Name).ToArray());

            // Adding Untagged shows both CurrentFsr and StreamlineOnly
            untaggedCheck.IsChecked = true;
            WaitForMainWindowReady(vm);
            Assert.Equal(new[] { "CurrentFsr", "StreamlineOnly" }, vm.Games.Select(r => r.Name).ToArray());

            // Clear filters resets all checkboxes and restores all 3 games
            clearButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitForMainWindowReady(vm);
            Assert.Equal(3, vm.Games.Count);
            Assert.False(onlyOutdated.IsChecked == true);
            Assert.False(onlyModified.IsChecked == true);
            Assert.False(filterFsr.IsChecked == true);
            Assert.False(filterSl.IsChecked == true);

            filterButton.Flyout.Hide();
            TestUi.Flush();
        }
        finally
        {
            window.Close();
            TestUi.Flush();
        }
    });

    [Fact]
    public void MainWindow_BatchRestore_RestoresBackupsAcrossMultipleGamesAndRecordsHistory() => fixture.Run(root =>
    {
        LanguageAppearance.Apply("en-US");
        var stateDir = Path.Combine(root, "batch-restore-state");
        var gameOneDir = Directory.CreateDirectory(Path.Combine(root, "RestoreGameOne")).FullName;
        var gameTwoDir = Directory.CreateDirectory(Path.Combine(root, "RestoreGameTwo")).FullName;

        var originalOne = StreamlineMutationDialogTests.DllBytes("original-one").Concat(new byte[256]).ToArray();
        var updatedOne = StreamlineMutationDialogTests.DllBytes("updated-one");
        var originalTwo = StreamlineMutationDialogTests.DllBytes("original-two").Concat(new byte[512]).ToArray();
        var updatedTwo = StreamlineMutationDialogTests.DllBytes("updated-two");

        var dllOne = Path.Combine(gameOneDir, "nvngx_dlss.dll");
        var dllTwo = Path.Combine(gameTwoDir, "nvngx_dlss.dll");
        File.WriteAllBytes(dllOne, updatedOne);
        File.WriteAllBytes(dllOne + ".dlsss", originalOne);
        File.WriteAllBytes(dllTwo, updatedTwo);
        File.WriteAllBytes(dllTwo + ".dlsss", originalTwo);

        var library = new PersistentLibrary(new LibraryStateStore(stateDir));
        library.UpdateState(state =>
        {
            state.HasSelectedStorageProfile = true;
            state.HasCompletedInitialDeepScan = true;
            state.GridView = false;
        });
        library.AddManualGames([gameOneDir, gameTwoDir]);

        var window = CreateMainWindow(stateDir, DllCatalog.Empty(), []);
        try
        {
            window.Show();
            var vm = (MainWindowViewModel)window.DataContext!;
            WaitForMainWindowReady(vm);
            Assert.Equal(2, vm.Games.Count);

            var restoreTask = window.RunBatchRestoreAsync(vm.Games.ToArray(), showReportDialog: false);
            WaitUntil(() => restoreTask.IsCompleted);
            var results = restoreTask.GetAwaiter().GetResult();
            WaitForMainWindowReady(vm);

            Assert.Equal(2, results.Count);
            Assert.All(results, result => Assert.True(result.Success, result.Message));
            Assert.Equal(originalOne, File.ReadAllBytes(dllOne));
            Assert.Equal(originalTwo, File.ReadAllBytes(dllTwo));
            Assert.False(File.Exists(dllOne + ".dlsss"));
            Assert.False(File.Exists(dllTwo + ".dlsss"));

            var reloaded = new PersistentLibrary(new LibraryStateStore(stateDir));
            Assert.Contains(reloaded.GetGameHistory(gameOneDir), entry => entry.EventType == "Batch restore result");
            Assert.Contains(reloaded.GetGameHistory(gameTwoDir), entry => entry.EventType == "Batch restore result");

            var rowOne = vm.Games.Single(row => row.Name == "RestoreGameOne");
            var rowTwo = vm.Games.Single(row => row.Name == "RestoreGameTwo");
            Assert.Equal(originalOne.Length, rowOne.ScanResult!.Dlls.Single().FileLength);
            Assert.Equal(originalTwo.Length, rowTwo.ScanResult!.Dlls.Single().FileLength);
        }
        finally
        {
            window.Close();
            TestUi.Flush();
        }
    });

    [Fact]
    public void GameDetailsWindow_AndSettingsPage_ExposeSteamSyncButtonAndInvokeCallbacks() => fixture.RunWithOwner((owner, root) =>
    {
        LanguageAppearance.Apply("en-US");

        // 1. Steam game displays "Sync to Steam Launch Options" and invokes callback (success & Steam-running error).
        var steamGame = new GameRowViewModel(new SelectedGame("Steam Fixture", root, "1091500"));
        var callCount = 0;
        var throwSteamRunning = false;
        var steamDetails = new GameDetailsWindow(
            steamGame,
            manual: false,
            saveTitle: _ => { },
            action: _ => Task.CompletedTask,
            chooseVersion: _ => Task.CompletedTask,
            syncSteamLaunchOptions: () =>
            {
                callCount++;
                if (throwSteamRunning)
                {
                    throw new InvalidOperationException("Steam is currently running. Close Steam completely before syncing Launch Options so Steam does not overwrite localconfig.vdf.");
                }

                return Task.FromResult("Synced Steam Launch Options: updated 1 app across 1 file.");
            });

        var steamClosed = steamDetails.ShowDialog(owner);
        try
        {
            TestUi.Flush();
            var syncButton = steamDetails.GetVisualDescendants().OfType<Button>()
                .SingleOrDefault(b => b.Name == "SyncSteamLaunchOptionsButton");
            Assert.NotNull(syncButton);
            Assert.True(syncButton!.IsVisible);
            Assert.True(syncButton.IsEnabled);

            syncButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitUntil(() => callCount == 1 && syncButton.IsEnabled);
            Assert.Contains(
                steamDetails.GetVisualDescendants().OfType<TextBlock>(),
                text => text.Text?.Contains("updated 1 app", StringComparison.Ordinal) == true);

            throwSteamRunning = true;
            syncButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitUntil(() => callCount == 2 && syncButton.IsEnabled);
            Assert.Contains(
                steamDetails.GetVisualDescendants().OfType<TextBlock>(),
                text => text.Text?.Contains("Steam is currently running", StringComparison.Ordinal) == true);
        }
        finally
        {
            steamDetails.Close();
            TestUi.Flush();
            Assert.True(steamClosed.IsCompleted);
        }

        // 2. Non-Steam game hides/omits "Sync to Steam Launch Options".
        var nonSteamGame = new GameRowViewModel(new SelectedGame("Manual Fixture", root, null));
        var nonSteamDetails = new GameDetailsWindow(
            nonSteamGame,
            manual: true,
            saveTitle: _ => { },
            action: _ => Task.CompletedTask,
            chooseVersion: _ => Task.CompletedTask);
        var nonSteamClosed = nonSteamDetails.ShowDialog(owner);
        try
        {
            TestUi.Flush();
            Assert.DoesNotContain(
                nonSteamDetails.GetVisualDescendants().OfType<Button>(),
                b => b.Name == "SyncSteamLaunchOptionsButton");
        }
        finally
        {
            nonSteamDetails.Close();
            TestUi.Flush();
            Assert.True(nonSteamClosed.IsCompleted);
        }

        // 3. SettingsPage has "Sync presets to Steam Launch Options" button & status text.
        var settingsLibrary = new PersistentLibrary(new LibraryStateStore(Path.Combine(root, "settings-sync-state")));
        var settingsSyncCalls = 0;
        var settingsWindow = new SettingsWindow(
            settingsLibrary,
            syncSteamPresets: _ =>
            {
                settingsSyncCalls++;
                return Task.FromResult("Synced Steam Launch Options: updated 2 apps across 1 file.");
            });
        settingsWindow.Show();
        try
        {
            TestUi.Flush();
            var button = settingsWindow.FindControl<Button>("SyncSteamPresetsButton")!;
            var status = settingsWindow.FindControl<TextBlock>("SteamPresetSyncStatusText")!;
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitUntil(() => settingsSyncCalls == 1 && button.IsEnabled);
            Assert.Contains("updated 2 apps", status.Text, StringComparison.Ordinal);
        }
        finally
        {
            settingsWindow.Close();
            TestUi.Flush();
        }
    });

    private static string CreateGameWithDlss(string root, string folderName, string dllLabel)
    {
        var dir = Directory.CreateDirectory(Path.Combine(root, folderName)).FullName;
        File.WriteAllBytes(Path.Combine(dir, "nvngx_dlss.dll"), StreamlineMutationDialogTests.DllBytes(dllLabel));
        return dir;
    }

    private static DllCatalog CreateCatalog(
        string root,
        (string Version, ulong VersionNumber, byte[] Bytes)[] dlssEntries,
        (string Version, ulong VersionNumber, byte[] Bytes)[] fsrDx12Entries)
    {
        var manifest = DllTypes.All.ToDictionary(family => family.ManifestKey, _ => Array.Empty<object>());
        manifest["dlss"] = dlssEntries.Select(entry => (object)ToManifestEntry(entry.Version, entry.VersionNumber, entry.Bytes, "dlss")).ToArray();
        manifest["fsr_31_dx12"] = fsrDx12Entries.Select(entry => (object)ToManifestEntry(entry.Version, entry.VersionNumber, entry.Bytes, "fsr_31_dx12")).ToArray();
        var path = Path.Combine(root, "v103-manifest.json");
        File.WriteAllText(path, JsonSerializer.Serialize(manifest));
        return DllCatalog.Load(path);
    }

    private static Dictionary<string, object?> ToManifestEntry(string version, ulong versionNumber, byte[] bytes, string key) => new()
    {
        ["version"] = version,
        ["version_number"] = versionNumber,
        ["md5_hash"] = Convert.ToHexString(System.Security.Cryptography.MD5.HashData(bytes)),
        ["zip_md5_hash"] = new string('0', 32),
        ["download_url"] = $"https://example.invalid/{key}-{version}.zip",
        ["file_size"] = bytes.Length,
        ["zip_file_size"] = 1,
        ["is_signature_valid"] = true,
        ["is_dev_file"] = false,
    };

    private static MainWindow CreateMainWindow(string stateDir, DllCatalog catalog, IReadOnlyList<SteamGame> steamGames) =>
        new(new MainWindowServices(
            () => new(catalog, new PersistentLibrary(new LibraryStateStore(stateDir)), null),
            _ => Task.FromResult(new SteamDiscoveryResult(steamGames, [])),
            (_, _) => new([], []),
            () => null));

    private static void WaitForMainWindowReady(MainWindowViewModel vm)
    {
        WaitUntil(() => !vm.IsLoadingLibrary && !vm.IsBusy && !vm.IsPublishingView);
        TestUi.Flush();
    }

    private static void WaitUntil(Func<bool> condition)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && timer.Elapsed < TimeSpan.FromSeconds(10))
        {
            TestUi.Flush();
            Thread.Sleep(1);
        }

        Assert.True(condition(), "Timed out waiting for headless Avalonia UI condition.");
    }

    private static byte[] BuildVersionedPe64Dll(string productName, string fileVersion)
    {
        var fixedInfo = new byte[52];
        BinaryPrimitives.WriteUInt32LittleEndian(fixedInfo.AsSpan(0), 0xfeef04bd);
        BinaryPrimitives.WriteUInt32LittleEndian(fixedInfo.AsSpan(4), 0x10000);
        BinaryPrimitives.WriteUInt32LittleEndian(fixedInfo.AsSpan(8), (3u << 16) | 5u);
        BinaryPrimitives.WriteUInt32LittleEndian(fixedInfo.AsSpan(12), 0u);
        BinaryPrimitives.WriteUInt32LittleEndian(fixedInfo.AsSpan(24), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(fixedInfo.AsSpan(28), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(fixedInfo.AsSpan(32), 0x00040004);

        var pairs = new (string Key, string Value)[]
        {
            ("FileVersion", fileVersion),
            ("ProductName", productName),
            ("FileDescription", productName),
            ("InternalName", "fixture.dll"),
            ("OriginalFilename", "fixture.dll"),
        };
        var stringBlocks = pairs
            .Select(pair => BuildVersionBlock(pair.Key, Encoding.Unicode.GetBytes(pair.Value + '\0'), isText: true))
            .ToArray();
        var payload = BuildVersionBlock(
            "VS_VERSION_INFO",
            fixedInfo,
            isText: false,
            BuildVersionBlock(
                "StringFileInfo",
                [],
                isText: true,
                BuildVersionBlock("040904b0", [], isText: true, stringBlocks)));

        const int rsrcSectionSize = 2048;
        var data = new byte[512 + rsrcSectionSize];
        void U16(int offset, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset), value);
        void U32(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset), value);

        U16(0, 0x5a4d);
        U32(60, 128);
        U32(128, 0x4550);
        U16(132, 0x8664);
        U16(134, 1);
        U16(148, 240);
        U16(150, 0x2022);
        const int optional = 152;
        U16(optional, 0x20b);
        U32(optional + 32, 4096);
        U32(optional + 36, 512);
        U32(optional + 56, 8192);
        U32(optional + 60, 512);
        U32(optional + 108, 16);
        U32(optional + 128, 4096);
        U32(optional + 132, rsrcSectionSize);

        var section = optional + 240;
        ".rsrc"u8.CopyTo(data.AsSpan(section));
        U32(section + 8, rsrcSectionSize);
        U32(section + 12, 4096);
        U32(section + 16, rsrcSectionSize);
        U32(section + 20, 512);
        U32(section + 36, 0x40000040);

        U16(526, 1);
        U32(528, 16);
        U32(532, 0x80000018);
        U16(550, 1);
        U32(552, 1);
        U32(556, 0x80000030);
        U16(574, 1);
        U32(576, 1033);
        U32(580, 72);
        U32(584, 4096 + 128);
        U32(588, (uint)payload.Length);
        payload.CopyTo(data, 640);
        return data;
    }

    private static byte[] BuildVersionBlock(string key, byte[] value, bool isText, params byte[][] children)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.Unicode, leaveOpen: true);
        writer.Write((ushort)0);
        writer.Write((ushort)(isText ? value.Length / 2 : value.Length));
        writer.Write((ushort)(isText ? 1 : 0));
        writer.Write(Encoding.Unicode.GetBytes(key + '\0'));
        void Align()
        {
            while (stream.Position % 4 != 0)
            {
                writer.Write((byte)0);
            }
        }

        Align();
        writer.Write(value);
        foreach (var child in children)
        {
            Align();
            writer.Write(child);
        }

        var result = stream.ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(result, (ushort)result.Length);
        return result;
    }
}
