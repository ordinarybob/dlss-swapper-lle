using DlssSwapper.Shared;
using Xunit;

namespace DllRegistry.Tests;

public sealed class OverlappingRootSchedulerTests
{
    [Fact]
    public async Task RunAsync_SerializesOverlappingRootsInOrder_WhileRunningDisjointRootsInParallel()
    {
        var baseDir = Directory.CreateTempSubdirectory("lle-root-sched-").FullName;
        try
        {
            var parent = Path.Combine(baseDir, "GameRoot");
            var child = Path.Combine(parent, "SubFolder");
            var disjoint = Path.Combine(baseDir, "OtherGame");
            var items = new[] { parent, child, disjoint };

            var orderLock = new object();
            var overlapOrder = new List<string>();
            var parentStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var disjointStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseParent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var childObservedParentFinished = false;
            var parentFinished = false;

            var runTask = OverlappingRootScheduler.RunAsync(
                items,
                static root => root,
                maxConcurrency: 2,
                async (item, _) =>
                {
                    if (item == parent)
                    {
                        parentStarted.TrySetResult();
                        await disjointStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
                        await releaseParent.Task;
                        lock (orderLock)
                        {
                            parentFinished = true;
                            overlapOrder.Add("parent");
                        }

                        return "parent";
                    }

                    if (item == child)
                    {
                        lock (orderLock)
                        {
                            childObservedParentFinished = parentFinished;
                            overlapOrder.Add("child");
                        }

                        return "child";
                    }

                    disjointStarted.TrySetResult();
                    await parentStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    return "disjoint";
                });

            await Task.WhenAll(parentStarted.Task, disjointStarted.Task).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Empty(overlapOrder);
            releaseParent.SetResult();

            var results = await runTask.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(["parent", "child", "disjoint"], results);
            Assert.True(childObservedParentFinished);
            Assert.Equal(["parent", "child"], overlapOrder);
        }
        finally
        {
            Directory.Delete(baseDir, recursive: true);
        }
    }

    [Fact]
    public async Task RunAsync_RespectsCancellation()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            OverlappingRootScheduler.RunAsync(
                ["a", "b"],
                static item => Path.Combine(Path.GetTempPath(), item),
                maxConcurrency: 2,
                static (_, token) =>
                {
                    token.ThrowIfCancellationRequested();
                    return Task.FromResult(0);
                },
                cts.Token));
    }

    [Fact]
    public async Task RunAsync_PredecessorFailureDoesNotDeadlockDependentWork()
    {
        var baseDir = Directory.CreateTempSubdirectory("lle-root-sched-err-").FullName;
        try
        {
            var parent = Path.Combine(baseDir, "Game");
            var child = Path.Combine(parent, "Bin");
            var childRan = false;

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                OverlappingRootScheduler.RunAsync(
                    [parent, child],
                    static item => item,
                    maxConcurrency: 1,
                    (item, _) =>
                    {
                        if (item == parent)
                        {
                            throw new InvalidOperationException("parent failed");
                        }

                        childRan = true;
                        return Task.FromResult(1);
                    }));

            Assert.True(childRan);
        }
        finally
        {
            Directory.Delete(baseDir, recursive: true);
        }
    }
}
