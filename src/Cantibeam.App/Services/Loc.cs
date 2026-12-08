using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Cantibeam.Core.Storage;

namespace Cantibeam.App.Services;

/// <summary>
/// Interface translations. Texts are written in English, in the XAML and in code (through <see cref="T"/>
/// and <see cref="F"/>); each language is a JSON file mapping the English text to its translation, so a
/// missing translation simply shows the English. Literal texts in the XAML are translated as each
/// control loads, which covers every window, menu, dialog and template without markup in the views.
/// </summary>
public static class Loc
{
    public sealed record Language(string Code, string Name)
    {
        public override string ToString() => Name;
    }

    /// <summary>The languages the interface is available in, in their own names.</summary>
    public static IReadOnlyList<Language> Languages { get; } =
    [
        new("en", "English"),
        new("nl", "Nederlands"),
        new("de", "Deutsch"),
        new("fr", "Français"),
        new("es", "Español"),
    ];

    private static Dictionary<string, string> _map = new(StringComparer.Ordinal);

    /// <summary>The active language code.</summary>
    public static string Current { get; private set; } = "en";

    /// <summary>Picks the language (a code from <see cref="Languages"/>, or null for the system's) and loads it.</summary>
    public static void Initialise(string? setting)
    {
        var code = string.IsNullOrWhiteSpace(setting) ? CultureInfo.CurrentUICulture.TwoLetterISOLanguageName : setting;
        Current = Languages.Any(l => l.Code == code) ? code : "en";
        _map = Load(Current);
        Control.LoadedEvent.AddClassHandler<Control>((control, _) => Translate(control), handledEventsToo: true);
    }

    /// <summary>Reads only the language from the settings file, before the rest of the program starts.</summary>
    public static string? ReadLanguageSetting() => ReadLanguageSetting(AppPaths.Resolve().SettingsFile);

    /// <summary>Reads only the language from the given settings file.</summary>
    public static string? ReadLanguageSetting(string file)
    {
        try
        {
            if (!File.Exists(file))
            {
                return null;
            }

            using var doc = JsonDocument.Parse(File.ReadAllBytes(file));
            return doc.RootElement.TryGetProperty("Language", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>The translation of an English text.</summary>
    public static string T(string english) => _map.TryGetValue(english, out var text) && text.Length > 0 ? text : english;

    /// <summary>Translates an English format string ({0}, {1}, ...) and fills it in.</summary>
    public static string F(string english, params object?[] args) => string.Format(CultureInfo.CurrentCulture, T(english), args);

    /// <summary>The translations of one language (English text to translation); empty for English.</summary>
    public static Dictionary<string, string> Load(string code)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream($"Cantibeam.App.Languages.{code}.json");
        return stream is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : JsonSerializer.Deserialize<Dictionary<string, string>>(stream) ?? new Dictionary<string, string>(StringComparer.Ordinal);
    }

    private static void Translate(Control control)
    {
        if (_map.Count == 0)
        {
            return;
        }

        switch (control)
        {
            // Text a ContentPresenter made from its content is translated through that content instead.
            case TextBlock text when text.Parent is not ContentPresenter && text.Inlines is not { Count: > 0 }:
                Replace(text, TextBlock.TextProperty);
                break;
            case TextBox box:
                Replace(box, TextBox.PlaceholderTextProperty);
                break;
            case Window window:
                Replace(window, Window.TitleProperty);
                break;
        }

        // Items generated for a list show the item itself (a song or theme name): those stay as they are.
        if (control is ContentControl content && content.Content is string && !ReferenceEquals(content.Content, content.DataContext))
        {
            Replace(content, ContentControl.ContentProperty);
        }

        if (control is HeaderedContentControl headered && headered.Header is string)
        {
            Replace(headered, HeaderedContentControl.HeaderProperty);
        }
        else if (control is HeaderedSelectingItemsControl menu && menu.Header is string)
        {
            Replace(menu, HeaderedSelectingItemsControl.HeaderProperty);
        }

        if (ToolTip.GetTip(control) is string)
        {
            Replace(control, ToolTip.TipProperty);
        }

        Replace(control, AutomationProperties.NameProperty);
    }

    private static void Replace(AvaloniaObject target, AvaloniaProperty property)
    {
        // Only literal texts: a bound value (a song title, a status message) is never overwritten.
        if (target.GetValue(property) is string { Length: > 0 } english
            && _map.TryGetValue(english, out var text) && text.Length > 0
            && BindingOperations.GetBindingExpressionBase(target, property) is null)
        {
            target.SetValue(property, text);
        }
    }
}
