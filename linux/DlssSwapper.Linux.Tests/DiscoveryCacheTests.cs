using DlssSwapper.Linux.Cli.Core;
using DlssSwapper.Linux.Cli.Platform;
using Xunit;

namespace DlssSwapper.Linux.Tests;

public sealed class DiscoveryCacheTests
{
    [Fact]
    public void ReconciliationAndSnapshotPersistence_RequireCompleteSourceEvidence()
    {
        var root = Path.Combine(Path.GetTempPath(), "discovery-policy-fixture");
        var source = new DiscoverySourceKey("GOG Wine", Path.Combine(root, "system.reg"));
        var old = new ProviderGame(new(GameProvider.Gog, "42"), "Old title", Path.Combine(root, "game"), source.Path) { Source = source };
        foreach (var state in new[] { DiscoverySourceState.Partial, DiscoverySourceState.Unavailable })
        {
            var result = DiscoveryCacheReconciliation.Providers([old], new([], []) { Sources = [new(source.Kind, source.Path, state)] });
            Assert.Equal(old, Assert.Single(result.Games));
            Assert.Equal(old, Assert.Single(result.UnverifiedGames));
        }

        var completed = new DiscoverySourceOutcome(source.Kind, source.Path, DiscoverySourceState.Complete);
        Assert.Empty(DiscoveryCacheReconciliation.Providers([old], new([], []) { Sources = [completed] }).Games);
        var updated = old with { Name = "New title" };
        var refreshed = DiscoveryCacheReconciliation.Providers([old], new([updated], []));
        Assert.Equal("New title", Assert.Single(refreshed.Games).Name);
        Assert.Empty(refreshed.UnverifiedGames);
        Assert.Single(DiscoveryCacheReconciliation.Providers([old], new([], []) { Sources = [completed, completed with { State = DiscoverySourceState.Partial }] }).UnverifiedGames);
        Assert.Single(DiscoveryCacheReconciliation.Providers([old with { Source = null }], new([], []) { Sources = [completed] }).UnverifiedGames);
        var steam = new SteamGame("42", "Steam fixture", old.InstallDirectory, root, Path.Combine(root, "appmanifest_42.acf"));
        Assert.Single(DiscoveryCacheReconciliation.Steam([steam], new([], [])).UnverifiedGames);
        Assert.Empty(DiscoveryCacheReconciliation.Steam([steam], new([], []) { Sources = [new("SteamLibrary", root, DiscoverySourceState.Complete)] }).Games);
        VerifySnapshotPersistence();
    }

    private static void VerifySnapshotPersistence()
    {
        var root = Path.Combine(Path.GetTempPath(), "lle-snapshot-" + Guid.NewGuid().ToString("N"));
        try
        {
            var library = new PersistentLibrary(new LibraryStateStore(root));
            library.UpdateState(state => state.CardSize = 7);
            var game = new SteamGame("42", "Saved game", Path.Combine(root, "game"), root, Path.Combine(root, "appmanifest_42.acf"));
            DiscoverySnapshot.Save(library, new([game], []), new([], []));
            var saved = new PersistentLibrary(new LibraryStateStore(root));
            Assert.Equal(game, Assert.Single(saved.State.DiscoverySnapshot!.SteamGames));
            Assert.Equal(7, saved.State.CardSize);
            var scan = new ScanResult(new(game.Name, game.InstallDirectory, game.AppId),
                [new(DllType.Dlss, Path.Combine(game.InstallDirectory, "nvngx_dlss.dll"), "nvngx_dlss.dll", new string('a', 32), "2.0")], []);
            DiscoverySnapshot.SaveScans(library, [scan]);
            var cached = Assert.Single(DiscoverySnapshot.ReadScans(new PersistentLibrary(new LibraryStateStore(root))));
            Assert.NotNull(cached.CachedAtUtc);
            Assert.Equal("2.0", Assert.Single(cached.Dlls).Version);
            var failed = scan with { Dlls = [], Warnings = ["Folder unavailable"] };
            var retained = Assert.Single(DiscoverySnapshot.ReconcileScans([cached], [failed]));
            Assert.Equal(cached.CachedAtUtc, retained.CachedAtUtc);
            Assert.Single(retained.Dlls);
            Assert.Equal("Folder unavailable", Assert.Single(retained.Warnings));
            Assert.Null(Assert.Single(DiscoverySnapshot.ReconcileScans([cached], [scan])).CachedAtUtc);
            Assert.Empty(DiscoverySnapshot.ReconcileScans([cached], []));
            var candidate = new DllCatalogEntry(DllType.Dlss, "3.0", 1, new string('b', 32), "", null, 1, 0, true, false);
            Assert.Equal(
                UpdatePlanStatus.Skipped,
                Assert.Single(new UpdatePlanner().Plan([cached], new Dictionary<DllType, DllCatalogEntry> { [DllType.Dlss] = candidate })).Status);
            DiscoverySnapshot.SaveScans(library, [scan with { Dlls = [], Warnings = ["Unavailable"] }]);
            Assert.Single(Assert.Single(DiscoverySnapshot.ReadScans(library)).Dlls);
            var updatedScan = scan with { Dlls = [Assert.Single(scan.Dlls) with { Version = "3.0" }] };
            DiscoverySnapshot.SaveScans(library, [updatedScan]);
            Assert.Equal("3.0", Assert.Single(Assert.Single(DiscoverySnapshot.ReadScans(new PersistentLibrary(new LibraryStateStore(root)))).Dlls).Version);
            DiscoverySnapshot.SaveScans(library, [cached]);
            Assert.Equal("3.0", Assert.Single(Assert.Single(DiscoverySnapshot.ReadScans(library)).Dlls).Version);
            DiscoverySnapshot.SaveScans(library, [scan]);
            Assert.Equal("2.0", Assert.Single(Assert.Single(DiscoverySnapshot.ReadScans(new PersistentLibrary(new LibraryStateStore(root)))).Dlls).Version);
            library.UpdateState(state => state.LibrarySelection = [new() { Id = "Steam", IsEnabled = false }]);
            Assert.Empty(DiscoverySnapshot.ReadScans(library));
            library.UpdateState(state => state.LibrarySelection = []);
            library.ExcludeSteamGame(game.AppId);
            Assert.Empty(DiscoverySnapshot.ReadScans(library));
            library.RestoreSteamGames();
            Assert.Single(DiscoverySnapshot.ReadScans(library));
            var manualRoot = Path.Combine(root, "manual");
            Directory.CreateDirectory(manualRoot);
            library.AddManualGames([manualRoot]);
            DiscoverySnapshot.SaveScans(library, [scan with { Game = new("Manual", manualRoot, null) }]);
            Assert.Equal(2, DiscoverySnapshot.ReadScans(library).Count);
            library.RemoveManualGame(manualRoot);
            Assert.Single(DiscoverySnapshot.ReadScans(library));
            var empty = new SteamDiscoveryResult([], []) { Sources = [new("SteamLibrary", root, DiscoverySourceState.Complete)] };
            using (var held = new FileStream(Path.Combine(root, ".state.write.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.Throws<IOException>(() => DiscoverySnapshot.Save(library, empty, new([], [])));
                Assert.Single(library.State.DiscoverySnapshot!.SteamGames);
            }

            Assert.Single(new PersistentLibrary(new LibraryStateStore(root)).State.DiscoverySnapshot!.SteamGames);
            DiscoverySnapshot.Save(library, new([], []), new([], []));
            Assert.Single(library.State.DiscoverySnapshot!.SteamGames);
            DiscoverySnapshot.Save(library, empty, new([], []));
            Assert.Empty(new PersistentLibrary(new LibraryStateStore(root)).State.DiscoverySnapshot!.SteamGames);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }
}
