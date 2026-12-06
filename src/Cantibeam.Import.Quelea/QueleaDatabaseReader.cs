using Cantibeam.Core.Songs;
using Cantibeam.Core.Themes;
using Cantibeam.Import.Quelea.Hsqldb;
using Cantibeam.Import.Quelea.Java;

namespace Cantibeam.Import.Quelea;

public sealed record QueleaDatabaseContent(
    IReadOnlyList<(Song Song, string SourceId)> Songs,
    IReadOnlyList<Theme> Themes,
    IReadOnlyList<string> Warnings);

/// <summary>Maps Quelea's Hibernate tables (songs, theme, textShadow) to Cantibeam objects.</summary>
public static class QueleaDatabaseReader
{
    public static async Task<QueleaDatabaseContent> ReadAsync(string databaseBasePath, CancellationToken cancellationToken = default)
    {
        var db = await HsqlDatabase.LoadAsync(databaseBasePath, cancellationToken).ConfigureAwait(false);
        var warnings = new List<string>(db.Warnings);

        var shadows = new Dictionary<long, TextShadow>();
        if (db.Table("TEXTSHADOW") is { } shadowTable)
        {
            foreach (var row in shadowTable.Rows)
            {
                if (shadowTable.Get(row, "ID").AsLong() is not long id)
                {
                    continue;
                }

                shadows[id] = new TextShadow
                {
                    Color = ThemeColor.Parse(shadowTable.Get(row, "SHADOWCOLOR").AsString(), new TextShadow().Color),
                    OffsetX = shadowTable.Get(row, "OFFSETX").AsDouble() ?? 3,
                    OffsetY = shadowTable.Get(row, "OFFSETY").AsDouble() ?? 3,
                    Radius = shadowTable.Get(row, "RADIUS").AsDouble() ?? 2,
                    Enabled = shadowTable.Get(row, "use").AsBool() ?? true,
                };
            }
        }

        var themes = new Dictionary<long, Theme>();
        if (db.Table("THEME") is { } themeTable)
        {
            foreach (var row in themeTable.Rows)
            {
                if (themeTable.Get(row, "ID").AsLong() is not long id)
                {
                    continue;
                }

                themes[id] = MapTheme(themeTable, row, shadows);
            }
        }

        var songs = new List<(Song, string)>();
        var songTable = db.Table("SONGS");
        if (songTable is null)
        {
            warnings.Add("No songs table found in the Quelea database.");
        }
        else
        {
            foreach (var row in songTable.Rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var id = songTable.Get(row, "ID").AsLong();
                var title = Str(songTable, row, "TITLE");
                if (id is null || title.Length == 0)
                {
                    continue;
                }

                var song = new Song
                {
                    Title = title,
                    Author = Str(songTable, row, "AUTHOR"),
                    Lyrics = Str(songTable, row, "LYRICS").Replace("\r\n", "\n", StringComparison.Ordinal),
                    Ccli = Str(songTable, row, "CCLI"),
                    Copyright = Str(songTable, row, "COPYRIGHT"),
                    Year = Str(songTable, row, "YEAR"),
                    Publisher = Str(songTable, row, "PUBLISHER"),
                    Key = Str(songTable, row, "key"),
                    Capo = Str(songTable, row, "CAPO"),
                    Notes = Str(songTable, row, "INFO"),
                    Sequence = Str(songTable, row, "SONGSEQUENCE"),
                };

                if (songTable.Get(row, "THEME_ID").AsLong() is long themeId && themes.TryGetValue(themeId, out var theme))
                {
                    song.ThemeName = theme.Name;
                }

                var translations = songTable.Get(row, "TRANSLATIONS");
                if (!translations.IsNull)
                {
                    var bytes = translations.AsBytes()
                                ?? (translations.AsLong() is long lobId ? await db.ReadLobAsync(lobId, cancellationToken).ConfigureAwait(false) : null);
                    var map = bytes is null ? null : JavaSerializedMap.TryRead(bytes);
                    if (map is null)
                    {
                        warnings.Add($"Could not read translations of \"{title}\".");
                    }
                    else
                    {
                        foreach (var (language, lyrics) in map)
                        {
                            song.Translations[language] = lyrics;
                        }
                    }
                }

                songs.Add((song, id.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            }
        }

        // Theme names are not unique in Quelea; keep the first of each name.
        var distinctThemes = themes.Values.DistinctBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        return new QueleaDatabaseContent(songs, distinctThemes, warnings);
    }

    private static Theme MapTheme(HsqlTable t, HsqlValue[] row, Dictionary<long, TextShadow> shadows)
    {
        var image = Str(t, row, "BACKGROUNDIMAGE");
        var video = Str(t, row, "BACKGROUNDVID");
        var theme = new Theme
        {
            Name = Str(t, row, "NAME") is { Length: > 0 } n ? n : "Imported theme",
            FontFamily = Str(t, row, "FONTNAME") is { Length: > 0 } f ? f : Theme.Default.FontFamily,
            FontColor = ThemeColor.Parse(Str(t, row, "FONTCOLOUR"), ThemeColor.White),
            Bold = t.Get(row, "ISFONTBOLD").AsBool() ?? false,
            Italic = t.Get(row, "ISFONTITALIC").AsBool() ?? false,
            TranslateFontFamily = Str(t, row, "TRANSLATEFONTNAME") is { Length: > 0 } tf ? tf : Theme.Default.TranslateFontFamily,
            TranslateFontColor = ThemeColor.Parse(Str(t, row, "TRANSLATEFONTCOLOUR"), Theme.Default.TranslateFontColor),
            TranslateBold = t.Get(row, "ISTRANSLATEFONTBOLD").AsBool() ?? false,
            TranslateItalic = t.Get(row, "ISTRANSLATEFONTITALIC").AsBool() ?? true,
            BackgroundColor = ThemeColor.Parse(Str(t, row, "BACKGROUNDCOLOR"), ThemeColor.Black),
            StretchVideo = t.Get(row, "VIDEOSTRETCH").AsBool() ?? true,
            Position = (TextPosition)Math.Clamp((int)(t.Get(row, "TEXTPOSITION").AsLong() ?? -1), -1, 8),
            Alignment = (TextAlign)Math.Clamp((int)(t.Get(row, "TEXTALIGNMENT").AsLong() ?? 0), -1, 1),
        };

        if (video.Length > 0)
        {
            theme = theme with { BackgroundKind = BackgroundKind.Video, BackgroundPath = video };
        }
        else if (image.Length > 0)
        {
            theme = theme with { BackgroundKind = BackgroundKind.Image, BackgroundPath = image };
        }

        if (t.Get(row, "TEXTSHADOW_ID").AsLong() is long shadowId && shadows.TryGetValue(shadowId, out var shadow))
        {
            theme = theme with { Shadow = shadow };
        }

        return theme;
    }

    private static string Str(HsqlTable t, HsqlValue[] row, string column) => t.Get(row, column).AsString() ?? string.Empty;
}
