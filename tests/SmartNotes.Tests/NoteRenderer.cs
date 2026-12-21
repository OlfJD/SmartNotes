using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SmartNotes.Core.Models;
using SmartNotes.Core.Services;
using SmartNotes.UI.Skins;
using SmartNotes.UI.Windows;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Point = System.Windows.Point;

namespace SmartNotes.Tests;

/// <summary>
/// Draws real note windows to PNG files, for checking a look without clicking through the app:
/// <c>dotnet run --project tests\SmartNotes.Tests -- --render &lt;folder&gt; [skins|features|menu|picker|settingspages|dialogs|...]</c>.
/// Uses the unit-test data folder, never your notes. The windows stay far off-screen and never take the focus, and menus and
/// popups are drawn without opening them, so it can run while someone works at the PC (except living and livingcost).
/// </summary>
public static class NoteRenderer
{
    public static int Run(string outDir, string set)
    {
        Directory.CreateDirectory(outDir);
        TestData.ResetUnitDataDir();
        // pack://application:,,,/ must mean the app's resources (fonts, themes), not this test program's. WPF fixes it on
        // first use (to the entry assembly), so it is set through its field.
        typeof(Application).GetField("_resourceAssembly", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .SetValue(null, typeof(SmartNotes.App).Assembly);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        foreach (var dict in new[] { "UI/Icons/LucideIcons.xaml", "UI/Icons/SkinIcons.xaml", "UI/Themes/DarkTheme.xaml", "UI/Themes/ThemedControls.xaml" })
        {
            app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/" + dict) });
        }
        LocalizationService.Instance.SetLanguage(Environment.GetEnvironmentVariable("SMARTNOTES_RENDER_LANG") ?? "en");

        var storage = new NoteStorageService();
        var settings = new SettingsService();
        settings.Settings.EnableSpellCheck = false; // no red squiggles in pictures

        if (set == "settings") return RenderSettingsPreviews(outDir, storage, settings);
        if (set == "settingspages") return RenderSettingsPages(outDir, storage, settings);
        if (set == "dialogs") return RenderDialogs(outDir);
        if (set == "readme") return RenderReadme(outDir, storage, settings);
        if (set == "livingcost") return LivingCost(storage, settings);
        if (set == "seatile")
        {
            // empty Deep Sea water (no creature, no bubbles), for drawing creature ideas onto
            var theme = NoteSkin.Get(NoteSkin.DeepSeaKey).Tint(NoteColorTheme.Get("Cyan"));
            var art = SkinArt.Build(NoteSkin.Get(NoteSkin.DeepSeaKey), 240, 240, theme, "B0A7", 2, 0, new NoteItem { SkinKey = NoteSkin.DeepSeaKey }, "", null, livingParts: true)!;
            var tileVisual = new DrawingVisual();
            using (var dc = tileVisual.RenderOpen()) dc.DrawDrawing(art);
            Save(ToBitmap(tileVisual, 240, 240, 2), Path.Combine(outDir, "sea-empty.png"));
            Console.WriteLine($"Rendered sea-empty.png to {outDir}");
            return 0;
        }

        var shots = set switch
        {
            "features" => FeatureShots(),
            "menu" => MenuShots(),
            "picker" => NoteSkin.All.Select((skin, i) =>
            {
                var note = Sample(skin.Key, new[] { "Amber", "Rose", "Cyan", "Emerald", "Gold", "Violet", "Mint", "Obsidian", "#C2410C", "Cyan" }[i], "Picker");
                return ("picker-" + skin.Key, note, (Func<StickyNoteWindow, BitmapSource?>?)ThemePicker);
            }).Append(("picker-mixing", Sample(NoteSkin.ClassicKey, "Violet", "Mixing"), PickerMixingAColor)).ToList(),
            "living" => LivingShots(settings),
            "creatures" => DeepSeaArt.CreatureKeys.Select((key, i) =>
            {
                var note = Sample(NoteSkin.DeepSeaKey, new[] { "Cyan", "Violet", "Amber" }[i], key, "A short note\nwith two lines");
                note.SetEmblem(NoteSkin.DeepSeaKey, key);
                note.Height = 340;
                return ("creature-" + key, note, (Func<StickyNoteWindow, BitmapSource?>?)null);
            }).ToList(),
            // every theme at the smallest note width: all header buttons (More and Close too) must stay visible
            "narrow" => NoteSkin.All.Select(skin =>
            {
                var note = Sample(skin.Key, "Cyan", "Narrow", "The smallest a note gets");
                note.Width = 280;
                note.Height = 200;
                return ("narrow-" + skin.Key, note, (Func<StickyNoteWindow, BitmapSource?>?)null);
            }).ToList(),
            _ => SkinShots(),
        };

        var tiles = new List<(string Label, BitmapSource Image)>();
        // SMARTNOTES_RENDER_PART=2/3: only every third picture from the second on, so several runs can share a set
        if (Environment.GetEnvironmentVariable("SMARTNOTES_RENDER_PART")?.Split('/') is { Length: 2 } part)
        {
            shots = shots.Where((_, i) => i % int.Parse(part[1]) == int.Parse(part[0]) - 1).ToList();
        }
        foreach (var (name, note, prepare) in shots)
        {
            storage.AddNote(note);
            var win = new StickyNoteWindow(note, storage, settings, _ => { }, _ => { }) { ShowActivated = false };
            ShowOffScreen(win);
            Pump(400);
            BitmapSource? image;
            try
            {
                image = prepare?.Invoke(win) ?? Render((FrameworkElement)win.Content);
            }
            finally
            {
                win.Close();
            }
            if (image == null) continue;
            Save(image, Path.Combine(outDir, name + ".png"));
            tiles.Add((name, image));
        }
        Save(Sheet(tiles), Path.Combine(outDir, "sheet-" + set + ".png"));
        Console.WriteLine($"Rendered {tiles.Count} picture(s) to {outDir}");
        return 0;
    }

    /// <summary>The Settings > Appearance live preview, once per skin.</summary>
    private static int RenderSettingsPreviews(string outDir, NoteStorageService storage, SettingsService settings)
    {
        var tiles = new List<(string Label, BitmapSource Image)>();
        var dialog = new SettingsDialog(settings, storage, () => { });
        ShowOffScreen(dialog);
        dialog.NavAppearance.IsChecked = true; // the page with the preview
        Pump(400);
        foreach (var skin in NoteSkin.All)
        {
            dialog.SelectDefaultTheme(skin.Key);
            Pump(300);
            var image = Render(dialog.PreviewNoteHost);
            Save(image, Path.Combine(outDir, "settings-" + skin.Key + ".png"));
            tiles.Add(("settings-" + skin.Key, image));
        }
        dialog.Close();
        Save(Sheet(tiles), Path.Combine(outDir, "sheet-settings.png"));
        Console.WriteLine($"Rendered {tiles.Count} picture(s) to {outDir}");
        return 0;
    }

    /// <summary>Toasts, the message box, the reminder dialog and the program picker, in the app's look and a few themes.</summary>
    private static int RenderDialogs(string outDir)
    {
        var tiles = new List<(string Label, BitmapSource Image)>();
        void Shot(string name, Window w, int wait = 500)
        {
            ShowOffScreen(w);
            Pump(wait);
            var image = Render((FrameworkElement)w.Content);
            w.Close();
            Save(image, Path.Combine(outDir, name + ".png"));
            tiles.Add((name, image));
        }
        Shot("toast-app", new ToastWindow("Keyboard shortcuts", "Another program already uses Win+Alt+N → Win+Alt+J, so SmartNotes switched to the key after the arrow.", "keyboard", null, ToastTone.Warning, null, null, TimeSpan.FromMinutes(1)));
        Shot("toast-reminder-deepsea", new ToastWindow("Reminder", "Call the bank", "bell", NoteSkin.Get(NoteSkin.DeepSeaKey), ToastTone.Info, () => { }, "Show Note", TimeSpan.FromMinutes(1)));
        Shot("toast-paper", new ToastWindow("SmartNotes", "\"Shopping\" is back from the trash.", "undo-2", NoteSkin.Get(NoteSkin.PaperKey), ToastTone.Info, null, null, TimeSpan.FromMinutes(1)));
        Shot("toast-terminal", new ToastWindow("SmartNotes", "Notes arranged.", "layers", NoteSkin.Get(NoteSkin.TerminalKey), ToastTone.Info, null, null, TimeSpan.FromMinutes(1)));

        Shot("language-prompt", new LanguagePromptDialog(new System.Globalization.CultureInfo("de-DE")));
        var plain = new ModernMessageBox();
        plain.TxtTitle.Text = "SmartNotes";
        plain.TxtHeading.Text = "Delete 3 notes for good?";
        plain.TxtMessage.Text = "This can't be undone.";
        plain.BtnPrimary.Content = "Delete";
        plain.BtnSecondary.Content = "Cancel";
        plain.BtnSecondary.Visibility = Visibility.Visible;
        Shot("messagebox-app", plain);

        var box = new ModernMessageBox();
        SmartNotes.UI.Controls.SkinMenus.ApplyToPanel(box, NoteSkin.Get(NoteSkin.InkWashiKey));
        box.TxtTitle.Text = "SmartNotes";
        box.TxtHeading.Text = "Could not move the note to the trash";
        box.TxtMessage.Text = "The note was kept. Try again in a moment.";
        box.BtnPrimary.Content = "Got it";
        Shot("messagebox-inkwashi", box);

        Shot("reminder-dialog-terminal", new ReminderDialog(null, DateTime.Now, NoteSkin.Get(NoteSkin.TerminalKey)));
        Shot("reminder-dialog-medieval", new ReminderDialog(new NoteReminder { At = DateTime.Today.AddDays(1).AddHours(9), Repeat = ReminderRepeat.Weekdays }, DateTime.Now, NoteSkin.Get(NoteSkin.MedievalKey)));
        // a made-up list (with Windows' own programs for the icons), so the picture shows no one's real PC
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var demo = new List<SmartNotes.Core.Native.OpenProgram>
        {
            new("Code.exe", "Visual Studio Code", null, true),
            new("notepad.exe", "Notepad", Path.Combine(win, "System32", "notepad.exe"), true),
            new("explorer.exe", "File Explorer", Path.Combine(win, "explorer.exe"), true),
            new("mspaint.exe", "Paint", Path.Combine(win, "System32", "mspaint.exe")),
            new("calc.exe", "Calculator", Path.Combine(win, "System32", "calc.exe")),
            new("Game.exe", "Your favourite game"),
            new("TaxSoftware.exe", "Tax software"),
        };
        Shot("program-picker-blueprint", new ProgramPickerDialog(NoteSkin.Get(NoteSkin.BlueprintKey), "Code.exe", demo), 1500);

        Save(Sheet(tiles), Path.Combine(outDir, "sheet-dialogs.png"));
        Console.WriteLine($"Rendered {tiles.Count} picture(s) to {outDir}");
        return 0;
    }

    /// <summary>The whole Settings window, once per page.</summary>
    private static int RenderSettingsPages(string outDir, NoteStorageService storage, SettingsService settings)
    {
        settings.Settings.SyncFolder = @"C:\Users\you\OneDrive";
        settings.Settings.LivingThemes = true;
        settings.Settings.DefaultSkinKey = NoteSkin.InkWashiKey;
        settings.Settings.DefaultColorKey = "Rose";
        var tiles = new List<(string Label, BitmapSource Image)>();
        var dialog = new SettingsDialog(settings, storage, () => { });
        ShowOffScreen(dialog);
        Pump(400);
        foreach (var (name, nav) in new[]
        {
            ("general", dialog.NavGeneral), ("appearance", dialog.NavAppearance), ("shortcuts", dialog.NavHotkeys),
            ("spelling", dialog.NavProofing), ("trash", dialog.NavTrash), ("memory", dialog.NavPerformance),
        })
        {
            nav.IsChecked = true; // the real navigation: highlight and page together
            Pump(300);
            var tilesOnPage = dialog.DefaultThemeTiles.Children.OfType<SmartNotes.UI.Controls.ThemeTile>().ToList();
            for (int wait = 0; name == "appearance" && wait < 20 && tilesOnPage.Any(t => t.Picture == null); wait++) Pump(100);
            if (tilesOnPage.Any(t => t.Picture == null)) Console.WriteLine("MISSING theme pictures: " + string.Join(", ", tilesOnPage.Where(t => t.Picture == null).Select(t => t.Key)));
            var image = Render((FrameworkElement)dialog.Content);
            Save(image, Path.Combine(outDir, "settings-page-" + name + ".png"));
            tiles.Add(("settings-page-" + name, image));
        }
        var preview = Render(dialog.PreviewNoteHost); // as it opens, nothing changed
        tiles.Add(("settings-preview-on-open (default: Ink & Washi, Rose)", preview));
        dialog.Close();
        Save(Sheet(tiles), Path.Combine(outDir, "sheet-settingspages.png"));
        Console.WriteLine($"Rendered {tiles.Count} picture(s) to {outDir}");
        return 0;
    }

    /// <summary>
    /// <c>--render &lt;folder&gt; livingcost</c>: what each living animation costs. A note of each theme is shown on a
    /// screen without the mouse, measured still and then animating (marked as hovered), in this process. Unlike the
    /// app-wide <c>--perf</c>, nothing has the focus, so no text caret blinks and Windows' foreground rules can't
    /// change the result between runs. Prints percent of one core.
    /// </summary>
    private static int LivingCost(NoteStorageService storage, SettingsService settings)
    {
        settings.Settings.LivingThemes = true;
        var cursor = System.Windows.Forms.Cursor.Position;
        var screen = System.Windows.Forms.Screen.AllScreens.FirstOrDefault(s => !s.Bounds.Contains(cursor)) ?? System.Windows.Forms.Screen.PrimaryScreen!;
        var me = System.Diagnostics.Process.GetCurrentProcess();
        double Measure(int seconds)
        {
            me.Refresh();
            var before = me.TotalProcessorTime;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Pump(seconds * 1000);
            me.Refresh();
            return (me.TotalProcessorTime - before).TotalMilliseconds / sw.Elapsed.TotalMilliseconds * 100;
        }

        Console.WriteLine("Living animations, one 340 x 360 note, percent of one core (still / animating):");
        foreach (var (skin, color, creature) in new[]
        {
            ("Classic", "Cyan", ""), ("Astral", "Violet", ""), ("EldenRing", "Gold", ""), ("Cyberpunk", "Rose", ""),
            ("DeepSea", "Cyan", "Jellyfish"), ("DeepSea", "Violet", "Anglerfish"), ("DeepSea", "Amber", "Nautilus"),
        })
        {
            var note = Sample(skin, color, skin, "Some text in the note\nand a second line");
            note.Height = 360;
            if (creature.Length > 0) note.SetEmblem(NoteSkin.DeepSeaKey, creature);
            storage.AddNote(note);
            var win = new StickyNoteWindow(note, storage, settings, _ => { }, _ => { }) { ShowActivated = false };
            win.Show();
            win.MoveToScreenPosition(screen.WorkingArea.Left + 120, screen.WorkingArea.Top + 120);
            Pump(3500); // the first paint, fonts and code loading settle first
            double still = Measure(6);
            typeof(StickyNoteWindow).GetField("_hovered", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(win, true);
            win.UpdateLiving();
            Pump(600);
            double moving = Measure(8);
            win.Close();
            Console.WriteLine($"  {(skin + " " + creature).Trim(),-22}{still,6:0.00} % / {moving,6:0.00} %");
        }
        return 0;
    }

    /// <summary>
    /// The README pictures: every theme with its own content (themes.png, the teal backdrop of the first README
    /// picture, rows of 3 - 4 - 3) and the Deep Sea creatures as a strip like constellations.png (sea-creatures.png).
    /// Copy both into docs/images.
    /// </summary>
    private static int RenderReadme(string outDir, NoteStorageService storage, SettingsService settings)
    {
        var shots = new List<BitmapSource>();
        foreach (var note in ReadmeNotes())
        {
            storage.AddNote(note);
            var win = new StickyNoteWindow(note, storage, settings, _ => { }, _ => { }) { ShowActivated = false };
            ShowOffScreen(win);
            Pump(400);
            try { shots.Add(Render((FrameworkElement)win.Content)); }
            finally { win.Close(); }
        }

        int[] rows = { 3, 4, 3 };
        const double gap = 30, pad = 44;
        double cellW = shots.Max(s => s.Width), cellH = shots.Max(s => s.Height);
        double width = pad * 2 + 4 * cellW + 3 * gap, height = pad * 2 + rows.Length * cellH + (rows.Length - 1) * gap;
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(0x24, 0x4A, 0x52), Color.FromRgb(0x0B, 0x17, 0x1E), new Point(0, 0), new Point(1, 1)),
                null, new Rect(0, 0, width, height));
            int i = 0;
            for (int r = 0; r < rows.Length; r++)
            {
                double x0 = (width - (rows[r] * cellW + (rows[r] - 1) * gap)) / 2, y = pad + r * (cellH + gap);
                for (int c = 0; c < rows[r]; c++, i++)
                {
                    var s = shots[i];
                    dc.DrawImage(s, new Rect(x0 + c * (cellW + gap) + (cellW - s.Width) / 2, y + (cellH - s.Height) / 2, s.Width, s.Height));
                }
            }
        }
        Save(ToBitmap(visual, width, height, 1.25), Path.Combine(outDir, "themes.png"));

        // the creatures: the theme's art alone, the name below in the creature's light
        var sea = NoteSkin.Get(NoteSkin.DeepSeaKey);
        string[] colors = { "Cyan", "Violet", "Amber" };
        const double tile = 240, labelH = 44, cpad = 28;
        double sw = cpad + DeepSeaArt.CreatureKeys.Count * (tile + cpad), sh = cpad + tile + labelH;
        var strip = new DrawingVisual();
        using (var dc = strip.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x0A, 0x13, 0x18)), null, new Rect(0, 0, sw, sh));
            for (int i = 0; i < DeepSeaArt.CreatureKeys.Count; i++)
            {
                string key = DeepSeaArt.CreatureKeys[i];
                var note = new NoteItem { SkinKey = NoteSkin.DeepSeaKey, ColorKey = colors[i] };
                note.SetEmblem(NoteSkin.DeepSeaKey, key);
                var theme = sea.Tint(NoteColorTheme.Get(colors[i]));
                double x = cpad + i * (tile + cpad);
                if (SkinArt.Build(sea, tile, tile, theme, "SEA" + i, 1.25, 0, note, "") is { } art)
                {
                    dc.PushTransform(new TranslateTransform(x, cpad));
                    dc.DrawDrawing(art);
                    dc.Pop();
                }
                var color = (Color)System.Windows.Media.ColorConverter.ConvertFromString(theme.AccentHex);
                var label = new FormattedText(key, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface(new System.Windows.Media.FontFamily("Segoe UI"),FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), 15, new SolidColorBrush(color), 1.25);
                dc.DrawText(label, new Point(x + (tile - label.Width) / 2, cpad + tile + 14));
            }
        }
        Save(ToBitmap(strip, sw, sh, 1.25), Path.Combine(outDir, "sea-creatures.png"));
        Console.WriteLine($"Rendered themes.png and sea-creatures.png to {outDir}");
        return 0;
    }

    private static BitmapSource ToBitmap(DrawingVisual visual, double width, double height, double scale)
    {
        var bmp = new RenderTargetBitmap((int)Math.Ceiling(width * scale), (int)Math.Ceiling(height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bmp.Render(visual);
        bmp.Freeze();
        return bmp;
    }

    /// <summary>One note per theme, each with something of its own (like the first README picture).</summary>
    private static List<NoteItem> ReadmeNotes()
    {
        NoteItem N(string skin, string color, string title, string text = "", NoteViewMode mode = NoteViewMode.Text)
        {
            var n = Sample(skin, color, title, text, mode);
            n.Height = 340; // 340 wide, like the first README picture
            n.ModifiedAt = DateTime.Now; // "Just now"
            return n;
        }

        var classic = N("Classic", "Cyan", "Weekly plan", mode: NoteViewMode.Checklist);
        classic.Checklist = Tasks(("Ship v2.7", true), ("Answer the issues", false), ("Groceries", false), ("Call the bank", false));
        var paper = N("Paper", "Amber", "Call Mom", "Sunday after lunch.\nAsk about the garden\nand the new kitten.");
        var cyber = N("Cyberpunk", "Gold", "Snippets", mode: NoteViewMode.CopyCompartments);
        cyber.CopyList = new() { new() { Text = "git pull --rebase" }, new() { Text = "dotnet run" }, new() { Text = "ssh dev@box" } };
        var medieval = N("Medieval", "Amber", "Quest log", "Find the old map in the attic.\nReturn the borrowed sword\nbefore the full moon.");
        var elden = N("EldenRing", "Amber", "Lands Between", mode: NoteViewMode.Checklist);
        elden.Checklist = Tasks(("Rest at the site of grace", true), ("Three smithing stones", false), ("Ride north", false));
        var astral = N("Astral", "Violet", "Night sky", "Clear skies after ten.\nOrion rises in the east.");
        astral.SetEmblem(NoteSkin.AstralKey, "Orion");
        var terminal = N("Terminal", "Emerald", "todo.txt", mode: NoteViewMode.Checklist);
        terminal.Checklist = Tasks(("back up the server", true), ("update drivers", false), ("reboot", false));
        var blueprint = N("Blueprint", "Cyan", "Shed plans", "Walls 2.4 x 1.8 m\nDoor on the east side\n12 boards, 2 hinges");
        var washi = N("InkWashi", "Rose", "Garden", "Plant the maple in spring.\nRake the gravel.\nTea with Aiko on Sunday.");
        var deep = N("DeepSea", "Cyan", "Dive log", "Saturday 9:00\nCheck the tanks\nNight dive at the reef");
        deep.SetEmblem(NoteSkin.DeepSeaKey, "Jellyfish");
        return new() { classic, paper, cyber, medieval, elden, astral, terminal, blueprint, washi, deep };
    }

    // ---------------------------------------------------------------- what to draw

    private static NoteItem Sample(string skin, string color, string title, string text = "", NoteViewMode mode = NoteViewMode.Text) => new()
    {
        Title = title,
        Content = text,
        SkinKey = skin,
        ColorKey = color,
        ViewMode = mode,
        Width = 340,
        Height = 300,
        X = 100,
        Y = 100,
        ModifiedAt = DateTime.Now.AddMinutes(-12),
    };

    private static List<TodoCheckItem> Tasks(params (string Text, bool Done)[] tasks) =>
        tasks.Select(t => new TodoCheckItem { Text = t.Text, IsDone = t.Done }).ToList();

    private static List<(string, NoteItem, Func<StickyNoteWindow, BitmapSource?>?)> SkinShots()
    {
        var list = new List<(string, NoteItem, Func<StickyNoteWindow, BitmapSource?>?)>();
        string[] colors = { "Amber", "Cyan", "Violet", "Emerald", "Rose", "Gold", "Mint", "Obsidian" };
        int i = 0;
        foreach (var skin in NoteSkin.All)
        {
            var note = Sample(skin.Key, colors[i++ % colors.Length], "Today's Priorities", mode: NoteViewMode.Checklist);
            note.Checklist = Tasks(("Reply to Sam", true), ("Book the dentist", false), ("Water the plants", false));
            list.Add(("skin-" + skin.Key, note, null));
        }
        return list;
    }

    private static List<(string, NoteItem, Func<StickyNoteWindow, BitmapSource?>?)> FeatureShots()
    {
        var reminder = Sample("Classic", "Amber", "Call the bank", "Ask about the transfer fee.\nAccount number is on the letter.");
        reminder.Reminder = new NoteReminder { At = DateTime.Now.AddMinutes(-1) };

        var daily = Sample("Classic", "Emerald", "Morning", mode: NoteViewMode.Checklist);
        daily.RepeatDaily = true;
        daily.Streak = 6;
        daily.DailyDay = NoteSchedule.DayOf(DateTime.Now, 4);
        daily.Checklist = Tasks(("Stretch", true), ("Water the plants", true), ("Vitamins", true));

        var linked = Sample("Cyberpunk", "Cyan", "Build keys", "F5  run\nF9  breakpoint\nF10 step over\nCtrl+K C  comment");
        linked.LinkedApp = "Code.exe";
        linked.LinkedAppName = "Visual Studio Code";
        linked.Reminder = new NoteReminder { At = DateTime.Today.AddDays(1).AddHours(9), Repeat = ReminderRepeat.Weekdays };

        var sketch = Sample("Classic", "Cyan", "Doodle", mode: NoteViewMode.Sketch);
        sketch.Sketch = SmartNotes.UI.Controls.SketchData.ToBase64(SketchTests.Doodle());
        var sketchInk = Sample("InkWashi", "Rose", "Garden plan", mode: NoteViewMode.Sketch);
        sketchInk.Sketch = sketch.Sketch;

        var paperReminder = Sample("Paper", "Rose", "Stand-up", "Notes for the team meeting");
        paperReminder.Reminder = new NoteReminder { At = DateTime.Now.AddMinutes(-1) };

        return new()
        {
            ("feature-reminder-ringing", reminder, w => { w.FireReminder(DateTime.Now); Pump(1200); return Render((FrameworkElement)w.Content); }),
            ("feature-reminder-paper", paperReminder, w => { w.FireReminder(DateTime.Now); Pump(1200); return Render((FrameworkElement)w.Content); }),
            ("feature-daily-streak", daily, null),
            ("feature-linked-and-badge", linked, null),
            ("feature-sketch", sketch, null),
            ("feature-sketch-inkwashi", sketchInk, null),
        };
    }

    private static List<(string, NoteItem, Func<StickyNoteWindow, BitmapSource?>?)> MenuShots()
    {
        var list = new List<(string, NoteItem, Func<StickyNoteWindow, BitmapSource?>?)>();
        foreach (var skin in new[] { "Classic", "Paper", "Terminal", "Blueprint", "InkWashi", "DeepSea" })
        {
            var note = Sample(skin, "Amber", "Menu", mode: NoteViewMode.Checklist);
            note.Checklist = Tasks(("one", false));
            list.Add(("menu-" + skin, note, w => RenderDetached((ContextMenu)Call(w, "BuildMoreMenu")!)));
        }
        return list;
    }

    /// <summary>Living themes caught mid-animation (the hover / focus state is simulated).</summary>
    private static List<(string, NoteItem, Func<StickyNoteWindow, BitmapSource?>?)> LivingShots(SettingsService settings)
    {
        settings.Settings.LivingThemes = true;
        BitmapSource? After(StickyNoteWindow w, string method, int ms)
        {
            // animations only advance while WPF renders the window: put it on screen, all but invisible
            w.Opacity = 0.01;
            w.MoveToScreenPosition(40, 40);
            Pump(150);
            Call(w, "Window_MouseEnter_Living");
            if (method.Length > 0) Call(w, method);
            Pump(ms);
            return Render((FrameworkElement)w.Content);
        }
        // Deep Sea: the same note twice, 1.6 s apart (bubbles higher up, the creature moved)
        BitmapSource? Twice(StickyNoteWindow w)
        {
            var first = After(w, "", 1200);
            Pump(1600);
            return first == null ? null : SideBySide(first, Render((FrameworkElement)w.Content));
        }
        NoteItem Sea(string creature, string color)
        {
            var n = Sample("DeepSea", color, creature, "Watch the bubbles.");
            n.SetEmblem(NoteSkin.DeepSeaKey, creature);
            n.Height = 340;
            return n;
        }
        var sealNote = Sample("Medieval", "Rose", "Last Will", "Sealed and locked.");
        sealNote.IsLocked = true;
        return new()
        {
            ("living-deepsea-jellyfish", Sea("Jellyfish", "Cyan"), Twice),
            ("living-deepsea-anglerfish", Sea("Anglerfish", "Violet"), Twice),
            ("living-deepsea-nautilus", Sea("Nautilus", "Amber"), Twice),
            ("living-medieval-seal", sealNote, w => After(w, "", 900)),
            ("living-astral-star", Sample("Astral", "Violet", "Night watch", "Look up."), w => After(w, "LaunchShootingStar", 260)),
            ("living-elden-rune", Sample("EldenRing", "Gold", "Grace", "The rune breathes."), w => After(w, "", 2000)),
            ("living-cyberpunk-glitch", Sample("Cyberpunk", "Rose", "Saved!", "glitch on save"), w => After(w, "GlitchIfLiving", 50)),
        };
    }

    private static object? Call(StickyNoteWindow w, string method, params object?[] args) =>
        typeof(StickyNoteWindow).GetMethod(method, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(w, args);

    /// <summary>Shows a window where no screen is, without a taskbar button and without taking the focus.</summary>
    private static void ShowOffScreen(Window w)
    {
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.ShowActivated = false;
        w.ShowInTaskbar = false;
        w.Left = w.Top = -30000;
        w.Show();
    }

    /// <summary>The theme picker as it looks when opened from this note.</summary>
    /// <summary>The picker after a click on the rainbow dot, on a note with one of the preset colours.</summary>
    private static BitmapSource? PickerMixingAColor(StickyNoteWindow win)
    {
        ThemePicker(win);
        win.ColorDotsGrid.Children.OfType<SmartNotes.UI.Controls.ColorDot>().Last()
            .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        return RenderDetached(win.ColorPopupRoot);
    }

    private static BitmapSource? ThemePicker(StickyNoteWindow win)
    {
        typeof(StickyNoteWindow).GetMethod("ColorPopup_Opened", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(win, new object?[] { null, EventArgs.Empty });
        // the theme pictures are painted one after the other in idle time
        var tiles = win.SkinButtonsGrid.Children.OfType<SmartNotes.UI.Controls.ThemeTile>().ToList();
        for (int wait = 0; wait < 30 && tiles.Any(t => t.Picture == null); wait++) Pump(100);
        if (tiles.Any(t => t.Picture == null)) Console.WriteLine("MISSING theme pictures: " + string.Join(", ", tiles.Where(t => t.Picture == null).Select(t => t.Key)));
        return RenderDetached(win.ColorPopupRoot);
    }

    /// <summary>Draws a popup's or menu's content that is in no window: laid out twice, as sizes set after the first layout count, too.</summary>
    private static BitmapSource RenderDetached(FrameworkElement element)
    {
        for (int i = 0; i < 2; i++)
        {
            element.InvalidateMeasure();
            element.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
            element.Arrange(new Rect(element.DesiredSize));
            element.UpdateLayout();
            Pump(150);
        }
        return Render(element);
    }

    // ---------------------------------------------------------------- drawing

    private static void Pump(int ms)
    {
        var until = DateTime.Now.AddMilliseconds(ms);
        while (DateTime.Now < until)
        {
            Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background, new Action(() => { }));
            Thread.Sleep(15);
        }
    }

    private const double Scale = 2.0;

    private static BitmapSource Render(FrameworkElement element)
    {
        element.UpdateLayout();
        // with its margin (room for a dialog's shadow), from where the element sits in its parent
        var margin = element.Margin;
        var offset = VisualTreeHelper.GetOffset(element);
        var area = new Rect(offset.X - margin.Left, offset.Y - margin.Top, element.ActualWidth + margin.Left + margin.Right, element.ActualHeight + margin.Top + margin.Bottom);
        int w = (int)Math.Ceiling(area.Width * Scale), h = (int)Math.Ceiling(area.Height * Scale);
        var bmp = new RenderTargetBitmap(Math.Max(1, w), Math.Max(1, h), 96 * Scale, 96 * Scale, PixelFormats.Pbgra32);
        // through a VisualBrush: rendering the element itself would include its offset inside its parent
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            // the element's own area exactly (an effect such as a drop shadow would otherwise widen and shift it)
            dc.DrawRectangle(new VisualBrush(element)
            {
                Stretch = Stretch.None,
                AlignmentX = AlignmentX.Left,
                AlignmentY = AlignmentY.Top,
                Viewbox = area,
                ViewboxUnits = BrushMappingMode.Absolute,
            }, null, new Rect(area.Size));
        }
        bmp.Render(visual);
        bmp.Freeze();
        return bmp;
    }

    private static BitmapSource SideBySide(BitmapSource a, BitmapSource b)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawImage(a, new Rect(0, 0, a.Width, a.Height));
            dc.DrawImage(b, new Rect(a.Width + 12, 0, b.Width, b.Height));
        }
        var bmp = new RenderTargetBitmap((int)((a.Width + b.Width + 12) * Scale), (int)(Math.Max(a.Height, b.Height) * Scale), 96 * Scale, 96 * Scale, PixelFormats.Pbgra32);
        bmp.Render(visual);
        bmp.Freeze();
        return bmp;
    }

    /// <summary>All pictures on one dark sheet with their names, three per row.</summary>
    private static BitmapSource Sheet(List<(string Label, BitmapSource Image)> tiles)
    {
        const int perRow = 3;
        const double pad = 24, labelH = 26;
        double cellW = tiles.Count == 0 ? 100 : tiles.Max(t => t.Image.Width), cellH = tiles.Count == 0 ? 100 : tiles.Max(t => t.Image.Height);
        int rows = Math.Max(1, (tiles.Count + perRow - 1) / perRow);
        double width = pad + Math.Min(perRow, Math.Max(1, tiles.Count)) * (cellW + pad), height = pad + rows * (cellH + labelH + pad);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x2B, 0x31, 0x3C)), null, new Rect(0, 0, width, height));
            var typeface = new Typeface("Segoe UI");
            for (int i = 0; i < tiles.Count; i++)
            {
                double x = pad + i % perRow * (cellW + pad), y = pad + i / perRow * (cellH + labelH + pad);
                var label = new FormattedText(tiles[i].Label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 14, Brushes.Gainsboro, 1.0);
                dc.DrawText(label, new Point(x, y));
                dc.DrawImage(tiles[i].Image, new Rect(x, y + labelH, tiles[i].Image.Width, tiles[i].Image.Height));
            }
        }
        var bmp = new RenderTargetBitmap((int)(width * 1.5), (int)(height * 1.5), 96 * 1.5, 96 * 1.5, PixelFormats.Pbgra32);
        bmp.Render(visual);
        bmp.Freeze();
        return bmp;
    }

    private static void Save(BitmapSource image, string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var file = File.Create(path);
        encoder.Save(file);
    }
}
