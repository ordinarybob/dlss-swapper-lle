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

internal static class BatchTagsDialog
{
    public static async Task<int?> ShowAsync(XamlRoot xamlRoot, IReadOnlyList<Game> selectedGames)
    {
        ArgumentNullException.ThrowIfNull(xamlRoot);
        ArgumentNullException.ThrowIfNull(selectedGames);

        if (selectedGames.Count == 0)
        {
            return null;
        }

        var allLibraryTags = GameManager.Instance.GetAllDistinctTags();
        var tagsOnSelectedGames = selectedGames
            .SelectMany(static game => game.Tags)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static tag => tag, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var contentPanel = new StackPanel
        {
            Spacing = 12,
        };

        contentPanel.Children.Add(new TextBlock
        {
            Text = ResourceHelper.GetFormattedResourceTemplate("BatchTags_SelectedCountTemplate", selectedGames.Count),
            TextWrapping = TextWrapping.Wrap,
        });

        var clearExistingCheckBox = new CheckBox
        {
            Content = ResourceHelper.GetString("BatchTags_ClearExistingFirst"),
            MinWidth = 0,
        };
        contentPanel.Children.Add(clearExistingCheckBox);

        contentPanel.Children.Add(new TextBlock
        {
            Text = ResourceHelper.GetString("BatchTags_AddSectionTitle"),
            FontWeight = FontWeights.SemiBold,
        });

        var addTagsTextBox = new TextBox
        {
            PlaceholderText = ResourceHelper.GetString("GameTags_AddTagsPlaceholder"),
            AcceptsReturn = false,
        };
        contentPanel.Children.Add(addTagsTextBox);

        var addTagCheckBoxes = new List<CheckBox>(allLibraryTags.Count);
        if (allLibraryTags.Count > 0)
        {
            var addCheckBoxPanel = new StackPanel { Spacing = 2 };
            foreach (var tag in allLibraryTags)
            {
                var checkBox = new CheckBox
                {
                    Content = tag,
                    Tag = tag,
                    MinWidth = 0,
                };
                addTagCheckBoxes.Add(checkBox);
                addCheckBoxPanel.Children.Add(checkBox);
            }

            contentPanel.Children.Add(new ScrollViewer
            {
                MaxHeight = 140,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = addCheckBoxPanel,
            });
        }

        contentPanel.Children.Add(new TextBlock
        {
            Text = ResourceHelper.GetString("BatchTags_RemoveSectionTitle"),
            FontWeight = FontWeights.SemiBold,
        });

        var removeTagCheckBoxes = new List<CheckBox>(tagsOnSelectedGames.Count);
        if (tagsOnSelectedGames.Count > 0)
        {
            var removeCheckBoxPanel = new StackPanel { Spacing = 2 };
            foreach (var tag in tagsOnSelectedGames)
            {
                var checkBox = new CheckBox
                {
                    Content = tag,
                    Tag = tag,
                    MinWidth = 0,
                };
                removeTagCheckBoxes.Add(checkBox);
                removeCheckBoxPanel.Children.Add(checkBox);
            }

            contentPanel.Children.Add(new ScrollViewer
            {
                MaxHeight = 140,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = removeCheckBoxPanel,
            });
        }
        else
        {
            contentPanel.Children.Add(new TextBlock
            {
                Text = ResourceHelper.GetString("BatchTags_NoTagsToRemove"),
                TextWrapping = TextWrapping.Wrap,
                Opacity = 0.75,
            });
        }

        clearExistingCheckBox.Checked += (_, _) =>
        {
            foreach (var checkBox in removeTagCheckBoxes)
            {
                checkBox.IsEnabled = false;
            }
        };
        clearExistingCheckBox.Unchecked += (_, _) =>
        {
            foreach (var checkBox in removeTagCheckBoxes)
            {
                checkBox.IsEnabled = true;
            }
        };

        var errorText = new TextBlock
        {
            Foreground = new SolidColorBrush(Colors.IndianRed),
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };
        contentPanel.Children.Add(errorText);

        var dialog = new EasyContentDialog(xamlRoot)
        {
            Title = ResourceHelper.GetString("BatchTags_Title"),
            PrimaryButtonText = ResourceHelper.GetString("General_Apply"),
            CloseButtonText = ResourceHelper.GetString("General_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            Content = new ScrollViewer
            {
                MaxHeight = 520,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = contentPanel,
            },
        };
        dialog.Resources["ContentDialogMinWidth"] = 460d;
        dialog.Resources["ContentDialogMaxWidth"] = 600d;

        int? appliedCount = null;
        var failedGames = new List<Game>();

        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                errorText.Visibility = Visibility.Collapsed;
                errorText.Text = string.Empty;

                var clearExisting = clearExistingCheckBox.IsChecked == true;
                var rawAddTags = new List<string>();
                foreach (var checkBox in addTagCheckBoxes)
                {
                    if (checkBox.IsChecked == true && checkBox.Tag is string tag)
                    {
                        rawAddTags.Add(tag);
                    }
                }

                IReadOnlyList<string> tagsToAdd;
                try
                {
                    var parsedInput = GameTagRules.ParseTagsInput(addTagsTextBox.Text);
                    rawAddTags.AddRange(parsedInput);
                    tagsToAdd = GameTagRules.NormalizeTags(rawAddTags);
                }
                catch (ArgumentException ex)
                {
                    errorText.Text = ex.Message;
                    errorText.Visibility = Visibility.Visible;
                    args.Cancel = true;
                    return;
                }

                var tagsToRemove = new List<string>();
                if (clearExisting == false)
                {
                    foreach (var checkBox in removeTagCheckBoxes)
                    {
                        if (checkBox.IsChecked == true && checkBox.Tag is string tag)
                        {
                            tagsToRemove.Add(tag);
                        }
                    }
                }

                var plannedUpdates = new List<(Game Game, IReadOnlyList<string> NewTags)>(selectedGames.Count);
                foreach (var game in selectedGames)
                {
                    try
                    {
                        IReadOnlyList<string> nextTags = clearExisting
                            ? Array.Empty<string>()
                            : game.Tags;

                        if (clearExisting == false && tagsToRemove.Count > 0)
                        {
                            nextTags = GameTagRules.RemoveTags(nextTags, tagsToRemove);
                        }

                        if (tagsToAdd.Count > 0)
                        {
                            nextTags = GameTagRules.AddTags(nextTags, tagsToAdd);
                        }

                        plannedUpdates.Add((game, nextTags));
                    }
                    catch (ArgumentException ex)
                    {
                        errorText.Text = $"{game.Title}: {ex.Message}";
                        errorText.Visibility = Visibility.Visible;
                        args.Cancel = true;
                        return;
                    }
                }

                var updatedCount = 0;
                failedGames.Clear();

                foreach (var (game, newTags) in plannedUpdates)
                {
                    var previousTagsJson = game.TagsJson;
                    var nextTagsJson = GameTagRules.SerializeJson(newTags);
                    if (string.Equals(previousTagsJson, nextTagsJson, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    game.SetTags(newTags);
                    if (await game.SaveToDatabaseAsync(bypassBatch: true) == false)
                    {
                        game.TagsJson = previousTagsJson;
                        failedGames.Add(game);
                        continue;
                    }

                    updatedCount++;
                }

                if (updatedCount > 0)
                {
                    GameManager.Instance.RefreshAfterTagChange();
                }

                appliedCount = updatedCount;
            }
            finally
            {
                deferral.Complete();
            }
        };

        await dialog.ShowAsync();

        if (failedGames.Count > 0)
        {
            var failureDialog = new EasyContentDialog(xamlRoot)
            {
                Title = ResourceHelper.GetString("General_Error"),
                CloseButtonText = ResourceHelper.GetString("General_Close"),
                DefaultButton = ContentDialogButton.Close,
                Content = ResourceHelper.GetFormattedResourceTemplate("BatchTags_SaveFailedTemplate", failedGames.Count),
            };
            await failureDialog.ShowAsync();
        }

        return appliedCount;
    }
}
