using DlssSwapper.Linux.Cli.Core;
using Xunit;

namespace DlssSwapper.Linux.Tests;

public sealed class FilterStateTests
{
    [Fact]
    public void SwappableFilter_MigratesPersistsAndRollsBackFailedSaves()
    {
        var root = Path.Combine(Path.GetTempPath(), "filter-state-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var store = new LibraryStateStore(root);
            File.WriteAllText(store.StatePath, "{\"SchemaVersion\":2}");
            var library = new PersistentLibrary(store);
            Assert.True(library.State.HideNonSwappableGames);
            Assert.True(library.State.GroupGameLibrariesTogether);
            library.UpdateState(state => state.GroupGameLibrariesTogether = false);
            Assert.False(new LibraryStateStore(root).Load().GroupGameLibrariesTogether);
            library.UpdateState(state => state.HideNonSwappableGames = false);
            Assert.False(new LibraryStateStore(root).Load().HideNonSwappableGames);
            using var held = new FileStream(Path.Combine(root, ".state.write.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            Assert.Throws<IOException>(() => library.UpdateState(state => state.GroupGameLibrariesTogether = true));
            Assert.False(library.State.GroupGameLibrariesTogether);
            Assert.Throws<IOException>(() => library.UpdateState(state => state.HideNonSwappableGames = true));
            Assert.False(library.State.HideNonSwappableGames);
            Assert.False(new LibraryStateStore(root).Load().HideNonSwappableGames);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
