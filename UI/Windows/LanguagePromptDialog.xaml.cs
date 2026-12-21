using System;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using SmartNotes.Core.Native;

namespace SmartNotes.UI.Windows;

/// <summary>Asks once, on a German Windows, whether SmartNotes should be in German. Enter: German, Escape: English.</summary>
public partial class LanguagePromptDialog : Window
{
    private readonly CultureInfo _detectedCulture;

    public bool UserSwitchedLanguage { get; private set; } = false;
    public string SelectedLanguageCode { get; private set; } = "en";
    public string SelectedProofingTag { get; private set; } = "en-US";

    public LanguagePromptDialog(CultureInfo detectedCulture)
    {
        _detectedCulture = detectedCulture;
        InitializeComponent();

        Loaded += (s, e) => WindowBlurHelper.ApplyModernWindowStyles(this);

        KeyDown += (s, e) =>
        {
            if (e.Key == Key.Enter)
            {
                BtnSwitchLanguage_Click(this, new RoutedEventArgs());
            }
            else if (e.Key == Key.Escape)
            {
                BtnKeepEnglish_Click(this, new RoutedEventArgs());
            }
        };
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { }
        }
    }

    private void BtnSwitchLanguage_Click(object sender, RoutedEventArgs e)
    {
        UserSwitchedLanguage = true;
        SelectedLanguageCode = _detectedCulture.TwoLetterISOLanguageName.ToLowerInvariant();
        SelectedProofingTag = _detectedCulture.Name;
        DialogResult = true;
        Close();
    }

    private void BtnKeepEnglish_Click(object sender, RoutedEventArgs e)
    {
        UserSwitchedLanguage = false;
        SelectedLanguageCode = "en";
        SelectedProofingTag = "en-US";
        DialogResult = false;
        Close();
    }
}
