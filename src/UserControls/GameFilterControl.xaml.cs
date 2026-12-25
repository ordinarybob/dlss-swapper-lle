using System;
using System.Linq;
using DLSS_Swapper.Data;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DLSS_Swapper.UserControls;

public sealed partial class GameFilterControl : UserControl
{
    private GameFilterControlViewModel ViewModel { get; }

    public GameFilterControl()
    {
        this.InitializeComponent();
        ViewModel = new GameFilterControlViewModel();
        DataContext = ViewModel;
        RefreshDynamicTagFilters();
    }

    public void RefreshDynamicTagFilters()
    {
        ViewModel.SyncFromGameManager();
        TagFilterPanel.Children.Clear();

        var untaggedCheckBox = new CheckBox
        {
            Content = ViewModel.TranslationProperties.UntaggedText,
            IsChecked = GameManager.Instance.FilterIncludeUntagged,
            MinWidth = 0,
        };
        untaggedCheckBox.Checked += (_, _) =>
        {
            GameManager.Instance.FilterIncludeUntagged = true;
            GameManager.Instance.RefreshFilters();
            ViewModel.NotifyHasActiveAdvancedFilters();
        };
        untaggedCheckBox.Unchecked += (_, _) =>
        {
            GameManager.Instance.FilterIncludeUntagged = false;
            GameManager.Instance.RefreshFilters();
            ViewModel.NotifyHasActiveAdvancedFilters();
        };
        TagFilterPanel.Children.Add(untaggedCheckBox);

        var tagsToShow = GameManager.Instance.GetAllDistinctTags()
            .Concat(GameManager.Instance.SelectedFilterTags)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static tag => tag, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (tagsToShow.Count == 0)
        {
            TagFilterPanel.Children.Add(new TextBlock
            {
                Text = ViewModel.TranslationProperties.NoTagsYetText,
                Opacity = 0.7,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0),
            });
            return;
        }

        foreach (var tag in tagsToShow)
        {
            var tagValue = tag;
            var checkBox = new CheckBox
            {
                Content = tagValue,
                Tag = tagValue,
                IsChecked = GameManager.Instance.SelectedFilterTags.Contains(tagValue),
                MinWidth = 0,
            };
            checkBox.Checked += (_, _) =>
            {
                GameManager.Instance.SelectedFilterTags.Add(tagValue);
                GameManager.Instance.RefreshFilters();
                ViewModel.NotifyHasActiveAdvancedFilters();
            };
            checkBox.Unchecked += (_, _) =>
            {
                GameManager.Instance.SelectedFilterTags.Remove(tagValue);
                GameManager.Instance.RefreshFilters();
                ViewModel.NotifyHasActiveAdvancedFilters();
            };
            TagFilterPanel.Children.Add(checkBox);
        }
    }

    void ClearFiltersButton_Click(object sender, RoutedEventArgs e)
    {
        GameManager.Instance.ClearAdvancedFilters();
        RefreshDynamicTagFilters();
    }
}
