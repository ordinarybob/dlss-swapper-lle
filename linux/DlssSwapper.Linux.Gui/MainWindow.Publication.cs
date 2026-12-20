using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Threading;
using DlssSwapper.Linux.Gui.ViewModels;
using DlssSwapper.Shared;

namespace DlssSwapper.Linux.Gui;

public sealed partial class MainWindow
{
    private Task _viewPublication = Task.CompletedTask;
    private Task _rowPreparation = Task.CompletedTask;
    private bool _preparingRows;
    private long _publicationGeneration;
    private IReadOnlyList<GameGroup<GameRowViewModel>> _lastGroups = [];
    private int UiBatchSize => _library?.State.UiCollectionBatchSize ?? 550;

    private async Task RunUiBatchesAsync<T>(IEnumerable<T> items, Action<T> apply, long? generation = null)
    {
        var count = 0;
        var slice = Stopwatch.StartNew();
        foreach (var item in items)
        {
            _lifetime.Token.ThrowIfCancellationRequested();
            if (generation is not null && generation != _publicationGeneration) return;
            apply(item);
            if (++count >= UiBatchSize || slice.ElapsedMilliseconds >= 8)
            {
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                count = 0;
                slice.Restart();
            }
        }
    }

    private async Task PublishViewAsync(IReadOnlyList<GameRowViewModel> rows,
        IReadOnlyList<GameGroup<GameRowViewModel>> groups)
    {
        var generation = ++_publicationGeneration;
        _lastGroups = groups;
        _viewModel.IsPublishingView = true;
        try
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            if (generation != _publicationGeneration) return;
            _lifetime.Token.ThrowIfCancellationRequested();
            _viewModel.Games.Clear();
            _viewModel.GameGroups.Clear();
            _viewModel.ListRows.Clear();
            _viewModel.GridRows.Clear();
            await RunUiBatchesAsync(rows, row => _viewModel.Games.Add(row), generation);
            foreach (var group in groups)
            {
                if (generation != _publicationGeneration) return;
                _lifetime.Token.ThrowIfCancellationRequested();
                var items = new ObservableCollection<GameRowViewModel>();
                _viewModel.GameGroups.Add(new(group.Name, items));
                await RunUiBatchesAsync(group.Items, items.Add, generation);
            }
            if (generation != _publicationGeneration) return;
            if (_viewModel.IsListView)
            {
                await RunUiBatchesAsync(BuildListRows(groups), _viewModel.ListRows.Add, generation);
            }
            else
            {
                await RunUiBatchesAsync(BuildGridRows(groups, _viewModel.GridColumns), _viewModel.GridRows.Add, generation);
            }
            if (generation == _publicationGeneration) UpdateSelectionSummary();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception error) { AddAlert("Warning", LanguageAppearance.Format("Linux_GuiRemainingGameListFailed", "Could not update the game list: {0}", error.Message)); }
        finally
        {
            if (generation == _publicationGeneration) _viewModel.IsPublishingView = false;
        }
    }

    private void RebuildActiveViewRows()
    {
        if (_preparingRows || _lifetime.IsCancellationRequested)
        {
            return;
        }

        if (_viewModel.IsListView)
        {
            _viewModel.GridRows.Clear();
            _viewModel.ListRows.Clear();
            foreach (var item in BuildListRows(_lastGroups))
            {
                _viewModel.ListRows.Add(item);
            }
        }
        else
        {
            _viewModel.ListRows.Clear();
            _viewModel.GridRows.Clear();
            foreach (var item in BuildGridRows(_lastGroups, _viewModel.GridColumns))
            {
                _viewModel.GridRows.Add(item);
            }
        }
    }

    private static IEnumerable<object> BuildListRows(IReadOnlyList<GameGroup<GameRowViewModel>> groups)
    {
        foreach (var group in groups)
        {
            if (group.HasHeader)
            {
                yield return new GameGroupHeaderViewModel(group.Name);
            }

            foreach (var item in group.Items)
            {
                yield return item;
            }
        }
    }

    private static IEnumerable<object> BuildGridRows(IReadOnlyList<GameGroup<GameRowViewModel>> groups, int columns)
    {
        var rowWidth = Math.Max(1, columns);
        foreach (var group in groups)
        {
            if (group.HasHeader)
            {
                yield return new GameGroupHeaderViewModel(group.Name);
            }

            for (var index = 0; index < group.Items.Count; index += rowWidth)
            {
                var count = Math.Min(rowWidth, group.Items.Count - index);
                var slice = new GameRowViewModel[count];
                for (var offset = 0; offset < count; offset++)
                {
                    slice[offset] = group.Items[index + offset];
                }

                yield return new GameGridRowViewModel(slice);
            }
        }
    }
}
