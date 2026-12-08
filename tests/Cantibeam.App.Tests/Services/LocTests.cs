using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Cantibeam.App.Services;

namespace Cantibeam.App.Tests.Services;

/// <summary>Changes the process-wide interface language, so it runs alone, and always ends in English again.</summary>
[Collection(nameof(SerialTests))]
public sealed class LocTests : IDisposable
{
    private static readonly string[] Translated = ["nl", "de", "fr", "es"];

    private readonly string _dir = Directory.CreateTempSubdirectory("cantibeam-loc-").FullName;

    public void Dispose()
    {
        Loc.Initialise("en");
        Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void Every_language_has_its_translations()
    {
        Assert.Equal(["en", "nl", "de", "fr", "es"], Loc.Languages.Select(l => l.Code));
        Assert.Equal("Nederlands", Loc.Languages[1].ToString());
        Assert.Empty(Loc.Load("en"));
        Assert.Empty(Loc.Load("xx"));
        foreach (var code in Translated)
        {
            Assert.True(Loc.Load(code).Count > 100, code);
        }
    }

    [Fact]
    public Task Texts_are_translated_and_formatted() => UI.Run(() =>
    {
        Loc.Initialise("nl");
        Assert.Equal("nl", Loc.Current);
        Assert.Equal("Annuleren", Loc.T("Cancel"));
        Assert.Equal("Not in any language file", Loc.T("Not in any language file"));
        Assert.Equal("3 + 4", Loc.F("{0} + {1}", 3, 4));

        Loc.Initialise("xx");
        Assert.Equal("en", Loc.Current);
        Assert.Equal("Cancel", Loc.T("Cancel"));
    });

    [Fact]
    public Task Without_a_choice_the_system_language_is_used() => UI.Run(() =>
    {
        var before = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo("de-DE");
            Loc.Initialise(null);
            Assert.Equal("de", Loc.Current);
            CultureInfo.CurrentUICulture = new CultureInfo("ja-JP");
            Loc.Initialise("  ");
            Assert.Equal("en", Loc.Current);
        }
        finally
        {
            CultureInfo.CurrentUICulture = before;
        }
    });

    [Fact]
    public void The_language_is_read_from_the_settings_file_alone()
    {
        var file = Path.Combine(_dir, "settings.json");
        Assert.Null(Loc.ReadLanguageSetting(file));
        File.WriteAllText(file, """{"Language":"fr","Other":1}""");
        Assert.Equal("fr", Loc.ReadLanguageSetting(file));
        File.WriteAllText(file, """{"Language":null}""");
        Assert.Null(Loc.ReadLanguageSetting(file));
        File.WriteAllText(file, """{"Other":1}""");
        Assert.Null(Loc.ReadLanguageSetting(file));
        File.WriteAllText(file, "{ damaged");
        Assert.Null(Loc.ReadLanguageSetting(file));
        Assert.Null(Loc.ReadLanguageSetting(_dir)); // A folder: cannot be read as a file.
    }

    [Fact]
    public Task Literal_texts_in_controls_are_translated_as_they_load_and_bound_values_are_not() => UI.Run(() =>
    {
        Loc.Initialise("nl");
        var bound = new TextBlock { DataContext = new { Name = "Cancel" } };
        bound.Bind(TextBlock.TextProperty, new Binding("Name"));
        var inlines = new TextBlock();
        inlines.Inlines!.Add(new Avalonia.Controls.Documents.Run("Cancel"));
        var button = new Button { Content = "Save" };
        ToolTip.SetTip(button, "Delete");
        AutomationProperties.SetName(button, "Close");
        var tab = new TabItem { Header = "Songs", Content = new TextBlock { Text = "Bible" } };
        var menu = new MenuItem { Header = "_File" };
        var list = new ListBox { ItemsSource = new List<string> { "Cancel" } };
        var window = new Window
        {
            Title = "Options",
            Content = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = "Cancel" },
                    new TextBox { PlaceholderText = "Search songs" },
                    bound,
                    inlines,
                    button,
                    new TabControl { ItemsSource = new[] { tab } },
                    new Menu { ItemsSource = new[] { menu } },
                    list,
                    new TextBlock { Text = "Not translated anywhere" },
                },
            },
        };
        window.Show();
        UI.Pump();

        var panel = (StackPanel)window.Content!;
        Assert.Equal("Opties", window.Title);
        Assert.Equal("Annuleren", ((TextBlock)panel.Children[0]).Text);
        Assert.Equal("Liederen zoeken", ((TextBox)panel.Children[1]).PlaceholderText);
        Assert.Equal("Cancel", bound.Text);
        Assert.Equal("Opslaan", button.Content);
        Assert.Equal("Verwijderen", ToolTip.GetTip(button));
        Assert.Equal("Sluiten", AutomationProperties.GetName(button));
        Assert.Equal("Liederen", tab.Header);
        Assert.Equal("_Bestand", menu.Header);
        Assert.Equal("Not translated anywhere", ((TextBlock)panel.Children[8]).Text);

        // A list showing its items (song or theme names) leaves them as they are.
        var item = list.ContainerFromIndex(0) as ListBoxItem;
        Assert.Equal("Cancel", item?.Content);
        window.Close();
    });

    [Fact]
    public Task In_English_nothing_is_replaced() => UI.Run(() =>
    {
        Loc.Initialise("en");
        var window = new Window { Title = "Options", Content = new TextBlock { Text = "Cancel" } };
        window.Show();
        UI.Pump();
        Assert.Equal("Options", window.Title);
        window.Close();
    });
}
