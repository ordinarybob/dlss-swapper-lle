using DlssSwapper.Linux.Cli.Core;
using Xunit;

namespace DlssSwapper.Linux.Tests;

public sealed class ManualGameImportTests
{
    [Fact]
    public async Task SingleGameEditor_SavesAtomicallyAndRejectsFailedDrafts()
    {
        var root = Path.Combine(Path.GetTempPath(), "manual-editor-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var library = new PersistentLibrary(new LibraryStateStore(Path.Combine(root, "state")));
            var game = Path.Combine(root, "game");
            Directory.CreateDirectory(game);
            var other = Path.Combine(root, "other");
            Directory.CreateDirectory(other);
            library.UpdateState(_ => { });
            var statePath = Path.Combine(library.StateDirectory, "state.json");
            var baseline = File.ReadAllText(statePath);
            async Task Reject(Func<Task> action)
            {
                var exception = await Record.ExceptionAsync(action);
                Assert.True(exception is IOException or OperationCanceledException, "Invalid or failed import succeeded");
                Assert.Equal(baseline, File.ReadAllText(statePath));
                Assert.Empty(library.State.ManualGames);
                var covers = Path.Combine(library.StateDirectory, "custom-covers");
                Assert.True(!Directory.Exists(covers) || Directory.GetFiles(covers).Length == 0, "Failed import retained draft cover");
            }

            await Reject(() => ManualGameImportWorkflow.SaveAsync(library, game, "Name", null, new Processor(), () => [game]));
            await Reject(() => ManualGameImportWorkflow.SaveAsync(library, game, " ", null, new Processor(), () => []));
            await Reject(() => ManualGameImportWorkflow.SaveAsync(library, Path.GetPathRoot(game)!, "Name", null, new Processor(), () => []));
            await Reject(() => ManualGameImportWorkflow.SaveAsync(library, Path.Combine(root, "missing"), "Name", null, new Processor(), () => []));
            using (var cancelled = new CancellationTokenSource())
            {
                cancelled.Cancel();
                await Reject(() => ManualGameImportWorkflow.SaveAsync(library, game, "Name", [1], new Processor(), () => [], cancelled.Token));
            }

            await Reject(() => ManualGameImportWorkflow.SaveAsync(library, game, "Name", [1], new Processor(fail: true), () => []));
            using (var cancelled = new CancellationTokenSource())
            {
                await Reject(() => ManualGameImportWorkflow.SaveAsync(library, game, "Name", [1],
                    new Processor(afterWrite: cancelled.Cancel), () => [], cancelled.Token));
            }

            using (var cancelled = new CancellationTokenSource())
            {
                var processor = new PausedProcessor();
                var pending = ManualGameImportWorkflow.SaveAsync(library, game, "Name", [1], processor, () => [], cancelled.Token);
                try
                {
                    await processor.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    Assert.False(pending.IsCompleted);
                    Assert.Equal(baseline, File.ReadAllText(statePath));
                    cancelled.Cancel();
                    await Reject(() => pending);
                }
                finally
                {
                    cancelled.Cancel();
                    try { await pending; }
                    catch (OperationCanceledException) { }
                }
            }

            using (var held = new FileStream(Path.Combine(library.StateDirectory, ".state.write.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                await Reject(() => ManualGameImportWorkflow.SaveAsync(library, game, "Name", [1], new Processor(), () => []));
            }

            var discovered = false;
            await Reject(() => ManualGameImportWorkflow.SaveAsync(library, game, "Name", [1],
                new Processor(afterWrite: () => discovered = true), () => discovered ? [game] : []));
            await Reject(() => ManualGameImportWorkflow.SaveAsync(library, game, "Name", [1],
                new Processor(afterWrite: () => Directory.Delete(game)), () => []));
            Directory.CreateDirectory(game);
            var saved = await ManualGameImportWorkflow.SaveAsync(library, game, "Custom title", [1, 2, 3], new Processor(), () => []);
            var reloaded = new PersistentLibrary(new LibraryStateStore(library.StateDirectory));
            Assert.Equal("Custom title", saved.Name);
            Assert.Equal(saved.Name, Assert.Single(reloaded.State.ManualGames).Name);
            Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(reloaded.FindGamePreference(game)!.CustomArtworkPath!));
            await ManualGameImportWorkflow.SaveAsync(library, other, "No cover", null, new Processor(), () => []);
            reloaded = new PersistentLibrary(new LibraryStateStore(library.StateDirectory));
            Assert.Equal(2, reloaded.State.ManualGames.Count);
            Assert.Null(reloaded.FindGamePreference(other)?.CustomArtworkPath);
            await Assert.ThrowsAsync<IOException>(() => ManualGameImportWorkflow.SaveAsync(library, game, "Duplicate", null, new Processor(), () => []));
            Assert.Equal(2, library.State.ManualGames.Count);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private sealed class PausedProcessor : IArtworkImageProcessor
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task SavePortraitAsync(ReadOnlyMemory<byte> source, string destinationPath,
            int maximumWidth, int maximumHeight, CancellationToken cancellationToken)
        {
            await File.WriteAllBytesAsync(destinationPath, source.ToArray(), cancellationToken);
            Started.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }
    }

    private sealed class Processor(bool fail = false, Action? afterWrite = null) : IArtworkImageProcessor
    {
        public async Task SavePortraitAsync(ReadOnlyMemory<byte> source, string destinationPath,
            int maximumWidth, int maximumHeight, CancellationToken cancellationToken)
        {
            await File.WriteAllBytesAsync(destinationPath, source.ToArray(), cancellationToken);
            afterWrite?.Invoke();
            if (fail) throw new IOException("Invalid image fixture");
        }
    }
}
