using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DlssSwapper.Linux.Cli.Core;
using DlssSwapper.Linux.Cli.Platform;
using DlssSwapper.Linux.Gui;
using DlssSwapper.Linux.Gui.ViewModels;
using DlssSwapper.Shared;
using Xunit;

namespace DlssSwapper.Linux.Gui.Tests;

[Collection("Avalonia")]
public sealed class V102GuiFeaturesTests(AvaloniaHeadlessFixture fixture)
{
    [Fact]
    public void GameDetailsWindow_PresetSelectorsSaveCallbackAndSteamLaunchOptionsPreview() => fixture.RunWithOwner((owner, root) =>
    {
        var game = new GameRowViewModel(new SelectedGame("Preset Fixture", root, null));
        var saved = new List<DlssPresetSelection>();
        var failSaves = false;
        var globalPresets = new DlssPresetSelection { RayReconstruction = "e" };

        var details = new GameDetailsWindow(
            game,
            manual: false,
            saveTitle: _ => { },
            action: _ => Task.CompletedTask,
            chooseVersion: _ => Task.CompletedTask,
            gamePresets: null,
            globalPresets: globalPresets,
            savePresets: selection =>
            {
                if (failSaves) throw new IOException("disk locked");
                saved.Add(selection);
            });

        var closed = details.ShowDialog(owner);
        try
        {
            TestUi.Flush();
            var sr = details.GetVisualDescendants().OfType<ComboBox>().Single(box => box.Name == "PresetSuperResolutionComboBox");
            var rr = details.GetVisualDescendants().OfType<ComboBox>().Single(box => box.Name == "PresetRayReconstructionComboBox");
            var fg = details.GetVisualDescendants().OfType<ComboBox>().Single(box => box.Name == "PresetFrameGenerationComboBox");
            var preview = details.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "SteamLaunchOptionsTextBox");

            Assert.Contains("NGX_DLSS_RR_OVERRIDE=on,NGX_DLSS_RR_OVERRIDE_RENDER_PRESET_SELECTION=render_preset_e", preview.Text, StringComparison.Ordinal);

            SelectValue(sr, "k");
            TestUi.Flush();
            Assert.Equal("k", saved[^1].SuperResolution);
            Assert.Contains("NGX_DLSS_SR_OVERRIDE=on,NGX_DLSS_SR_OVERRIDE_RENDER_PRESET_SELECTION=render_preset_k", preview.Text, StringComparison.Ordinal);
            Assert.Contains("NGX_DLSS_RR_OVERRIDE=on,NGX_DLSS_RR_OVERRIDE_RENDER_PRESET_SELECTION=render_preset_e", preview.Text, StringComparison.Ordinal);

            SelectValue(rr, "default");
            TestUi.Flush();
            Assert.Equal("default", saved[^1].RayReconstruction);
            Assert.DoesNotContain("NGX_DLSS_RR_OVERRIDE", preview.Text, StringComparison.Ordinal);

            sr.SelectedIndex = 0;
            rr.SelectedIndex = 0;
            TestUi.Flush();
            Assert.True(saved[^1].IsEmpty);
            Assert.Contains("NGX_DLSS_RR_OVERRIDE=on,NGX_DLSS_RR_OVERRIDE_RENDER_PRESET_SELECTION=render_preset_e", preview.Text, StringComparison.Ordinal);

            failSaves = true;
            SelectValue(fg, "latest");
            TestUi.Flush();
            Assert.Equal(0, fg.SelectedIndex);
            Assert.Contains(details.GetVisualDescendants().OfType<TextBlock>(), text => text.Text?.Contains("disk locked", StringComparison.Ordinal) == true);
        }
        finally
        {
            details.Close();
            TestUi.Flush();
            Assert.True(closed.IsCompleted);
        }
    });

    [Fact]
    public void BatchUpdateWindow_PresetOnlyApplyFiresAppliedWithoutTouchingFiles() => fixture.RunWithOwner((owner, root) =>
    {
        var manifest = Path.Combine(root, "batch-preset-manifest.json");
        File.WriteAllText(manifest, JsonSerializer.Serialize(DllTypes.All.ToDictionary(family => family.ManifestKey, _ => Array.Empty<object>())));
        var catalog = DllCatalog.Load(manifest);
        var gameDir = Directory.CreateDirectory(Path.Combine(root, "game")).FullName;
        var dllPath = Path.Combine(gameDir, "nvngx_dlss.dll");
        var originalBytes = "preset-only-fixture-bytes"u8.ToArray();
        File.WriteAllBytes(dllPath, originalBytes);
        var originalTimestamp = File.GetLastWriteTimeUtc(dllPath);
        var scan = new ScanResult(
            new SelectedGame("Preset Batch Game", gameDir, null),
            [new DetectedDll(DllType.Dlss, dllPath, "nvngx_dlss.dll", DllScanner.ComputeMd5(dllPath), "3.0")],
            []);

        LanguageAppearance.Apply("en-US");
        var window = new BatchUpdateWindow(catalog, [scan], new ThrowingHttpHandler(), dllCacheRoot: Path.Combine(root, "cache"));
        var appliedCount = 0;
        window.Applied += () => { appliedCount++; window.Close(); };
        var closed = window.ShowDialog(owner);
        try
        {
            TestUi.Flush();
            var sr = window.GetVisualDescendants().OfType<ComboBox>().Single(box => box.Name == "PresetSuperResolutionComboBox");
            var fg = window.GetVisualDescendants().OfType<ComboBox>().Single(box => box.Name == "PresetFrameGenerationComboBox");
            SelectValue(sr, "k");
            fg.SelectedIndex = 1; // Inherit global (clears per-game override)
            TestUi.Flush();

            var apply = window.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Apply"));
            apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            TestUi.Flush();

            Assert.Equal(1, appliedCount);
            Assert.True(closed.IsCompleted);
            Assert.True(window.HasPresetChanges);
            Assert.True(window.PresetChanges.ChangeSuperResolution);
            Assert.Equal("k", window.PresetChanges.SuperResolution);
            Assert.False(window.PresetChanges.ChangeRayReconstruction);
            Assert.True(window.PresetChanges.ChangeFrameGeneration);
            Assert.Null(window.PresetChanges.FrameGeneration);
            Assert.Empty(window.Results);
            Assert.Equal(originalBytes, File.ReadAllBytes(dllPath));
            Assert.Equal(originalTimestamp, File.GetLastWriteTimeUtc(dllPath));
            Assert.False(File.Exists(dllPath + ".dlsss"));
        }
        finally
        {
            if (window.IsVisible) window.Close();
            TestUi.Flush();
        }
    });

    [Fact]
    public void MainWindow_UpdateBannerShowsAndDismissPersists() => fixture.Run(root =>
    {
        var stateRoot = Path.Combine(root, "state");
        var library = new PersistentLibrary(new LibraryStateStore(stateRoot));
        library.UpdateState(state =>
        {
            state.HasSelectedStorageProfile = true;
            state.HasCompletedInitialDeepScan = true;
        });

        var window = new MainWindow(new MainWindowServices(
            () => new(DllCatalog.Empty(), new PersistentLibrary(new LibraryStateStore(stateRoot)), null),
            _ => Task.FromResult(new SteamDiscoveryResult([], [])),
            (_, _) => new([], []),
            () => null));
        try
        {
            window.Show();
            var vm = (MainWindowViewModel)window.DataContext!;
            var timer = System.Diagnostics.Stopwatch.StartNew();
            while ((vm.IsLoadingLibrary || vm.IsBusy || vm.IsPublishingView) && timer.Elapsed < TimeSpan.FromSeconds(10))
            {
                TestUi.Flush();
                Thread.Sleep(1);
            }

            Assert.False(vm.HasStartupError, vm.StartupError);
            var banner = window.FindControl<Border>("UpdateBanner")!;
            var bannerText = window.FindControl<TextBlock>("UpdateBannerText")!;
            Assert.False(banner.IsVisible);

            var update = new LleUpdateInfo(
                "v9.9.9",
                new Version(9, 9, 9, 0),
                new Uri("https://github.com/ordinarybob/dlss-swapper-lle/releases/tag/v9.9.9"),
                "Release 9.9.9",
                DateTimeOffset.UtcNow);
            vm.ShowUpdateBanner(update);
            TestUi.Flush();

            Assert.True(banner.IsVisible);
            Assert.Contains("v9.9.9", bannerText.Text, StringComparison.Ordinal);

            window.FindControl<Button>("UpdateBannerDismissButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            TestUi.Flush();

            Assert.False(banner.IsVisible);
            var reloaded = new PersistentLibrary(new LibraryStateStore(stateRoot)).State;
            Assert.Equal("v9.9.9", reloaded.DismissedUpdateTag);
        }
        finally
        {
            window.Close();
            TestUi.Flush();
        }
    });

    [Fact]
    public void SettingsPage_IncludesLutrisBottlesTogglesGlobalPresetsAndUpdateControls() => fixture.Run(root =>
    {
        var store = new LibraryStateStore(Path.Combine(root, "settings-state"));
        var library = new PersistentLibrary(store);
        var lutrisDir = Path.Combine(root, "lutris");
        var bottlesDir = Path.Combine(root, "bottles");

        LanguageAppearance.Apply("en-US");
        var settings = new SettingsWindow(library);
        settings.Show();
        try
        {
            TestUi.Flush();
            var lutrisToggle = settings.GetVisualDescendants().OfType<CheckBox>().Single(box => Equals(box.Content, "Lutris"));
            var bottlesToggle = settings.GetVisualDescendants().OfType<CheckBox>().Single(box => Equals(box.Content, "Bottles"));
            Assert.True(lutrisToggle.IsEnabled);
            Assert.True(bottlesToggle.IsEnabled);

            var lutrisDirsBox = settings.FindControl<TextBox>("LutrisDirectoriesTextBox")!;
            var bottlesDirsBox = settings.FindControl<TextBox>("BottlesDirectoriesTextBox")!;
            var sr = settings.FindControl<ComboBox>("GlobalPresetSrComboBox")!;
            var rr = settings.FindControl<ComboBox>("GlobalPresetRrComboBox")!;
            var fg = settings.FindControl<ComboBox>("GlobalPresetFgComboBox")!;
            var checkUpdates = settings.FindControl<CheckBox>("CheckForUpdatesCheckBox")!;
            var checkButton = settings.FindControl<Button>("CheckForUpdatesButton")!;
            var statusText = settings.FindControl<TextBlock>("UpdateCheckStatusText")!;

            Assert.NotNull(rr);
            Assert.NotNull(fg);
            Assert.NotNull(checkButton);
            Assert.NotNull(statusText);
            Assert.True(checkUpdates.IsChecked == true);

            lutrisDirsBox.Text = lutrisDir;
            bottlesDirsBox.Text = bottlesDir;
            SelectValue(sr, "k");
            checkUpdates.IsChecked = false;
            settings.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Save"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            TestUi.Flush();

            var reloaded = new PersistentLibrary(new LibraryStateStore(store.StateDirectory)).State;
            Assert.Equal(new[] { lutrisDir }, reloaded.LutrisDirectories);
            Assert.Equal(new[] { bottlesDir }, reloaded.BottlesDirectories);
            Assert.Equal("k", reloaded.GlobalDlssPresets.SuperResolution);
            Assert.False(reloaded.CheckForUpdates);
        }
        finally
        {
            if (settings.IsVisible) settings.Close();
            TestUi.Flush();
        }
    });

    private static void SelectValue(ComboBox combo, string value)
    {
        var choices = (IReadOnlyList<DlssPresetChoice>)combo.ItemsSource!;
        var index = DlssPresetUi.FindChoiceIndex(choices, value);
        Assert.True(index > 0 || string.Equals(choices[0].Value, value, StringComparison.OrdinalIgnoreCase),
            $"Preset value '{value}' was not found in selector '{combo.Name}'.");
        combo.SelectedIndex = index;
    }

    private sealed class ThrowingHttpHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Unexpected HTTP request in preset-only batch test.");
    }
}
