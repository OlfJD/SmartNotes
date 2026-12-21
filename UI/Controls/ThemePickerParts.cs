using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using SmartNotes.Core.Models;
using SmartNotes.Core.Services;

namespace SmartNotes.UI.Controls;

/// <summary>
/// A picture with a name to choose from: a theme, a Great Rune, a constellation. Tiles in one panel exclude each other
/// (radio buttons); the chosen one has a ring. Look: the ThemeTile style in DarkTheme.xaml, in the colours of the Menu* tokens.
/// </summary>
public class ThemeTile : System.Windows.Controls.RadioButton
{
    public static readonly DependencyProperty PictureProperty =
        DependencyProperty.Register(nameof(Picture), typeof(ImageSource), typeof(ThemeTile), new PropertyMetadata(null));
    public static readonly DependencyProperty CaptionProperty =
        DependencyProperty.Register(nameof(Caption), typeof(string), typeof(ThemeTile), new PropertyMetadata(""));

    public static readonly DependencyProperty PictureWidthProperty =
        DependencyProperty.Register(nameof(PictureWidth), typeof(double), typeof(ThemeTile), new PropertyMetadata(Skins.SkinThumbnail.Width));
    public static readonly DependencyProperty PictureHeightProperty =
        DependencyProperty.Register(nameof(PictureHeight), typeof(double), typeof(ThemeTile), new PropertyMetadata(Skins.SkinThumbnail.Height));

    public string Key { get; init; } = "";
    public double PictureWidth { get => (double)GetValue(PictureWidthProperty); init => SetValue(PictureWidthProperty, value); }
    public double PictureHeight { get => (double)GetValue(PictureHeightProperty); init => SetValue(PictureHeightProperty, value); }

    public ImageSource? Picture
    {
        get => (ImageSource?)GetValue(PictureProperty);
        set => SetValue(PictureProperty, value);
    }

    /// <summary>The name under the picture; empty for tiles that only show it as a tooltip.</summary>
    public string Caption
    {
        get => (string)GetValue(CaptionProperty);
        set => SetValue(CaptionProperty, value);
    }
}

/// <summary>A round colour to choose from; the chosen one has a ring. Look: the ColorDot style in DarkTheme.xaml.</summary>
public class ColorDot : System.Windows.Controls.RadioButton
{
    public static readonly DependencyProperty FillProperty =
        DependencyProperty.Register(nameof(Fill), typeof(System.Windows.Media.Brush), typeof(ColorDot), new PropertyMetadata(null));

    public string Key { get; init; } = "";

    public System.Windows.Media.Brush? Fill
    {
        get => (System.Windows.Media.Brush?)GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }
}

/// <summary>What both theme pickers (a note's palette and Settings > Appearance) are built from.</summary>
public static class ThemePickerParts
{
    /// <summary>The preset colours in rainbow order.</summary>
    public static readonly IReadOnlyList<string> ColorKeys = new[] { "Rose", "Amber", "Gold", "Emerald", "Mint", "Cyan", "Obsidian", "Violet" };

    /// <summary>One tile per theme; the pictures come later (<see cref="PaintThemes"/>).</summary>
    public static void FillThemes(System.Windows.Controls.Panel panel, Action<string> picked, double pictureScale = 1)
    {
        panel.Children.Clear();
        foreach (var skin in NoteSkin.All)
        {
            string name = LocalizationService.T(skin.LocalizationKey);
            var tile = new ThemeTile
            {
                Key = skin.Key, Caption = name,
                PictureWidth = Skins.SkinThumbnail.Width * pictureScale, PictureHeight = Skins.SkinThumbnail.Height * pictureScale,
            };
            AutomationProperties.SetName(tile, name);
            tile.Click += (s, e) => picked(tile.Key);
            panel.Children.Add(tile);
        }
    }

    /// <summary>One dot per preset colour.</summary>
    public static void FillColors(System.Windows.Controls.Panel panel, Action<string> picked)
    {
        panel.Children.Clear();
        foreach (string key in ColorKeys)
        {
            string name = LocalizationService.T("Theme_" + key);
            var dot = new ColorDot { Key = key, Fill = NoteColorTheme.Get(key).PrimaryBrush, ToolTip = name };
            AutomationProperties.SetName(dot, name);
            dot.Click += (s, e) => picked(dot.Key);
            panel.Children.Add(dot);
        }
    }

    /// <summary>Marks the tile or dot with that key as the chosen one (none if there is no such key).</summary>
    public static void Select(System.Windows.Controls.Panel panel, string? key)
    {
        foreach (var child in panel.Children.OfType<System.Windows.Controls.RadioButton>())
        {
            string own = child is ThemeTile tile ? tile.Key : child is ColorDot dot ? dot.Key : "";
            child.IsChecked = string.Equals(own, key ?? "", StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// Paints the theme pictures in a colour, one after the other between other work, so opening the picker or dragging a
    /// colour never waits for them. <paramref name="stillWanted"/> stops a run that a newer one has replaced.
    /// </summary>
    public static async void PaintThemes(System.Windows.Controls.Panel panel, string colorKey, AppSettings settings, NoteItem? note, Func<bool> stillWanted)
    {
        double dpi = VisualTreeHelper.GetDpi(panel).DpiScaleX;
        foreach (var tile in panel.Children.OfType<ThemeTile>().ToList())
        {
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
            if (!stillWanted()) return;
            try
            {
                tile.Picture = Skins.SkinThumbnail.Render(NoteSkin.Get(tile.Key), colorKey, settings, note, dpi);
            }
            catch (Exception ex)
            {
                AppLog.Error("Painting a theme picture", ex); // the name below it still works
            }
        }
    }
}
