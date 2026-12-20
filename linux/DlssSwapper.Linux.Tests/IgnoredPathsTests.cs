using DlssSwapper.Linux.Cli.Core;
using Xunit;

namespace DlssSwapper.Linux.Tests;

public sealed class IgnoredPathsTests
{
    [Fact]
    public async Task IgnoredPaths_ExcludeRootsAndDescendantsAndRestoreMembership()
    {
        var root = Directory.CreateTempSubdirectory("lle-ignored-paths-");
        try
        {
            var ignored = Path.Combine(root.FullName, "Games");
            var child = Path.Combine(ignored, "Game");
            var neighbor = Path.Combine(root.FullName, "GamesOther");
            var library = new PersistentLibrary(new LibraryStateStore(Path.Combine(root.FullName, "state")));
            library.UpdateState(state =>
            {
                state.IgnoredPaths = [ignored + Path.DirectorySeparatorChar, ignored];
                state.ManualGames = [new() { Name = "Ignored", RootPath = child }, new() { Name = "Visible", RootPath = neighbor }];
            });
            var reopened = new PersistentLibrary(new LibraryStateStore(library.StateDirectory));
            Assert.Single(reopened.State.IgnoredPaths);
            Assert.True(GameViewPolicy.IsIgnored(reopened.State, ignored));
            Assert.True(GameViewPolicy.IsIgnored(reopened.State, child));
            Assert.False(GameViewPolicy.IsIgnored(reopened.State, neighbor));
            Assert.Equal("Visible", Assert.Single(reopened.Merge(new([], []))).Name);
            Assert.Equal(2, reopened.State.ManualGames.Count);
            // The excluded root does not exist: either scanner must skip it before filesystem validation.
            var service = new LibraryScanService(DllCatalog.Empty());
            var fast = await service.ScanFastAsync([new("Ignored", child, null)], reopened.State);
            var deep = await service.ScanDeepAsync([new("Ignored", child, null)], reopened);
            foreach (var scan in new[] { fast, deep })
            {
                Assert.Equal("Game folder is excluded by ignored paths.", Assert.Single(Assert.Single(scan.Games).Warnings));
            }

            reopened.UpdateState(state => state.IgnoredPaths = []);
            Assert.Equal(2, reopened.Merge(new([], [])).Count);
            Assert.Throws<IOException>(() => GameViewPolicy.NormalizeIgnoredPaths(["relative"]));
        }
        finally
        {
            root.Delete(true);
        }
    }
}
