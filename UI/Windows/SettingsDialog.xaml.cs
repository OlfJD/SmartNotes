using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SmartNotes.Core.Models;
using SmartNotes.Core.Native;
using SmartNotes.Core.Services;
using SmartNotes.UI.Controls;

namespace SmartNotes.UI.Windows;

public partial class SettingsDialog : Window
{
    private readonly SettingsService _settingsService;
    private readonly NoteStorageService? _storageService;
    private readonly Action _onSettingsSaved;

    public SettingsDialog(SettingsService settingsService, NoteStorageService? storageService, Action onSettingsSaved)
    {
        _settingsService = settingsService;
        _storageService = storageService;
        _onSettingsSaved = onSettingsSaved;

        InitializeComponent();

        Loaded += OnWindowLoaded;
        // Picking a language previews it right away (every open note follows). Closing without saving must undo that.
        string languageBefore = LocalizationService.Instance.CurrentLanguage;
        Closed += (s, e) =>
        {
            if (!_saved) LocalizationService.Instance.SetLanguage(languageBefore);
        };
    }

    private bool _saved;

    public SettingsDialog(SettingsService settingsService, Action onSettingsSaved)
        : this(settingsService, null, onSettingsSaved)
    {
    }

    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        WindowBlurHelper.ApplyModernWindowStyles(this);
        LoadValues();
        ApplyLocalization();
        RefreshTrashStatus();
        RefreshRamStatus();
        UpdateLivePreview();
    }

    private bool _suppressEvents = false;

    private void LoadValues()
    {
        var s = _settingsService.Settings;
        ChkStartup.IsChecked = s.LaunchOnStartup;
        ChkDesktopStuck.IsChecked = s.DefaultPinMode == NotePinMode.DesktopStuck;
        ChkLivingThemes.IsChecked = s.LivingThemes;
        // the keys the shortcuts are really on (one may have moved to its spare key, see App.RegisterMissingHotkeys)
        foreach (var (label, action) in new[] { (TxtKeyNewNote, "NewNote"), (TxtKeyBringAll, "BringAll"), (TxtKeyShowHide, "ShowHide") })
        {
            string key = App.Instance?.HotkeyLabel(action) ?? "";
            if (key.Length > 0) label.Text = key;
        }
        _pendingSyncFolder = s.SyncFolder ?? "";
        UpdateSyncCard();
        ChkUnfocusedTransparency.IsChecked = s.EnableUnfocusedTransparency;
        ChkHotkeys.IsChecked = s.EnableGlobalHotkeys;
        ChkAutoTrimMemory.IsChecked = s.AutoOptimizeMemory;

        _suppressEvents = true;
        try
        {
            SliderUnfocusedOpacity.Value = Math.Round(s.UnfocusedOpacity * 100);
            TxtUnfocusedOpacityPercent.Text = $"{(int)SliderUnfocusedOpacity.Value}%";
            PnlUnfocusedOpacitySlider.Visibility = s.EnableUnfocusedTransparency ? Visibility.Visible : Visibility.Collapsed;

            // Populate UI Languages
            CmbAppLanguage.ItemsSource = LocalizationService.SupportedLanguages.Select(l => l.DisplayName).ToList();
            var currentAppLang = LocalizationService.SupportedLanguages.FirstOrDefault(l => l.Code.Equals(s.AppLanguage, StringComparison.OrdinalIgnoreCase));
            if (string.IsNullOrEmpty(currentAppLang.DisplayName)) currentAppLang = LocalizationService.SupportedLanguages[0];
            CmbAppLanguage.SelectedItem = currentAppLang.DisplayName;

            // Populate Proofing Languages
            CmbProofingLanguage.ItemsSource = TextProofingService.SupportedLanguages.Select(l => l.DisplayName).ToList();
            var currentLang = TextProofingService.SupportedLanguages.FirstOrDefault(l => l.Code.Equals(s.ProofingLanguage, StringComparison.OrdinalIgnoreCase))
                ?? TextProofingService.SupportedLanguages[0];
            CmbProofingLanguage.SelectedItem = currentLang.DisplayName;
            UpdateProofingLanguageStatus();

            // Populate Proofing Toggles
            ChkSpellCheck.IsChecked = s.EnableSpellCheck;
            ChkAutocorrect.IsChecked = s.EnableAutocorrect;
            ChkAutoCapitalize.IsChecked = s.AutoCapitalizeSentences;
            ChkSmartSymbols.IsChecked = s.SmartSymbolReplacements;

            _defaultThemeKey = NoteSkin.Get(s.DefaultSkinKey).Key;
            _defaultColorKey = s.DefaultColorKey;
            BuildSkinFontRows(s);

            // Populate Font Sizes ("Default" used to sit on 14 pt although new notes start at 16 pt)
            CmbDefaultFontSize.ItemsSource = FontSizeChoices.Select(size => LocalizationService.T($"FontSize_{size}")).ToList();
            CmbDefaultFontSize.SelectedIndex = NearestFontSizeIndex(s.DefaultFontSize);
        }
        finally
        {
            _suppressEvents = false;
        }
    }

    private static readonly int[] FontSizeChoices = { 12, 14, 16, 18, 20 };

    /// <summary>The closest offered size, so opening and saving Settings never changes an in-between value much.</summary>
    private static int NearestFontSizeIndex(double size)
    {
        int best = 2; // 16 pt, the default
        for (int i = 0; i < FontSizeChoices.Length; i++)
        {
            if (Math.Abs(FontSizeChoices[i] - size) < Math.Abs(FontSizeChoices[best] - size)) best = i;
        }
        return best;
    }

    private double SelectedFontSize => FontSizeChoices[Math.Clamp(CmbDefaultFontSize.SelectedIndex, 0, FontSizeChoices.Length - 1)];

    private void ApplyLocalization()
    {
        Title = LocalizationService.T("Settings_Title");
        foreach (var (label, key) in new (TextBlock, string)[]
        {
            (TxtSettingsHeaderTitle, "Settings_Title"),
            (TxtBtnCancel, "Btn_Cancel"),
            (TxtBtnSave, "Btn_Save"),

            (TxtNavGeneral, "Nav_General"),
            (TxtNavAppearance, "Nav_Appearance"),
            (TxtNavHotkeys, "Nav_Hotkeys"),
            (TxtNavProofing, "Nav_Proofing"),
            (TxtNavTrash, "Nav_Trash"),
            (TxtNavPerformance, "Nav_Performance"),

            (TxtAppLangTitle, "General_AppLangTitle"),
            (TxtStartupTitle, "General_StartupTitle"),
            (TxtStartupDesc, "General_StartupDesc"),
            (TxtDesktopStuckTitle, "General_DesktopStuckTitle"),
            (TxtDesktopStuckDesc, "General_DesktopStuckDesc"),
            (TxtTransparencyTitle, "ColorPopup_DimUnfocused"), // the same switch as in a note's theme picker
            (TxtTransparencyDesc, "General_TransparencyDesc"),
            (TxtUnfocusedOpacityTitle, "ColorPopup_UnfocusedOpacity"),
            (TxtSyncTitle, "Sync_Title"),
            (TxtSyncDesc, "Sync_Desc"),
            (TxtChooseSyncFolder, "Sync_Choose"),
            (TxtSyncOff, "Sync_TurnOff"),

            (TxtDefaultSkinTitle, "Appearance_DefaultSkinTitle"),
            (TxtDefaultSkinDesc, "Appearance_DefaultSkinDesc"),
            (TxtDefaultColorTitle, "ColorPopup_Color"),
            (TxtDefaultFontSizeTitle, "Appearance_DefaultFontSizeTitle"),
            (TxtLivingThemesTitle, "Appearance_LivingTitle"),
            (TxtLivingThemesDesc, "Appearance_LivingDesc"),
            (TxtSkinFontsTitle, "Appearance_SkinFontsTitle"),
            (TxtSkinFontsDesc, "Appearance_SkinFontsDesc"),
            (PreviewNoteTitle, "Appearance_PreviewTitle"),
            (PreviewNoteBody, "Appearance_PreviewBody"),

            (TxtHotkeysToggleTitle, "Hotkeys_ToggleTitle"),
            (TxtHotkeysToggleDesc, "Hotkeys_ToggleDesc"),
            (TxtShortcut1Title, "Hotkeys_NewNote"),
            (TxtShortcut1Desc, "Hotkeys_NewNoteDesc"),
            (TxtShortcutFrontTitle, "Hotkeys_BringFront"),
            (TxtShortcutFrontDesc, "Hotkeys_BringFrontDesc"),
            (TxtShortcut3Title, "Hotkeys_ToggleNotes"),
            (TxtShortcut3Desc, "Hotkeys_ToggleNotesDesc"),

            (TxtSpellCheckTitle, "Proofing_SpellCheckTitle"),
            (TxtSpellCheckDesc, "Proofing_SpellCheckDesc"),
            (TxtProofingDictTitle, "Proofing_DictTitle"),
            (TxtAutocorrectTitle, "Proofing_AutocorrectTitle"),
            (TxtAutocorrectDesc, "Proofing_AutocorrectDesc"),
            (TxtAutoCapTitle, "Proofing_AutoCapTitle"),
            (TxtAutoCapDesc, "Proofing_AutoCapDesc"),
            (TxtSmartSymbolsTitle, "Proofing_SmartSymbolsTitle"),
            (TxtSmartSymbolsDesc, "Proofing_SmartSymbolsDesc"),
            (TxtCustomRulesBtnTitle, "Proofing_CustomRulesBtn"),
            (TxtCustomRulesBtnDesc, "Proofing_CustomRulesDesc"),
            (TxtOpenCustomRules, "Proofing_CustomRulesEdit"),

            (TxtRetentionTitle, "Trash_RetentionTitle"),
            (TxtRetentionDesc, "Trash_RetentionDesc"),
            (TxtOpenTrashBtn, "Trash_OpenExplorerBtn"),
            (TxtEmptyTrashBtn, "Trash_EmptyBtn"),

            (TxtAutoTrimTitle, "Perf_AutoTrimTitle"),
            (TxtAutoTrimDesc, "Perf_AutoTrimDesc"),
            (TxtWorkingSetTitle, "Perf_WorkingSetTitle"),
            (TxtTrimRamBtn, "Perf_TrimNowBtn"),
        })
        {
            label.Text = LocalizationService.T(key);
        }
        TxtSettingsHeaderBadge.Text = LocalizationService.T("App_VersionBadge", UpdateService.CurrentVersion.ToString(3));
        System.Windows.Automation.AutomationProperties.SetName(BtnCloseHeader, LocalizationService.T("Btn_Cancel"));

        // lists with texts in them: the same choice again, in the new language
        bool wasSuppressed = _suppressEvents;
        _suppressEvents = true;
        int size = CmbDefaultFontSize.SelectedIndex;
        CmbDefaultFontSize.ItemsSource = FontSizeChoices.Select(s => LocalizationService.T($"FontSize_{s}")).ToList();
        CmbDefaultFontSize.SelectedIndex = size;
        LocalizeSkinFontRows();
        _suppressEvents = wasSuppressed;
        DefaultThemeTiles.Children.Clear();
        DefaultColorDots.Children.Clear();
        _picturesFor = null;
        ShowDefaultLook();

        ShowPageTitle();
        UpdateSyncCard();
        UpdateProofingLanguageStatus();
        RefreshTrashStatus();
        RefreshRamStatus();
    }

    /// <summary>The page's name above it: the same words as in the list on the left.</summary>
    private void ShowPageTitle()
    {
        foreach (var (nav, label) in new[]
        {
            (NavGeneral, TxtNavGeneral), (NavAppearance, TxtNavAppearance), (NavHotkeys, TxtNavHotkeys),
            (NavProofing, TxtNavProofing), (NavTrash, TxtNavTrash), (NavPerformance, TxtNavPerformance),
        })
        {
            if (nav.IsChecked == true) TxtPageTitle.Text = label.Text;
        }
    }

    private void CmbAppLanguage_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents) return;
        if (CmbAppLanguage.SelectedItem is string selectedAppLangName)
        {
            var matched = LocalizationService.SupportedLanguages.FirstOrDefault(l => l.DisplayName == selectedAppLangName);
            if (!string.IsNullOrEmpty(matched.Code))
            {
                LocalizationService.Instance.SetLanguage(matched.Code);
                ApplyLocalization();
            }
        }
    }

    private void CmbProofingLanguage_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateProofingLanguageStatus();
    }

    private void UpdateProofingLanguageStatus()
    {
        if (TxtLanguageStatus == null || CmbProofingLanguage == null) return;

        string? selectedName = CmbProofingLanguage.SelectedItem as string;
        var matched = TextProofingService.SupportedLanguages.FirstOrDefault(l => l.DisplayName == selectedName)
            ?? TextProofingService.SupportedLanguages[0];

        bool isSupported = TextProofingService.IsLanguageSupported(matched.Code);
        if (isSupported)
        {
            TxtLanguageStatus.Text = LocalizationService.T("Proofing_StatusSupported");
            TxtLanguageStatus.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        }
        else
        {
            TxtLanguageStatus.Text = LocalizationService.T("Proofing_StatusNotSupported", matched.DisplayName);
            TxtLanguageStatus.SetResourceReference(TextBlock.ForegroundProperty, "NeonAmberGlowBrush");
        }
    }

    private void NavRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton rb || rb.Tag is not string tag) return;
        if (PanelGeneral == null || PanelAppearance == null || PanelHotkeys == null ||
            PanelProofing == null || PanelTrash == null || PanelPerformance == null) return;

        PanelGeneral.Visibility = tag == "General" ? Visibility.Visible : Visibility.Collapsed;
        PanelAppearance.Visibility = tag == "Appearance" ? Visibility.Visible : Visibility.Collapsed;
        PanelHotkeys.Visibility = tag == "Hotkeys" ? Visibility.Visible : Visibility.Collapsed;
        PanelProofing.Visibility = tag == "Proofing" ? Visibility.Visible : Visibility.Collapsed;
        PanelTrash.Visibility = tag == "Trash" ? Visibility.Visible : Visibility.Collapsed;
        PanelPerformance.Visibility = tag == "Performance" ? Visibility.Visible : Visibility.Collapsed;

        ShowPageTitle();
        if (tag == "Appearance") ShowDefaultLook();
    }

    /// <summary>The list of shortcuts fades while they are switched off.</summary>
    private void ChkHotkeys_Changed(object sender, RoutedEventArgs e)
    {
        if (HotkeyList != null) HotkeyList.Opacity = ChkHotkeys.IsChecked == true ? 1.0 : 0.45;
    }

    private void ChkUnfocusedTransparency_Click(object sender, RoutedEventArgs e)
    {
        PnlUnfocusedOpacitySlider.Visibility = ChkUnfocusedTransparency.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SliderUnfocusedOpacity_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressEvents) return;
        if (TxtUnfocusedOpacityPercent != null)
        {
            TxtUnfocusedOpacityPercent.Text = $"{(int)SliderUnfocusedOpacity.Value}%";
        }
    }

    private readonly Dictionary<string, (ComboBox Title, ComboBox Text)> _skinFontCombos = new();

    /// <summary>One row per skin that offers a choice of fonts: skin name, title font, text font.</summary>
    private void BuildSkinFontRows(AppSettings s)
    {
        SkinFontRowsPanel.Children.Clear();
        _skinFontCombos.Clear();

        var header = NewFontRowGrid();
        header.Children.Add(NewFontRowLabel("Appearance_FontTitleColumn", 1, true));
        header.Children.Add(NewFontRowLabel("Appearance_FontTextColumn", 2, true));
        SkinFontRowsPanel.Children.Add(header);

        foreach (var skin in NoteSkin.All)
        {
            if (skin.TitleFonts.Count == 0 && skin.TextFonts.Count == 0) continue;

            var row = NewFontRowGrid();
            row.Children.Add(NewFontRowLabel(skin.LocalizationKey, 0, false));
            var title = NewFontCombo(skin.TitleFonts, skin.ResolveTitleFont(s), 1);
            var text = NewFontCombo(skin.TextFonts, skin.ResolveTextFont(s), 2);
            row.Children.Add(title);
            row.Children.Add(text);
            SkinFontRowsPanel.Children.Add(row);
            _skinFontCombos[skin.Key] = (title, text);
        }
    }

    private void LocalizeSkinFontRows()
    {
        foreach (var label in SkinFontRowsPanel.Children.OfType<Grid>().SelectMany(row => row.Children.OfType<TextBlock>()))
        {
            if (label.Tag is string key) label.Text = LocalizationService.T(key);
        }
    }

    private static Grid NewFontRowGrid()
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        return grid;
    }

    private static TextBlock NewFontRowLabel(string textKey, int column, bool isHeader)
    {
        var label = new TextBlock
        {
            Text = LocalizationService.T(textKey),
            Tag = textKey,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(column == 0 ? 0 : 8, 0, 0, 0)
        };
        label.SetResourceReference(TextBlock.FontSizeProperty, isHeader ? "FontSizeCaption" : "FontSizeBody");
        label.SetResourceReference(TextBlock.ForegroundProperty, isHeader ? "TextSecondaryBrush" : "TextPrimaryBrush");
        Grid.SetColumn(label, column);
        return label;
    }

    private ComboBox NewFontCombo(IReadOnlyList<SkinFontOption> options, SkinFontOption? selected, int column)
    {
        var combo = new ComboBox { Height = 34, Margin = new Thickness(8, 0, 0, 0) };
        foreach (var option in options)
        {
            var item = new ComboBoxItem { Content = option.DisplayName, Tag = option.Key, FontFamily = option.Family, FontSize = 15 };
            combo.Items.Add(item);
            if (selected != null && option.Key == selected.Key) combo.SelectedItem = item;
        }
        combo.SelectionChanged += (sender, e) =>
        {
            if (!_suppressEvents) UpdateLivePreview();
        };
        Grid.SetColumn(combo, column);
        return combo;
    }

    /// <summary>The option currently selected in a font combo (falls back to the skin default).</summary>
    private static SkinFontOption? SelectedFont(ComboBox combo, IReadOnlyList<SkinFontOption> options)
    {
        if (combo.SelectedItem is ComboBoxItem item && item.Tag is string key)
        {
            foreach (var option in options)
            {
                if (option.Key == key) return option;
            }
        }
        return options.Count > 0 ? options[0] : null;
    }

    // ---------------------------------------------------------------- theme and colour of new notes

    private string _defaultThemeKey = NoteSkin.Get(null).Key;
    private string _defaultColorKey = "";
    private string? _picturesFor;
    private int _paintRun;

    internal void SelectDefaultTheme(string key)
    {
        _defaultThemeKey = NoteSkin.Get(key).Key;
        ShowDefaultLook();
    }

    internal void SelectDefaultColor(string key)
    {
        _defaultColorKey = key;
        ShowDefaultLook();
    }

    /// <summary>Marks the chosen theme and colour, repaints the theme pictures in that colour and updates the preview.</summary>
    private void ShowDefaultLook()
    {
        if (!IsLoaded || PanelAppearance.Visibility != Visibility.Visible) return; // shown when the page is
        if (DefaultThemeTiles.Children.Count == 0) ThemePickerParts.FillThemes(DefaultThemeTiles, SelectDefaultTheme, pictureScale: 1.3);
        if (DefaultColorDots.Children.Count == 0) ThemePickerParts.FillColors(DefaultColorDots, SelectDefaultColor);
        ThemePickerParts.Select(DefaultThemeTiles, _defaultThemeKey);
        ThemePickerParts.Select(DefaultColorDots, NoteColorTheme.Get(_defaultColorKey).Key);
        DefaultColorRow.IsEnabled = !NoteSkin.Get(_defaultThemeKey).UsesRunes; // Elden Ring takes its colours from a Great Rune
        DefaultColorRow.Opacity = DefaultColorRow.IsEnabled ? 1.0 : 0.35;

        if (_picturesFor != _defaultColorKey)
        {
            _picturesFor = _defaultColorKey;
            int run = ++_paintRun;
            ThemePickerParts.PaintThemes(DefaultThemeTiles, _defaultColorKey, _settingsService.Settings, null, () => run == _paintRun);
        }
        UpdateLivePreview();
    }

    private void CmbDefaultFontSize_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents) return;
        UpdateLivePreview();
    }

    private void UpdateLivePreview()
    {
        if (PreviewNoteCard == null || PreviewNoteHeader == null || PreviewNoteTitle == null || PreviewNoteBody == null)
            return;

        var skin = NoteSkin.Get(_defaultThemeKey);
        var theme = skin.UsesRunes ? GreatRune.Get(null).Theme : skin.Tint(NoteColorTheme.Get(_defaultColorKey));

        PreviewNoteCard.CornerRadius = new CornerRadius(Math.Min(12, skin.CardRadius));
        PreviewNoteCard.BorderThickness = new Thickness(Math.Min(3.5, skin.CardBorder));
        PreviewNoteHeader.CornerRadius = new CornerRadius(Math.Min(9, skin.HeaderRadius), Math.Min(9, skin.HeaderRadius), 0, 0);
        SkinFontOption? previewTitleFont = null, previewTextFont = null;
        if (_skinFontCombos.TryGetValue(skin.Key, out var fontCombos))
        {
            previewTitleFont = SelectedFont(fontCombos.Title, skin.TitleFonts);
            previewTextFont = SelectedFont(fontCombos.Text, skin.TextFonts);
        }
        PreviewNoteTitle.FontFamily = previewTitleFont?.Family ?? skin.TitleFont;
        PreviewNoteTitle.FontWeight = previewTitleFont?.Weight ?? skin.TitleWeight;
        PreviewNoteTitle.FontSize = 13.5 * (previewTitleFont?.Scale ?? skin.TitleScale);
        PreviewNoteBody.FontWeight = previewTextFont?.Weight ?? skin.BodyWeight;
        PreviewNoteBody.FontFamily = previewTextFont?.Family ?? skin.Font;

        PreviewNoteCard.Background = theme.BgBrush;
        PreviewNoteCard.BorderBrush = theme.BorderBrush;
        PreviewNoteHeader.Background = theme.HeaderBgBrush;
        PreviewNoteHeader.BorderBrush = theme.BorderBrush;

        // Shaped skins: no card; their own painter draws the body behind the mini note, and the header row sits in
        // the painted header strip (same insets as on a real note)
        _previewSkin = skin;
        _previewTheme = theme;
        if (skin.CustomArt)
        {
            PreviewNoteCard.Background = Brushes.Transparent;
            PreviewNoteCard.BorderThickness = new Thickness(0);
            PreviewNoteHeader.Background = Brushes.Transparent;
            PreviewNoteHeader.BorderThickness = new Thickness(0);
            PreviewNoteHeader.Height = 44;
            var inset = skin.ContentInset;
            PreviewNoteStack.Margin = new Thickness(inset.Left, inset.Top + skin.HeaderTopPad, inset.Right, inset.Bottom + 8);
            PreviewNoteHost.Height = 146;
        }
        else
        {
            PreviewNoteHeader.ClearValue(HeightProperty);
            PreviewNoteHeader.BorderThickness = new Thickness(0, 0, 0, 2);
            PreviewNoteStack.Margin = new Thickness(0);
            PreviewNoteHost.Height = 146;
        }
        DrawPreviewArt();
        PreviewNoteTitle.Foreground = skin.AccentTitle ? theme.GlowBrush : theme.TextPrimaryBrush;
        PreviewNoteBody.Foreground = theme.TextPrimaryBrush;
        PreviewPinIcon.Foreground = theme.TextMutedBrush; // readable on parchment and paper too
        PreviewNoteIcon.Foreground = theme.PrimaryBrush;

        PreviewNoteBody.FontSize = SelectedFontSize * (previewTextFont?.Scale ?? 1.0);
    }

    // ---------------------------------------------------------------- sync folder

    /// <summary>The folder chosen in this dialog; applied with Save, like every other setting here.</summary>
    private string _pendingSyncFolder = "";

    private void BtnChooseSyncFolder_Click(object sender, RoutedEventArgs e)
    {
        using var picker = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = LocalizationService.T("Sync_PickerTitle"),
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true,
            InitialDirectory = _pendingSyncFolder.Length > 0 ? _pendingSyncFolder : DefaultSyncStart(),
        };
        if (picker.ShowDialog() != System.Windows.Forms.DialogResult.OK || string.IsNullOrWhiteSpace(picker.SelectedPath)) return;
        string folder = picker.SelectedPath;
        // the app's own data folder would sync with itself
        if (folder.StartsWith(Core.AppPaths.DataFolder, StringComparison.OrdinalIgnoreCase))
        {
            ModernMessageBox.Show(LocalizationService.T("Sync_NotDataFolder"), "SmartNotes", ModernMessageButtons.OK, ModernMessageIcon.Warning, owner: this);
            return;
        }
        _pendingSyncFolder = folder;
        UpdateSyncCard();
    }

    private void BtnSyncOff_Click(object sender, RoutedEventArgs e)
    {
        _pendingSyncFolder = "";
        UpdateSyncCard();
    }

    /// <summary>OneDrive if it is set up, else Documents.</summary>
    private static string DefaultSyncStart()
    {
        string? oneDrive = Environment.GetEnvironmentVariable("OneDrive");
        return !string.IsNullOrWhiteSpace(oneDrive) && System.IO.Directory.Exists(oneDrive)
            ? oneDrive
            : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    }

    private void UpdateSyncCard()
    {
        if (TxtSyncPath == null) return;
        bool on = _pendingSyncFolder.Length > 0;
        TxtSyncPath.Text = on ? System.IO.Path.Combine(_pendingSyncFolder, Core.Services.SyncService.SubfolderName) : LocalizationService.T("Sync_Off");
        TxtSyncPath.ToolTip = on ? TxtSyncPath.Text : null;
        BtnSyncOff.IsEnabled = on;

        var sync = App.Instance?.Sync;
        string status;
        if (!on) status = LocalizationService.T("Sync_OffDesc");
        else if (!string.Equals(_pendingSyncFolder, _settingsService.Settings.SyncFolder, StringComparison.OrdinalIgnoreCase)) status = LocalizationService.T("Sync_AfterSave");
        else if (sync?.LastError is { } error) status = LocalizationService.T("Sync_Problem", error);
        else if (sync?.LastSync is { } last) status = LocalizationService.T("Sync_Status", last.ToString("t"), sync.OtherDevices);
        else status = "";
        TxtSyncStatus.Text = status;
        TxtSyncStatus.Visibility = status.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private NoteSkin? _previewSkin;
    private NoteColorTheme? _previewTheme;

    private void PreviewNoteHost_SizeChanged(object sender, SizeChangedEventArgs e) => DrawPreviewArt();

    private void DrawPreviewArt()
    {
        if (PreviewArtHost == null || PreviewNoteHost == null) return;
        if (_previewSkin == null || _previewTheme == null || !_previewSkin.CustomArt)
        {
            PreviewArtHost.Drawing = null;
            return;
        }
        PreviewArtHost.Drawing = SmartNotes.UI.Skins.SkinArt.Build(_previewSkin, PreviewNoteHost.ActualWidth, PreviewNoteHost.ActualHeight,
            _previewTheme, "PREV", System.Windows.Media.VisualTreeHelper.GetDpi(this).PixelsPerDip, bottomReserve: 34);
    }

    private void RefreshTrashStatus()
    {
        int count = _storageService?.GetDeletedNotes().Count ?? 0;
        TxtTrashCount.Text = LocalizationService.T("Trash_CountFormat", count, LocalizationService.PluralSuffix(count));
        BtnEmptyTrash.IsEnabled = count > 0;
        BtnEmptyTrash.Opacity = count > 0 ? 1.0 : 0.45;
    }

    private void RefreshRamStatus()
    {
        double mb = MemoryOptimizer.GetCurrentMemoryUsageMb();
        TxtRamStatus.Text = LocalizationService.T("Perf_HealthyStatus", mb);
    }

    private void BtnOpenTrash_Click(object sender, RoutedEventArgs e)
    {
        _storageService?.OpenTrashFolderInExplorer();
    }

    private void BtnEmptyTrash_Click(object sender, RoutedEventArgs e)
    {
        int count = _storageService?.GetDeletedNotes().Count ?? 0;
        if (count == 0) return;
        var answer = ModernMessageBox.Show(LocalizationService.T("Trash_ConfirmText"), "SmartNotes", ModernMessageButtons.OKCancel, ModernMessageIcon.Warning,
            LocalizationService.T("Trash_ConfirmTitle", count, LocalizationService.PluralSuffix(count)), this, LocalizationService.T("Trash_ConfirmBtn"));
        if (answer != MessageBoxResult.OK) return;
        _storageService!.ClearTrash();
        RefreshTrashStatus();
    }

    private void BtnOptimizeRam_Click(object sender, RoutedEventArgs e)
    {
        var (before, after, freed) = MemoryOptimizer.TrimMemory();
        TxtRamStatus.Text = LocalizationService.T("Perf_TrimmedStatus", after, freed);
    }

    private void BtnOpenCustomRules_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!System.IO.File.Exists(TextProofingService.CustomRulesPath))
            {
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(TextProofingService.CustomRulesPath)!);
                var starterRules = new List<AutocorrectRule>
                {
                    new("brb", "be right back"),
                    new("omw", "on my way"),
                    new("addr", "123 Main St")
                };
                string json = System.Text.Json.JsonSerializer.Serialize(starterRules, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
                System.IO.File.WriteAllText(TextProofingService.CustomRulesPath, json);
            }
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("notepad.exe", TextProofingService.CustomRulesPath) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ModernMessageBox.Show(LocalizationService.T("Proofing_OpenFileFailed", System.IO.Path.GetFileName(TextProofingService.CustomRulesPath), ex.Message),
                "SmartNotes", ModernMessageButtons.OK, ModernMessageIcon.Warning, LocalizationService.T("Proofing_CustomRulesBtn"), this);
        }
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { }
        }
    }

    private void SaveBtn_Click(object sender, RoutedEventArgs e)
    {
        var s = _settingsService.Settings;
        s.LaunchOnStartup = ChkStartup.IsChecked == true;
        // On: new notes start stuck to the desktop (behind your apps). Off: they start on top of other windows.
        s.DefaultPinMode = ChkDesktopStuck.IsChecked == true ? NotePinMode.DesktopStuck : NotePinMode.AlwaysOnTop;
        s.LivingThemes = ChkLivingThemes.IsChecked == true;
        s.SyncFolder = _pendingSyncFolder;
        s.EnableUnfocusedTransparency = ChkUnfocusedTransparency.IsChecked == true;
        s.UnfocusedOpacity = Math.Clamp(SliderUnfocusedOpacity.Value / 100.0, 0.15, 0.90);
        s.EnableGlobalHotkeys = ChkHotkeys.IsChecked == true;
        s.AutoOptimizeMemory = ChkAutoTrimMemory.IsChecked == true;
        MemoryOptimizer.AutoTrimEnabled = s.AutoOptimizeMemory;

        if (CmbAppLanguage.SelectedItem is string selectedAppLangName)
        {
            var matchedAppLang = LocalizationService.SupportedLanguages.FirstOrDefault(l => l.DisplayName == selectedAppLangName);
            if (!string.IsNullOrEmpty(matchedAppLang.Code))
            {
                s.AppLanguage = matchedAppLang.Code;
                LocalizationService.Instance.SetLanguage(s.AppLanguage);
            }
        }

        // Text Proofing Settings
        s.EnableSpellCheck = ChkSpellCheck.IsChecked == true;
        s.EnableAutocorrect = ChkAutocorrect.IsChecked == true;
        s.AutoCapitalizeSentences = ChkAutoCapitalize.IsChecked == true;
        s.SmartSymbolReplacements = ChkSmartSymbols.IsChecked == true;

        if (CmbProofingLanguage.SelectedItem is string selectedDisplayName)
        {
            var matchedLang = TextProofingService.SupportedLanguages.FirstOrDefault(l => l.DisplayName == selectedDisplayName);
            if (matchedLang != null)
            {
                s.ProofingLanguage = matchedLang.Code;
            }
        }

        s.DefaultColorKey = _defaultColorKey;
        s.DefaultSkinKey = _defaultThemeKey;

        foreach (var pair in _skinFontCombos)
        {
            if (pair.Value.Title.SelectedItem is ComboBoxItem titleItem && titleItem.Tag is string titleKey) s.SkinTitleFonts[pair.Key] = titleKey;
            if (pair.Value.Text.SelectedItem is ComboBoxItem textItem && textItem.Tag is string textKey) s.SkinTextFonts[pair.Key] = textKey;
        }

        s.DefaultFontSize = SelectedFontSize;

        _settingsService.Save();
        _saved = true;
        _onSettingsSaved();
        Close();
    }

    private void CloseBtn_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
