using DlssSwapper.Linux.Cli.Core;
using Xunit;

namespace DlssSwapper.Linux.Tests;

public sealed class BatchHistoryTests
{
    [Fact]
    public void BatchHistory_SavesTogetherOrPreservesPriorState()
    {
        var root = Path.Combine(Path.GetTempPath(), "lle-batch-history-" + Guid.NewGuid().ToString("N"));
        try
        {
            var library = new PersistentLibrary(new LibraryStateStore(root));
            library.UpdateState(state => state.CardSize = 7);
            var results = Enumerable.Range(0, 3).Select(index => new OperationResult(
                new SelectedGame(index.ToString(), Path.Combine(root, "game" + index), null),
                "DLSS",
                "nvngx_dlss.dll",
                index == 0,
                index == 0 ? "Updated." : "Cancelled.",
                index == 0 ? OperationOutcome.Completed : OperationOutcome.Cancelled)).ToArray();
            using (var held = new FileStream(Path.Combine(root, ".state.write.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.Throws<IOException>(() => library.RecordOperationHistory(results, "Batch update result"));
                Assert.Empty(library.State.GameHistory);
            }

            Assert.Empty(new PersistentLibrary(new LibraryStateStore(root)).State.GameHistory);
            library.RecordOperationHistory(results, "Batch update result");
            var saved = new PersistentLibrary(new LibraryStateStore(root)).State;
            Assert.Equal(3, saved.GameHistory.Count);
            Assert.Equal(7, saved.CardSize);
            Assert.Equal(2, saved.GameHistory.Count(item => item.Version == "Cancelled."));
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
