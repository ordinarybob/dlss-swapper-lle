using CommunityToolkit.Mvvm.ComponentModel;
using DLSS_Swapper.Data;

namespace DLSS_Swapper.UserControls;

public partial class GameFilterControlViewModel : ObservableObject
{
    bool _isSyncing;

    [ObservableProperty]
    public partial bool HideNonSwappableGames { get; set; } = false;

    [ObservableProperty]
    public partial bool ShowHiddenGames { get; set; } = false;

    [ObservableProperty]
    public partial bool GroupGameLibrariesTogether { get; set; } = false;

    [ObservableProperty]
    public partial bool OnlyOutdatedGames { get; set; } = false;

    [ObservableProperty]
    public partial bool OnlyModifiedGames { get; set; } = false;

    [ObservableProperty]
    public partial bool FilterDlss { get; set; } = false;

    [ObservableProperty]
    public partial bool FilterDlssFg { get; set; } = false;

    [ObservableProperty]
    public partial bool FilterDlssRr { get; set; } = false;

    [ObservableProperty]
    public partial bool FilterFsr31 { get; set; } = false;

    [ObservableProperty]
    public partial bool FilterXeSs { get; set; } = false;

    [ObservableProperty]
    public partial bool FilterStreamline { get; set; } = false;

    public bool HasActiveAdvancedFilters => GameManager.Instance.HasActiveAdvancedFilters;

    public GameFilterControlViewModelTranslationProperties TranslationProperties { get; } = new GameFilterControlViewModelTranslationProperties();

    public GameFilterControlViewModel()
    {
        SyncFromGameManager();
    }

    public void SyncFromGameManager()
    {
        _isSyncing = true;
        try
        {
            HideNonSwappableGames = Settings.Instance.HideNonDLSSGames;
            ShowHiddenGames = GameManager.Instance.ShowHiddenGames;
            GroupGameLibrariesTogether = Settings.Instance.GroupGameLibrariesTogether;

            OnlyOutdatedGames = GameManager.Instance.OnlyOutdatedGames;
            OnlyModifiedGames = GameManager.Instance.OnlyModifiedGames;

            var familyFilter = GameManager.Instance.ActiveFamilyFilter;
            FilterDlss = (familyFilter & GameTriageFamilyFilter.Dlss) != 0;
            FilterDlssFg = (familyFilter & GameTriageFamilyFilter.DlssFg) != 0;
            FilterDlssRr = (familyFilter & GameTriageFamilyFilter.DlssRr) != 0;
            FilterFsr31 = (familyFilter & GameTriageFamilyFilter.Fsr31) != 0;
            FilterXeSs = (familyFilter & GameTriageFamilyFilter.XeSs) != 0;
            FilterStreamline = (familyFilter & GameTriageFamilyFilter.Streamline) != 0;
        }
        finally
        {
            _isSyncing = false;
        }

        NotifyHasActiveAdvancedFilters();
    }

    public void NotifyHasActiveAdvancedFilters()
    {
        OnPropertyChanged(nameof(HasActiveAdvancedFilters));
    }

    partial void OnOnlyOutdatedGamesChanged(bool value)
    {
        if (_isSyncing)
        {
            return;
        }

        GameManager.Instance.OnlyOutdatedGames = value;
        GameManager.Instance.RefreshFilters();
        NotifyHasActiveAdvancedFilters();
    }

    partial void OnOnlyModifiedGamesChanged(bool value)
    {
        if (_isSyncing)
        {
            return;
        }

        GameManager.Instance.OnlyModifiedGames = value;
        GameManager.Instance.RefreshFilters();
        NotifyHasActiveAdvancedFilters();
    }

    partial void OnFilterDlssChanged(bool value) => UpdateFamilyFilter(GameTriageFamilyFilter.Dlss, value);
    partial void OnFilterDlssFgChanged(bool value) => UpdateFamilyFilter(GameTriageFamilyFilter.DlssFg, value);
    partial void OnFilterDlssRrChanged(bool value) => UpdateFamilyFilter(GameTriageFamilyFilter.DlssRr, value);
    partial void OnFilterFsr31Changed(bool value) => UpdateFamilyFilter(GameTriageFamilyFilter.Fsr31, value);
    partial void OnFilterXeSsChanged(bool value) => UpdateFamilyFilter(GameTriageFamilyFilter.XeSs, value);
    partial void OnFilterStreamlineChanged(bool value) => UpdateFamilyFilter(GameTriageFamilyFilter.Streamline, value);

    void UpdateFamilyFilter(GameTriageFamilyFilter flag, bool enabled)
    {
        if (_isSyncing)
        {
            return;
        }

        var current = GameManager.Instance.ActiveFamilyFilter;
        GameManager.Instance.ActiveFamilyFilter = enabled
            ? current | flag
            : current & ~flag;
        GameManager.Instance.RefreshFilters();
        NotifyHasActiveAdvancedFilters();
    }
}
