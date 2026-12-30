using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using DlssSwapper.Shared;

namespace DlssSwapper.Linux.Gui;

public sealed record BatchTagResult(
    IReadOnlyList<string> AddTags,
    IReadOnlyList<string> RemoveTags,
    bool ClearExisting);

public sealed class BatchTagWindow : Window
{
    private readonly List<(string Tag, CheckBox Box)> _addCheckBoxes = [];
    private readonly List<(string Tag, CheckBox Box)> _removeCheckBoxes = [];
    private readonly TextBox _addTagsTextBox;
    private readonly CheckBox _clearExistingCheckBox;
    private readonly StackPanel _removeTagsPanel;
    private readonly TextBlock _validationText;

    public BatchTagWindow(
        int selectedGameCount,
        IReadOnlyList<string> existingLibraryTags,
        IReadOnlyList<string> tagsOnSelectedGames)
    {
        ArgumentNullException.ThrowIfNull(existingLibraryTags);
        ArgumentNullException.ThrowIfNull(tagsOnSelectedGames);

        var normalizedLibraryTags = GameTagRules.NormalizeTagsLenient(existingLibraryTags);
        var normalizedSelectedTags = GameTagRules.NormalizeTagsLenient(tagsOnSelectedGames);

        Title = $"Batch edit tags — {selectedGameCount} game{DialogUi.Plural(selectedGameCount)}";
        Width = 540;
        Height = 560;
        MinWidth = 420;
        MinHeight = 380;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var layout = new Grid
        {
            RowDefinitions = new("Auto,*,Auto,Auto"),
            Margin = new Thickness(18),
            RowSpacing = 12,
        };

        var header = new StackPanel { Spacing = 4 };
        header.Children.Add(new TextBlock
        {
            Text = $"Edit tags on {selectedGameCount} selected game{DialogUi.Plural(selectedGameCount)}",
            FontSize = 18,
            FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap,
        });
        header.Children.Add(new TextBlock
        {
            Text = "Add or remove tags across all selected games. Game files are not modified.",
            TextWrapping = TextWrapping.Wrap,
            Classes = { "muted" },
            FontSize = 12,
        });
        layout.Children.Add(header);

        var contentStack = new StackPanel { Spacing = 12, Margin = new Thickness(0, 0, 16, 0) };

        var addSection = new StackPanel { Spacing = 6 };
        addSection.Children.Add(new TextBlock { Text = "Add tags", FontWeight = FontWeight.SemiBold });
        _addTagsTextBox = new TextBox
        {
            Name = "AddTagsTextBox",
            PlaceholderText = "Add tags (comma-separated)...",
        };
        AutomationProperties.SetName(_addTagsTextBox, "Add tags");
        addSection.Children.Add(_addTagsTextBox);

        var addPanel = new StackPanel
        {
            Name = "AddExistingTagsPanel",
            Spacing = 4,
            Margin = new Thickness(0, 0, 16, 0),
        };
        if (normalizedLibraryTags.Count == 0)
        {
            addPanel.Children.Add(new TextBlock
            {
                Text = "No existing library tags yet.",
                Classes = { "muted" },
                FontSize = 12,
            });
        }
        else
        {
            foreach (var tag in normalizedLibraryTags)
            {
                var box = new CheckBox
                {
                    Content = tag,
                    Tag = tag,
                };
                _addCheckBoxes.Add((tag, box));
                addPanel.Children.Add(box);
            }
        }

        addSection.Children.Add(new Border
        {
            Classes = { "card" },
            Padding = new Thickness(10),
            Child = new ScrollViewer
            {
                MaxHeight = 140,
                Content = addPanel,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            },
        });
        contentStack.Children.Add(addSection);

        var removeSection = new StackPanel { Spacing = 6 };
        removeSection.Children.Add(new TextBlock { Text = "Remove tags", FontWeight = FontWeight.SemiBold });
        _removeTagsPanel = new StackPanel
        {
            Name = "RemoveTagsPanel",
            Spacing = 4,
            Margin = new Thickness(0, 0, 16, 0),
        };
        if (normalizedSelectedTags.Count == 0)
        {
            _removeTagsPanel.Children.Add(new TextBlock
            {
                Text = "Selected games currently have no tags.",
                Classes = { "muted" },
                FontSize = 12,
            });
        }
        else
        {
            foreach (var tag in normalizedSelectedTags)
            {
                var box = new CheckBox
                {
                    Content = tag,
                    Tag = tag,
                };
                _removeCheckBoxes.Add((tag, box));
                _removeTagsPanel.Children.Add(box);
            }
        }

        removeSection.Children.Add(new Border
        {
            Classes = { "card" },
            Padding = new Thickness(10),
            Child = new ScrollViewer
            {
                MaxHeight = 120,
                Content = _removeTagsPanel,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            },
        });
        contentStack.Children.Add(removeSection);

        _clearExistingCheckBox = new CheckBox
        {
            Name = "ClearExistingCheckBox",
            Content = "Clear all existing tags first",
        };
        _clearExistingCheckBox.IsCheckedChanged += (_, _) =>
        {
            _removeTagsPanel.IsEnabled = _clearExistingCheckBox.IsChecked != true;
        };
        contentStack.Children.Add(_clearExistingCheckBox);

        var mainScroll = new ScrollViewer
        {
            Content = contentStack,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        Grid.SetRow(mainScroll, 1);
        layout.Children.Add(mainScroll);

        _validationText = new TextBlock
        {
            Name = "ValidationTextBlock",
            [!TextBlock.ForegroundProperty] = new DynamicResourceExtension("LleErrorTextBrush"),
            TextWrapping = TextWrapping.Wrap,
        };
        Grid.SetRow(_validationText, 2);
        layout.Children.Add(_validationText);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
        };
        var applyButton = new Button
        {
            Name = "ApplyBatchTagsButton",
            Content = LanguageAppearance.Get("General_Apply", "Apply"),
            MinWidth = 96,
            IsDefault = true,
        };
        applyButton.Classes.Add("primary");
        var cancelButton = new Button
        {
            Name = "CancelBatchTagsButton",
            Content = LanguageAppearance.Get("General_Cancel", "Cancel"),
            MinWidth = 96,
            IsCancel = true,
        };
        applyButton.Click += (_, _) => Apply();
        cancelButton.Click += (_, _) => Close(null);
        actions.Children.Add(applyButton);
        actions.Children.Add(cancelButton);
        Grid.SetRow(actions, 3);
        layout.Children.Add(actions);

        Content = layout;
    }

    private void Apply()
    {
        try
        {
            var clearExisting = _clearExistingCheckBox.IsChecked == true;
            var selectedAdd = new List<string>();
            foreach (var (tag, box) in _addCheckBoxes)
            {
                if (box.IsChecked == true)
                {
                    selectedAdd.Add(tag);
                }
            }

            var typedAdd = GameTagRules.ParseTagsInput(_addTagsTextBox.Text);
            var addTags = GameTagRules.NormalizeTags(selectedAdd.Concat(typedAdd));

            var removeTags = new List<string>();
            if (!clearExisting)
            {
                foreach (var (tag, box) in _removeCheckBoxes)
                {
                    if (box.IsChecked == true)
                    {
                        removeTags.Add(tag);
                    }
                }
            }

            if (addTags.Count == 0 && removeTags.Count == 0 && !clearExisting)
            {
                _validationText.Text = "Select at least one tag change to apply.";
                return;
            }

            _validationText.Text = string.Empty;
            Close(new BatchTagResult(addTags, removeTags, clearExisting));
        }
        catch (ArgumentException error)
        {
            _validationText.Text = error.Message;
        }
    }
}
