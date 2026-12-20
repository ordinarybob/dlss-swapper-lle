using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace DLSS_Swapper.Data;

internal sealed class GameCoverHydrationQueue
{
    readonly record struct WorkItem(
        Game Game,
        bool RefreshFromSource,
        TaskCompletionSource Completion);

    static readonly Lazy<GameCoverHydrationQueue> _instance = new(() => new GameCoverHydrationQueue());

    public static GameCoverHydrationQueue Instance => _instance.Value;

    readonly Channel<WorkItem> _queue = Channel.CreateUnbounded<WorkItem>(
        new UnboundedChannelOptions
        {
            SingleWriter = false,
            SingleReader = false,
        });

    readonly ConcurrentDictionary<(string GameId, bool RefreshFromSource), TaskCompletionSource> _queuedWork = new();
    readonly object _concurrencyLock = new();
    readonly Queue<TaskCompletionSource> _waiters = new();
    int _active;
    int _limit;

    internal static void SetConcurrency(int limit)
    {
        if (!_instance.IsValueCreated) return;
        var queue = _instance.Value;
        lock (queue._concurrencyLock)
        {
            queue._limit = limit;
            queue.DispatchWaitersLocked();
        }
    }

    void ReleaseSlotLocked()
    {
        --_active;
        DispatchWaitersLocked();
    }

    void DispatchWaitersLocked()
    {
        while (_active < _limit && _waiters.TryDequeue(out var waiter))
        {
            ++_active;
            waiter.TrySetResult();
        }
    }

    Task WaitForCapacityAsync()
    {
        lock (_concurrencyLock)
        {
            if (_active < _limit && _waiters.Count == 0)
            {
                ++_active;
                return Task.CompletedTask;
            }

            var waiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiters.Enqueue(waiter);
            return waiter.Task;
        }
    }

    GameCoverHydrationQueue()
    {
        _limit = Settings.Instance.CoverHydrationConcurrency;
        for (var i = 0; i < Settings.MaxCoverHydrationConcurrency; i++)
        {
            _ = RunWorkerAsync();
        }
    }

    public void Enqueue(Game game, bool refreshFromSource = false)
    {
        _ = ObserveCompletionAsync(EnqueueAsync(game, refreshFromSource));
    }

    static async Task ObserveCompletionAsync(Task completion)
    {
        try
        {
            await completion.ConfigureAwait(false);
        }
        catch
        {
            // The worker already logs artwork failures for fire-and-forget callers.
        }
    }

    public Task EnqueueAsync(Game game, bool refreshFromSource = false)
    {
        var workKey = (game.ID, refreshFromSource);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var queuedCompletion = _queuedWork.GetOrAdd(workKey, completion);
        if (ReferenceEquals(queuedCompletion, completion) == false)
        {
            return queuedCompletion.Task;
        }

        if (_queue.Writer.TryWrite(new WorkItem(game, refreshFromSource, completion)) == false)
        {
            _queuedWork.TryRemove(workKey, out _);
            var error = new InvalidOperationException("Unable to queue game artwork.");
            completion.TrySetException(error);
            throw error;
        }

        return completion.Task;
    }

    async Task RunWorkerAsync()
    {
        await foreach (var workItem in _queue.Reader.ReadAllAsync())
        {
            await WaitForCapacityAsync().ConfigureAwait(false);
            Exception? failure = null;
            try
            {
                if (workItem.RefreshFromSource)
                {
                    await workItem.Game.RefreshCoverFromSourceAsync().ConfigureAwait(false);
                }
                else
                {
                    await workItem.Game.LoadCoverImageAsync().ConfigureAwait(false);
                }
            }
            catch (Exception err)
            {
                failure = err;
                Logger.Error(err, $"Unable to load artwork for {workItem.Game.Title}.");
            }
            finally
            {
                lock (_concurrencyLock)
                {
                    ReleaseSlotLocked();
                }
                _queuedWork.TryRemove((workItem.Game.ID, workItem.RefreshFromSource), out _);
                if (failure is null)
                {
                    workItem.Completion.TrySetResult();
                }
                else
                {
                    workItem.Completion.TrySetException(failure);
                }
            }
        }
    }
}
