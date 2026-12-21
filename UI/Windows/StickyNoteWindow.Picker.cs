using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using SmartNotes.Core.Models;
using SmartNotes.Core.Services;
using SmartNotes.UI.Controls;
using SmartNotes.UI.Skins;

namespace SmartNotes.UI.Windows;

/// <summary>
/// The theme picker (palette button): theme, Great Rune or emblem, colour and opacity. Every choice shows on the note
/// right away and the picker stays open to compare; a click outside closes it. Nothing is built before it is first opened.
/// </summary>
public partial class StickyNoteWindow
{
    private const string CustomDotKey = "custom";

    private double _currentHue = 25.0; // 0 to 360
    private double _currentSat = 0.90; // 0 to 1
    private double _currentVal = 0.95; // 0 to 1
    private bool _isDraggingSatVal;
    private bool _isDraggingHue;
    private bool _suppressHexChanged;
    private bool _suppressTransparencyEvents;

    private void BtnColorPicker_Click(object sender, RoutedEventArgs e) => ColorPopup.IsOpen = !ColorPopup.IsOpen;

    private void LocalizePicker()
    {
        TxtNoteStyleHeader.Text = LocalizationService.T("ColorPopup_NoteStyle");
        TxtGreatRunesHeader.Text = LocalizationService.T("ColorPopup_GreatRunes");
        TxtColorHeader.Text = LocalizationService.T("ColorPopup_Color");
        TxtNoteOpacityHeader.Text = LocalizationService.T("ColorPopup_NoteOpacity");
        TxtDimWhenUnfocusedHeader.Text = LocalizationService.T("ColorPopup_DimUnfocused");
        TxtUnfocusedOpacityHeader.Text = LocalizationService.T("ColorPopup_UnfocusedOpacity");
        AutomationProperties.SetName(SliderActiveOpacity, TxtNoteOpacityHeader.Text);
        AutomationProperties.SetName(ChkUnfocusedDim, TxtDimWhenUnfocusedHeader.Text);
        AutomationProperties.SetName(SliderUnfocusedOpacity, TxtUnfocusedOpacityHeader.Text);
        AutomationProperties.SetName(TxtCustomHex, LocalizationService.T("ColorPopup_CustomColor"));

        // built again, with names in the new language, when the picker is next opened
        SkinButtonsGrid.Children.Clear();
        RuneButtonsGrid.Children.Clear();
        ColorDotsGrid.Children.Clear();
        _picturesFor = "";
    }

    private void ColorPopup_Opened(object? sender, EventArgs e)
    {
        ColorPopupScroll.MaxHeight = Math.Max(240, ScreenWorkArea().Height - 48); // low screens scroll instead of cutting it off
        if (SkinButtonsGrid.Children.Count == 0) ThemePickerParts.FillThemes(SkinButtonsGrid, PickTheme);
        if (ColorDotsGrid.Children.Count == 0) FillColorDots();

        ReadHsvFromNote();
        UpdatePickerSections();
        CustomColorPanel.Visibility = HasCustomColor ? Visibility.Visible : Visibility.Collapsed;
        PaintThemePictures();
        ShowOpacityValues();
    }

    private void ColorPopup_Closed(object? sender, EventArgs e)
    {
        _paintRun++; // pictures still being painted are not needed any more
        if (!_unfocusedOpacityChanged) return;
        _unfocusedOpacityChanged = false;
        _settingsService.Save(); // once, not for every step of the slider
    }

    // ---------------------------------------------------------------- themes

    private int _paintRun;
    private string _picturesFor = "";

    /// <summary>Repaints the theme pictures if the colour, rune or emblem they show has changed.</summary>
    private void PaintThemePictures()
    {
        string wanted = $"{_note.ColorKey}|{_note.RuneKey}|{_note.GetEmblem(NoteSkin.AstralKey)}|{_note.GetEmblem(NoteSkin.DeepSeaKey)}";
        if (wanted == _picturesFor) return;
        _picturesFor = wanted;
        int run = ++_paintRun;
        ThemePickerParts.PaintThemes(SkinButtonsGrid, _note.ColorKey, _settingsService.Settings, _note, () =>
        {
            if (run == _paintRun) return true;
            if (_picturesFor == wanted) _picturesFor = ""; // stopped half-way: the next time paints them all
            return false;
        });
    }

    private void PickTheme(string skinKey)
    {
        ApplySkin(skinKey);
        UpdatePickerSections();
        RequestSave(isTyping: false);
    }

    /// <summary>Shows what the current theme offers: a Great Rune instead of a colour (Elden Ring), an emblem (Astral, Deep Sea).</summary>
    private void UpdatePickerSections()
    {
        ThemePickerParts.Select(SkinButtonsGrid, _currentSkin.Key);
        ThemePickerParts.Select(ColorDotsGrid, HasCustomColor ? CustomDotKey : NoteColorTheme.Get(_note.ColorKey).Key);

        bool runes = _currentSkin.UsesRunes;
        RuneSection.Visibility = runes ? Visibility.Visible : Visibility.Collapsed;
        ColorSection.Visibility = runes ? Visibility.Collapsed : Visibility.Visible;
        if (runes)
        {
            if (RuneButtonsGrid.Children.Count == 0) FillRunes();
            ThemePickerParts.Select(RuneButtonsGrid, GreatRune.Get(_note.RuneKey).Key);
        }

        var emblems = Emblems.For(_currentSkin);
        EmblemSection.Visibility = emblems != null ? Visibility.Visible : Visibility.Collapsed;
        if (emblems != null) FillEmblems(emblems); // drawn in the note's colour, so new each time
    }

    /// <summary>A small square tile with only a tooltip for a name (runes, constellations, creatures).</summary>
    private static ThemeTile EmblemTile(string key, string name, ImageSource picture, Action<string> picked)
    {
        var tile = new ThemeTile { Key = key, PictureWidth = 31, PictureHeight = 31, Picture = picture, ToolTip = name };
        AutomationProperties.SetName(tile, name);
        tile.Click += (s, e) => picked(key);
        return tile;
    }

    private int EmblemPixels => (int)Math.Round(31 * Math.Max(1, VisualTreeHelper.GetDpi(this).DpiScaleX));

    private void FillRunes()
    {
        RuneButtonsGrid.Children.Clear();
        string lang = LocalizationService.Instance.CurrentLanguage;
        foreach (var rune in GreatRune.All)
        {
            RuneButtonsGrid.Children.Add(EmblemTile(rune.Key, rune.DisplayName(lang), RuneArt.Render(rune.Key, EmblemPixels), key =>
            {
                ApplyRune(key);
                PaintThemePictures();
                RequestSave(isTyping: false);
            }));
        }
    }

    /// <summary>Automatic (picked from the note's id), then one tile per constellation or creature.</summary>
    private void FillEmblems(EmblemSet emblems)
    {
        EmblemButtonsGrid.Children.Clear();
        TxtEmblemHeader.Text = LocalizationService.T(emblems.HeaderKey);
        string lang = LocalizationService.Instance.CurrentLanguage;
        foreach (string key in emblems.Keys.Prepend(""))
        {
            string name = key.Length == 0 ? LocalizationService.T("Constellation_Auto") : emblems.DisplayName(key, lang);
            EmblemButtonsGrid.Children.Add(EmblemTile(key, name, emblems.RenderTile(key, EmblemPixels, _currentTheme.GlowBrush.Color), picked =>
            {
                _note.SetEmblem(_currentSkin.Key, picked);
                UpdateSkinGeometry();
                PaintThemePictures();
                RequestSave(isTyping: false);
            }));
        }
        ThemePickerParts.Select(EmblemButtonsGrid, _note.GetEmblem(_currentSkin.Key));
    }

    // ---------------------------------------------------------------- colour

    private bool HasCustomColor => _note.ColorKey is { } key && !NoteColorTheme.Themes.ContainsKey(key) && NoteColorTheme.Get(key).Key.StartsWith('#');

    private void FillColorDots()
    {
        ThemePickerParts.FillColors(ColorDotsGrid, PickColor);
        string name = LocalizationService.T("ColorPopup_CustomColor");
        var custom = new ColorDot { Key = CustomDotKey, ToolTip = name, Fill = RainbowBrush };
        AutomationProperties.SetName(custom, name);
        custom.Click += (s, e) => CustomColorPanel.Visibility = Visibility.Visible;
        ColorDotsGrid.Children.Add(custom);
    }

    private static readonly LinearGradientBrush RainbowBrush = CreateRainbow();

    private static LinearGradientBrush CreateRainbow()
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        string[] colors = { "#F43F5E", "#F59E0B", "#84CC16", "#06B6D4", "#6366F1", "#D946EF" };
        for (int i = 0; i < colors.Length; i++)
        {
            brush.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(colors[i]), 0.12 + 0.76 * i / (colors.Length - 1)));
        }
        brush.Freeze();
        return brush;
    }

    private void PickColor(string colorKey)
    {
        _customColorPending = false; // a custom colour still on its way must not replace this one
        CustomColorPanel.Visibility = Visibility.Collapsed;
        ApplyTheme(colorKey);
        ReadHsvFromNote();
        ColorPicked();
    }

    /// <summary>After the note took a new colour: everything in the picker that is drawn in it.</summary>
    private void ColorPicked()
    {
        if (Emblems.For(_currentSkin) is { } emblems) FillEmblems(emblems);
        PaintThemePictures();
        RequestSave(isTyping: false);
    }

    private bool _customColorPending;

    /// <summary>Shows the colour being mixed on the note. While dragging, only as often as the note can keep up.</summary>
    private void ApplyCustomColor()
    {
        if (_customColorPending) return;
        _customColorPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (!_customColorPending) return;
            _customColorPending = false;
            var color = HsvToRgb(_currentHue, _currentSat, _currentVal);
            ApplyTheme($"#{color.R:X2}{color.G:X2}{color.B:X2}");
            RequestSave(isTyping: false);
            if (!_isDraggingHue && !_isDraggingSatVal) ColorPicked(); // the small pictures follow when the mouse is let go
        });
    }

    private void ReadHsvFromNote()
    {
        RgbToHsv(NoteColorTheme.Get(_note.ColorKey).PrimaryBrush.Color, out _currentHue, out _currentSat, out _currentVal);
        ShowHsv();
    }

    /// <summary>The handles are placed in pixels, and the fields have no size before they are first unfolded.</summary>
    private void ColorField_SizeChanged(object sender, SizeChangedEventArgs e) => ShowHsv(updateHex: false);

    /// <summary>Puts the handles, the field's hue and the hex code where the current colour is.</summary>
    private void ShowHsv(bool updateHex = true)
    {
        Canvas.SetLeft(SatValThumb, _currentSat * SatValPickerGrid.ActualWidth);
        Canvas.SetTop(SatValThumb, (1.0 - _currentVal) * SatValPickerGrid.ActualHeight);
        Canvas.SetLeft(HueThumb, _currentHue / 360.0 * HueBarGrid.ActualWidth);
        var hue = new SolidColorBrush(HsvToRgb(_currentHue, 1.0, 1.0));
        HueBaseRect.Fill = hue;
        HueThumb.Fill = hue;
        var color = HsvToRgb(_currentHue, _currentSat, _currentVal);
        SatValThumb.Fill = new SolidColorBrush(color);
        if (!updateHex) return;
        _suppressHexChanged = true;
        TxtCustomHex.Text = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        _suppressHexChanged = false;
    }

    private void SatValPicker_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _isDraggingSatVal = SatValPickerGrid.CaptureMouse();
        SetSatVal(e.GetPosition(SatValPickerGrid));
    }

    private void SatValPicker_MouseMove(object sender, MouseEventArgs e)
    {
        if (_isDraggingSatVal) SetSatVal(e.GetPosition(SatValPickerGrid));
    }

    private void SatValPicker_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingSatVal) return;
        _isDraggingSatVal = false;
        SatValPickerGrid.ReleaseMouseCapture();
        ApplyCustomColor();
    }

    private void SetSatVal(Point p)
    {
        _currentSat = Math.Clamp(p.X / Math.Max(1, SatValPickerGrid.ActualWidth), 0.0, 1.0);
        _currentVal = Math.Clamp(1.0 - p.Y / Math.Max(1, SatValPickerGrid.ActualHeight), 0.0, 1.0);
        ShowHsv();
        ApplyCustomColor();
    }

    private void HueBar_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _isDraggingHue = HueBarGrid.CaptureMouse();
        SetHue(e.GetPosition(HueBarGrid));
    }

    private void HueBar_MouseMove(object sender, MouseEventArgs e)
    {
        if (_isDraggingHue) SetHue(e.GetPosition(HueBarGrid));
    }

    private void HueBar_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingHue) return;
        _isDraggingHue = false;
        HueBarGrid.ReleaseMouseCapture();
        ApplyCustomColor();
    }

    private void SetHue(Point p)
    {
        _currentHue = Math.Clamp(p.X / Math.Max(1, HueBarGrid.ActualWidth), 0.0, 1.0) * 359.9; // 360 is red again and would jump back to the start
        ShowHsv();
        ApplyCustomColor();
    }

    /// <summary>A typed colour counts as soon as it is complete; anything else leaves the note as it is.</summary>
    private void TxtCustomHex_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressHexChanged || !_isLoaded || !TryParseHex(TxtCustomHex.Text, out var color)) return;
        RgbToHsv(color, out _currentHue, out _currentSat, out _currentVal);
        ShowHsv(updateHex: false); // not the text: the caret would jump
        ApplyCustomColor();
    }

    /// <summary>"#1E90FF" or "1E90FF".</summary>
    internal static bool TryParseHex(string? text, out Color color)
    {
        color = default;
        string hex = (text ?? "").Trim().TrimStart('#');
        if (hex.Length != 6 || !hex.All(Uri.IsHexDigit)) return false;
        int rgb = Convert.ToInt32(hex, 16);
        color = Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        return true;
    }

    internal static Color HsvToRgb(double hue, double saturation, double value)
    {
        int hi = Convert.ToInt32(Math.Floor(hue / 60)) % 6;
        double f = hue / 60 - Math.Floor(hue / 60);

        value = value * 255;
        byte v = Convert.ToByte(Math.Clamp(value, 0, 255));
        byte p = Convert.ToByte(Math.Clamp(value * (1 - saturation), 0, 255));
        byte q = Convert.ToByte(Math.Clamp(value * (1 - f * saturation), 0, 255));
        byte t = Convert.ToByte(Math.Clamp(value * (1 - (1 - f) * saturation), 0, 255));

        return hi switch
        {
            0 => Color.FromRgb(v, t, p),
            1 => Color.FromRgb(q, v, p),
            2 => Color.FromRgb(p, v, t),
            3 => Color.FromRgb(p, q, v),
            4 => Color.FromRgb(t, p, v),
            _ => Color.FromRgb(v, p, q)
        };
    }

    internal static void RgbToHsv(Color color, out double hue, out double saturation, out double value)
    {
        double r = color.R / 255.0;
        double g = color.G / 255.0;
        double b = color.B / 255.0;

        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double delta = max - min;

        value = max;
        saturation = max == 0 ? 0 : delta / max;

        if (delta == 0) hue = 0;
        else if (max == r) hue = (60 * ((g - b) / delta) + 360) % 360;
        else if (max == g) hue = (60 * ((b - r) / delta) + 120) % 360;
        else hue = (60 * ((r - g) / delta) + 240) % 360;
    }

    // ---------------------------------------------------------------- opacity

    private bool _unfocusedOpacityChanged;

    private void ShowOpacityValues()
    {
        var settings = _settingsService.Settings;
        _suppressTransparencyEvents = true;
        SliderActiveOpacity.Value = Math.Round(_userConfiguredOpacity * 100);
        TxtActiveOpacityPercent.Text = $"{SliderActiveOpacity.Value:F0}%";
        ChkUnfocusedDim.IsChecked = settings.EnableUnfocusedTransparency;
        SliderUnfocusedOpacity.Value = Math.Round(settings.UnfocusedOpacity * 100);
        TxtUnfocusedOpacityPercent.Text = $"{SliderUnfocusedOpacity.Value:F0}%";
        UnfocusedOpacityControlsPanel.Visibility = settings.EnableUnfocusedTransparency ? Visibility.Visible : Visibility.Collapsed;
        _suppressTransparencyEvents = false;
    }

    private void SliderActiveOpacity_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressTransparencyEvents || !_isLoaded) return;
        _userConfiguredOpacity = Math.Clamp(SliderActiveOpacity.Value / 100.0, 0.3, 1.0);
        _note.Opacity = _userConfiguredOpacity;
        TxtActiveOpacityPercent.Text = $"{SliderActiveOpacity.Value:F0}%";
        ApplyFocusOpacity(IsActive);
        RequestSave(isTyping: false);
    }

    private void ChkUnfocusedDim_Click(object sender, RoutedEventArgs e)
    {
        _settingsService.Settings.EnableUnfocusedTransparency = ChkUnfocusedDim.IsChecked == true;
        _settingsService.Save();
        ShowOpacityValues();
        App.Instance?.NotifyTransparencySettingsChanged();
    }

    private void SliderUnfocusedOpacity_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressTransparencyEvents || !_isLoaded) return;
        _settingsService.Settings.UnfocusedOpacity = Math.Clamp(SliderUnfocusedOpacity.Value / 100.0, 0.15, 0.90);
        _unfocusedOpacityChanged = true; // saved when the picker closes
        TxtUnfocusedOpacityPercent.Text = $"{SliderUnfocusedOpacity.Value:F0}%";
        App.Instance?.NotifyTransparencySettingsChanged();
    }
}
