using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SmartNotes.Core.Models;
using WpfPen = System.Windows.Media.Pen;
using WpfPoint = System.Windows.Point;
using WpfSize = System.Windows.Size;
using WpfFlowDirection = System.Windows.FlowDirection;

namespace SmartNotes.UI.Skins;

/// <summary>
/// A small picture of a theme for the theme pickers (a note's palette, Settings): the theme's own art in the chosen
/// colour with a sample of its title font, so a theme can be picked by its look instead of by its name.
/// </summary>
public static class SkinThumbnail
{
    public const double Width = 62, Height = 46;

    // Painted at about two thirds of a small note's size, then scaled down: header, edges and ornaments keep their proportions
    private const double PaintWidth = 194, PaintHeight = 144;

    /// <param name="colorKey">The note colour (a theme key or "#RRGGBB").</param>
    /// <param name="note">The note the picker belongs to, for its rune and emblem; null in Settings.</param>
    public static ImageSource Render(NoteSkin skin, string colorKey, AppSettings? settings, NoteItem? note, double dpiScale)
    {
        var theme = skin.UsesRunes ? GreatRune.Get(note?.RuneKey ?? GreatRune.DefaultKey).Theme : skin.Tint(NoteColorTheme.Get(colorKey));
        double oversample = Math.Max(1, dpiScale) * 2; // fine lines stay smooth when WPF scales the picture down again
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(Width / PaintWidth, Height / PaintHeight));
            var body = SkinArt.Build(skin, PaintWidth, PaintHeight, theme, "0A1B", dpiScale, bottomReserve: 14, note, title: "Aa");
            if (body != null) dc.DrawDrawing(body);
            else DrawCard(dc, theme);
            DrawSample(dc, skin, theme, settings, dpiScale);
            dc.Pop();
        }
        var picture = new RenderTargetBitmap((int)Math.Ceiling(Width * oversample), (int)Math.Ceiling(Height * oversample),
            96 * oversample, 96 * oversample, PixelFormats.Pbgra32);
        picture.Render(visual);
        picture.Freeze();
        return picture;
    }

    /// <summary>Classic has no art of its own: its rounded card with the header strip.</summary>
    private static void DrawCard(DrawingContext dc, NoteColorTheme theme)
    {
        const double radius = 18, border = 4;
        var card = new Rect(border / 2, border / 2, PaintWidth - border, PaintHeight - border);
        dc.PushClip(new RectangleGeometry(card, radius, radius));
        dc.DrawRectangle(theme.BgBrush, null, card);
        dc.DrawRectangle(theme.HeaderBgBrush, null, new Rect(0, 0, PaintWidth, 40));
        dc.DrawRectangle(theme.BorderBrush, null, new Rect(0, 40, PaintWidth, 3));
        dc.Pop();
        dc.DrawRoundedRectangle(null, new WpfPen(theme.BorderBrush, border), card, radius, radius);
    }

    private static void DrawSample(DrawingContext dc, NoteSkin skin, NoteColorTheme theme, AppSettings? settings, double dpiScale)
    {
        var font = skin.ResolveTitleFont(settings);
        var ink = skin.AccentTitle ? theme.GlowBrush : theme.TextPrimaryBrush;
        var text = new FormattedText("Aa", CultureInfo.InvariantCulture, WpfFlowDirection.LeftToRight,
            new Typeface(font?.Family ?? skin.TitleFont, FontStyles.Normal, font?.Weight ?? skin.TitleWeight, FontStretches.Normal),
            50 * (font?.Scale ?? skin.TitleScale), ink, dpiScale);
        double left = skin.ContentInset.Left + 18, top = 40 + skin.ContentInset.Top + skin.HeaderTopPad;
        double bottom = PaintHeight - skin.ContentInset.Bottom;
        dc.DrawText(text, new WpfPoint(left, Math.Max(34, top + (bottom - top - text.Height) / 2)));
    }
}
