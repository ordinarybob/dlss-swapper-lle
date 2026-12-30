using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using DlssSwapper.Shared;

namespace DlssSwapper.Linux.Gui;

public sealed class GameTagsWindow : Window
{
    private readonly List<(string Tag, CheckBox Box)> _existingCheckBoxes = [];
    private readonly TextBox _newTagsTextBox;
    private readonly TextBlock _validationText;

    public GameTagsWindow(
        string gameName,
        IReadOnlyList<string> currentTags,
        IReadOnlyList<string> existingLibraryTags)
    {
        ArgumentNullException.ThrowIfNull(currentTags);
        ArgumentNullException.ThrowIfNull(existingLibraryTags);

        var normalizedCurrent = GameTagRules.NormalizeTagsLenient(currentTags);
        var currentSet = new HashSet<string>(normalizedCurrent, StringComparer.OrdinalIgnoreCase);
        var allExisting = GameTagRules.NormalizeTagsLenient(existingLibraryTags.Concat(normalizedCurrent));

        Title = $"Edit tags — {gameName}";
        Width = 480;
        Height = 460;
        MinWidth = 380;
        MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var layout = new Grid
        {
            RowDefinitions = new("Auto,*,Auto,Auto,Auto"),
            Margin = new Thickness(18),
            RowSpacing = 12,
        };

        var header = new StackPanel { Spacing = 4 };
        header.Children.Add(new TextBlock
        {
            Text = gameName,
            FontSize = 18,
            FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap,
        });
        header.Children.Add(new TextBlock
        {
            Text = "Select existing tags or enter new comma-separated tags for this game.",
            TextWrapping = TextWrapping.Wrap,
            Classes = { "muted" },
            FontSize = 12,
        });
        layout.Children.Add(header);

        var tagsPanel = new StackPanel
        {
            Name = "ExistingTagsPanel",
            Spacing = 4,
            Margin = new Thickness(0, 0, 16, 0),
        };
        if (allExisting.Count == 0)
        {
            tagsPanel.Children.Add(new TextBlock
            {
                Text = "No existing tags in your library yet. Add new tags below.",
                TextWrapping = TextWrapping.Wrap,
                Classes = { "muted" },
                FontSize = 12,
            });
        }
        else
        {
            foreach (var tag in allExisting)
            {
                var box = new CheckBox
                {
                    Content = tag,
                    Tag = tag,
                    IsChecked = currentSet.Contains(tag),
                };
                _existingCheckBoxes.Add((tag, box));
                tagsPanel.Children.Add(box);
            }
        }

        var listBorder = new Border
        {
            Classes = { "card" },
            Padding = new Thickness(10),
            Child = new ScrollViewer
            {
                Content = tagsPanel,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            },
        };
        Grid.SetRow(listBorder, 1);
        layout.Children.Add(listBorder);

        var addSection = new StackPanel { Spacing = 4 };
        addSection.Children.Add(new TextBlock
        {
            Text = "Add new tags",
            FontWeight = FontWeight.SemiBold,
        });
        _newTagsTextBox = new TextBox
        {
            Name = "NewTagsTextBox",
            PlaceholderText = "Add tags (comma-separated)...",
        };
        AutomationProperties.SetName(_newTagsTextBox, "Add tags");
        addSection.Children.Add(_newTagsTextBox);
        Grid.SetRow(addSection, 2);
        layout.Children.Add(addSection);

        _validationText = new TextBlock
        {
            Name = "ValidationTextBlock",
            [!TextBlock.ForegroundProperty] = new DynamicResourceExtension("LleErrorTextBrush"),
            TextWrapping = TextWrapping.Wrap,
        };
        Grid.SetRow(_validationText, 3);
        layout.Children.Add(_validationText);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
        };
        var saveButton = new Button
        {
            Name = "SaveTagsButton",
            Content = LanguageAppearance.Get("General_Save", "Save"),
            MinWidth = 96,
            IsDefault = true,
        };
        saveButton.Classes.Add("primary");
        var cancelButton = new Button
        {
            Name = "CancelTagsButton",
            Content = LanguageAppearance.Get("General_Cancel", "Cancel"),
            MinWidth = 96,
            IsCancel = true,
        };
        saveButton.Click += (_, _) => Save();
        cancelButton.Click += (_, _) => Close(null);
        actions.Children.Add(saveButton);
        actions.Children.Add(cancelButton);
        Grid.SetRow(actions, 4);
        layout.Children.Add(actions);

        Content = layout;
    }

    private void Save()
    {
        try
        {
            var selected = new List<string>();
            foreach (var (tag, box) in _existingCheckBoxes)
            {
                if (box.IsChecked == true)
                {
                    selected.Add(tag);
                }
            }

            var added = GameTagRules.ParseTagsInput(_newTagsTextBox.Text);
            var combined = GameTagRules.NormalizeTags(selected.Concat(added));
            _validationText.Text = string.Empty;
            Close(combined);
        }
        catch (ArgumentException error)
        {
            _validationText.Text = error.Message;
        }
    }
}
