using System.Text.Json;
using DlssSwapper.Linux.Cli.Core;
using DlssSwapper.Linux.Cli.Platform;
using DlssSwapper.Shared;
using Xunit;

namespace DlssSwapper.Linux.Tests;

public sealed class LibrarySelectionTests
{
    [Fact]
    public void LibrarySelection_PreservesDataOrderingAndExplicitCliDiscovery()
    {
        var root = Path.Combine(Path.GetTempPath(), "library-selection-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var library = new PersistentLibrary(new LibraryStateStore(Path.Combine(root, "state")));
            Assert.Equal(LibrarySelection.DefaultOrder, LibrarySelection.Read(library.State).Select(entry => entry.Id));
            Assert.All(LibrarySelection.Read(library.State), entry => Assert.True(entry.IsEnabled));
            var gameRoot = Path.Combine(root, "game");
            Directory.CreateDirectory(gameRoot);
            library.AddManualGames([gameRoot]);
            library.UpdateGamePreference(gameRoot, preference => { preference.Notes = "Keep me"; preference.IsFavorite = true; });
            library.UpdateState(state => state.LibrarySelection = [new() { Id = "Manually Added", IsEnabled = false }, new() { Id = "Steam" }]);
            var game = new SelectedGame("Game", gameRoot, null);
            Assert.False(LibrarySelection.Includes(library.State, game));
            var reloaded = new PersistentLibrary(new LibraryStateStore(library.StateDirectory));
            Assert.Single(reloaded.State.ManualGames);
            Assert.Equal("Keep me", reloaded.FindGamePreference(gameRoot)!.Notes);
            Assert.Equal("Manually Added", LibrarySelection.Read(reloaded.State)[0].Id);
            Assert.False(LibrarySelection.Includes(reloaded.State, game));
            var groups = GameGrouping.Build(["Steam", "Manually Added", "GOG"], item => item == "Steam", item => item, true,
                LibrarySelection.Read(reloaded.State).Select(entry => entry.Id).ToArray());
            Assert.Equal(new[] { "Favourites", "Manually Added", "Steam", "GOG" }, groups.Select(group => group.Name));
            using (var held = new FileStream(Path.Combine(library.StateDirectory, ".state.write.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.Throws<IOException>(() => library.UpdateState(state => state.LibrarySelection[0].IsEnabled = true));
                Assert.False(LibrarySelection.Includes(library.State, game));
            }

            library.UpdateState(state => state.LibrarySelection[0].IsEnabled = true);
            Assert.True(LibrarySelection.Includes(library.State, game));
            library.UpdateState(state =>
            {
                state.LibrarySelection = LibrarySelection.Read(state).Select(entry => new LibrarySelectionEntry { Id = entry.Id, IsEnabled = false }).ToList();
            });
            var discoveryState = new LinuxLibraryState { LibrarySelection = library.State.LibrarySelection, ProviderWinePrefixes = ["relative-prefix"] };
            var disabled = ProviderDiscovery.Discover(discoveryState, default, includeDefaults: false, respectLibrarySelection: true);
            Assert.Empty(disabled.Games);
            Assert.Empty(disabled.Warnings);
            Assert.Empty(disabled.Sources);
            Assert.NotEmpty(ProviderDiscovery.Discover(discoveryState, default, includeDefaults: false).Warnings);
            VerifySavedMetadata(library);
            VerifyIndependentProviders(root, gameRoot);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static void VerifySavedMetadata(PersistentLibrary library)
    {
        library.UpdateState(state => state.LibrarySelection.Insert(0, new LibrarySelectionEntry
        {
            Id = "Future library",
            IsEnabled = false,
            AdditionalData = new() { ["futureSettings"] = JsonSerializer.SerializeToElement(new { value = "retain", options = new[] { 1, 2 } }) },
        }));
        library.UpdateState(state =>
        {
            var entries = LibrarySelection.Read(state).ToList();
            var steam = entries.Single(entry => entry.Id == "Steam");
            entries.Remove(steam);
            entries.Insert(0, steam);
            steam.IsEnabled = true;
            state.LibrarySelection = entries;
        });
        var loaded = new PersistentLibrary(new LibraryStateStore(library.StateDirectory));
        var unknown = loaded.State.LibrarySelection.Single(entry => entry.Id == "Future library");
        Assert.False(unknown.IsEnabled);
        Assert.Equal("retain", unknown.AdditionalData!["futureSettings"].GetProperty("value").GetString());
        Assert.Equal(2, unknown.AdditionalData["futureSettings"].GetProperty("options").GetArrayLength());
        var path = Path.Combine(library.StateDirectory, "state.json");
        var before = File.ReadAllText(path);
        foreach (var invalid in new[] { "duplicate", "null", "empty" })
        {
            Assert.Throws<InvalidDataException>(() =>
                library.UpdateState(state =>
                {
                    if (invalid == "null") state.LibrarySelection = null!;
                    else state.LibrarySelection.Add(new LibrarySelectionEntry { Id = invalid == "duplicate" ? "Steam" : "" });
                }));
            Assert.Equal(before, File.ReadAllText(path));
            Assert.True(LibrarySelection.Enabled(library.State, "Steam"));
        }
    }

    private static void VerifyIndependentProviders(string root, string gameRoot)
    {
        var heroic = Path.Combine(root, "heroic");
        var legendary = Path.Combine(heroic, "legendaryConfig", "legendary");
        Directory.CreateDirectory(legendary);
        Directory.CreateDirectory(Path.Combine(heroic, "gog_store"));
        File.WriteAllText(Path.Combine(legendary, "installed.json"), JsonSerializer.Serialize(new
        { epic = new { app_name = "epic", title = "Epic fixture", install_path = gameRoot } }));
        File.WriteAllText(Path.Combine(heroic, "gog_store", "installed.json"), JsonSerializer.Serialize(new
        { installed = new[] { new { appName = "gog", install_path = gameRoot, platform = "linux" } } }));
        var state = new LinuxLibraryState { HeroicConfigDirectories = [heroic], LibrarySelection = [new() { Id = "Epic Games Store", IsEnabled = false }] };
        var result = ProviderDiscovery.Discover(state, default, includeDefaults: false, respectLibrarySelection: true);
        Assert.Equal(GameProvider.Gog, Assert.Single(result.Games).Identity.Provider);
        state.LibrarySelection = [new() { Id = "GOG", IsEnabled = false }];
        result = ProviderDiscovery.Discover(state, default, includeDefaults: false, respectLibrarySelection: true);
        Assert.Equal(GameProvider.Epic, Assert.Single(result.Games).Identity.Provider);
    }
}
