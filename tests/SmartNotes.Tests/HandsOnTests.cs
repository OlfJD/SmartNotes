using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using SmartNotes.Core.Models;
using SmartNotes.Core.Native;
using SmartNotes.Core.Services;
using static SmartNotes.Tests.AppDriver;

namespace SmartNotes.Tests;

/// <summary>What UI Automation can't show: real clicks and drags with the mouse. Every press first makes sure that the
/// window under the pointer belongs to the test copy, so nothing else on the screen is ever clicked.</summary>
public static class HandsOnTests
{
    private static NoteItem Note(string title, double x = 300, double y = 200, NotePinMode pin = NotePinMode.AlwaysOnTop) =>
        new() { Title = title, X = x, Y = y, Width = 340, Height = 320, PinMode = pin };

    [Test(E2E = true)]
    public static void ThemePicker_EveryChoiceShowsAtOnce_AndItStaysOpen()
    {
        using var mouse = new Mouse();
        using var app = Start(nameof(ThemePicker_EveryChoiceShowsAtOnce_AndItStaysOpen), new[] { Note("Pick") });
        var note = app.WaitForNoteWindows(1)[0];
        NoteItem Saved() => app.ReadNotes().Single();
        AutomationElement? Choice(string name) => app.TopWindows()
            .Select(w => w.FindFirst(TreeScope.Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.RadioButton),
                new PropertyCondition(AutomationElement.NameProperty, name))))
            .FirstOrDefault(e => e != null);
        void Pick(string key)
        {
            AutomationElement? choice = null;
            Assert.Eventually(() => (choice = Choice(LocalizationService.T(key))) != null, $"'{LocalizationService.T(key)}' in the open picker");
            Thread.Sleep(250); // the popup fades in, and sections move when the theme changes
            mouse.Click(app, choice!);
        }

        mouse.Click(app, Find(note, "BtnColorPicker"));
        Pick("Skin_Blueprint");
        Assert.Eventually(() => Saved().SkinKey == NoteSkin.BlueprintKey, "the theme is on the note");
        Pick("Theme_Rose");
        Assert.Eventually(() => Saved().ColorKey == "Rose", "the colour is on the note, without an Apply button");
        app.Photograph(note, "picker-1");

        Pick("ColorPopup_CustomColor");
        AutomationElement? hex = null;
        Assert.Eventually(() => (hex = app.WindowContaining("TxtCustomHex") is { } w ? TryFind(w, "TxtCustomHex") : null) is { Current.IsOffscreen: false },
            "the colour field unfolds");
        Assert.Equal("Rose", Saved().ColorKey, "opening it changes nothing yet");
        SetText(hex!, "#1E90FF");
        Assert.Eventually(() => Saved().ColorKey == "#1E90FF", "a typed colour counts as soon as it is complete");
        app.Photograph(note, "picker-2");

        // the field is above the hue bar, which is beside the hex box
        var box = hex!.Current.BoundingRectangle;
        mouse.Drag(app, new(box.Left - 200, box.Top - 80), new(box.Left - 60, box.Top - 40));
        Assert.Eventually(() => Saved().ColorKey is { Length: 7 } key && key != "#1E90FF", "dragging in the field mixes a colour");
        string mixed = Saved().ColorKey;
        Assert.Eventually(() => string.Equals(GetText(hex), Saved().ColorKey, StringComparison.OrdinalIgnoreCase), "the code follows the drag");
        app.Photograph(note, "picker-3");
        Assert.True(Choice(LocalizationService.T("Skin_Blueprint")) != null, "the picker is still open to compare");

        mouse.Click(app, Find(note, "TxtTitle"));
        Assert.Eventually(() => Choice(LocalizationService.T("Skin_Blueprint")) == null, "a click outside closes it");
        Thread.Sleep(600);
        Assert.Equal(mixed, Saved().ColorKey, "and keeps the colour");
    }

    [Test(E2E = true)]
    public static void HiddenNotes_StayHidden()
    {
        using var mouse = new Mouse();
        using var app = Start(nameof(HiddenNotes_StayHidden), new[] { Note("Focused", pin: NotePinMode.DesktopStuck), Note("Other", x: 700, pin: NotePinMode.DesktopStuck) },
            new() { ["EnableGlobalHotkeys"] = true });
        // asked from Windows: a window shown behind WPF's back still counts as hidden for UI Automation
        var handles = app.WaitForNoteWindows(2).Select(Handle).ToList();
        var focused = app.NoteWithTitle("Focused");
        PressWinAlt('A'); // over the open windows, so it can be clicked
        Thread.Sleep(500);
        mouse.Click(app, Find(focused, "TxtContent"));
        Assert.Eventually(() => GetForegroundWindow() == Handle(focused), "precondition: the clicked note has the focus");

        PressWinAlt('S');
        app.WaitForNoteWindows(0);
        var other = OpenCoverWindow(); // takes the focus from the note that had it
        try
        {
            PumpUi(700);
            Assert.Equal(0, handles.Count(IsWindowVisible), "note windows shown after another window took the focus");
        }
        finally { other.Close(); }

        // saving Settings applies them to every note, the hidden ones too: that used to show them all
        app.OpenTrayMenu();
        app.InvokeMenuItem("Settings & Preferences...");
        AutomationElement? settings = null;
        Assert.Eventually(() => (settings = app.WindowContaining("BtnSave")) != null, "Settings open");
        Invoke(Find(settings!, "BtnSave"));
        Assert.Eventually(() => app.WindowContaining("BtnSave") == null, "Settings close");
        Thread.Sleep(700);
        Assert.Equal(0, handles.Count(IsWindowVisible), "note windows shown after Settings were saved");
        PressWinAlt('S');
        app.WaitForNoteWindows(2);
    }

    [Test(E2E = true)]
    public static void Dragging_SnapsToTheEdgesOfTheScreenTheNoteIsOn()
    {
        using var mouse = new Mouse();
        foreach (var area in ScreenPlacement.WorkAreas()) // one screen is enough, but only a second one shows what used to be wrong
        {
            string screen = $"screen at {area.left},{area.top}";
            using var app = Start(nameof(Dragging_SnapsToTheEdgesOfTheScreenTheNoteIsOn), new[] { Note("Drag") });
            var note = app.WaitForNoteWindows(1)[0];
            IntPtr hwnd = Handle(note);
            MoveWindow(hwnd, area.left + 400, area.top + 300);
            Thread.Sleep(400);
            GetWindowRect(hwnd, out var start);

            // the free part of the header, between the pin and the note modes
            var pin = Find(note, "BtnPinMode").Current.BoundingRectangle;
            var modes = Find(note, "BtnTextMode").Current.BoundingRectangle;
            var grip = new System.Windows.Point((pin.Right + modes.Left) / 2, pin.Top + pin.Height / 2);

            mouse.Drag(app, grip, new(grip.X + (area.left + 14 - start.Left), grip.Y + 60));
            GetWindowRect(hwnd, out var now);
            Assert.Equal(area.left, now.Left, $"{screen}: 14 px from the left edge, the note sits on it");
            Assert.Equal(start.Top + 60, now.Top, $"{screen}: and goes exactly where it was dragged otherwise");

            var from = new System.Windows.Point(grip.X + now.Left - start.Left, grip.Y + now.Top - start.Top);
            mouse.Drag(app, from, new(from.X + (area.right - 14 - now.Right), from.Y + (area.bottom - 12 - now.Bottom)));
            GetWindowRect(hwnd, out var corner);
            Assert.Equal(area.right, corner.Right, $"{screen}: snapped to the right edge");
            Assert.Equal(area.bottom, corner.Bottom, $"{screen}: and to the taskbar or bottom edge");
        }
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);

    // ---------------------------------------------------------------- mouse

    /// <summary>The real mouse. Puts the pointer back where it was at the end.</summary>
    private sealed class Mouse : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
        [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT p);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll")] private static extern void mouse_event(uint flags, int dx, int dy, uint data, IntPtr extra);
        [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);

        private readonly POINT _before;
        private readonly IntPtr _dpiBefore = SetThreadDpiAwarenessContext((IntPtr)(-4)); // per monitor: real pixels on every screen

        public Mouse() => GetCursorPos(out _before);

        public void Dispose()
        {
            SetCursorPos(_before.X, _before.Y);
            if (_dpiBefore != IntPtr.Zero) SetThreadDpiAwarenessContext(_dpiBefore);
        }

        public void Click(AppDriver app, AutomationElement element)
        {
            var r = element.Current.BoundingRectangle;
            Press(app, new(r.Left + r.Width / 2, r.Top + r.Height / 2));
            Thread.Sleep(60);
            Release();
        }

        public void Drag(AppDriver app, System.Windows.Point from, System.Windows.Point to)
        {
            Press(app, from);
            try
            {
                Thread.Sleep(150); // a hand takes longer, too: Windows measures the drag from where the pointer is when it starts it
                const int steps = 25;
                for (int i = 1; i <= steps; i++)
                {
                    SetCursorPos((int)Math.Round(from.X + (to.X - from.X) * i / steps), (int)Math.Round(from.Y + (to.Y - from.Y) * i / steps));
                    Thread.Sleep(15);
                }
                Thread.Sleep(150);
            }
            finally { Release(); }
            Thread.Sleep(250);
        }

        private static void Press(AppDriver app, System.Windows.Point at)
        {
            var p = new POINT { X = (int)Math.Round(at.X), Y = (int)Math.Round(at.Y) };
            SetCursorPos(p.X, p.Y);
            Thread.Sleep(80);
            GetWindowThreadProcessId(WindowFromPoint(p), out uint pid);
            Assert.True(pid == app.Process.Id, $"the window at {p.X},{p.Y} is SmartNotes' (nothing was clicked)");
            mouse_event(0x0002, 0, 0, 0, IntPtr.Zero);
        }

        private static void Release() => mouse_event(0x0004, 0, 0, 0, IntPtr.Zero);
    }

    /// <summary>With SMARTNOTES_TEST_PHOTOS set to a folder: a picture of the screen around the note, to look at afterwards.</summary>
    private static void Photograph(this AppDriver app, AutomationElement note, string name)
    {
        if (Environment.GetEnvironmentVariable("SMARTNOTES_TEST_PHOTOS") is not { Length: > 0 } folder) return;
        Thread.Sleep(700); // theme pictures are painted in idle time
        GetWindowRect(Handle(note), out var r);
        using var picture = new System.Drawing.Bitmap(760, 640);
        using (var g = System.Drawing.Graphics.FromImage(picture)) g.CopyFromScreen(r.Left - 40, r.Top - 20, 0, 0, picture.Size);
        Directory.CreateDirectory(folder);
        picture.Save(Path.Combine(folder, name + ".png"));
    }
}
