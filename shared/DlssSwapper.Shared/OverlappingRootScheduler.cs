namespace DlssSwapper.Shared;

/// <summary>Executes work items concurrently for disjoint directory roots while serializing overlapping roots
/// without consuming concurrency slots while waiting on predecessors.</summary>
public static class OverlappingRootScheduler
{
    public static async Task<List<TResult>> RunAsync<TItem, TResult>(
        IReadOnlyList<TItem> items,
        Func<TItem, string?> getRoot,
        int maxConcurrency,
        Func<TItem, CancellationToken, Task<TResult>> execute,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(getRoot);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxConcurrency, 1);
        ArgumentNullException.ThrowIfNull(execute);

        if (items.Count == 0)
        {
            return [];
        }

        var normalizedRoots = new string?[items.Count];
        for (var i = 0; i < items.Count; i++)
        {
            normalizedRoots[i] = NormalizeRoot(getRoot(items[i]));
        }

        var results = new TResult[items.Count];
        var tasks = new Task[items.Count];
        using var semaphore = new SemaphoreSlim(maxConcurrency, maxConcurrency);

        for (var i = 0; i < items.Count; i++)
        {
            var index = i;
            var item = items[index];
            List<Task>? predecessors = null;
            for (var j = 0; j < i; j++)
            {
                if (RootsOverlap(normalizedRoots[j], normalizedRoots[i]))
                {
                    predecessors ??= [];
                    predecessors.Add(tasks[j]);
                }
            }

            var capturedPredecessors = predecessors;
            tasks[index] = Task.Run(
                () => RunItemAsync(item, index, capturedPredecessors, results, semaphore, execute, cancellationToken),
                cancellationToken);
        }

        await Task.WhenAll(tasks).ConfigureAwait(false);
        return new List<TResult>(results);
    }

    private static async Task RunItemAsync<TItem, TResult>(
        TItem item,
        int index,
        List<Task>? predecessors,
        TResult[] results,
        SemaphoreSlim semaphore,
        Func<TItem, CancellationToken, Task<TResult>> execute,
        CancellationToken cancellationToken)
    {
        if (predecessors is not null)
        {
            foreach (var predecessor in predecessors)
            {
                try
                {
                    await predecessor.ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // Predecessor failures remain faulted on their own Task and are rethrown by Task.WhenAll.
                }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        await semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            results[index] = await execute(item, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            semaphore.Release();
        }
    }

    private static string? NormalizeRoot(string? root)
    {
        if (string.IsNullOrWhiteSpace(root))
        {
            return null;
        }

        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static bool RootsOverlap(string? left, string? right)
    {
        if (left is null || right is null)
        {
            return false;
        }

        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        return IsSameOrAncestor(left, right, comparison) || IsSameOrAncestor(right, left, comparison);
    }

    private static bool IsSameOrAncestor(string ancestor, string candidate, StringComparison comparison)
    {
        if (string.Equals(ancestor, candidate, comparison))
        {
            return true;
        }

        if (candidate.Length <= ancestor.Length || !candidate.StartsWith(ancestor, comparison))
        {
            return false;
        }

        if (ancestor.EndsWith(Path.DirectorySeparatorChar) || ancestor.EndsWith(Path.AltDirectorySeparatorChar))
        {
            return true;
        }

        var next = candidate[ancestor.Length];
        return next == Path.DirectorySeparatorChar || next == Path.AltDirectorySeparatorChar;
    }
}
