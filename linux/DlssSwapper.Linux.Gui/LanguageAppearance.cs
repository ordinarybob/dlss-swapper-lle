using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using DlssSwapper.Linux.Cli.Core;

namespace DlssSwapper.Linux.Gui;

internal static class LanguageAppearance
{
    private static Translations? _current;
    private static ResourceDictionary? _appliedDictionary;
    public static Translations? Current => _current;
    public static event Action? Changed;
    public static string Get(string key, string fallback) => _current?.Get(key, fallback) ?? fallback;
    public static string Format(string key, string fallback, params object?[] arguments) =>
        _current?.Format(key, fallback, arguments) ?? string.Format(fallback, arguments);

    public static void Apply(string language, IReadOnlyDictionary<string, string>? preview = null)
    {
        var translations = new Translations(language);
        if (preview is not null)
            foreach (var pair in preview)
                if (!string.IsNullOrWhiteSpace(pair.Value))
                    ((Dictionary<string, string>)translations.Values)[pair.Key] = pair.Value;
        var previous = _current;
        _current = translations;
        if (Application.Current is not { } app) return;
        if (_appliedDictionary is not null
            && previous is not null
            && previous.RightToLeft == translations.RightToLeft
            && previous.Values.Count == translations.Values.Count
            && HasIdenticalValues(previous.Values, translations.Values))
        {
            Changed?.Invoke();
            return;
        }

        var next = new ResourceDictionary();
        foreach (var pair in translations.Values) next[pair.Key] = pair.Value;
        next["LleFlowDirection"] = translations.RightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

        if (_appliedDictionary is not null)
        {
            var index = app.Resources.MergedDictionaries.IndexOf(_appliedDictionary);
            if (index >= 0) app.Resources.MergedDictionaries[index] = next;
            else app.Resources.MergedDictionaries.Add(next);
        }
        else
        {
            app.Resources.MergedDictionaries.Add(next);
        }

        _appliedDictionary = next;
        Changed?.Invoke();
    }

    private static bool HasIdenticalValues(IReadOnlyDictionary<string, string> left, IReadOnlyDictionary<string, string> right)
    {
        foreach (var pair in left)
        {
            if (!right.TryGetValue(pair.Key, out var value) || !string.Equals(pair.Value, value, StringComparison.Ordinal))
                return false;
        }

        return true;
    }
}
