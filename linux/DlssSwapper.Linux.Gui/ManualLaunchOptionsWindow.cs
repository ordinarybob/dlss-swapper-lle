using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using DlssSwapper.Linux.Cli.Core;

namespace DlssSwapper.Linux.Gui;

internal sealed class ManualLaunchOptionsWindow : Window
{
    internal ManualLaunchOptionsWindow(string name, ManualGameLaunch draft)
    {
        Title = $"Launch options — {name}";
        Width = 540; Height = 540; MinWidth = 440; MinHeight = 340;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var layout = new Grid { RowDefinitions = new("*,Auto"), Margin = new Thickness(20), RowSpacing = 12 };
        var fields = new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 16, 0) };
        var method = new ComboBox { Name = "LaunchMethod", ItemsSource = new[] { "Native Linux", "Wine" },
            SelectedIndex = draft.Kind == ManualLaunchKind.Wine ? 1 : 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        fields.Children.Add(new TextBlock { Text = LanguageAppearance.Get("Linux_LaunchMethod", "Launch method") }); fields.Children.Add(method);
        TextBox Field(string label, string id, string? value)
        {
            fields.Children.Add(new TextBlock { Text = label });
            var input = new TextBox { Name = id, Text = value ?? "" };
            fields.Children.Add(input); return input;
        }
        var runner = Field(LanguageAppearance.Get("Linux_LaunchWine", "Wine executable"), "WineRunner", draft.Runner);
        var browse = new Button { Content = LanguageAppearance.Get("Linux_ManualLaunchSetupWindow_113", "Browse for Wine…") };
        var error = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        browse.Click += async (_, _) =>
        {
            try
            {
                var files = await StorageProvider.OpenFilePickerAsync(new() { Title = LanguageAppearance.Get("Linux_ProviderWineLaunchDialog_159", "Choose Wine executable"), AllowMultiple = false });
                if (IsVisible && files.Count > 0) runner.Text = files[0].Path.LocalPath;
            }
            catch (Exception ex) { error.Text = ex.Message; }
        };
        fields.Children.Add(browse);
        var prefix = Field(LanguageAppearance.Get("Linux_LaunchPrefix", "Wine prefix (optional)"), "WinePrefix", draft.WinePrefix);
        void UpdateMethod() => runner.IsEnabled = prefix.IsEnabled = browse.IsEnabled = method.SelectedIndex == 1;
        method.SelectionChanged += (_, _) => UpdateMethod(); UpdateMethod();
        var working = Field(LanguageAppearance.Get("Linux_LaunchWorkingFolder", "Working folder (optional)"), "WorkingDirectory", draft.WorkingDirectory);
        var args = Field(LanguageAppearance.Get("Linux_LaunchArguments", "Arguments (one argument per line; do not add shell quoting)"), "LaunchArguments", string.Join("\n", draft.Arguments));
        args.AcceptsReturn = true; args.MinHeight = 80;
        fields.Children.Add(error);
        layout.Children.Add(new ScrollViewer { Content = fields, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        var done = new Button { Content = "Done", MinWidth = 88, Classes = { "primary" } }; var cancel = new Button { Content = "Cancel", MinWidth = 88 };
        done.Click += (_, _) => Close(draft with
        {
            Kind = method.SelectedIndex == 1 ? ManualLaunchKind.Wine : ManualLaunchKind.Native,
            Runner = runner.Text, WinePrefix = prefix.Text, WorkingDirectory = working.Text ?? "",
            Arguments = ParseArguments(args.Text)
        });
        cancel.Click += (_, _) => Close();
        actions.Children.Add(done); actions.Children.Add(cancel);
        Grid.SetRow(actions, 1); layout.Children.Add(actions); Content = layout;
    }

    private static string[] ParseArguments(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        var parts = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var end = parts.Length;
        while (end > 0 && parts[end - 1].Length == 0)
        {
            end--;
        }

        return end == parts.Length ? parts : parts[..end];
    }
}
