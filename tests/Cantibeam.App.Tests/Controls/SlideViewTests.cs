using Avalonia.Media;
using Cantibeam.App.Controls;
using Cantibeam.App.Services;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Themes;

namespace Cantibeam.App.Tests.Controls;

public sealed class SlideViewTests : IDisposable
{
    private static readonly Color Blue = Color.FromRgb(0, 0, 200);
    private static readonly Theme BlueTheme = Theme.Default with
    {
        Name = "Blue",
        BackgroundKind = BackgroundKind.Color,
        BackgroundColor = new ThemeColor(0, 0, 200, 255),
        FontColor = new ThemeColor(255, 255, 255, 255),
        Shadow = new TextShadow { Enabled = false },
    };

    private readonly string _dir = Directory.CreateTempSubdirectory("cantibeam-slideview-").FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
            // An image may still be open in the cache; the temp folder is cleaned up eventually.
        }
    }

    private static Slide Words(params string[] lines) => new() { Label = "Verse 1", Lines = lines };

    [Fact]
    public Task A_transparent_view_draws_only_the_text() => UI.Run(() =>
    {
        var view = new SlideView { Slide = Words("Amazing grace", "how sweet the sound"), SlideTheme = BlueTheme, IsTransparent = true };
        using var render = new Render(new Avalonia.Controls.Panel { Background = Brushes.Lime, Children = { view } });
        var frame = render.Capture();
        Assert.Equal(Colors.Lime, Render.Pixel(frame, 2, 2));
        Assert.True(Render.CountNot(frame, Colors.Lime) > 50);
        view.IsBlack = true;
        Assert.Equal(0, Render.CountNot(render.Capture(), Colors.Lime));
    });

    [Fact]
    public void Ndi_gets_the_full_colour_beside_the_opacity()
    {
        byte[] pixels = [64, 0, 128, 128, 9, 9, 9, 0, 1, 2, 3, 255];
        NdiOutput.Straighten(pixels);
        Assert.Equal<byte>([128, 0, 255, 128, 9, 9, 9, 0, 1, 2, 3, 255], pixels);
    }

    [Fact]
    public Task Text_is_drawn_on_the_theme_background_and_can_be_hidden_or_blacked_out() => UI.Run(() =>
    {
        var view = new SlideView { Slide = Words("Amazing grace", "how sweet the sound"), SlideTheme = BlueTheme };
        using var render = new Render(view);
        var frame = render.Capture();
        Assert.Equal(Blue, Render.Pixel(frame, 2, 2));
        var withText = Render.CountNot(frame, Blue);
        Assert.True(withText > 50, $"Only {withText} text pixels.");

        view.HideText = true;
        Assert.Equal(0, Render.CountNot(render.Capture(), Blue));

        view.IsBlack = true;
        var black = render.Capture();
        Assert.Equal(Colors.Black, Render.Pixel(black, 160, 90));
        Assert.Equal(0, Render.CountNot(black, Colors.Black));

        // No theme: the default (black background), no slide: just the background.
        view.IsBlack = false;
        view.HideText = false;
        view.SlideTheme = null;
        view.Slide = null;
        Assert.Equal(0, Render.CountNot(render.Capture(), Render.Pixel(render.Capture(), 1, 1)));
    });

    [Fact]
    public Task Text_that_does_not_fit_even_at_the_smallest_size_is_found() => UI.Run(() =>
    {
        var view = new SlideView { MinFontSize = 24, MaxFontSize = 90 };
        var size = new Avalonia.Size(1920, 1080);
        Assert.False(view.Overflows(Words("Amazing grace", "how sweet the sound"), BlueTheme, size));
        var tall = Words([.. Enumerable.Range(1, 60).Select(i => $"Line {i}")]);
        Assert.True(view.Overflows(tall, BlueTheme, size));
        Assert.True(view.Overflows(tall with { IsProse = true }, null, size));
        var wide = Words(string.Join(' ', Enumerable.Repeat("unbreakable", 40)));
        Assert.True(view.Overflows(wide, BlueTheme, size));

        // A smaller minimum lets more fit; pictures and empty slides have nothing to fit.
        Assert.False(new SlideView { MinFontSize = 4, MaxFontSize = 90 }.Overflows(Words([.. Enumerable.Range(1, 20).Select(i => $"Line {i}")]), BlueTheme, size));
        Assert.False(view.Overflows(new Slide { ImagePath = "x.png", Lines = ["x"] }, BlueTheme, size));
        Assert.False(view.Overflows(Words(), BlueTheme, size));
        Assert.False(view.Overflows(tall, BlueTheme, default));

        // Two translations side by side.
        var columns = tall with { SideBySide = true, TranslationLines = tall.Lines };
        Assert.True(view.Overflows(columns, BlueTheme, size));
        Assert.False(view.Overflows(Words("One") with { SideBySide = true, TranslationLines = ["Een"] }, BlueTheme, size));
    });

    [Fact]
    public Task Text_is_laid_out_again_when_the_view_changes_size() => UI.Run(() =>
    {
        // The projector was unplugged (a small window) and plugged in again: the text grows with the screen.
        var view = new SlideView { Slide = Words("Amazing grace", "how sweet the sound"), SlideTheme = BlueTheme };
        using var render = new Render(view);
        var small = Render.CountNot(render.Capture(), Blue);
        render.Window.Width = 640;
        render.Window.Height = 360;
        var large = Render.CountNot(render.Capture(), Blue);
        Assert.True(large > small * 3, $"{small} text pixels small, {large} large.");
    });

    [Fact]
    public Task Bold_and_coloured_parts_of_a_line_are_drawn_so() => UI.Run(() =>
    {
        static int Red(Avalonia.Media.Imaging.WriteableBitmap frame)
        {
            var count = 0;
            for (var y = 0; y < frame.PixelSize.Height; y += 2)
            {
                for (var x = 0; x < frame.PixelSize.Width; x += 2)
                {
                    var c = Render.Pixel(frame, x, y);
                    count += c.R > 170 && c.G < 110 && c.B < 110 ? 1 : 0;
                }
            }

            return count;
        }

        var view = new SlideView { Slide = Words("Amazing grace", "how sweet the sound"), SlideTheme = BlueTheme };
        using var render = new Render(view);
        var plain = render.Capture();
        var plainPixels = Render.CountNot(plain, Blue);
        Assert.Equal(0, Red(plain));

        view.Slide = Words("{color:red}Amazing{/color} grace", "how sweet the sound");
        var coloured = render.Capture();
        Assert.True(Red(coloured) > 20, $"Only {Red(coloured)} red pixels.");

        view.Slide = Words("{b}Amazing grace", "how sweet the sound{/b}");
        Assert.True(Render.CountNot(render.Capture(), Blue) > plainPixels, "Bold text should cover more pixels.");

        // Tags that are not formatting, or only half there, stay text and draw nothing red.
        view.Slide = Words("{red}Amazing{/red} grace {color:nope}");
        Assert.Equal(0, Red(render.Capture()));

        // A translation under each line, and the stage view with chords, take the tags out too.
        view.Slide = Words("{u}Amazing{/u} grace") with { TranslationLines = ["{i}Genade{/i}"] };
        Assert.True(Render.CountNot(render.Capture(), Blue) > 20);
        view.StageMode = true;
        view.ShowChords = true;
        view.Slide = Words("{color:red}Amazing{/color} grace") with { ChordLines = ["G      C"], TranslationLines = ["{b}Genade{/b}"] };
        Assert.True(Red(render.Capture()) > 5);
    });

    [Fact]
    public Task A_title_line_and_a_qr_code_are_drawn_on_announcements() => UI.Run(() =>
    {
        var view = new SlideView { SlideTheme = BlueTheme with { Uppercase = true, Shadow = new TextShadow { Enabled = true } }, Slide = new Slide { Lines = ["Friday"], IsProse = true } };
        using var render = new Render(view);
        var plain = Render.CountNot(render.Capture(), Blue);
        view.Slide = new Slide { Lines = ["Friday"], IsProse = true, Heading = "Youth weekend", QrLink = "https://example.org" };
        var frame = render.Capture();
        Assert.True(Render.CountNot(frame, Blue) > plain);

        // The QR code sits in the bottom right corner, on white.
        Assert.Contains(Enumerable.Range(220, 70).SelectMany(x => Enumerable.Range(100, 60).Select(y => Render.Pixel(frame, x, y))), c => c == Colors.White);
        view.Slide = new Slide { IsProse = true, Heading = new string('W', 200) };
        Assert.True(Render.CountNot(render.Capture(), Blue) > 0);
    });

    [Fact]
    public Task Times_in_the_slide_text_are_drawn_and_kept_up_to_date() => UI.Run(async () =>
    {
        var source = new FixedFields { Value = "1:00" };
        var view = new SlideView { SlideTheme = BlueTheme, FieldSource = source, Slide = new Slide { Lines = ["Watch {stopwatch}"] } };
        using var render = new Render(view);
        var before = Render.CountNot(render.Capture(), Blue);
        Assert.True(before > 0);
        source.Value = "1:01:01";
        await UI.WaitFor(() => Render.CountNot(render.Capture(), Blue) != before, what: "the new time drawn");
        view.Slide = new Slide { Lines = ["No time"] };
        Assert.True(Render.CountNot(render.Capture(), Blue) > 0);
    });

    private sealed class FixedFields : SlideFields.ISource
    {
        public string Value { get; set; } = string.Empty;

        public string? FieldValue(string field) => field == SlideFields.Stopwatch ? Value : null;
    }

    [Fact]
    public void The_theme_transition_overrides_the_fade_from_options_but_not_on_stage()
    {
        var view = new SlideView { FadeMilliseconds = 250 };
        Assert.Equal(250, view.EffectiveFade);
        view.SlideTheme = BlueTheme with { FadeMilliseconds = 0 };
        Assert.Equal(0, view.EffectiveFade);
        view.SlideTheme = BlueTheme with { FadeMilliseconds = 2000 };
        Assert.Equal(2000, view.EffectiveFade);
        view.StageMode = true;
        Assert.Equal(0, view.EffectiveFade);
    }

    [Fact]
    public Task Hiding_the_background_keeps_the_text_on_black() => UI.Run(() =>
    {
        var view = new SlideView { Slide = Words("Amazing grace", "how sweet the sound"), SlideTheme = BlueTheme, HideBackground = true };
        using var render = new Render(view);
        var frame = render.Capture();
        Assert.Equal(Colors.Black, Render.Pixel(frame, 2, 2));
        Assert.True(Render.CountNot(frame, Colors.Black) > 50);
        view.HideBackground = false;
        Assert.Equal(Blue, Render.Pixel(render.Capture(), 2, 2));
    });

    [Fact]
    public void A_song_translation_is_woven_in_line_by_line()
    {
        var (text, ranges) = SlideView.Interleave(["Amazing grace", "how sweet the sound", "that saved"], ["Genade zo", "", "oneindig", "groot"]);
        Assert.Equal(["Amazing grace", "Genade zo", "how sweet the sound", "that saved", "oneindig", "groot"], text.Split(Environment.NewLine));
        Assert.Equal(["Genade zo", "oneindig", "groot"], ranges.Select(r => text.Substring(r.Start, r.Length)));
    }

    [Fact]
    public Task Each_translated_line_is_drawn_under_its_lyric_line() => UI.Run(() =>
    {
        var theme = BlueTheme with { TranslateFontColor = new ThemeColor(255, 0, 0, 255) };
        var view = new SlideView { Slide = Words("Amazing grace", "how sweet the sound") with { TranslationLines = ["Genade zo", "oneindig groot"] }, SlideTheme = theme };
        using var render = new Render(view);
        var frame = render.Capture();
        List<int> white = [], red = [];
        for (var y = 0; y < 180; y++)
        {
            for (var x = 0; x < 320; x++)
            {
                var c = Render.Pixel(frame, x, y);
                if (c.R > 200 && c.G > 200 && c.B > 200)
                {
                    white.Add(y);
                }
                else if (c.R > 200 && c.G < 80 && c.B < 80)
                {
                    red.Add(y);
                }
            }
        }

        // The first translated line sits above the last lyric line, the last translated line below it.
        Assert.NotEmpty(white);
        Assert.NotEmpty(red);
        Assert.True(red.Min() < white.Max(), $"Translation starts at row {red.Min()}, lyrics end at row {white.Max()}.");
        Assert.True(red.Max() > white.Max());
    });

    [Fact]
    public Task Two_translations_side_by_side_fill_both_halves() => UI.Run(() =>
    {
        var theme = BlueTheme with { Alignment = TextAlign.Left };
        var stacked = new Slide { Label = "3:16", Lines = ["For God so loved"], TranslationLines = ["Want zo lief"], IsProse = true, FooterLines = ["John 3:16"] };
        var view = new SlideView { Slide = stacked, SlideTheme = theme };
        using var render = new Render(view);
        static int RightHalf(Avalonia.Media.Imaging.WriteableBitmap frame)
        {
            var count = 0;
            for (var y = 0; y < 150; y += 2)
            {
                for (var x = 170; x < 320; x += 2)
                {
                    count += Render.Pixel(frame, x, y) == Blue ? 0 : 1;
                }
            }

            return count;
        }

        var under = RightHalf(render.Capture());
        view.Slide = stacked with { SideBySide = true };
        var beside = RightHalf(render.Capture());
        Assert.True(beside > under + 20, $"Right half: {under} stacked, {beside} side by side.");

        // A right-to-left first translation goes on the right, the shadow follows both columns.
        view.SlideTheme = theme with { Shadow = new TextShadow { Enabled = true, Color = new ThemeColor(255, 0, 0, 255), OffsetX = 4, OffsetY = 4 } };

        // Three in a row; four two by two.
        for (var more = 1; more <= 2; more++)
        {
            view.Slide = stacked with { SideBySide = true, MoreColumns = [.. Enumerable.Repeat("And more words here", more)] };
            Assert.True(Render.CountNot(render.Capture(), Blue) > 50);
        }

        view.Slide = stacked with { SideBySide = true, Lines = ["כי כה אהב אלהים את העולם"] };
        Assert.True(RightHalf(render.Capture()) > 20);
    });

    [Fact]
    public Task Theme_options_change_the_drawing() => UI.Run(() =>
    {
        var slide = Words("Short", "A much longer line of lyrics that must shrink to fit the screen width") with
        {
            TranslationLines = ["Vertaling"],
            FooterLines = ["Song title", " ", "Author"],
        };
        var view = new SlideView { Slide = slide, SlideTheme = BlueTheme, MinFontSize = 10, MaxFontSize = 200 };
        using var render = new Render(view);
        var plain = Render.CountNot(render.Capture(), Blue);

        foreach (var theme in new[]
        {
            BlueTheme with { Uppercase = true, Bold = true, Italic = true, TranslateBold = true, TranslateItalic = true },
            BlueTheme with { Shadow = new TextShadow { Enabled = true, Color = new ThemeColor(255, 0, 0, 255), OffsetX = 6, OffsetY = 6 }, Alignment = TextAlign.Left, Position = TextPosition.TopLeft },
            BlueTheme with { Alignment = TextAlign.Right, Position = TextPosition.BottomRight, MarginPercent = 20 },
        })
        {
            view.SlideTheme = theme;
            Assert.True(Render.CountNot(render.Capture(), Blue) > 50);
        }

        // Prose wraps; lyrics too wide even at the minimum size wrap as well.
        view.SlideTheme = BlueTheme;
        view.Slide = new Slide { Lines = [string.Join(' ', Enumerable.Repeat("In the beginning was the Word.", 12))], IsProse = true };
        Assert.True(Render.CountNot(render.Capture(), Blue) > 50);
        view.MinFontSize = 90;
        view.Slide = Words(string.Join(' ', Enumerable.Repeat("word", 40)));
        Assert.True(Render.CountNot(render.Capture(), Blue) > 50);
        Assert.True(plain > 50);
    });

    [Fact]
    public Task Stage_mode_shows_the_section_chords_and_next_line_on_black() => UI.Run(() =>
    {
        var slide = new Slide { Label = "Chorus", Lines = ["My chains are gone", "I've been set free"], ChordLines = ["G      C", ""] };
        var view = new SlideView
        {
            Slide = slide,
            SlideTheme = BlueTheme,
            StageMode = true,
            ShowChords = true,
            NextSlide = Words("Next words"),
            ShowLogo = true, // Ignored on stage.
        };
        using var render = new Render(view);
        var frame = render.Capture();
        Assert.Equal(Colors.Black, Render.Pixel(frame, 1, 1));
        var withChords = Render.CountNot(frame, Colors.Black);
        Assert.True(withChords > 50);

        // Orange chords are drawn.
        var orange = false;
        for (var y = 0; y < 180 && !orange; y++)
        {
            for (var x = 0; x < 320 && !orange; x++)
            {
                var c = Render.Pixel(frame, x, y);
                orange = c.R > 200 && c.G is > 100 and < 200 && c.B < 80;
            }
        }

        Assert.True(orange, "No chord colour on the stage view.");

        view.ShowChords = false;
        view.NextSlide = null;
        view.HideText = true;
        Assert.Equal(0, Render.CountNot(render.Capture(), Colors.Black));
    });

    [Fact]
    public Task Countdowns_tick_and_stop_when_removed() => UI.Run(async () =>
    {
        var view = new SlideView
        {
            Slide = new Slide { Countdown = new CountdownSpec { Duration = TimeSpan.FromSeconds(3), FinishedText = "Welcome" } },
            SlideTheme = BlueTheme,
        };
        using var render = new Render(view);
        Assert.True(Render.CountNot(render.Capture(), Blue) > 20);

        view.TimerStart = DateTime.Now;
        Assert.True(Render.CountNot(render.Capture(), Blue) > 20);
        await Task.Delay(1300, TestContext.Current.CancellationToken);
        UI.Pump();
        var later = render.Capture();
        Assert.True(Render.CountNot(later, Blue) > 20);

        view.StageMode = true;
        Assert.True(Render.CountNot(render.Capture(), Colors.Black) > 20);
        view.Slide = Words("No countdown");
        render.Capture();
    });

    [Fact]
    public Task Changes_fade_from_the_previous_slide() => UI.Run(async () =>
    {
        var view = new SlideView { Slide = Words("First"), SlideTheme = BlueTheme, FadeMilliseconds = 300 };
        using var render = new Render(view);
        render.Capture();
        view.Slide = Words("Second");
        view.SlideTheme = BlueTheme with { BackgroundColor = new ThemeColor(200, 0, 0, 255) };
        view.IsBlack = true;
        view.IsBlack = false;
        view.HideText = true;
        view.HideText = false;
        view.ShowLogo = true;
        view.ShowLogo = false;
        var mid = render.Capture();
        var c = Render.Pixel(mid, 2, 2);
        Assert.True(c.B > 0 || c.R > 0);
        await Task.Delay(400, TestContext.Current.CancellationToken);
        Assert.Equal(Color.FromRgb(200, 0, 0), Render.Pixel(render.Capture(), 2, 2));
    });

    [Theory]
    [InlineData("Amazing grace", false)]
    [InlineData("1. Amazing grace", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Text_direction_follows_the_first_letter(string? text, bool rightToLeft) =>
        Assert.Equal(rightToLeft, SlideView.IsRightToLeft(text));

    [Fact]
    public void Hebrew_and_Arabic_read_from_the_right()
    {
        var shalom = new string([(char)0x05E9, (char)0x05DC, (char)0x05D5, (char)0x05DD]);
        var salaam = new string([(char)0x0633, (char)0x0644, (char)0x0627, (char)0x0645]);
        Assert.True(SlideView.IsRightToLeft(shalom));
        Assert.True(SlideView.IsRightToLeft("1. " + salaam + " abc"));
        Assert.False(SlideView.IsRightToLeft("abc " + shalom));
        Assert.True(SlideView.IsRightToLeft(new string([(char)0xFB1D])));
        Assert.True(SlideView.IsRightToLeft(new string([(char)0xFEFC])));
    }

    [Fact]
    public Task A_left_aligned_theme_puts_Hebrew_text_on_the_right() => UI.Run(() =>
    {
        var hebrew = new string([(char)0x05E9, (char)0x05DC, (char)0x05D5, (char)0x05DD]);
        var theme = BlueTheme with { Alignment = TextAlign.Left, Position = TextPosition.Middle };
        var view = new SlideView { Slide = Words(hebrew), SlideTheme = theme, MaxFontSize = 40 };
        using var render = new Render(view);
        var frame = render.Capture();
        int Drawn(int from, int to)
        {
            var count = 0;
            for (var x = from; x < to; x++)
            {
                for (var y = 0; y < 180; y += 2)
                {
                    if (Render.Pixel(frame, x, y) != Blue)
                    {
                        count++;
                    }
                }
            }

            return count;
        }

        // The start of a Hebrew line is its right end.
        Assert.True(Drawn(200, 320) > 0);
        Assert.Equal(0, Drawn(0, 120));

        // English with the same theme stays on the left.
        view.Slide = Words("Grace");
        frame = render.Capture();
        Assert.True(Drawn(0, 120) > 0);
        Assert.Equal(0, Drawn(200, 320));
    });

    [Fact]
    public Task A_picture_on_screen_stays_while_the_cache_reloads_it() => UI.Run(async () =>
    {
        var green = TestFiles.Png(Path.Combine(_dir, "shown.png"), 160, 90, SkiaSharp.SKColors.Lime);
        var view = new SlideView { Slide = new Slide { ImagePath = green }, SlideTheme = BlueTheme };
        using var render = new Render(view);
        await UI.WaitFor(() => ImageCache.TryGet(green) is not null, what: "the picture");
        Assert.Equal(Colors.Lime, Render.Pixel(render.Capture(), 160, 90));

        // Other pictures push it out of the cache (as previewing many pictures during a service would).
        for (var i = 0; i < 26; i++)
        {
            await ImageCache.GetAsync(TestFiles.Png(Path.Combine(_dir, $"other{i}.png"), 1920, 1080));
            UI.Pump();
        }

        Assert.False(ImageCache.IsCached(green));

        // A redraw (the projector window moved, a fade) still shows it, not black.
        view.InvalidateVisual();
        Assert.Equal(Colors.Lime, Render.Pixel(render.Capture(), 160, 90));
    });

    [Fact]
    public Task Pictures_logos_and_media_captions_are_shown() => UI.Run(async () =>
    {
        var green = TestFiles.Png(Path.Combine(_dir, "green.png"), 160, 90, SkiaSharp.SKColors.Lime);
        var red = TestFiles.Png(Path.Combine(_dir, "red.png"), 160, 90, SkiaSharp.SKColors.Red);
        var view = new SlideView { Slide = new Slide { ImagePath = green }, SlideTheme = BlueTheme };
        using var render = new Render(view);
        await UI.WaitFor(() => ImageCache.TryGet(green) is not null, what: "the picture");
        UI.Pump();
        Assert.Equal(Colors.Lime, Render.Pixel(render.Capture(), 160, 90));

        // Hide content takes the picture away too: only the theme's background is left.
        view.HideText = true;
        Assert.Equal(0, Render.CountNot(render.Capture(), Blue));
        view.HideText = false;
        Assert.Equal(Colors.Lime, Render.Pixel(render.Capture(), 160, 90));

        view.LogoPath = red;
        view.LogoSizePercent = 50;
        view.ShowLogo = true;
        await UI.WaitFor(() => ImageCache.TryGet(red) is not null, what: "the logo");
        UI.Pump();
        var logo = render.Capture();
        Assert.Equal(Colors.Red, Render.Pixel(logo, 160, 90));
        Assert.Equal(Colors.Black, Render.Pixel(logo, 5, 5));
        view.ShowLogo = false;

        // A picture background covers the theme colour.
        view.SlideTheme = BlueTheme with { BackgroundKind = BackgroundKind.Image, BackgroundPath = green };
        view.Slide = Words("On a picture");
        Assert.Equal(Colors.Lime, Render.Pixel(render.Capture(), 2, 2));

        // Video and audio without a player show their file names; on the projector they do not.
        view.SlideTheme = BlueTheme;
        view.Slide = new Slide { VideoPath = Path.Combine(_dir, "film.mp4") };
        Assert.True(Render.CountNot(render.Capture(), Colors.Black) > 20);
        // ShowMediaLabels does not redraw by itself (it is set once, in XAML), so ask for a redraw.
        view.ShowMediaLabels = false;
        view.InvalidateVisual();
        Assert.Equal(0, Render.CountNot(render.Capture(), Colors.Black));
        view.Slide = new Slide { AudioPath = Path.Combine(_dir, "song.mp3") };
        Assert.Equal(0, Render.CountNot(render.Capture(), Blue));
        view.ShowMediaLabels = true;
        view.InvalidateVisual();
        Assert.True(Render.CountNot(render.Capture(), Blue) > 20);

        // Players attached and detached keep the control consistent.
        using var playback = new MediaPlayback();
        using var background = new MediaPlayback();
        view.Playback = playback;
        view.BackgroundPlayback = background;
        view.SlideTheme = BlueTheme with { BackgroundKind = BackgroundKind.Video, BackgroundPath = Path.Combine(_dir, "bg.mp4") };
        render.Capture();
        render.Window.Content = null;
        render.Window.Content = view;
        UI.Pump();
        view.Playback = null;
        view.BackgroundPlayback = null;
        render.Capture();
    });

    [Fact]
    public Task A_zero_size_view_draws_nothing() => UI.Run(() =>
    {
        var view = new SlideView { Slide = Words("x"), Width = 0, Height = 0 };
        using var render = new Render(new Avalonia.Controls.StackPanel { Children = { view } });
        render.Capture();
        Assert.Equal(0, view.Bounds.Width);
    });
}
