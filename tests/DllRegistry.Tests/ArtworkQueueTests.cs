using System.Threading.Channels;
using DLSS_Swapper.Data;
using Xunit;

namespace DllRegistry.Tests;

[Collection("StaticState")]
public sealed class ArtworkQueueTests
{
    [Fact]
    public async Task Queue_SupportsLiveConcurrencyAdjustmentsDeduplicationAndFailureRecovery()
    {
        var started = Channel.CreateUnbounded<Game>();
        var releases = Enumerable.Range(0, 5)
            .Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))
            .ToArray();
        var count = 0;
        var games = Enumerable.Range(0, 5).Select(i => new Game($"artwork-{i}", async () =>
        {
            Interlocked.Increment(ref count);
            await started.Writer.WriteAsync(new Game(i.ToString(), () => Task.CompletedTask));
            await releases[i].Task;
        })).ToArray();

        try
        {
            var queue = GameCoverHydrationQueue.Instance;
            GameCoverHydrationQueue.SetConcurrency(2);
            var tasks = games.Select(game => queue.EnqueueAsync(game)).ToArray();

            async Task<Game> NextAsync() => await started.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));

            var first = await NextAsync();
            _ = await NextAsync();
            Assert.Same(tasks[0], queue.EnqueueAsync(games[0]));

            GameCoverHydrationQueue.SetConcurrency(1);
            releases[int.Parse(first.ID)].SetResult();
            await tasks[int.Parse(first.ID)].WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(2, Volatile.Read(ref count));

            GameCoverHydrationQueue.SetConcurrency(3);
            _ = await NextAsync();
            _ = await NextAsync();
            Assert.Equal(4, Volatile.Read(ref count));

            foreach (var release in releases)
            {
                release.TrySetResult();
            }

            await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(5, count);

            var failing = new Game("artwork-failure", () => Task.FromException(new IOException("fixture")));
            await Assert.ThrowsAsync<IOException>(() => queue.EnqueueAsync(failing));
            await queue.EnqueueAsync(new Game("artwork-after-failure", () => Task.CompletedTask));
        }
        finally
        {
            foreach (var release in releases)
            {
                release.TrySetResult();
            }

            GameCoverHydrationQueue.SetConcurrency(2);
        }
    }
}
