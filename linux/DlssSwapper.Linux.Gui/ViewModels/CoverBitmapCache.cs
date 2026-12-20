using System.Runtime.CompilerServices;

namespace DlssSwapper.Linux.Gui.ViewModels;

/// <summary>Tracks live decoded cover bitmaps using a bounded LRU policy and weak row references.</summary>
internal sealed class CoverBitmapCache
{
    public const int MaxEntries = 250;

    public static CoverBitmapCache Shared { get; } = new();

    private readonly object _gate = new();
    private readonly LinkedList<WeakReference<GameRowViewModel>> _order = new();
    private readonly ConditionalWeakTable<GameRowViewModel, LinkedListNode<WeakReference<GameRowViewModel>>> _nodes = new();

    public bool HasCapacity
    {
        get
        {
            lock (_gate)
            {
                PruneDeadEntriesLocked();
                return _order.Count < MaxEntries;
            }
        }
    }

    public void Touch(GameRowViewModel row)
    {
        List<GameRowViewModel>? evicted = null;
        lock (_gate)
        {
            if (_nodes.TryGetValue(row, out var existing))
            {
                _order.Remove(existing);
                _order.AddFirst(existing);
            }
            else
            {
                var node = new LinkedListNode<WeakReference<GameRowViewModel>>(new WeakReference<GameRowViewModel>(row));
                _order.AddFirst(node);
                _nodes.Add(row, node);
            }

            if (_order.Count > MaxEntries)
            {
                PruneDeadEntriesLocked();
            }

            if (_order.Count > MaxEntries)
            {
                var candidate = _order.Last;
                while (_order.Count > MaxEntries && candidate is not null)
                {
                    var previous = candidate.Previous;
                    if (!candidate.Value.TryGetTarget(out var target))
                    {
                        _order.Remove(candidate);
                    }
                    else if (!ReferenceEquals(target, row) && !target.IsRealized)
                    {
                        _order.Remove(candidate);
                        _nodes.Remove(target);
                        evicted ??= [];
                        evicted.Add(target);
                    }

                    candidate = previous;
                }
            }
        }

        if (evicted is not null)
        {
            foreach (var target in evicted)
            {
                target.EvictArtwork();
            }
        }
    }

    public void Remove(GameRowViewModel row)
    {
        lock (_gate)
        {
            if (_nodes.TryGetValue(row, out var node))
            {
                _order.Remove(node);
                _nodes.Remove(row);
            }
        }
    }

    private void PruneDeadEntriesLocked()
    {
        var current = _order.First;
        while (current is not null)
        {
            var next = current.Next;
            if (!current.Value.TryGetTarget(out _))
            {
                _order.Remove(current);
            }

            current = next;
        }
    }
}
