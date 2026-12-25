using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DlssSwapper.Shared;
using DLSS_Swapper.Data;
using DLSS_Swapper.Helpers;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DLSS_Swapper.UserControls;

internal static class GameTagsDialog
{
    public static async Task<bool> ShowAsync(XamlRoot xamlRoot, Game game)
    {
        ArgumentNullException.ThrowIfNull(xamlRoot);
        ArgumentNullException.ThrowIfNull(game);

        var currentGameTags = new HashSet<string>(game.Tags, StringComparer.OrdinalIgnoreCase);
        var allTags = GameManager.Instance.GetAllDistinctTags()
            .Concat(game.Tags)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static tag => tag, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var tagCheckBoxes = new List<CheckBox>(allTags.Count);
        var contentPanel = new StackPanel
        {
            Spacing = 10,
        };

        if (allTags.Count > 0)
        {
            contentPanel.Children.Add(new TextBlock
            {
                Text = ResourceHelper.GetString("GameTags_ExistingTags"),
                FontWeight = FontWeights.SemiBold,
            });

            var checkBoxPanel = new StackPanel { Spacing = 2 };
            foreach (var tag in allTags)
            {
                var checkBox = new CheckBox
                {
                    Content = tag,
                    Tag = tag,
                    IsChecked = currentGameTags.Contains(tag),
                    MinWidth = 0,
                };
                tagCheckBoxes.Add(checkBox);
                checkBoxPanel.Children.Add(checkBox);
            }

            contentPanel.Children.Add(new ScrollViewer
            {
                MaxHeight = 200,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = checkBoxPanel,
            });
        }
        else
        {
            contentPanel.Children.Add(new TextBlock
            {
                Text = ResourceHelper.GetString("GameTags_NoExistingTags"),
                TextWrapping = TextWrapping.Wrap,
                Opacity = 0.75,
            });
        }

        var addTagsTextBox = new TextBox
        {
            Header = ResourceHelper.GetString("GameTags_AddTagsLabel"),
            PlaceholderText = ResourceHelper.GetString("GameTags_AddTagsPlaceholder"),
            AcceptsReturn = false,
        };
        contentPanel.Children.Add(addTagsTextBox);

        var errorText = new TextBlock
        {
            Foreground = new SolidColorBrush(Colors.IndianRed),
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };
        contentPanel.Children.Add(errorText);

        var dialog = new EasyContentDialog(xamlRoot)
        {
            Title = ResourceHelper.GetFormattedResourceTemplate("GameTags_EditDialog_TitleTemplate", game.Title),
            PrimaryButtonText = ResourceHelper.GetString("General_Save"),
            CloseButtonText = ResourceHelper.GetString("General_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            Content = contentPanel,
        };
        dialog.Resources["ContentDialogMinWidth"] = 420d;
        dialog.Resources["ContentDialogMaxWidth"] = 560d;

        var saved = false;
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                errorText.Visibility = Visibility.Collapsed;
                errorText.Text = string.Empty;

                var combinedTags = new List<string>();
                foreach (var checkBox in tagCheckBoxes)
                {
                    if (checkBox.IsChecked == true && checkBox.Tag is string tag)
                    {
                        combinedTags.Add(tag);
                    }
                }

                IReadOnlyList<string> parsedNewTags;
                IReadOnlyList<string> normalizedTags;
                try
                {
                    parsedNewTags = GameTagRules.ParseTagsInput(addTagsTextBox.Text);
                    combinedTags.AddRange(parsedNewTags);
                    normalizedTags = GameTagRules.NormalizeTags(combinedTags);
                }
                catch (ArgumentException ex)
                {
                    errorText.Text = ex.Message;
                    errorText.Visibility = Visibility.Visible;
                    args.Cancel = true;
                    return;
                }

                var previousTagsJson = game.TagsJson;
                game.SetTags(normalizedTags);
                if (string.Equals(previousTagsJson, game.TagsJson, StringComparison.Ordinal))
                {
                    return;
                }

                if (await game.SaveToDatabaseAsync(bypassBatch: true) == false)
                {
                    game.TagsJson = previousTagsJson;
                    errorText.Text = ResourceHelper.GetString("GamePage_MetadataSaveFailed");
                    errorText.Visibility = Visibility.Visible;
                    args.Cancel = true;
                    return;
                }

                GameManager.Instance.RefreshAfterTagChange();
                saved = true;
            }
            finally
            {
                deferral.Complete();
            }
        };

        await dialog.ShowAsync();
        return saved;
    }
}
