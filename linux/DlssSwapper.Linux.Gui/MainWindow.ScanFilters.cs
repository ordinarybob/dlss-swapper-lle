using DlssSwapper.Linux.Cli.Core;

namespace DlssSwapper.Linux.Gui;

public sealed partial class MainWindow
{
    private bool _includeHidden;
    private bool _filterOnlyOutdated;
    private bool _filterOnlyModified;
    private readonly HashSet<string> _filterFamilies = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _filterSelectedTags = new(StringComparer.OrdinalIgnoreCase);
    private bool _filterIncludeUntagged;

    private GameTriageCriteria BuildTriageCriteria() => new(
        OnlyOutdated: _filterOnlyOutdated,
        OnlyModified: _filterOnlyModified,
        Families: _filterFamilies.Count > 0 ? _filterFamilies : null,
        SelectedTags: _filterSelectedTags.Count > 0 ? _filterSelectedTags : null,
        IncludeUntagged: _filterIncludeUntagged);
}
