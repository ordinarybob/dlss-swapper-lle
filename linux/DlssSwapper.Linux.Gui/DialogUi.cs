using Avalonia.Controls;
using Avalonia.Media;

namespace DlssSwapper.Linux.Gui;

internal static class DialogUi
{
    internal static TextBlock Text(string? text, double size = 14) =>
        new() { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap };

    internal static string Plural(int count) => count == 1 ? string.Empty : "s";
}
