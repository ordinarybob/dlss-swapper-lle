using DlssSwapper.Linux.Cli.Core;
using Xunit;

namespace DlssSwapper.Linux.Tests;

public sealed class CustomCoverTests
{
    [Fact]
    public async Task CustomCovers_OwnCopyAndPreserveSourcesOnRemoval()
    {
        var root = Path.Combine(Path.GetTempPath(), "custom-cover-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var library = new PersistentLibrary(new LibraryStateStore(Path.Combine(root, "state")));
            var game = Path.Combine(root, "game");
            var source = Path.Combine(root, "source.png");
            await File.WriteAllBytesAsync(source, [1, 2, 3]);
            Assert.Equal(source, CustomCoverWorkflow.ValidateSelection([source]));
            foreach (var selection in new string?[][] { [], [source, source], [null], [Path.Combine(root, "bad.exe")], [Path.Combine(root, "missing.png")] })
            {
                Assert.Throws<IOException>(() => CustomCoverWorkflow.ValidateSelection(selection));
            }

            var target = await CustomCoverWorkflow.SaveAsync(library, game, source, new Processor());
            File.Delete(source);
            Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(target));
            Assert.Equal(target, new PersistentLibrary(new LibraryStateStore(library.StateDirectory)).FindGamePreference(game)!.CustomArtworkPath);
            await File.WriteAllBytesAsync(source, [4, 5, 6]);
            var committed = File.ReadAllText(Path.Combine(library.StateDirectory, "state.json"));
            var delayed = new DelayedProcessor();
            var pending = CustomCoverWorkflow.SaveAsync(library, game, source, delayed);
            await delayed.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            library.UpdateGamePreference(game, value => value.CustomArtworkPath = source);
            delayed.Continue.SetResult();
            await Assert.ThrowsAsync<IOException>(() => pending);
            Assert.Equal(source, library.FindGamePreference(game)!.CustomArtworkPath);
            library.UpdateGamePreference(game, value => value.CustomArtworkPath = target);
            committed = File.ReadAllText(Path.Combine(library.StateDirectory, "state.json"));
            foreach (var mode in new[] { "decode", "cancel", "empty" })
            {
                using var cancellation = new CancellationTokenSource();
                if (mode == "cancel")
                {
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(
                        () => CustomCoverWorkflow.SaveAsync(library, game, source, new FailingProcessor(mode, cancellation), cancellation.Token));
                }
                else
                {
                    await Assert.ThrowsAsync<IOException>(
                        () => CustomCoverWorkflow.SaveAsync(library, game, source, new FailingProcessor(mode, cancellation), cancellation.Token));
                }

                Assert.Equal(committed, File.ReadAllText(Path.Combine(library.StateDirectory, "state.json")));
                Assert.Equal(target, library.FindGamePreference(game)!.CustomArtworkPath);
                Assert.True(File.Exists(target));
                Assert.Single(Directory.GetFiles(Path.Combine(library.StateDirectory, "custom-covers")));
                Assert.Equal(new byte[] { 4, 5, 6 }, File.ReadAllBytes(source));
            }

            using (var held = new FileStream(Path.Combine(library.StateDirectory, ".state.write.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                await Assert.ThrowsAsync<IOException>(() => CustomCoverWorkflow.SaveAsync(library, game, source, new Processor()));
                Assert.Equal(target, library.FindGamePreference(game)!.CustomArtworkPath);
                Assert.Throws<IOException>(() => CustomCoverWorkflow.Remove(library, game));
                Assert.Equal(target, library.FindGamePreference(game)!.CustomArtworkPath);
            }

            Assert.Single(Directory.GetFiles(Path.Combine(library.StateDirectory, "custom-covers")));
            CustomCoverWorkflow.Remove(library, game);
            Assert.Null(library.FindGamePreference(game)?.CustomArtworkPath);
            Assert.True(File.Exists(target));
            library.UpdateGamePreference(game, value => value.CustomArtworkPath = source);
            Assert.Throws<IOException>(() => CustomCoverWorkflow.Remove(library, game, target));
            Assert.Equal(source, library.FindGamePreference(game)!.CustomArtworkPath);
            Assert.Equal(source, new PersistentLibrary(new LibraryStateStore(library.StateDirectory)).FindGamePreference(game)!.CustomArtworkPath);
            CustomCoverWorkflow.Remove(library, game);
            Assert.True(File.Exists(source));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private sealed class DelayedProcessor : IArtworkImageProcessor
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Continue { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task SavePortraitAsync(ReadOnlyMemory<byte> source, string destinationPath, int maximumWidth,
            int maximumHeight, CancellationToken cancellationToken)
        {
            Started.SetResult();
            await Continue.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
            await File.WriteAllBytesAsync(destinationPath, source.ToArray(), cancellationToken);
        }
    }

    private sealed class FailingProcessor(string mode, CancellationTokenSource cancellation) : IArtworkImageProcessor
    {
        public async Task SavePortraitAsync(ReadOnlyMemory<byte> source, string destinationPath, int maximumWidth,
            int maximumHeight, CancellationToken cancellationToken)
        {
            await File.WriteAllBytesAsync(destinationPath, mode == "empty" ? [] : new byte[] { 9 }, cancellationToken);
            if (mode == "decode") throw new IOException("Fixture decode failure after partial output.");
            if (mode == "cancel") cancellation.Cancel();
        }
    }

    private sealed class Processor : IArtworkImageProcessor
    {
        public Task SavePortraitAsync(ReadOnlyMemory<byte> source, string destinationPath, int maximumWidth,
            int maximumHeight, CancellationToken cancellationToken)
        {
            Assert.True(maximumWidth == 400 && maximumHeight == 600, "Wrong portrait bounds");
            return File.WriteAllBytesAsync(destinationPath, source.ToArray(), cancellationToken);
        }
    }
}
