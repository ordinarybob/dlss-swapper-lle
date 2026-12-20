using System.Text.Json;
using System.Text.Json.Nodes;
using DlssSwapper.Linux.Cli.Core;
using DlssSwapper.Linux.Cli.Platform;
using Xunit;

namespace DlssSwapper.Linux.Tests;

public sealed class StatePersistenceTests
{
    [Fact]
    public void StartupRecovery_DistinguishesCatalogAndStateFailures()
    {
        using var temporary = new TemporaryDirectory();
        var manifest = TestSupport.WriteManifest(temporary.Path, "fixture"u8.ToArray());
        var store = new LibraryStateStore(Path.Combine(temporary.Path, "state"));
        var missing = LibraryStartup.Load(manifest + ".missing", store);
        Assert.False(missing.Succeeded);
        Assert.Contains("DLL catalog", missing.Error!, StringComparison.Ordinal);
        Assert.False(Directory.Exists(store.StateDirectory));
        Assert.True(LibraryStartup.Load(manifest + ".missing", store, manifest).Succeeded);
        Assert.False(File.Exists(store.StatePath));
        var corruptCatalog = Path.Combine(temporary.Path, "corrupt-manifest.json");
        File.WriteAllText(corruptCatalog, "{broken");
        Assert.True(LibraryStartup.Load(corruptCatalog, store, manifest).Succeeded);
        Assert.Equal("{broken", File.ReadAllText(corruptCatalog));
        var bothFailed = LibraryStartup.Load(corruptCatalog, store, manifest + ".missing");
        Assert.False(bothFailed.Succeeded);
        Assert.Contains(corruptCatalog, bothFailed.Error!, StringComparison.Ordinal);
        Assert.Contains(manifest + ".missing", bothFailed.Error!, StringComparison.Ordinal);
        Assert.True(LibraryStartup.Load(manifest, store).Succeeded);
        Assert.False(File.Exists(store.StatePath));
        Directory.CreateDirectory(store.StateDirectory);
        foreach (var invalid in new[] { "{broken", "{\"schemaVersion\":999}" })
        {
            File.WriteAllText(store.StatePath, invalid);
            var failed = LibraryStartup.Load(manifest, store);
            Assert.False(failed.Succeeded);
            Assert.Null(failed.Library);
            Assert.Contains("saved library", failed.Error!, StringComparison.Ordinal);
            Assert.Contains(store.StatePath, failed.Error!, StringComparison.Ordinal);
            Assert.Equal(invalid, File.ReadAllText(store.StatePath));
            var fallbackFailed = LibraryStartup.Load(corruptCatalog, store, manifest);
            Assert.False(fallbackFailed.Succeeded);
            Assert.Null(fallbackFailed.Library);
            Assert.Contains("saved library", fallbackFailed.Error!, StringComparison.Ordinal);
            Assert.Equal(invalid, File.ReadAllText(store.StatePath));
        }

        File.WriteAllText(store.StatePath, "{\"schemaVersion\":2,\"hddMode\":true}");
        var recovered = LibraryStartup.Load(manifest, store);
        Assert.True(recovered.Succeeded);
        Assert.True(recovered.Library!.State.HddMode);
    }

    [Fact]
    public void ConflictingStateRecords_RejectedWithoutDataLoss()
    {
        using var temporary = new TemporaryDirectory();
        var root = Path.Combine(temporary.Path, "unavailable");
        var cases = new[]
        {
            new LinuxLibraryState { ManualGames = [new() { RootPath = root, Name = "First" }, new() { RootPath = root, Name = "Second" }] },
            new LinuxLibraryState { GamePreferences = [new() { RootPath = root, Notes = "First" }, new() { RootPath = root, Notes = "Second" }] },
            new LinuxLibraryState { GameHistory = [new() { RootPath = root, EventType = "" }] },
            new LinuxLibraryState { ManualGames = [null!] },
            new LinuxLibraryState { GamePreferences = [new() { RootPath = "", Notes = "Do not discard" }] },
        };
        foreach (var state in cases)
        {
            var store = new LibraryStateStore(temporary.Path);
            var original = JsonSerializer.Serialize(state, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
            File.WriteAllText(store.StatePath, original);
            Assert.Throws<InvalidDataException>(() => store.Load());
            Assert.Equal(original, File.ReadAllText(store.StatePath));
            Assert.Throws<InvalidOperationException>(() => store.Save(new LinuxLibraryState()));
            Assert.Equal(original, File.ReadAllText(store.StatePath));
        }

        var sameGame = new ManualGameState { RootPath = root, Name = "Same" };
        var samePreference = new GamePreferenceState { RootPath = root, Notes = "Keep" };
        var duplicates = new LinuxLibraryState
        {
            ManualGames = [sameGame, sameGame],
            GamePreferences = [samePreference, samePreference],
            GameHistory = [new() { RootPath = root, EventType = "event" }, new() { RootPath = root, EventType = "event" }],
        };
        var validStore = new LibraryStateStore(temporary.Path);
        File.WriteAllText(validStore.StatePath, JsonSerializer.Serialize(duplicates,
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
        var library = new PersistentLibrary(validStore);
        Assert.Single(library.State.ManualGames);
        Assert.Single(library.State.GamePreferences);
        Assert.Equal(2, library.State.GameHistory.Count);
        library.Save();
        var before = File.ReadAllText(validStore.StatePath);
        Assert.Throws<InvalidDataException>(() =>
            library.UpdateState(value => value.GamePreferences.Add(new() { RootPath = root, Notes = "Conflict" })));
        Assert.Equal(before, File.ReadAllText(validStore.StatePath));
        Assert.Equal("Keep", Assert.Single(library.State.GamePreferences).Notes);
    }

    [Fact]
    public void ExclusionPreservation_PreservesPreferencesAndHistory()
    {
        using var temporary = new TemporaryDirectory();
        var store = new LibraryStateStore(temporary.Path);
        var library = new PersistentLibrary(store);
        var steam = new SelectedGame("Steam", Path.Combine(temporary.Path, "steam"), "42");
        var provider = new SelectedGame("Provider", Path.Combine(temporary.Path, "provider"), null)
        {
            ProviderIdentity = new(GameProvider.Gog, "123"),
            ProviderIdentityAliases = [new(GameProvider.Epic, "alias")],
        };
        var manualRoot = Directory.CreateDirectory(Path.Combine(temporary.Path, "manual")).FullName;
        var manual = new SelectedGame("Manual", manualRoot, "manual-steam-hint");
        library.AddManualGames([manualRoot]);
        foreach (var game in new[] { steam, provider, manual })
        {
            library.UpdateGamePreference(game.RootPath, preference => { preference.Notes = "keep"; preference.IsFavorite = true; });
            library.RecordHistory(game.RootPath, "fixture", detail: "keep");
        }

        var before = File.ReadAllText(store.StatePath);
        using (var heldLock = new FileStream(Path.Combine(temporary.Path, ".state.write.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Throws<IOException>(() => LibraryRemovalWorkflow.Remove(library, provider));
            Assert.Equal(before, File.ReadAllText(store.StatePath));
            Assert.Empty(library.State.ExcludedProviderGames);
        }

        foreach (var game in new[] { steam, provider })
        {
            LibraryRemovalWorkflow.Remove(library, game);
            Assert.Equal("keep", library.FindGamePreference(game.RootPath)?.Notes ?? "missing");
            Assert.Single(library.GetGameHistory(game.RootPath));
        }

        var reopened = new PersistentLibrary(new LibraryStateStore(temporary.Path));
        Assert.Contains("42", reopened.State.ExcludedSteamAppIds);
        Assert.Contains(provider.ProviderIdentity!, reopened.State.ExcludedProviderGames);
        Assert.Contains(provider.ProviderIdentityAliases[0], reopened.State.ExcludedProviderGames);
        reopened.RestoreSteamGames();
        reopened.UpdateState(state => state.ExcludedProviderGames.Clear());
        foreach (var game in new[] { steam, provider })
        {
            Assert.Equal("keep", reopened.FindGamePreference(game.RootPath)?.Notes ?? "missing");
        }

        var beforeManualRemoval = File.ReadAllText(store.StatePath);
        using (var heldLock = new FileStream(Path.Combine(temporary.Path, ".state.write.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Throws<IOException>(() => LibraryRemovalWorkflow.Remove(reopened, manual));
            Assert.Equal(beforeManualRemoval, File.ReadAllText(store.StatePath));
            Assert.Single(reopened.State.ManualGames);
            Assert.Equal("keep", reopened.FindGamePreference(manualRoot)?.Notes ?? "missing");
            Assert.Single(reopened.GetGameHistory(manualRoot));
        }

        LibraryRemovalWorkflow.Remove(reopened, manual);
        Assert.Empty(reopened.State.ManualGames);
        Assert.Null(reopened.FindGamePreference(manualRoot));
        Assert.Empty(reopened.GetGameHistory(manualRoot));
        Assert.DoesNotContain("manual-steam-hint", reopened.State.ExcludedSteamAppIds);
        Assert.True(Directory.Exists(manualRoot));
    }

    [Fact]
    public void UnknownStateFields_SurviveEditsRollbackAndRestart()
    {
        using var temporary = new TemporaryDirectory();
        var root = Path.Combine(temporary.Path, "absent-game");
        var state = new LinuxLibraryState
        {
            ManualGames =
            [
                new()
                {
                    Name = "Game",
                    RootPath = root,
                    Launch = new(root + ".exe", temporary.Path, [""], ManualLaunchKind.Wine, root + "-wine"),
                },
            ],
            GamePreferences = [new() { RootPath = root }],
            GameHistory = [new() { RootPath = root, EventType = "fixture" }],
            ExcludedProviderGames = [new(GameProvider.Gog, "123")],
            ImportedDlls = [new(DllType.Dlss, "1", 1, new string('a', 32), "", null, 1, 0, true, false, IsImported: true)],
        };
        var json = JsonNode.Parse(JsonSerializer.Serialize(state,
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }))!;
        var stateLocations = new[] { "", "manualGames/0", "manualGames/0/launch", "gamePreferences/0", "excludedProviderGames/0", "importedDlls/0" };
        static JsonNode At(JsonNode node, string path)
        {
            if (path.Length == 0)
            {
                return node;
            }

            foreach (var part in path.Split('/'))
            {
                node = int.TryParse(part, out var index) ? node[index]! : node[part]!;
            }

            return node;
        }

        foreach (var location in stateLocations.Append("gameHistory/0"))
        {
            At(json, location)["unrecognizedFixture"] = JsonNode.Parse("{\"text\":\"  exact  \",\"values\":[null,true,123,{\"key\":\"value\"}]}");
        }

        var expectedHistoryMetadata = At(json, "gameHistory/0")["unrecognizedFixture"]!.ToJsonString();
        var store = new LibraryStateStore(temporary.Path);
        File.WriteAllText(store.StatePath, json.ToJsonString());
        var library = new PersistentLibrary(store);

        Assert.Contains(new(GameProvider.Gog, "123"), library.State.ExcludedProviderGames.ToHashSet());
        Assert.Equal(state.ImportedDlls[0], library.State.ImportedDlls[0]);
        Assert.Equal(state.ImportedDlls[0].GetHashCode(), library.State.ImportedDlls[0].GetHashCode());
        var launch = library.State.ManualGames[0].Launch!;
        var withoutMetadata = launch with { AdditionalData = null };
        Assert.Equal(launch, withoutMetadata);
        Assert.Equal(launch.GetHashCode(), withoutMetadata.GetHashCode());

        library.UpdateState(value => value.HddMode = true);
        var saved = File.ReadAllText(store.StatePath);
        var savedHistory = File.ReadAllText(store.HistoryPath);
        var savedStateNode = JsonNode.Parse(saved)!;
        Assert.Null(savedStateNode["gameHistory"]);
        foreach (var location in stateLocations)
        {
            Assert.Equal(
                At(json, location)["unrecognizedFixture"]!.ToJsonString(),
                At(savedStateNode, location)["unrecognizedFixture"]?.ToJsonString() ?? "missing");
        }

        var savedHistoryNode = JsonNode.Parse(savedHistory)!.AsArray();
        Assert.Equal(expectedHistoryMetadata, savedHistoryNode[0]!["unrecognizedFixture"]?.ToJsonString() ?? "missing");

        Assert.Throws<IOException>(() => library.UpdateState(value => { value.HddMode = false; throw new IOException("fixture rollback"); }));
        library.Save();
        Assert.Equal(saved, File.ReadAllText(store.StatePath));
        Assert.Equal(savedHistory, File.ReadAllText(store.HistoryPath));

        var reopenedStore = new LibraryStateStore(temporary.Path);
        var reopenedState = reopenedStore.Load();
        Assert.Equal(expectedHistoryMetadata, JsonNode.Parse(reopenedState.GameHistory[0].AdditionalData!["unrecognizedFixture"].GetRawText())!.ToJsonString());
        var reopened = new PersistentLibrary(new LibraryStateStore(temporary.Path));
        reopened.Save();
        Assert.Equal(saved, File.ReadAllText(store.StatePath));
        Assert.Equal(savedHistory, File.ReadAllText(store.HistoryPath));
    }

    [Fact]
    public void ExactNotePreservation_AcrossRestart()
    {
        using var temporary = new TemporaryDirectory();
        var store = new LibraryStateStore(temporary.Path);
        var notes = new[] { "  indented\r\n\tsecond line  \n", " \t\r\n", string.Empty };
        var source = new LinuxLibraryState
        {
            GamePreferences = notes.Select((note, index) => new GamePreferenceState
            {
                RootPath = Path.Combine(temporary.Path, $"absent-game-{index}"),
                Notes = note,
            }).ToList(),
        };
        var original = JsonSerializer.Serialize(source, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        File.WriteAllText(store.StatePath, original);
        var loaded = store.Load();
        Assert.Equal(original, File.ReadAllText(store.StatePath));
        for (var index = 0; index < notes.Length; index++)
        {
            Assert.Equal(notes[index], loaded.GamePreferences.Single(p => p.RootPath == source.GamePreferences[index].RootPath).Notes);
        }

        store.Save(loaded);
        var reopened = new LibraryStateStore(temporary.Path).Load();
        for (var index = 0; index < notes.Length; index++)
        {
            Assert.Equal(notes[index], reopened.GamePreferences.Single(p => p.RootPath == source.GamePreferences[index].RootPath).Notes);
        }
    }

    [Fact]
    public void FullHistoryPreservation_LegacyLoadsIntactAndNewWritesCapAtMax()
    {
        using var temporary = new TemporaryDirectory();
        var store = new LibraryStateStore(temporary.Path);
        var root = Path.Combine(temporary.Path, "absent-game");
        var otherRoot = Path.Combine(temporary.Path, "other-game");
        var source = new LinuxLibraryState
        {
            GameHistory = Enumerable.Range(0, 6002).Select(index => new GameHistoryState
            {
                RootPath = index % 2 == 0 ? root : otherRoot,
                EventTimeUtc = DateTimeOffset.UnixEpoch.AddSeconds(index),
                EventType = "fixture",
                Detail = $"  detail {index}\r\n",
            }).ToList(),
        };
        File.WriteAllText(store.StatePath, JsonSerializer.Serialize(source,
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
        var library = new PersistentLibrary(store);
        Assert.Equal(6002, library.State.GameHistory.Count);
        Assert.Equal(3001, library.GetGameHistory(root).Count);
        Assert.Equal("  detail 0\r\n", library.State.GameHistory.Single(h => h.EventTimeUtc == DateTimeOffset.UnixEpoch).Detail);

        library.RecordHistory(root, "fixture", detail: "  new detail\n");
        var reopenedStore = new LibraryStateStore(temporary.Path);
        var reopened = new PersistentLibrary(reopenedStore);
        Assert.Equal(LibraryStateStore.MaxHistoryEntries, reopened.State.GameHistory.Count);
        var historyFileEntries = JsonSerializer.Deserialize<List<GameHistoryState>>(
            File.ReadAllText(reopenedStore.HistoryPath),
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase })!;
        Assert.Equal(LibraryStateStore.MaxHistoryEntries, historyFileEntries.Count);
        Assert.Equal("  new detail\n", reopened.GetGameHistory(root)[0].Detail);
        Assert.Contains(reopened.State.GameHistory, h => h.Detail == "  detail 6001\r\n");
        Assert.DoesNotContain(reopened.State.GameHistory, h => h.EventTimeUtc == DateTimeOffset.UnixEpoch);

        // RecordHistoryBatch also caps at MaxHistoryEntries keeping the newest entries.
        var extraBatch = Enumerable.Range(0, 100).Select(offset => new GameHistoryState
        {
            RootPath = otherRoot,
            EventTimeUtc = DateTimeOffset.UtcNow.AddSeconds(10 + offset),
            EventType = "batch",
            Detail = $"batch-{offset}",
        }).ToArray();
        reopened.RecordHistoryBatch(extraBatch);
        var afterBatch = new LibraryStateStore(temporary.Path).Load();
        Assert.Equal(LibraryStateStore.MaxHistoryEntries, afterBatch.GameHistory.Count);
        Assert.Equal("batch-99", afterBatch.GameHistory[0].Detail);
        Assert.Contains(afterBatch.GameHistory, h => h.Detail == "  new detail\n");
    }

    [Fact]
    public void ManualImportInputAtomicity_RejectsPartialInput()
    {
        using var temporary = new TemporaryDirectory();
        var valid = Directory.CreateDirectory(Path.Combine(temporary.Path, "new-game")).FullName;
        var existing = Directory.CreateDirectory(Path.Combine(temporary.Path, "existing-game")).FullName;
        var store = new LibraryStateStore(Path.Combine(temporary.Path, "state"));
        var library = new PersistentLibrary(store);
        library.AddManualGames([existing]);
        var beforeMemory = JsonSerializer.Serialize(library.State);
        var beforeDisk = File.ReadAllText(store.StatePath);

        IEnumerable<string> FailingPaths()
        {
            yield return valid;
            throw new IOException("Fixture enumeration failed.");
        }

        foreach (var paths in new IEnumerable<string>[]
                 { new[] { valid, Path.Combine(temporary.Path, "missing") }, FailingPaths() })
        {
            Assert.ThrowsAny<IOException>(() => library.AddManualGames(paths));
            Assert.Equal(beforeMemory, JsonSerializer.Serialize(library.State));
            Assert.Equal(beforeDisk, File.ReadAllText(store.StatePath));
        }

        using (var heldLock = new FileStream(Path.Combine(store.StateDirectory, ".state.write.lock"),
                   FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Throws<IOException>(() => library.AddManualGames([valid]));
            Assert.Equal(beforeMemory, JsonSerializer.Serialize(library.State));
            Assert.Equal(beforeDisk, File.ReadAllText(store.StatePath));
        }

        Assert.Equal(1, library.AddManualGames([valid, existing, valid]));
        Assert.Equal(2, new LibraryStateStore(store.StateDirectory).Load().ManualGames.Count);
    }

    [Fact]
    public void ManualTitle_PersistsAndRejectsInvalidEdits()
    {
        using var temporary = new TemporaryDirectory();
        var root = Path.Combine(temporary.Path, "game");
        Directory.CreateDirectory(root);
        var store = new LibraryStateStore(Path.Combine(temporary.Path, "state"));
        var library = new PersistentLibrary(store);
        library.AddManualGames([root]);
        var before = File.ReadAllText(store.StatePath);
        using (var held = new FileStream(Path.Combine(Path.GetDirectoryName(store.StatePath)!, ".state.write.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Throws<IOException>(() => ManualGameTitle.Save(library, root, "new title"));
            Assert.Equal("game", Assert.Single(library.State.ManualGames).Name);
            Assert.Equal(before, File.ReadAllText(store.StatePath));
        }

        var saved = ManualGameTitle.Save(library, root, " A new title ");
        Assert.Equal("A new title", saved);
        Assert.Equal(saved, Assert.Single(new LibraryStateStore(Path.GetDirectoryName(store.StatePath)!).Load().ManualGames).Name);
        var committed = File.ReadAllText(store.StatePath);
        Assert.Throws<InvalidOperationException>(() => ManualGameTitle.Save(library, Path.Combine(temporary.Path, "provider"), "No"));
        Assert.Throws<ArgumentException>(() => ManualGameTitle.Save(library, root, "  "));
        Assert.Equal(committed, File.ReadAllText(store.StatePath));
    }

    [Fact]
    public void GamePreferenceSaveFailure_PreservesValuesAndAllowsRetry()
    {
        using var temporary = new TemporaryDirectory();
        var store = new LibraryStateStore(temporary.Path);
        var library = new PersistentLibrary(store);
        var root = Path.Combine(temporary.Path, "game");
        library.UpdateGamePreference(root, value => value.Notes = "original");
        var before = File.ReadAllText(store.StatePath);
        var artwork = Path.Combine(temporary.Path, "cover.png");
        Action<GamePreferenceState>[] edits =
        [
            value => value.Notes = "  draft\n",
            value => value.IsFavorite = true,
            value => value.IsHidden = true,
            value => value.CustomArtworkPath = artwork,
        ];
        using (var held = new FileStream(Path.Combine(temporary.Path, ".state.write.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            foreach (var edit in edits)
            {
                Assert.Throws<IOException>(() => library.UpdateGamePreference(root, edit));
                var current = library.FindGamePreference(root)!;
                Assert.Equal("original", current.Notes);
                Assert.False(current.IsFavorite);
                Assert.False(current.IsHidden);
                Assert.Null(current.CustomArtworkPath);
                Assert.Equal(before, File.ReadAllText(store.StatePath));
            }
        }

        foreach (var edit in edits)
        {
            library.UpdateGamePreference(root, edit);
        }

        var reopened = new PersistentLibrary(new LibraryStateStore(temporary.Path)).FindGamePreference(root)!;
        Assert.Equal("  draft\n", reopened.Notes);
        Assert.True(reopened.IsFavorite);
        Assert.True(reopened.IsHidden);
        Assert.Equal(artwork, reopened.CustomArtworkPath);
        var saved = File.ReadAllText(store.StatePath);
        using (var held = new FileStream(Path.Combine(temporary.Path, ".state.write.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Throws<IOException>(() => library.RecordHistory(root, "Cover changed", "Artwork", detail: artwork));
            Assert.Empty(library.GetGameHistory(root));
            Assert.Equal(saved, File.ReadAllText(store.StatePath));
            Assert.Equal(artwork, library.FindGamePreference(root)!.CustomArtworkPath);
        }
    }

    [Fact]
    public void StateRollback_RestoresInMemoryStateOnFailure()
    {
        using var temporary = new TemporaryDirectory();
        var store = new LibraryStateStore(temporary.Path);
        var library = new PersistentLibrary(store);
        library.Save();
        var before = File.ReadAllText(store.StatePath);
        using (var heldLock = new FileStream(Path.Combine(temporary.Path, ".state.write.lock"),
            FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Throws<IOException>(() => library.UpdateState(state => state.HddMode = true));
            Assert.False(library.State.HddMode);
            Assert.Throws<IOException>(() =>
                DlssSwapper.Linux.Cli.Program.ChangeStringState(library, state => state.AdditionalSteamRoots, temporary.Path, true, "Steam root"));
            Assert.Empty(library.State.AdditionalSteamRoots);
            library.State.GridView = false;
            Assert.Throws<IOException>(library.Save);
            Assert.True(library.State.GridView);
        }

        Assert.Equal(before, File.ReadAllText(store.StatePath));
        DlssSwapper.Linux.Cli.Program.ChangeStringState(library, state => state.AdditionalSteamRoots, temporary.Path, true, "Steam root");
        Assert.Equal(new[] { temporary.Path }, new LibraryStateStore(temporary.Path).Load().AdditionalSteamRoots);
        DlssSwapper.Linux.Cli.Program.ChangeStringState(library, state => state.AdditionalSteamRoots, temporary.Path, false, "Steam root");
        Assert.Throws<InvalidOperationException>(() =>
            library.UpdateState(state =>
            {
                state.HddMode = true;
                throw new InvalidOperationException("fixture callback failure");
            }));
        Assert.False(library.State.HddMode);
        library.UpdateState(state => state.HddMode = true);
        Assert.True(new LibraryStateStore(temporary.Path).Load().HddMode);
    }

    [Fact]
    public void StaleStateWriter_RejectsStaleAndOverlappingWrites()
    {
        using var temporary = new TemporaryDirectory();
        var first = new LibraryStateStore(temporary.Path);
        var second = new LibraryStateStore(temporary.Path);
        var firstState = first.Load();
        var secondState = second.Load();
        firstState.HddMode = true;
        first.Save(firstState);
        var committed = File.ReadAllText(first.StatePath);
        secondState.GridView = false;
        Assert.Throws<IOException>(() => second.Save(secondState));
        Assert.Equal(committed, File.ReadAllText(first.StatePath));

        secondState = second.Load();
        secondState.GridView = false;
        second.Save(secondState);
        Assert.True(second.Load().HddMode);
        Assert.Throws<IOException>(() => first.Save(firstState));

        var current = first.Load();
        using (var heldLock = new FileStream(Path.Combine(temporary.Path, ".state.write.lock"),
            FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Throws<IOException>(() => first.Save(current));
        }

        first.Save(current);
        File.WriteAllText(first.StatePath, "{broken");
        Assert.Throws<InvalidDataException>(() => first.Load());
        Assert.Throws<InvalidOperationException>(() => first.Save(new LinuxLibraryState()));
        Assert.Equal("{broken", File.ReadAllText(first.StatePath));
    }

    [Fact]
    public void StatePreservationBoundary_MigrationPreservesInput()
    {
        using var temporary = new TemporaryDirectory();
        var store = new LibraryStateStore(temporary.Path);
        var absentRoot = Path.Combine(temporary.Path, "unmounted-game");
        var original = JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            gridColumns = 8,
            manualGames = new[] { new { name = "Preserved game", rootPath = absentRoot } },
            gamePreferences = new[] { new { rootPath = absentRoot, isFavorite = true, notes = "Keep these notes" } },
            gameHistory = new[] { new { rootPath = absentRoot, eventType = "Update", detail = "Keep history" } },
        });
        File.WriteAllText(store.StatePath, original);
        var interruptedPath = Path.Combine(temporary.Path, ".state.json.interrupted.tmp");
        File.WriteAllText(interruptedPath, "{incomplete");
        var migrated = store.Load();
        Assert.Equal(original, File.ReadAllText(store.StatePath));
        Assert.Equal(LinuxLibraryState.CurrentSchemaVersion, migrated.SchemaVersion);
        Assert.Equal(absentRoot, Assert.Single(migrated.ManualGames).RootPath);
        Assert.Equal("Keep these notes", Assert.Single(migrated.GamePreferences).Notes);
        Assert.Equal("Keep history", Assert.Single(migrated.GameHistory).Detail);
        store.Save(migrated);
        Assert.Equal(absentRoot, Assert.Single(store.Load().ManualGames).RootPath);
        Assert.Equal("{incomplete", File.ReadAllText(interruptedPath));

        foreach (var invalid in new[] { "{", "null", "{\"schemaVersion\":0}", "{\"schemaVersion\":999}" })
        {
            File.WriteAllText(store.StatePath, invalid);
            Assert.Throws<InvalidDataException>(() => store.Load());
            Assert.Equal(invalid, File.ReadAllText(store.StatePath));
        }
    }

    [Fact]
    public async Task ConcurrentStateUpdates_RemainAtomic()
    {
        using var temporary = new TemporaryDirectory();
        var store = new LibraryStateStore(Path.Combine(temporary.Path, "state"));
        var library = new PersistentLibrary(store);
        var gameRoot = Directory.CreateDirectory(Path.Combine(temporary.Path, "game")).FullName;
        var tasks = Enumerable.Range(0, 20)
            .Select(index => Task.Run(() =>
            {
                library.UpdateState(state => state.CustomScanPatterns.Add($"fixtures/path{index}/unique/leaf"));
                library.RecordHistory(gameRoot, "Concurrent fixture", detail: index.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }))
            .ToArray();

        await Task.WhenAll(tasks);
        var reloaded = store.Load();
        Assert.Equal(20, reloaded.CustomScanPatterns.Count);
        Assert.Equal(20, reloaded.GameHistory.Count);
        Assert.Empty(Directory.EnumerateFiles(store.StateDirectory, "*.tmp"));
    }

    [Fact]
    public void PersistentLibraryState_SettingsPreferencesAndLegacyMigration()
    {
        using var temporary = new TemporaryDirectory();
        var stateDirectory = Path.Combine(temporary.Path, "state");
        var manualRoot = Directory.CreateDirectory(Path.Combine(temporary.Path, "Manual Game")).FullName;
        var groupRoot = Directory.CreateDirectory(Path.Combine(temporary.Path, "Grouped Games")).FullName;
        Directory.CreateDirectory(Path.Combine(groupRoot, "One"));
        var childTwo = Directory.CreateDirectory(Path.Combine(groupRoot, "Two")).FullName;
        var nested = Directory.CreateDirectory(Path.Combine(groupRoot, "One", "Nested")).FullName;

        var store = new LibraryStateStore(stateDirectory);
        var library = new PersistentLibrary(store);
        Assert.Equal(5, library.State.CardSize);
        Assert.True(library.State.GridView);
        Assert.Equal(15, library.State.Performance.ScanConcurrency);
        Assert.Equal(38, library.State.Performance.ArtworkConcurrency);
        var profile = new LinuxLibraryState { ScanConcurrency = 7, ArtworkConcurrency = 9 };
        profile.ApplyStorageProfile(true);
        Assert.Equal(PerformanceLimits.Hdd, profile.Performance);
        Assert.True(profile.HasSelectedStorageProfile);
        profile.ScanConcurrency = 7;
        profile.ArtworkConcurrency = 9;
        profile.ApplyStorageProfile(false);
        Assert.Equal(PerformanceLimits.Standard, profile.Performance);
        Assert.Equal(1, library.AddManualGames([manualRoot, manualRoot]));
        Assert.Equal(2, library.AddImmediateChildren(groupRoot));

        library.UpdateState(state =>
        {
            state.HddMode = true;
            state.HasCompletedInitialDeepScan = true;
            state.HasSelectedStorageProfile = true;
            state.AdditionalSteamRoots.Add(Path.Combine(temporary.Path, "Steam"));
            state.CustomScanPatterns.Add("*/custom/runtime");
            state.MediaWikiApiEndpoint = "https://example.invalid/w/api.php";
            state.MediaWikiImageHost = "images.example.invalid";
        });
        library.UpdateGamePreference(manualRoot, preference =>
        {
            preference.IsFavorite = true;
            preference.IsHidden = true;
            preference.Notes = "Fixture notes";
            preference.CustomArtworkPath = Path.Combine(temporary.Path, "cover.png");
        });
        library.RecordHistory(manualRoot, "DLL detected", "DLSS", "3.10.7", "Fixture history");
        Assert.Equal(2, library.State.Performance.ScanConcurrency);
        Assert.Equal(1, library.State.Performance.ArtworkConcurrency);
        Assert.True(library.ExcludeSteamGame("4242"));

        var steamRoot = Directory.CreateDirectory(Path.Combine(temporary.Path, "Steam Game")).FullName;
        var discovery = new SteamDiscoveryResult(
            [new SteamGame("4242", "Steam Fixture", steamRoot, temporary.Path, "fixture.acf")],
            []);
        var merged = library.Merge(discovery);
        Assert.Equal(3, merged.Count);
        Assert.DoesNotContain(merged, game => game.SteamAppId == "4242");
        Assert.DoesNotContain(merged, game => game.RootPath.EndsWith("Nested", StringComparison.Ordinal));

        var reloaded = new PersistentLibrary(store);
        Assert.True(reloaded.State.HddMode);
        Assert.True(reloaded.State.HasCompletedInitialDeepScan);
        Assert.True(reloaded.State.HasSelectedStorageProfile);
        Assert.Equal(3, reloaded.State.ManualGames.Count);
        Assert.Single(reloaded.State.CustomScanPatterns);
        var reloadedPreference = reloaded.FindGamePreference(manualRoot)!;
        Assert.True(reloadedPreference.IsFavorite);
        Assert.True(reloadedPreference.IsHidden);
        Assert.Equal("Fixture notes", reloadedPreference.Notes);
        var history = reloaded.GetGameHistory(manualRoot);
        Assert.Equal("3.10.7", Assert.Single(history).Version);
        Assert.Equal("https://example.invalid/w/api.php", reloaded.State.MediaWikiApiEndpoint);
        Assert.Equal("images.example.invalid", reloaded.State.MediaWikiImageHost);
        Assert.Equal(1, reloaded.RestoreSteamGames());
        Assert.Equal(4, reloaded.Merge(discovery).Count);
        Assert.True(LibraryStateStore.TryValidateArtworkSource(
            "https://wiki.example.invalid/w/api.php",
            "uploads.example.invalid",
            out var validatedEndpoint,
            out var validatedHost,
            out _));
        Assert.Equal("https://wiki.example.invalid/w/api.php", validatedEndpoint);
        Assert.Equal("uploads.example.invalid", validatedHost);
        Assert.False(LibraryStateStore.TryValidateArtworkSource(
            "http://wiki.example.invalid/w/api.php?unsafe=1",
            "https://uploads.example.invalid/path",
            out _,
            out _,
            out _));

        var stateJson = File.ReadAllText(store.StatePath);
        Assert.DoesNotContain("gridColumns", stateJson, StringComparison.Ordinal);
        Assert.DoesNotContain("gridRows", stateJson, StringComparison.Ordinal);
        Assert.DoesNotContain(nested, stateJson, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFiles(stateDirectory, "*.tmp"));
        Assert.True(Directory.Exists(childTwo));

        var legacyStateDirectory = Directory.CreateDirectory(Path.Combine(temporary.Path, "legacy-state")).FullName;
        File.WriteAllText(Path.Combine(legacyStateDirectory, "state.json"), "{\"schemaVersion\":1,\"gridColumns\":8,\"gridRows\":4}");
        var legacyStore = new LibraryStateStore(legacyStateDirectory);
        var migratedState = legacyStore.Load();
        Assert.Equal(3, migratedState.CardSize);
        Assert.Equal(LinuxLibraryState.CurrentSchemaVersion, migratedState.SchemaVersion);
        legacyStore.Save(migratedState);
        var migratedJson = File.ReadAllText(legacyStore.StatePath);
        Assert.DoesNotContain("gridColumns", migratedJson, StringComparison.Ordinal);
        Assert.DoesNotContain("gridRows", migratedJson, StringComparison.Ordinal);
    }

    [Fact]
    public void SplitState_ExcludesEmbeddedSectionsAndPersistsIndependently()
    {
        using var temporary = new TemporaryDirectory("lle-split-state-");
        var store = new LibraryStateStore(temporary.Path);
        var library = new PersistentLibrary(store);
        var gameRoot = Path.Combine(temporary.Path, "game");

        library.UpdateState(state => state.CardSize = 6);
        var initialStateJson = File.ReadAllText(store.StatePath);
        Assert.DoesNotContain("\"discoverySnapshot\"", initialStateJson, StringComparison.Ordinal);
        Assert.DoesNotContain("\"gameHistory\"", initialStateJson, StringComparison.Ordinal);
        Assert.False(File.Exists(store.DiscoveryCachePath));
        Assert.False(File.Exists(store.HistoryPath));

        var snapshot = new DiscoverySnapshot
        {
            SteamGames = [new SteamGame("100", "Split Game", gameRoot, temporary.Path, Path.Combine(temporary.Path, "appmanifest_100.acf"))],
            SavedAtUtc = DateTimeOffset.UtcNow,
        };
        library.SaveDiscoverySnapshot(snapshot);
        Assert.True(File.Exists(store.DiscoveryCachePath));
        Assert.Equal(initialStateJson, File.ReadAllText(store.StatePath));
        Assert.False(File.Exists(store.HistoryPath));

        var discoveryBytes = File.ReadAllBytes(store.DiscoveryCachePath);
        library.RecordHistory(gameRoot, "Updated", "DLSS", "3.10.0");
        Assert.True(File.Exists(store.HistoryPath));
        Assert.Equal(initialStateJson, File.ReadAllText(store.StatePath));
        Assert.Equal(discoveryBytes, File.ReadAllBytes(store.DiscoveryCachePath));

        var historyBytes = File.ReadAllBytes(store.HistoryPath);
        library.UpdateState(state => state.HddMode = true);
        Assert.Equal(discoveryBytes, File.ReadAllBytes(store.DiscoveryCachePath));
        Assert.Equal(historyBytes, File.ReadAllBytes(store.HistoryPath));
        var updatedStateJson = File.ReadAllText(store.StatePath);
        Assert.DoesNotContain("\"discoverySnapshot\"", updatedStateJson, StringComparison.Ordinal);
        Assert.DoesNotContain("\"gameHistory\"", updatedStateJson, StringComparison.Ordinal);
    }

    [Fact]
    public void SplitState_LegacyMigrationAndCrossSessionMutex()
    {
        using var temporary = new TemporaryDirectory("lle-legacy-split-");
        var store = new LibraryStateStore(temporary.Path);
        var gameRoot = Path.Combine(temporary.Path, "game");
        var legacy = new LinuxLibraryState
        {
            CardSize = 4,
            DiscoverySnapshot = new DiscoverySnapshot
            {
                SteamGames = [new SteamGame("77", "Legacy Game", gameRoot, temporary.Path, Path.Combine(temporary.Path, "appmanifest_77.acf"))],
                SavedAtUtc = DateTimeOffset.UnixEpoch,
            },
            GameHistory = [new GameHistoryState { RootPath = gameRoot, EventType = "LegacyEvent", Detail = "kept" }],
        };
        File.WriteAllText(store.StatePath, JsonSerializer.Serialize(legacy, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));

        var loaded = store.Load();
        Assert.Equal("77", Assert.Single(loaded.DiscoverySnapshot!.SteamGames).AppId);
        Assert.Equal("kept", Assert.Single(loaded.GameHistory).Detail);

        store.Save(loaded);
        var stateJson = File.ReadAllText(store.StatePath);
        Assert.DoesNotContain("\"discoverySnapshot\"", stateJson, StringComparison.Ordinal);
        Assert.DoesNotContain("\"gameHistory\"", stateJson, StringComparison.Ordinal);
        Assert.True(File.Exists(store.DiscoveryCachePath));
        Assert.True(File.Exists(store.HistoryPath));

        var reloaded = new LibraryStateStore(temporary.Path).Load();
        Assert.Equal("77", Assert.Single(reloaded.DiscoverySnapshot!.SteamGames).AppId);
        Assert.Equal("kept", Assert.Single(reloaded.GameHistory).Detail);

        using (var firstLease = store.AcquireCoordinationLock())
        {
            Assert.NotNull(firstLease);
        }
    }

    [Fact]
    public void ResetCoordination_RejectsActiveWritersAndValidatesTargets()
    {
        using var temporary = new TemporaryDirectory();
        var statePath = Path.Combine(temporary.Path, "config", "dlss-swapper-lle");
        var cachePath = Directory.CreateDirectory(Path.Combine(temporary.Path, "cache", "dlss-swapper-lle")).FullName;
        var store = new LibraryStateStore(statePath);
        var state = store.Load();
        store.Save(state);
        var before = File.ReadAllText(store.StatePath);
        var cacheFile = Path.Combine(cachePath, "keep-until-reset");
        File.WriteAllText(cacheFile, "fixture");
        using (var heldLock = new FileStream(Path.Combine(statePath, ".state.write.lock"),
            FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Throws<IOException>(() => new LocalDataResetService(store, cachePath).Reset());
            Assert.Equal(before, File.ReadAllText(store.StatePath));
            Assert.True(File.Exists(cacheFile));
        }

        var unexpectedCache = Directory.CreateDirectory(Path.Combine(temporary.Path, "not-app-data")).FullName;
        Assert.Throws<InvalidOperationException>(() => new LocalDataResetService(store, unexpectedCache).Reset());
        Assert.True(File.Exists(store.StatePath));
        new LocalDataResetService(store, cachePath).Reset();
        Assert.Throws<IOException>(() => store.Save(state));
        Assert.False(File.Exists(store.StatePath));
    }

    [Fact]
    public void LocalDataReset_ScopedToOwnedDirectories()
    {
        using var temporary = new TemporaryDirectory();
        var stateDirectory = Directory.CreateDirectory(Path.Combine(temporary.Path, "config", "dlss-swapper-lle")).FullName;
        var cacheDirectory = Directory.CreateDirectory(Path.Combine(temporary.Path, "cache", "dlss-swapper-lle")).FullName;
        var preserved = Directory.CreateDirectory(Path.Combine(temporary.Path, "SteamLibrary", "DLSS Swapper Artwork")).FullName;
        File.WriteAllText(Path.Combine(stateDirectory, "state.json"), "{}");
        File.WriteAllText(Path.Combine(cacheDirectory, "cached.dll"), "fixture");
        File.WriteAllText(Path.Combine(preserved, "cover.jpg"), "fixture");

        new LocalDataResetService(new LibraryStateStore(stateDirectory), cacheDirectory).Reset();

        Assert.False(Directory.Exists(stateDirectory));
        Assert.False(Directory.Exists(cacheDirectory));
        Assert.True(File.Exists(Path.Combine(preserved, "cover.jpg")));
    }
}
