using DLSS_Swapper.Attributes;
using DLSS_Swapper.Helpers;
using DLSS_Swapper.Interfaces;

namespace DLSS_Swapper.UserControls;

public class GameFilterControlViewModelTranslationProperties : LocalizedViewModelBase
{

    [TranslationProperty]
    public string OptionsText => $"{ResourceHelper.GetString("General_Options")}:";

    [TranslationProperty]
    public string GroupingText => $"{ResourceHelper.GetString("GamesPage_Grouping")}:";

    [TranslationProperty]
    public string HideGamesWithNoSwappableItemsText => ResourceHelper.GetString("GamesPage_HideGamesWithNoSwappableItems");

    [TranslationProperty]
    public string ShowHiddenGamesText => ResourceHelper.GetString("GamesPage_ShowHiddenGamesText");

    [TranslationProperty]
    public string GroupGamesFromTheSameLibraryTogetherText => ResourceHelper.GetString("GamesPage_GroupGamesFromTheSameLibraryTogether");

    [TranslationProperty]
    public string StatusText => $"{ResourceHelper.GetString("GamesPage_Filter_Status")}:";

    [TranslationProperty]
    public string OnlyOutdatedGamesText => ResourceHelper.GetString("GamesPage_Filter_OnlyOutdatedGames");

    [TranslationProperty]
    public string OnlyModifiedGamesText => ResourceHelper.GetString("GamesPage_Filter_OnlyModifiedGames");

    [TranslationProperty]
    public string TechnologyText => $"{ResourceHelper.GetString("GamesPage_Filter_Technology")}:";

    [TranslationProperty]
    public string TechDlssText => ResourceHelper.GetString("GamesPage_Filter_Tech_Dlss");

    [TranslationProperty]
    public string TechDlssFgText => ResourceHelper.GetString("GamesPage_Filter_Tech_DlssFg");

    [TranslationProperty]
    public string TechDlssRrText => ResourceHelper.GetString("GamesPage_Filter_Tech_DlssRr");

    [TranslationProperty]
    public string TechFsr31Text => ResourceHelper.GetString("GamesPage_Filter_Tech_Fsr31");

    [TranslationProperty]
    public string TechXeSsText => ResourceHelper.GetString("GamesPage_Filter_Tech_XeSs");

    [TranslationProperty]
    public string TechStreamlineText => ResourceHelper.GetString("GamesPage_Filter_Tech_Streamline");

    [TranslationProperty]
    public string TagsText => $"{ResourceHelper.GetString("GamesPage_Filter_Tags")}:";

    [TranslationProperty]
    public string UntaggedText => ResourceHelper.GetString("GamesPage_Filter_Untagged");

    [TranslationProperty]
    public string NoTagsYetText => ResourceHelper.GetString("GamesPage_Filter_NoTagsYet");

    [TranslationProperty]
    public string ClearFiltersText => ResourceHelper.GetString("GamesPage_Filter_ClearFilters");
}
