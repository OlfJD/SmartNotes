using System.Text.Json;
using SmartNotes.Core.Models;
using SmartNotes.Core.Services;
using SmartNotes.UI.Skins;

namespace SmartNotes.Tests;

/// <summary>The skins: names in both languages, per-note emblems, and the rules their painters follow.</summary>
public static class ThemeTests
{
    [Test]
    public static void Skins_HaveUniqueKeys_AndNamesInBothLanguages()
    {
        var keys = NoteSkin.All.Select(s => s.Key).ToList();
        Assert.Equal(keys.Count, keys.Distinct(StringComparer.OrdinalIgnoreCase).Count(), "unique skin keys");
        foreach (var skin in NoteSkin.All)
        {
            foreach (var lang in new[] { "en", "de" })
            {
                LocalizationService.Instance.SetLanguage(lang);
                Assert.True(LocalizationService.T(skin.LocalizationKey) != skin.LocalizationKey, $"{skin.Key} has a {lang} name");
            }
        }
        LocalizationService.Instance.SetLanguage("en");
    }

    [Test]
    public static void Skins_ShapedBodiesStayInsideTheirContentInset()
    {
        foreach (var skin in NoteSkin.All.Where(s => s.CustomArt))
        {
            var v = skin.VisualInset;
            var c = skin.ContentInset;
            Assert.True(v.Left <= c.Left && v.Top <= c.Top && v.Right <= c.Right && v.Bottom <= c.Bottom,
                $"{skin.Key}: the content starts inside the visible body");
        }
    }

    [Test]
    public static void Emblems_TheOldConstellationField_IsStillRead()
    {
        // a note saved by 2.6: the constellation had its own field
        var old = JsonSerializer.Deserialize<NoteItem>("{\"Title\":\"Sky\",\"SkinKey\":\"Astral\",\"ConstellationKey\":\"Orion\"}")!;
        Assert.Equal("Orion", old.GetEmblem(NoteSkin.AstralKey), "carried over into the emblems");

        string saved = JsonSerializer.Serialize(old);
        Assert.False(saved.Contains("ConstellationKey"), "the old field is not written again");
        var back = JsonSerializer.Deserialize<NoteItem>(saved)!;
        Assert.Equal("Orion", back.GetEmblem(NoteSkin.AstralKey), "and survives a save");
    }

    [Test]
    public static void Emblems_ArePerSkin_AndEmptyMeansAutomatic()
    {
        var note = new NoteItem();
        note.SetEmblem(NoteSkin.DeepSeaKey, "Nautilus");
        note.SetEmblem(NoteSkin.AstralKey, "Lyra");
        Assert.Equal("Nautilus", note.GetEmblem(NoteSkin.DeepSeaKey), "Deep Sea creature");
        Assert.Equal("Lyra", note.GetEmblem(NoteSkin.AstralKey), "Astral constellation, kept separately");
        note.SetEmblem(NoteSkin.DeepSeaKey, "");
        Assert.Equal("", note.GetEmblem(NoteSkin.DeepSeaKey), "back to automatic");
        Assert.True(DeepSeaArt.CreatureKeys.Contains(DeepSeaArt.Resolve("", "7F3A")), "automatic picks one of the creatures");
        Assert.Equal(DeepSeaArt.Resolve("", "7F3A"), DeepSeaArt.Resolve(null, "7F3A"), "the same one every time for the same note");
        Assert.Equal("Anglerfish", DeepSeaArt.Resolve("anglerfish", "7F3A"), "a chosen creature wins");
    }

    [Test]
    public static void InkWashi_SealCarriesTheFirstLetterOfTheTitle()
    {
        Assert.Equal("T", InkWashiArt.SealLetter("today's priorities"), "first letter, upper case");
        Assert.Equal("Ö", InkWashiArt.SealLetter("  ölwechsel"), "after spaces, umlauts too");
        Assert.Equal("3", InkWashiArt.SealLetter("3 things"), "a digit counts");
        Assert.Equal("印", InkWashiArt.SealLetter(""), "no title: 印 (seal)");
        Assert.Equal("印", InkWashiArt.SealLetter("— …"), "no letter at all");
    }

    /// <summary>Runs on a thread WPF accepts, with its pack:// addresses registered.</summary>
    private static void OnUiThread(Action action)
    {
        Exception? failed = null;
        var thread = new Thread(() =>
        {
            try
            {
                _ = System.Windows.Application.ResourceAssembly; // registers pack://
                action();
            }
            catch (Exception ex) { failed = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failed != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failed).Throw();
    }

    /// <summary>The file a font really comes from; a missing one is silently replaced by the next name in its list.</summary>
    private static string LoadedFrom(System.Windows.Media.FontFamily family) =>
        (family.GetTypefaces().Select(t => t.TryGetGlyphTypeface(out var glyphs) ? glyphs.FontUri.ToString() : null).FirstOrDefault(uri => uri != null) ?? "nothing").ToLowerInvariant();

    [Test]
    public static void Fonts_OfNotesAndMenus_ComeFromTheApp_NotASubstitute()
    {
        OnUiThread(() =>
        {
            foreach (var skin in NoteSkin.All)
            {
                foreach (var font in skin.TitleFonts.Concat(skin.TextFonts))
                {
                    string from = LoadedFrom(font.Family);
                    Assert.True(from.Contains("assets/fonts/"), $"{skin.Key}: {font.FamilyName} comes from {from}");
                }
            }
            int bundled = 0;
            foreach (string file in new[] { "Grace", "Cyberpunk", "Medieval", "Astral", "Terminal", "Blueprint", "InkWashi", "DeepSea" })
            {
                var menu = (System.Windows.ResourceDictionary)System.Windows.Application.LoadComponent(new Uri($"/SmartNotes;component/UI/Themes/{file}Menu.xaml", UriKind.Relative));
                foreach (var key in menu.Keys.OfType<string>())
                {
                    if (menu[key] is not System.Windows.Media.FontFamily family || !family.Source.Contains('#')) continue;
                    string from = LoadedFrom(family);
                    Assert.True(from.Contains("assets/fonts/"), $"{file}Menu {key} comes from {from}");
                    bundled++;
                }
            }
            Assert.True(bundled >= 28, $"all bundled menu fonts looked at ({bundled})");
        });
    }

    [Test]
    public static void ThemePicker_HasANameAndAPictureForEveryChoice()
    {
        foreach (string key in SmartNotes.UI.Controls.ThemePickerParts.ColorKeys)
        {
            Assert.Equal(key, NoteColorTheme.Get(key).Key, "a real preset, not the fallback");
            Assert.True(LocalizationService.T("Theme_" + key) != "Theme_" + key, $"{key} has a name");
        }
        Assert.Equal(NoteColorTheme.Themes.Count, SmartNotes.UI.Controls.ThemePickerParts.ColorKeys.Count, "every preset is offered");

        OnUiThread(() =>
        {
            foreach (var skin in NoteSkin.All)
            {
                var picture = (System.Windows.Media.Imaging.BitmapSource)SkinThumbnail.Render(skin, "#1E90FF", null, null, 1);
                var pixels = new int[picture.PixelWidth * picture.PixelHeight];
                picture.CopyPixels(pixels, picture.PixelWidth * 4, 0);
                Assert.True(pixels.Distinct().Count() > 20, $"{skin.Key} is painted");
            }
        });
    }

    [Test]
    public static void ThemePicker_TakesOnlyCompleteHexColors()
    {
        Assert.True(SmartNotes.UI.Windows.StickyNoteWindow.TryParseHex(" #1e90FF", out var blue), "a complete colour");
        Assert.Equal("#FF1E90FF", blue.ToString(), "read right");
        Assert.True(SmartNotes.UI.Windows.StickyNoteWindow.TryParseHex("1E90FF", out _), "also without #");
        foreach (string typing in new[] { "", "#", "#1E9", "#1E90F", "#1E90FG", "#1E90FF0" })
        {
            Assert.False(SmartNotes.UI.Windows.StickyNoteWindow.TryParseHex(typing, out _), $"\"{typing}\" leaves the note alone");
        }
    }

    [Test]
    public static void ThemePicker_ColorsSurviveTheWayThroughHueAndBrightness()
    {
        foreach (string hex in new[] { "#FF5500", "#1E90FF", "#808080", "#000000", "#FFFFFF", "#C2410C", "#FF0004" })
        {
            Assert.True(SmartNotes.UI.Windows.StickyNoteWindow.TryParseHex(hex, out var color), hex);
            SmartNotes.UI.Windows.StickyNoteWindow.RgbToHsv(color, out double h, out double s, out double v);
            var back = SmartNotes.UI.Windows.StickyNoteWindow.HsvToRgb(h, s, v);
            Assert.True(Math.Abs(back.R - color.R) <= 1 && Math.Abs(back.G - color.G) <= 1 && Math.Abs(back.B - color.B) <= 1, $"{hex} came back as {back}");
        }
    }

    [Test]
    public static void Fonts_OfMenus_AreNeverMadeBoldArtificially()
    {
        OnUiThread(() =>
        {
            static System.Windows.ResourceDictionary Load(string file) =>
                (System.Windows.ResourceDictionary)System.Windows.Application.LoadComponent(new Uri($"/SmartNotes;component/UI/Themes/{file}.xaml", UriKind.Relative));
            var classic = Load("DarkTheme");
            foreach (string file in new[] { "Grace", "Cyberpunk", "Medieval", "Paper", "Astral", "Terminal", "Blueprint", "InkWashi", "DeepSea" })
            {
                var menu = Load(file + "Menu");
                foreach (var (font, weight) in new[]
                {
                    ("MenuHeaderFont", "MenuHeaderFontWeight"), ("MenuItemFont", "MenuItemFontWeight"), ("MenuItemFont", "MenuStrongFontWeight"),
                    ("MenuChoiceFont", "MenuItemFontWeight"), ("MenuChoiceFont", "MenuStrongFontWeight"), ("MenuLabelFont", "MenuItemFontWeight")
                })
                {
                    var face = new System.Windows.Media.Typeface((System.Windows.Media.FontFamily)(menu[font] ?? classic[font]), System.Windows.FontStyles.Normal,
                        (System.Windows.FontWeight)(menu[weight] ?? classic[weight]), System.Windows.FontStretches.Normal);
                    Assert.True(face.TryGetGlyphTypeface(out var glyphs), $"{file}Menu {font} loads");
                    Assert.Equal(System.Windows.Media.StyleSimulations.None, glyphs.StyleSimulations, $"{file}Menu {font} at {weight}");
                }
            }
        });
    }
}
