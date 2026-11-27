using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using SmartNotes.Core.Models;
using SmartNotes.Core.Native;
using SmartNotes.Core.Services;
using SmartNotes.UI.Controls;
using SmartNotes.UI.Skins;

namespace SmartNotes.UI.Windows;

public enum ResizeDirection
{
    Left = 1,
    Right = 2,
    Top = 3,
    TopLeft = 4,
    TopRight = 5,
    Bottom = 6,
    BottomLeft = 7,
    BottomRight = 8
}

public partial class StickyNoteWindow : Window
{
    private readonly NoteStorageService _storageService;
    private readonly SettingsService _settingsService;
    private readonly Action<NoteItem> _onSpawnNewNote;
    private readonly Action<StickyNoteWindow> _onClosedCallback;
    private readonly DesktopWindowManager _desktopWindowManager;

    private static readonly SolidColorBrush AmberBrush = NoteColorTheme.CreateFrozenBrush("#F59E0B");
    private static readonly SolidColorBrush EmeraldBrush = NoteColorTheme.CreateFrozenBrush("#10B981");
    private static readonly SolidColorBrush CyanBrush = NoteColorTheme.CreateFrozenBrush("#06B6D4");
    private static readonly SolidColorBrush MutedBrush = NoteColorTheme.CreateFrozenBrush("#A8B5CD");
    /// <summary>App chrome accent (menus, popups) from the shared design tokens in DarkTheme.xaml.</summary>
    private static Brush AccentChromeBrush => (Application.Current?.TryFindResource("AccentBrush") as Brush) ?? AmberBrush;

    private NoteItem _note;
    private bool _isLoaded = false;
    private double _userConfiguredOpacity = 1.0;
    private DispatcherTimer? _saveDebounceTimer;
    private DispatcherTimer? _savedStatusResetTimer;
    private SolidColorBrush _currentGlowBrush = AmberBrush;
    private NoteSkin _currentSkin = NoteSkin.Get(null);
    private NoteColorTheme _currentTheme = NoteColorTheme.Get(null);
    private SolidColorBrush _inkAmber = AmberBrush;
    private SolidColorBrush _inkEmerald = EmeraldBrush;
    private SolidColorBrush _inkCyan = CyanBrush;
    private SolidColorBrush _inkMuted = MutedBrush;
    private SolidColorBrush _inkActive = AmberBrush; // the single accent: the note colour as the skin renders it
    private double _titleScale = 1.0;
    private double _textScale = 1.0;
    private ObservableCollection<TodoCheckItem> _checklistItems = new();
    private ObservableCollection<CopySnippetItem> _copyItems = new();

    private double _currentHue = 25.0; // 0 to 360
    private double _currentSat = 0.90; // 0 to 1
    private double _currentVal = 0.95; // 0 to 1
    private bool _isDraggingSatVal = false;
    private bool _isDraggingHue = false;
    private bool _suppressHexChanged = false;
    private bool _suppressTransparencyEvents = false;

    private readonly bool _startInForeground;

    public NoteItem Note => _note;
    /// <summary>The note's theme, for dialogs and messages it opens (they take its look).</summary>
    public NoteSkin CurrentSkin => _currentSkin;
    public DesktopWindowManager DesktopWindowManager => _desktopWindowManager;

    public StickyNoteWindow(
        NoteItem note,
        NoteStorageService storageService,
        SettingsService settingsService,
        Action<NoteItem> onSpawnNewNote,
        Action<StickyNoteWindow> onClosedCallback,
        bool startInForeground = false)
    {
        _note = note;
        _storageService = storageService;
        _settingsService = settingsService;
        _onSpawnNewNote = onSpawnNewNote;
        _onClosedCallback = onClosedCallback;
        _startInForeground = startInForeground;
        _desktopWindowManager = new DesktopWindowManager(this);

        InitializeComponent();

        // Position window according to saved note coordinates with virtual screen safety bounds
        double vLeft = SystemParameters.VirtualScreenLeft;
        double vTop = SystemParameters.VirtualScreenTop;
        double vWidth = SystemParameters.VirtualScreenWidth;
        double vHeight = SystemParameters.VirtualScreenHeight;

        Left = Math.Clamp(_note.X, vLeft, Math.Max(vLeft, vLeft + vWidth - 120));
        Top = Math.Clamp(_note.Y, vTop, Math.Max(vTop, vTop + vHeight - 120));
        Width = Math.Max(220, _note.Width);
        Height = Math.Max(180, _note.Height);
        _userConfiguredOpacity = Math.Clamp(_note.Opacity, 0.3, 1.0);
        Opacity = _userConfiguredOpacity;

        InitDebounceTimer();
        ApplyTheme(_note.ColorKey);
        ApplyNoteData();

        Loaded += OnWindowLoaded;
        LocationChanged += OnWindowPositionChanged;
        SizeChanged += OnWindowSizeChanged;
        Activated += (s, e) =>
        {
            ApplyFocusOpacity(true);
            UpdateBlockCursor();
            UpdateLiving();
        };
        Deactivated += (s, e) =>
        {
            _desktopWindowManager.SetInteracting(false);
            ApplyFocusOpacity(false);
            UpdateBlockCursor();
            UpdateLiving();
        };
        IsVisibleChanged += (s, e) => UpdateLiving();
        _desktopWindowManager.RaisedChanged += () => Dispatcher.BeginInvoke(UpdateStuckFooter);
        PreviewMouseDown += (s, e) =>
        {
            _desktopWindowManager.BringToFront();
            ApplyFocusOpacity(true);
        };
        PreviewKeyDown += (s, e) =>
        {
            // Suppress Alt+Space Windows system menu
            if ((e.Key == Key.System && e.SystemKey == Key.Space) ||
                ((Keyboard.Modifiers & ModifierKeys.Alt) != 0 && (e.Key == Key.Space || e.SystemKey == Key.Space)))
            {
                e.Handled = true;
            }
        };
        Closed += (s, e) =>
        {
            LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
            _saveRetryTimer?.Stop();
        };
    }

    private void InitDebounceTimer()
    {
        _saveDebounceTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(400)
        };
        _saveDebounceTimer.Tick += (s, e) =>
        {
            _saveDebounceTimer.Stop();
            SaveNoteState();
        };
    }

    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        WindowBlurHelper.ApplyModernWindowStyles(this);
        _desktopWindowManager.SetFloating(IsFloating, _note.PinMode);
        ApplyProofingSettings();
        ApplyLocalizedStrings();
        LocalizationService.Instance.LanguageChanged += OnLanguageChanged;

        // an app-linked note appears over its program without taking the focus from it
        if (_startInForeground || (_note.PinMode == NotePinMode.AlwaysOnTop && !_note.IsAppLinked))
        {
            _desktopWindowManager.BringToFront();
            TxtContent.Focus();
        }
        UpdateResizeGrip();
        _isLoaded = true;
        ApplyFocusOpacity(IsActive || _startInForeground);
    }

    public void ApplyLocalizedStrings()
    {
        if (BtnNewNote != null) BtnNewNote.ToolTip = LocalizationService.T("Tooltip_NewNote");
        if (BtnColorPicker != null) BtnColorPicker.ToolTip = LocalizationService.T("Tooltip_ColorPalette");
        if (BtnClose != null) BtnClose.ToolTip = LocalizationService.T("Tooltip_DeleteNote");
        if (BtnMore != null) BtnMore.ToolTip = LocalizationService.T("Tooltip_MoreOptions");
        if (BtnAddTask != null) BtnAddTask.ToolTip = LocalizationService.T("Tooltip_AddTask");
        if (BtnAddCopyItem != null) BtnAddCopyItem.ToolTip = LocalizationService.T("Tooltip_AddSnippet");
        if (BtnSketchPen != null) BtnSketchPen.ToolTip = LocalizationService.T("Tooltip_SketchPen");
        if (BtnSketchHighlighter != null) BtnSketchHighlighter.ToolTip = LocalizationService.T("Tooltip_SketchHighlighter");
        if (BtnSketchEraser != null) BtnSketchEraser.ToolTip = LocalizationService.T("Tooltip_SketchEraser");
        if (BtnSketchClear != null) BtnSketchClear.ToolTip = LocalizationService.T("Tooltip_SketchClear");

        if (TxtNoteStyleHeader != null) TxtNoteStyleHeader.Text = LocalizationService.T("ColorPopup_NoteStyle");
        BuildSkinButtons();
        if (TxtQuickNeonThemes != null) TxtQuickNeonThemes.Text = LocalizationService.T("ColorPopup_QuickThemes");
        if (TxtGreatRunesHeader != null) TxtGreatRunesHeader.Text = LocalizationService.T("ColorPopup_GreatRunes");
        if (RuneButtonsGrid != null) RuneButtonsGrid.Children.Clear(); // rebuilt with localized tooltips on next open
        if (TxtEmblemHeader != null && Emblems.For(_currentSkin) is { } emblemSet) TxtEmblemHeader.Text = LocalizationService.T(emblemSet.HeaderKey);
        if (TxtCustomPaletteCanvas != null) TxtCustomPaletteCanvas.Text = LocalizationService.T("ColorPopup_CustomCanvas");
        if (BtnApplyCustomColor != null) BtnApplyCustomColor.Content = LocalizationService.T("ColorPopup_Apply");
        if (TxtTransparencyDimming != null) TxtTransparencyDimming.Text = LocalizationService.T("ColorPopup_TransparencyDimming");
        if (TxtNoteOpacityHeader != null) TxtNoteOpacityHeader.Text = LocalizationService.T("ColorPopup_NoteOpacity");
        if (TxtDimWhenUnfocusedHeader != null) TxtDimWhenUnfocusedHeader.Text = LocalizationService.T("ColorPopup_DimUnfocused");
        if (TxtUnfocusedOpacityHeader != null) TxtUnfocusedOpacityHeader.Text = LocalizationService.T("ColorPopup_UnfocusedOpacity");

        if (BtnSwatchAmber != null) BtnSwatchAmber.ToolTip = LocalizationService.T("Theme_Amber");
        if (BtnSwatchEmerald != null) BtnSwatchEmerald.ToolTip = LocalizationService.T("Theme_Emerald");
        if (BtnSwatchViolet != null) BtnSwatchViolet.ToolTip = LocalizationService.T("Theme_Violet");
        if (BtnSwatchCyan != null) BtnSwatchCyan.ToolTip = LocalizationService.T("Theme_Cyan");
        if (BtnSwatchRose != null) BtnSwatchRose.ToolTip = LocalizationService.T("Theme_Rose");
        if (BtnSwatchObsidian != null) BtnSwatchObsidian.ToolTip = LocalizationService.T("Theme_Obsidian");
        if (BtnSwatchGold != null) BtnSwatchGold.ToolTip = LocalizationService.T("Theme_Gold");
        if (BtnSwatchMint != null) BtnSwatchMint.ToolTip = LocalizationService.T("Theme_Mint");

        if (TxtLockedBadge != null) TxtLockedBadge.Text = LocalizationService.T("Status_Locked");

        // tooltips of the checklist / copy rows (their templates refer to these resources)
        Resources["StrDragToReorder"] = LocalizationService.T("Tooltip_DragToReorder");
        Resources["StrDeleteTask"] = LocalizationService.T("Tooltip_DeleteTask");
        Resources["StrCopyRow"] = LocalizationService.T("Tooltip_CopySnippet");
        Resources["StrDeleteItem"] = LocalizationService.T("Tooltip_DeleteSnippet");

        UpdatePinModeUI(_note.PinMode);
        UpdateViewMode(_note.ViewMode);
        UpdateLockUI(_note.IsLocked);
        UpdateModifiedTime();
        UpdateReminderBadge();

        if (TxtTitlePlaceholder != null) TxtTitlePlaceholder.Text = LocalizationService.T("Placeholder_Title");
        if (TxtContentPlaceholder != null) TxtContentPlaceholder.Text = LocalizationService.T("Placeholder_Content");
        if (TxtNewTaskPlaceholder != null) TxtNewTaskPlaceholder.Text = LocalizationService.T("Placeholder_NewChecklist");
        if (TxtNewCopyItemPlaceholder != null) TxtNewCopyItemPlaceholder.Text = LocalizationService.T("Placeholder_NewSnippet");
    }

    private void OnLanguageChanged()
    {
        Dispatcher.Invoke(ApplyLocalizedStrings);
    }

    private void ApplyNoteData()
    {
        TxtTitle.Text = _note.Title;
        TxtContent.Text = _note.Content;
        TxtTitlePlaceholder.Visibility = string.IsNullOrEmpty(_note.Title) ? Visibility.Visible : Visibility.Collapsed;
        TxtContentPlaceholder.Visibility = string.IsNullOrEmpty(_note.Content) ? Visibility.Visible : Visibility.Collapsed;

        ApplyFontSizes();

        // Checklist setup
        _checklistItems = new ObservableCollection<TodoCheckItem>(_note.Checklist);
        _checklistItems.CollectionChanged += (s, e) => UpdateChecklistProgress(); // add, delete, clear done, reorder
        ChecklistItemsControl.ItemsSource = _checklistItems;

        // Copy list setup
        _copyItems = new ObservableCollection<CopySnippetItem>(_note.CopyList);
        CopyItemsControl.ItemsSource = _copyItems;
        SetupItemDrag();

        // Sketch setup
        InitSketch();

        // Ensure backward compatibility
        if (_note.IsChecklistMode && _note.ViewMode == NoteViewMode.Text)
        {
            _note.ViewMode = NoteViewMode.Checklist;
        }

        UpdateViewMode(_note.ViewMode);
        UpdatePinModeUI(_note.PinMode);
        UpdateLockUI(_note.IsLocked);
        UpdateModifiedTime();
        _savedContent = ContentFingerprint();
        _lastSavedVersion = TakeVersion();
        _savedStyle = StyleFingerprint();
    }

    /// <summary>What counts as an edit for "modified ... ago": text, tasks and copy rows (not moving, resizing or focus).</summary>
    private string? _savedContent;

    /// <summary>The note's content as last saved: becomes an earlier version when editing starts again after a pause.</summary>
    private NoteVersion? _lastSavedVersion;

    /// <summary>The note's content right now, as an independent copy (task and copy rows are edited in place).</summary>
    private NoteVersion TakeVersion() => new()
    {
        SavedAt = _note.ModifiedAt,
        Title = TxtTitle.Text ?? "",
        Content = TxtContent.Text ?? "",
        ViewMode = _note.ViewMode,
        Checklist = _checklistItems.Select(i => new TodoCheckItem { Text = i.Text, IsDone = i.IsDone }).ToList(),
        CopyList = _copyItems.Select(i => new CopySnippetItem { Text = i.Text }).ToList(),
        Sketch = SketchData.ToBase64(SketchCanvas.Strokes),
    };

    private string ContentFingerprint()
    {
        var sb = new StringBuilder();
        sb.Append(TxtTitle.Text).Append('\u0001').Append(TxtContent.Text).Append('\u0001').Append((int)_note.ViewMode);
        foreach (var item in _checklistItems) sb.Append('\u0002').Append(item.IsDone ? '1' : '0').Append(item.Text);
        foreach (var item in _copyItems) sb.Append('\u0003').Append(item.Text);
        sb.Append('\u0004').Append(_sketchRevision); // drawing counts as an edit too
        return sb.ToString();
    }

    public void ApplyTheme(string colorKey)
    {
        _note.ColorKey = colorKey;
        var skin = NoteSkin.Get(_note.SkinKey);
        // Rune skins take their accents from the note's Great Rune; the colour is kept for other skins.
        var theme = skin.UsesRunes ? GreatRune.Get(_note.RuneKey).Theme : skin.Tint(NoteColorTheme.Get(colorKey));

        try
        {
            _currentGlowBrush = theme.GlowBrush;

            NoteCardBorder.Background = theme.BgBrush;
            NoteCardBorder.BorderBrush = theme.BorderBrush;
            HeaderBorder.Background = theme.HeaderBgBrush;
            HeaderBorder.BorderBrush = theme.BorderBrush;
            LeftCompartmentBorder.BorderBrush = theme.BorderBrush;
            ModeCompartmentBorder.BorderBrush = theme.BorderBrush;
            ToolsCompartmentBorder.BorderBrush = theme.BorderBrush;

            TxtTitle.Foreground = skin.AccentTitle ? theme.GlowBrush : theme.TextPrimaryBrush;
            TxtContent.Foreground = theme.TextPrimaryBrush;
            TxtTitle.CaretBrush = theme.GlowBrush;
            TxtContent.CaretBrush = theme.GlowBrush;
            TxtNewTask.CaretBrush = theme.GlowBrush;
            TxtNewCopyItem.CaretBrush = theme.GlowBrush;
            IconPlus.Foreground = theme.GlowBrush;

            ApplySkinVisuals(skin, theme);
        }
        catch { }
    }

    public void ApplySkin(string skinKey)
    {
        _note.SkinKey = NoteSkin.Get(skinKey).Key;
        ApplyTheme(_note.ColorKey);
    }

    /// <summary>Sets the note's Great Rune (Elden Ring skin) and repaints.</summary>
    public void ApplyRune(string runeKey)
    {
        _note.RuneKey = GreatRune.Get(runeKey).Key;
        ApplyTheme(_note.ColorKey);
    }

    private void ApplySkinVisuals(NoteSkin skin, NoteColorTheme theme)
    {
        _currentSkin = skin;
        _currentTheme = theme;

        // Menus, tooltips & colour popup in the skin's own look (UI/Themes/*Menu.xaml; Classic keeps the defaults)
        SkinMenus.ApplyToPanel(this, skin);

        // --- Body: classic rounded card, or a body painted by the skin's art (UI/Skins) ---
        if (skin.CustomArt)
        {
            NoteCardBorder.Background = Brushes.Transparent;
            NoteCardBorder.BorderThickness = new Thickness(0);
            NoteCardBorder.CornerRadius = new CornerRadius(0);
            ContentGrid.Margin = skin.ContentInset;
            HeaderBorder.Background = Brushes.Transparent;
            HeaderBorder.BorderThickness = new Thickness(0);
            HeaderBorder.CornerRadius = new CornerRadius(0);
        }
        else
        {
            NoteCardBorder.CornerRadius = new CornerRadius(skin.CardRadius);
            NoteCardBorder.BorderThickness = new Thickness(skin.CardBorder);
            ContentGrid.Margin = new Thickness(0); // header radius = card radius - border, so all four corners match
            HeaderBorder.CornerRadius = new CornerRadius(skin.HeaderRadius, skin.HeaderRadius, 0, 0);
            HeaderBorder.BorderThickness = new Thickness(0, 0, 0, skin.HeaderDivider);
        }
        HeaderBorder.Padding = new Thickness(0, skin.HeaderTopPad, 0, 0);
        TitleRow.Padding = new Thickness(14, 8, 14 + skin.TitleReserveRight, 4);
        HeaderRow.Height = new GridLength(44 + skin.HeaderTopPad);

        // --- Typography & panel shape tokens ---
        var titleFont = skin.ResolveTitleFont(_settingsService.Settings);
        var textFont = skin.ResolveTextFont(_settingsService.Settings);
        _titleScale = titleFont?.Scale ?? skin.TitleScale;
        _textScale = textFont?.Scale ?? 1.0;
        Resources["SkinFont"] = textFont?.Family ?? skin.Font;
        Resources["SkinTitleFont"] = titleFont?.Family ?? skin.TitleFont;
        Resources["SkinMetaFont"] = skin.MetaFont;
        Resources["SkinBodyWeight"] = textFont?.Weight ?? skin.BodyWeight;
        Resources["SkinTitleWeight"] = titleFont?.Weight ?? skin.TitleWeight;
        Resources["SkinItemFontSize"] = 15.0 * _textScale;
        Resources["SkinHintFontSize"] = 14.5 * _textScale;
        Resources["SkinCompartmentRadius"] = new CornerRadius(skin.CompartmentRadius);
        Resources["SkinCompartmentCut"] = skin.CompartmentCut;
        Resources["SkinItemCut"] = skin.ItemCut;
        Resources["SkinCompartmentBorder"] = new Thickness(skin.CompartmentBorder);
        Resources["SkinItemRadius"] = new CornerRadius(skin.ItemRadius);
        Resources["SkinCheckRadius"] = new CornerRadius(Math.Min(5, skin.ItemRadius));
        Resources["SkinItemBorder"] = new Thickness(skin.ItemBorder);
        Resources["SkinInputRadius"] = new CornerRadius(skin.InputRadius);
        Resources["SkinInputBorder"] = new Thickness(skin.InputBorder);
        Resources["SkinAccentBrush"] = theme.GlowBrush;
        Resources["SkinAccentDimBrush"] = theme.BorderBrush;

        // --- Chrome ink (icons / helper text on the note surface) ---
        bool classic = skin.Key == NoteSkin.ClassicKey;
        _inkAmber = classic ? AmberBrush : NoteColorTheme.CreateFrozenBrush(skin.AmberHex);
        _inkEmerald = classic ? EmeraldBrush : NoteColorTheme.CreateFrozenBrush(skin.EmeraldHex);
        _inkCyan = classic ? CyanBrush : NoteColorTheme.CreateFrozenBrush(skin.CyanHex);
        _inkMuted = classic ? MutedBrush : NoteColorTheme.CreateFrozenBrush(skin.MutedHex);
        _inkActive = theme.GlowBrush;
        Resources["SkinMutedBrush"] = _inkMuted;
        Resources["SkinFaintBrush"] = NoteColorTheme.CreateFrozenBrush(skin.FaintHex);
        Resources["SkinPlaceholderBrush"] = NoteColorTheme.CreateFrozenBrush(skin.PlaceholderHex);
        Resources["SkinDangerBrush"] = NoteColorTheme.CreateFrozenBrush(skin.DangerHex);
        Resources["SkinAmberBrush"] = _inkAmber;
        Resources["SkinEmeraldBrush"] = classic ? theme.GlowBrush : _inkEmerald;   // "add" buttons
        Resources["SkinCyanBrush"] = classic ? theme.GlowBrush : _inkCyan;         // copy-row buttons
        Resources["SkinCaretBrush"] = theme.GlowBrush;
        if (skin.InkFromTheme)
        {
            // Terminal: every glyph on the glass is phosphor in the note's colour
            _inkMuted = theme.TextMutedBrush;
            _inkAmber = _inkEmerald = _inkCyan = theme.GlowBrush;
            Resources["SkinMutedBrush"] = _inkMuted;
            Resources["SkinFaintBrush"] = NoteColorTheme.CreateFrozenBrush(NoteSkin.Mix(theme.BgHex, theme.TextMutedHex, 0.75));
            Resources["SkinPlaceholderBrush"] = NoteColorTheme.CreateFrozenBrush(NoteSkin.Mix(theme.BgHex, theme.TextMutedHex, 0.85));
            Resources["SkinDangerBrush"] = theme.GlowBrush;
            Resources["SkinAmberBrush"] = theme.GlowBrush;
            Resources["SkinEmeraldBrush"] = theme.GlowBrush;
            Resources["SkinCyanBrush"] = theme.GlowBrush;
        }
        if (SketchCanvas != null) ApplySketchTool(); // the first pen colour is the note's own
        // Checklist ticks: boxes, or "[ ]" / "[x]" as text (Terminal)
        Resources["SkinBoxCheckVisibility"] = skin.TextCheckboxes ? Visibility.Collapsed : Visibility.Visible;
        Resources["SkinTextCheckVisibility"] = skin.TextCheckboxes ? Visibility.Visible : Visibility.Collapsed;
        UpdateBlockCursor();

        // --- Inner panels (header compartments, checklist / copy rows, inputs) ---
        if (skin.TintPanels)
        {
            var panelBg = NoteColorTheme.CreateFrozenBrush(skin.PanelBgHex ?? NoteSkin.Mix(theme.BgHex, theme.PrimaryHex, 0.07));
            var panelBorder = NoteColorTheme.CreateFrozenBrush(skin.PanelBorderHex ?? NoteSkin.Mix(theme.BgHex, theme.BorderHex, 0.55));
            Brush compartmentBg = skin.CompartmentBorder > 0 ? panelBg : Brushes.Transparent;
            LeftCompartmentBorder.Background = compartmentBg;
            ModeCompartmentBorder.Background = compartmentBg;
            ToolsCompartmentBorder.Background = compartmentBg;
            LeftCompartmentBorder.BorderBrush = panelBorder;
            ModeCompartmentBorder.BorderBrush = panelBorder;
            ToolsCompartmentBorder.BorderBrush = panelBorder;
            Resources["SkinItemBgBrush"] = panelBg;
            Resources["SkinItemBorderBrush"] = panelBorder;
            Resources["SkinInputBgBrush"] = panelBg;
            Resources["SkinInputBorderBrush"] = panelBorder;
            Resources["SkinItemTextBrush"] = theme.TextPrimaryBrush;
            Resources["SkinCheckBgBrush"] = skin.PanelBgHex != null ? panelBg : theme.BgBrush;
            Resources["SkinCheckMarkBrush"] = theme.GlowBrush;
            Resources["SkinCheckOnBgBrush"] = skin.PanelBgHex != null ? panelBg : NoteColorTheme.CreateFrozenBrush(NoteSkin.Mix(theme.BgHex, theme.GlowHex, 0.18));
            Resources["SkinCheckBorderBrush"] = skin.PanelBorderHex != null
                ? theme.BorderBrush
                : NoteColorTheme.CreateFrozenBrush(NoteSkin.Mix(theme.BgHex, theme.BorderHex, 0.85));
        }
        else
        {
            bool boxed = skin.CompartmentBorder > 0;
            LeftCompartmentBorder.Background = boxed ? NoteColorTheme.CreateFrozenBrush("#182030") : Brushes.Transparent;
            ModeCompartmentBorder.Background = boxed ? NoteColorTheme.CreateFrozenBrush("#141A28") : Brushes.Transparent;
            ToolsCompartmentBorder.Background = boxed ? NoteColorTheme.CreateFrozenBrush("#141A28") : Brushes.Transparent;
            Resources["SkinItemBgBrush"] = NoteColorTheme.CreateFrozenBrush("#141824");
            Resources["SkinItemBorderBrush"] = NoteColorTheme.CreateFrozenBrush("#2A3752");
            Resources["SkinInputBgBrush"] = NoteColorTheme.CreateFrozenBrush("#161D2E");
            Resources["SkinInputBorderBrush"] = NoteColorTheme.CreateFrozenBrush("#303E5C");
            Resources["SkinItemTextBrush"] = NoteColorTheme.CreateFrozenBrush("#F8FAFC");
            Resources["SkinCheckBgBrush"] = NoteColorTheme.CreateFrozenBrush("#1E2638");
            Resources["SkinCheckBorderBrush"] = NoteColorTheme.CreateFrozenBrush("#3B4C6F");
            Resources["SkinCheckMarkBrush"] = NoteColorTheme.CreateFrozenBrush("#10B981");
            Resources["SkinCheckOnBgBrush"] = NoteColorTheme.CreateFrozenBrush("#0F2922");
        }

        // --- Elden Ring: ornamental rule under the title ---
        bool elden = skin.TitleRule;
        EldenTitleDivider.Visibility = elden ? Visibility.Visible : Visibility.Collapsed;
        EldenDividerLine.Fill = null;
        if (elden)
        {
            var ink = theme.GlowBrush.Color;
            var divider = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
            divider.GradientStops.Add(new GradientStop(NoteSkin.WithAlpha(ink, 0), 0));
            divider.GradientStops.Add(new GradientStop(NoteSkin.WithAlpha(ink, 0.8), 0.5));
            divider.GradientStops.Add(new GradientStop(NoteSkin.WithAlpha(ink, 0), 1));
            divider.Freeze();
            EldenDividerLine.Fill = divider;
        }

        LucideIcon.SetPack(ContentGrid, skin.IconPack);
        LucideIcon.SetPack(ColorPopup, "");
        ApplyFontSizes();

        // Icon states depend on the chrome ink
        UpdateViewMode(_note.ViewMode);
        UpdateLockUI(_note.IsLocked);
        if (IconPin != null)
        {
            IconPin.Foreground = _note.PinMode switch
            {
                NotePinMode.DesktopStuck => _inkAmber,
                NotePinMode.AlwaysOnTop => _inkEmerald,
                _ => _inkMuted
            };
        }

        // Side resize zones must sit on visible pixels: fully transparent window pixels get no mouse input.
        ResizeEdgeLeft.Margin = new Thickness(skin.SideResizeInset, 14, 0, 14);
        ResizeEdgeRight.Margin = new Thickness(0, 14, skin.SideResizeInset, 14);
        ResizeEdgeLeft.Width = ResizeEdgeRight.Width = skin.SideResizeWidth;
        // Corners and top / bottom edges sit on the visible body. Their fill is all but invisible (alpha 1, see the XAML),
        // so they take the mouse even where a shaped skin cuts the corner away (Cyberpunk, the folded Paper corner).
        var v = skin.VisualInset;
        ResizeEdgeTop.Margin = new Thickness(14 + v.Left, v.Top, 14 + v.Right, 0);
        ResizeEdgeBottom.Margin = new Thickness(14 + v.Left, 0, 14 + v.Right, v.Bottom);
        ResizeCornerTopLeft.Margin = new Thickness(v.Left, v.Top, 0, 0);
        ResizeCornerTopRight.Margin = new Thickness(0, v.Top, v.Right, 0);
        ResizeCornerBottomLeft.Margin = new Thickness(v.Left, 0, 0, v.Bottom);
        ResizeCornerBottomRight.Margin = new Thickness(0, 0, v.Right, v.Bottom);

        UpdateResizeGrip();
        UpdateSkinGeometry();
    }

    /// <summary>Applies the note font size, corrected per font so different faces look the same size.</summary>
    private void ApplyFontSizes()
    {
        if (TxtTitle == null || TxtContent == null) return;
        double baseSize = Math.Max(11, _note.FontSize);
        TxtContent.FontSize = baseSize * _textScale;
        if (TxtContentPlaceholder != null) TxtContentPlaceholder.FontSize = TxtContent.FontSize;
        TxtTitle.FontSize = (baseSize + 1) * _titleScale;
        if (TxtTitlePlaceholder != null) TxtTitlePlaceholder.FontSize = TxtTitle.FontSize;
        RefreshSkinArtAfterLayout(); // the title row's height changed (Blueprint title block, Ink & Washi seal)
    }

    /// <summary>Repaints the body of custom-art skins for the current window size.</summary>
    private void UpdateSkinGeometry()
    {
        if (SkinArtHost == null || RootGrid == null) return;

        double w = RootGrid.ActualWidth;
        double h = RootGrid.ActualHeight;

        if (!_currentSkin.CustomArt || w < 120 || h < 120)
        {
            SkinArtHost.Drawing = null;
            UpdateLiving();
            return;
        }

        string tag = _note.Id.ToString("N").Substring(0, 4).ToUpperInvariant();
        SkinArtHost.Drawing = SkinArt.Build(_currentSkin, w, h, _currentTheme, tag, VisualTreeHelper.GetDpi(this).PixelsPerDip,
            RuneBottomReserve(h), _note, title: TxtTitle.Text ?? "", titleBand: TitleBand(), // the title as typed (Ink & Washi seal)
            livingParts: LivingOn); // parts that move are drawn by the living layers instead
        UpdateLiving(); // the rune / creature glow follows the new size
    }

    /// <summary>Where the title row is in the window (Blueprint frames it as a title block, Ink &amp; Washi stamps its seal there).</summary>
    private Rect? TitleBand()
    {
        if (TitleRow == null || TitleRow.ActualHeight <= 0 || !TitleRow.IsVisible) return null;
        try
        {
            var p = TitleRow.TranslatePoint(new Point(0, 0), RootGrid);
            return new Rect(p.X, p.Y, TitleRow.ActualWidth, TitleRow.ActualHeight);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>The note's visible body on screen, in physical pixels (shaped skins sit a few pixels inside the window).</summary>
    public Win32Api.RECT GetVisibleScreenRect() => ScreenRects.Deflate(GetWindowScreenRect(), VisualInsetPx);

    /// <summary>The skin's visible-edge inset in physical pixels.</summary>
    public Win32Api.RECT VisualInsetPx
    {
        get
        {
            var v = _currentSkin.VisualInset;
            double s = VisualTreeHelper.GetDpi(this).DpiScaleX;
            return new Win32Api.RECT((int)Math.Round(v.Left * s), (int)Math.Round(v.Top * s), (int)Math.Round(v.Right * s), (int)Math.Round(v.Bottom * s));
        }
    }

    /// <summary>
    /// Height at the bottom of the note the rune must stay clear of: the footer (time, LOCKED badge)
    /// and, in checklist / copy mode, the "Add new..." input row.
    /// </summary>
    private double RuneBottomReserve(double h)
    {
        double footerTop = h - _currentSkin.ContentInset.Bottom - 28;
        double top = footerTop;
        foreach (var input in new FrameworkElement?[] { NewTaskContainer, NewCopyItemContainer })
        {
            if (input == null || !input.IsVisible || input.ActualHeight <= 0) continue;
            try
            {
                double y = input.TranslatePoint(new Point(0, 0), RootGrid).Y;
                if (y > 0 && y < top) top = y;
            }
            catch (InvalidOperationException) { }
        }
        return h - top + 4;
    }

    /// <summary>Repaints the skin art once layout has settled (e.g. after the view mode changed).</summary>
    private void RefreshSkinArtAfterLayout()
    {
        if (!_currentSkin.CustomArt) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(UpdateSkinGeometry));
    }

    /// <summary>The stock window resize grip would float in the cut-away corner of shaped skins.</summary>
    private void UpdateResizeGrip()
    {
        if (Template?.FindName("WindowResizeGrip", this) is UIElement grip)
        {
            grip.Opacity = 0; // edges and corners resize; the grip glyph is not shown in any skin
        }
    }

    /// <summary>Fills the "Note Style" picker in the palette popup with one button per skin.</summary>
    private void BuildSkinButtons()
    {
        if (SkinButtonsGrid == null) return;
        SkinButtonsGrid.Children.Clear();
        foreach (var skin in NoteSkin.All)
        {
            var button = new Button
            {
                Padding = new Thickness(2, 6, 2, 6),
                Margin = new Thickness(2),
                Tag = skin.Key,
                Content = new TextBlock { Text = LocalizationService.T(skin.LocalizationKey), FontSize = 11.5, FontWeight = FontWeights.SemiBold }
            };
            button.SetResourceReference(StyleProperty, "PopupChoiceButtonStyle"); // skin-specific in themed popups
            button.Click += SkinButton_Click;
            SkinButtonsGrid.Children.Add(button);
        }
        UpdateSkinButtons();
    }

    /// <summary>Fills the "Great Runes" picker (rune skins only) with one rendered rune per button.</summary>
    private void BuildRuneButtons()
    {
        if (RuneButtonsGrid == null) return;
        RuneButtonsGrid.Children.Clear();
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        string lang = LocalizationService.Instance.CurrentLanguage;
        foreach (var rune in GreatRune.All)
        {
            // 5 columns in the 220 px popup leave 44 px per button: 38 px tile + 2 px margin each side.
            // The rune is drawn into the tile's full inner area, so nothing is clipped.
            var image = new System.Windows.Controls.Image
            {
                Source = RuneArt.Render(rune.Key, (int)Math.Round(35 * Math.Max(1, dpi))),
                Width = 35,
                Height = 35,
                Stretch = Stretch.Uniform
            };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            var tile = new Border
            {
                Width = 38,
                Height = 38,
                CornerRadius = new CornerRadius(1), // square, like the Grace menu frame
                Background = NoteColorTheme.CreateFrozenBrush("#0A0A07"),
                BorderThickness = new Thickness(1.5),
                Child = image
            };
            var button = new Button
            {
                Style = TryFindResource("IconButton") as Style,
                Padding = new Thickness(0),
                Margin = new Thickness(2),
                Tag = rune.Key,
                ToolTip = rune.DisplayName(lang),
                Content = tile
            };
            button.Click += RuneButton_Click;
            RuneButtonsGrid.Children.Add(button);
        }
        UpdateRuneButtons();
    }

    private void UpdateRuneButtons()
    {
        if (RuneButtonsGrid == null) return;
        var idle = RuneButtonsGrid.TryFindResource("MenuTileIdleBrush") as Brush ?? NoteColorTheme.CreateFrozenBrush("#2A2B21");
        var selectedBrush = GreatRune.Get(_note.RuneKey).Theme.GlowBrush;
        foreach (var child in RuneButtonsGrid.Children)
        {
            if (child is Button { Content: Border tile } btn)
            {
                bool selected = string.Equals(btn.Tag as string, _note.RuneKey, StringComparison.OrdinalIgnoreCase);
                tile.BorderBrush = selected ? selectedBrush : idle;
            }
        }
    }

    /// <summary>Rune skins pick a Great Rune instead of a colour, so the colour section is swapped out.</summary>
    private void UpdateColorPopupSections()
    {
        if (RuneSection == null || ColorSection == null) return;
        bool runes = _currentSkin.UsesRunes;
        RuneSection.Visibility = runes ? Visibility.Visible : Visibility.Collapsed;
        ColorSection.Visibility = runes ? Visibility.Collapsed : Visibility.Visible;
        if (runes)
        {
            if (RuneButtonsGrid.Children.Count == 0) BuildRuneButtons();
            else UpdateRuneButtons();
        }

        var emblems = Emblems.For(_currentSkin);
        if (EmblemSection != null) EmblemSection.Visibility = emblems != null ? Visibility.Visible : Visibility.Collapsed;
        if (emblems != null) BuildEmblemButtons(emblems); // tiles are tinted with the note colour, so rebuilt each time
    }

    /// <summary>Fills the emblem picker (Astral: constellations, Deep Sea: creatures): Automatic, then one tile each.</summary>
    private void BuildEmblemButtons(EmblemSet emblems)
    {
        if (EmblemButtonsGrid == null) return;
        EmblemButtonsGrid.Children.Clear();
        if (TxtEmblemHeader != null) TxtEmblemHeader.Text = LocalizationService.T(emblems.HeaderKey);
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        string lang = LocalizationService.Instance.CurrentLanguage;
        var glow = _currentTheme.GlowBrush.Color;
        var keys = new List<string> { "" };
        keys.AddRange(emblems.Keys);
        foreach (var key in keys)
        {
            // 6 columns in the 220 px popup leave ~36 px per button: 32 px tile + 2 px margin each side.
            var image = new System.Windows.Controls.Image
            {
                Source = emblems.RenderTile(key, (int)Math.Round(29 * Math.Max(1, dpi)), glow),
                Width = 29,
                Height = 29,
                Stretch = Stretch.Uniform
            };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            var tile = new Border
            {
                Width = 32,
                Height = 32,
                CornerRadius = new CornerRadius(2),
                BorderThickness = new Thickness(1.5),
                Child = image
            };
            var button = new Button
            {
                Style = TryFindResource("IconButton") as Style,
                Padding = new Thickness(0),
                Margin = new Thickness(2),
                Tag = key,
                ToolTip = key.Length == 0 ? LocalizationService.T("Constellation_Auto") : emblems.DisplayName(key, lang),
                Content = tile
            };
            button.Click += EmblemButton_Click;
            EmblemButtonsGrid.Children.Add(button);
        }
        UpdateEmblemButtons();
    }

    private void UpdateEmblemButtons()
    {
        if (EmblemButtonsGrid == null) return;
        var idle = EmblemButtonsGrid.TryFindResource("MenuTileIdleBrush") as Brush ?? NoteColorTheme.CreateFrozenBrush("#2A3752");
        string current = _note.GetEmblem(_currentSkin.Key);
        foreach (var child in EmblemButtonsGrid.Children)
        {
            if (child is Button { Content: Border tile } btn)
            {
                bool selected = string.Equals(btn.Tag as string, current, StringComparison.OrdinalIgnoreCase);
                tile.BorderBrush = selected ? _currentTheme.GlowBrush : idle;
            }
        }
    }

    private void EmblemButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string key)
        {
            _note.SetEmblem(_currentSkin.Key, key);
            UpdateEmblemButtons();
            UpdateSkinGeometry();
            RequestSave(isTyping: false);
        }
    }

    private void RuneButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string runeKey)
        {
            ApplyRune(runeKey);
            UpdateRuneButtons();
            ColorPopup.IsOpen = false;
            RequestSave(isTyping: false);
        }
    }

    private void UpdateSkinButtons()
    {
        if (SkinButtonsGrid == null) return;
        // Default menus: idle frame + the app accent; themed popups (SkinMenus) bring their own pair.
        bool themed = SkinMenus.For(_currentSkin) != null;
        var idle = SkinButtonsGrid.TryFindResource("MenuChoiceIdleBrush") as Brush ?? NoteColorTheme.CreateFrozenBrush("#2A3752");
        var selectedBrush = themed ? SkinButtonsGrid.TryFindResource("MenuChoiceSelectedBrush") as Brush ?? AccentChromeBrush : AccentChromeBrush;
        foreach (var child in SkinButtonsGrid.Children)
        {
            if (child is not Button btn) continue;
            bool selected = string.Equals(btn.Tag as string, _currentSkin.Key, StringComparison.Ordinal);
            btn.BorderBrush = selected ? selectedBrush : idle;
            // themed skins can also fill the selected choice (Cyberpunk: yellow with black text)
            if (themed && selected)
            {
                btn.SetResourceReference(BackgroundProperty, "MenuChoiceSelectedBgBrush");
                btn.SetResourceReference(ForegroundProperty, "MenuChoiceSelectedTextBrush");
            }
            else
            {
                btn.ClearValue(BackgroundProperty);
                btn.ClearValue(ForegroundProperty);
            }
        }
    }

    public void UpdateViewMode(NoteViewMode mode)
    {
        _note.ViewMode = mode;
        _note.IsChecklistMode = (mode == NoteViewMode.Checklist);

        if (TextModeContainer != null) TextModeContainer.Visibility = (mode == NoteViewMode.Text) ? Visibility.Visible : Visibility.Collapsed;
        if (ChecklistModeContainer != null) ChecklistModeContainer.Visibility = (mode == NoteViewMode.Checklist) ? Visibility.Visible : Visibility.Collapsed;
        if (CopyModeContainer != null) CopyModeContainer.Visibility = (mode == NoteViewMode.CopyCompartments) ? Visibility.Visible : Visibility.Collapsed;
        if (SketchModeContainer != null) SketchModeContainer.Visibility = (mode == NoteViewMode.Sketch) ? Visibility.Visible : Visibility.Collapsed;
        if (IconSketchMode != null) IconSketchMode.Foreground = (mode == NoteViewMode.Sketch) ? _inkActive : _inkMuted;
        if (BtnSketchMode != null) BtnSketchMode.ToolTip = LocalizationService.T(mode == NoteViewMode.Sketch ? "Tooltip_ActiveSketchMode" : "Tooltip_SketchMode");

        if (IconTextMode != null) IconTextMode.Foreground = (mode == NoteViewMode.Text) ? _inkActive : _inkMuted;
        if (IconChecklistMode != null) IconChecklistMode.Foreground = (mode == NoteViewMode.Checklist) ? _inkActive : _inkMuted;
        if (IconCopyMode != null) IconCopyMode.Foreground = (mode == NoteViewMode.CopyCompartments) ? _inkActive : _inkMuted;

        if (BtnTextMode != null) BtnTextMode.ToolTip = (mode == NoteViewMode.Text) ? LocalizationService.T("Tooltip_ActiveTextMode") : LocalizationService.T("Tooltip_TextMode");
        if (BtnChecklistMode != null) BtnChecklistMode.ToolTip = (mode == NoteViewMode.Checklist) ? LocalizationService.T("Tooltip_ActiveChecklistMode") : LocalizationService.T("Tooltip_ChecklistMode");
        if (BtnCopyMode != null) BtnCopyMode.ToolTip = (mode == NoteViewMode.CopyCompartments) ? LocalizationService.T("Tooltip_ActiveCopyMode") : LocalizationService.T("Tooltip_CopyMode");

        UpdateChecklistProgress();
        RefreshSkinArtAfterLayout(); // the rune moves above the "Add new..." row in list modes
    }

    private void UpdatePinModeUI(NotePinMode mode)
    {
        _note.PinMode = mode;
        _desktopWindowManager.SetFloating(IsFloating, mode);

        if (TxtPinIndicator == null || IconPin == null || BtnPinMode == null) return;
        if (IconPinFooter != null) IconPinFooter.IconKey = mode == NotePinMode.Normal ? "pin-off" : "pin";
        BtnPinMode.IsEnabled = !_note.IsAppLinked;

        switch (mode)
        {
            case NotePinMode.DesktopStuck:
                TxtPinIndicator.Text = LocalizationService.T("Pin_StuckToDesktop");
                IconPin.IconKey = "pin";
                IconPin.Foreground = _inkAmber;
                BtnPinMode.ToolTip = LocalizationService.T("Tooltip_Pin_StuckToDesktop");
                break;

            case NotePinMode.AlwaysOnTop:
                TxtPinIndicator.Text = LocalizationService.T("Pin_AlwaysOnTop");
                IconPin.IconKey = "pin";
                IconPin.Foreground = _inkEmerald;
                BtnPinMode.ToolTip = LocalizationService.T("Tooltip_Pin_AlwaysOnTop");
                break;

            case NotePinMode.Normal:
                TxtPinIndicator.Text = LocalizationService.T("Pin_Normal");
                IconPin.IconKey = "pin-off";
                IconPin.Foreground = _inkMuted;
                BtnPinMode.ToolTip = LocalizationService.T("Tooltip_Pin_Normal");
                break;
        }

        // App-linked: the link decides when the note is on screen, so the footer names the program and the pin waits
        if (_note.IsAppLinked)
        {
            string name = ShortName(LinkedAppDisplayName, 22);
            TxtPinIndicator.Text = LocalizationService.T("Link_Footer", name);
            if (IconPinFooter != null) IconPinFooter.IconKey = "app-window";
            IconPin.Foreground = _inkMuted;
            ToolTipService.SetShowOnDisabled(BtnPinMode, true);
            BtnPinMode.ToolTip = LocalizationService.T("Tooltip_Pin_Linked", LinkedAppDisplayName);
        }
        UpdateStuckFooter();
    }

    /// <summary>
    /// A note stuck to the desktop comes in front of your programs while you work in it (or after Bring All to Front)
    /// and goes back when another program is clicked. The footer says which of the two it is right now, instead of
    /// "Stuck to Desktop" on a note that is plainly in front.
    /// </summary>
    private void UpdateStuckFooter()
    {
        if (TxtPinIndicator == null || _note.PinMode != NotePinMode.DesktopStuck || IsFloating) return;
        bool inFront = _desktopWindowManager.IsRaised;
        TxtPinIndicator.Text = LocalizationService.T(inFront ? "Pin_StuckInFront" : "Pin_StuckToDesktop");
        TxtPinIndicator.ToolTip = inFront ? LocalizationService.T("Tooltip_StuckInFront") : null;
    }

    /// <summary>On top of everything without taking focus: an app-linked note, or a note whose reminder is ringing.</summary>
    private bool IsFloating => _note.IsAppLinked || IsReminding;

    // ---------------------------------------------------------------- reminders

    /// <summary>The reminder banner is up (until Done or Snooze): the note floats on top and stays on screen.</summary>
    public bool IsReminding { get; private set; }

    /// <summary>"Remind Me" in the ⋯ menu: quick times, Pick a Time…, and Remove when one is set.</summary>
    private MenuItem BuildReminderMenu()
    {
        var now = DateTime.Now;
        var sub = AppMenu.Sub(LocalizationService.T("Menu_RemindMe"), "bell");
        if (_note.Reminder != null && NoteSchedule.NextDue(_note.Reminder) != null)
        {
            sub.Items.Add(AppMenu.Item(ReminderText.Describe(_note.Reminder, now), "alarm-clock", null, MenuTone.Muted, isEnabled: false));
            sub.Items.Add(AppMenu.Separator());
        }
        var inOneHour = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0).AddHours(1);
        sub.Items.Add(AppMenu.Item(LocalizationService.T("Menu_RemindInOneHour"), null, () => SetReminder(new NoteReminder { At = inOneHour })));
        if (now.Hour < 17)
        {
            var evening = now.Date.AddHours(18);
            sub.Items.Add(AppMenu.Item(LocalizationService.T("Menu_RemindThisEvening", ReminderText.Time(evening)), null, () => SetReminder(new NoteReminder { At = evening })));
        }
        var morning = now.Date.AddDays(1).AddHours(9);
        sub.Items.Add(AppMenu.Item(LocalizationService.T("Menu_RemindTomorrowMorning", ReminderText.Time(morning)), null, () => SetReminder(new NoteReminder { At = morning })));
        sub.Items.Add(AppMenu.Item(LocalizationService.T("Menu_RemindPickTime"), "alarm-clock", PickReminderTime));
        if (_note.Reminder != null)
        {
            sub.Items.Add(AppMenu.Separator());
            sub.Items.Add(AppMenu.Item(LocalizationService.T("Reminder_Remove"), "bell-off", () => SetReminder(null)));
        }
        return sub;
    }

    private void PickReminderTime()
    {
        var dialog = new ReminderDialog(_note.Reminder, DateTime.Now, _currentSkin) { Owner = this };
        dialog.ShowDialog();
        if (dialog.Result == ReminderDialog.Outcome.Set) SetReminder(dialog.Reminder);
        else if (dialog.Result == ReminderDialog.Outcome.Removed) SetReminder(null);
    }

    private void SetReminder(NoteReminder? reminder)
    {
        _note.Reminder = reminder;
        UpdateReminderBadge();
        RequestSave(isTyping: false);
        if (reminder != null && NoteSchedule.NextDue(reminder) is { } due)
        {
            ShowStatus("bell", LocalizationService.T("Status_ReminderSet", ReminderText.When(due, DateTime.Now)), _inkEmerald);
        }
        App.Instance?.NotifyScheduleChanged();
    }

    /// <summary>The reminder is due: move it on (or use it up), bring the note forward over everything and let it glow.</summary>
    public void FireReminder(DateTime now)
    {
        if (_note.Reminder == null) return;
        _note.Reminder = NoteSchedule.AfterFiring(_note.Reminder, now);
        IsReminding = true;
        TxtReminderBanner.Text = LocalizationService.T("Reminder_Banner", ReminderText.Time(now));
        TxtReminderSnooze.Text = LocalizationService.T("Reminder_SnoozeButton", SnoozeMinutes);
        BtnReminderSnooze.ToolTip = LocalizationService.T("Tooltip_ReminderSnooze", SnoozeMinutes);
        BtnReminderDone.ToolTip = LocalizationService.T("Tooltip_ReminderDone");
        ReminderGlow.Color = _currentTheme.GlowBrush.Color;
        ReminderBanner.Background = _currentTheme.BgBrush; // opaque: some skins' input fill is see-through
        ReminderBanner.Visibility = Visibility.Visible;
        MakeRoomForBanner(true);
        // a gentle pulse for about a minute, then a steady glow (no animation keeps running after that)
        ReminderGlow.BeginAnimation(System.Windows.Media.Effects.DropShadowEffect.OpacityProperty, new DoubleAnimation(0.25, 1.0, TimeSpan.FromSeconds(0.9))
        {
            AutoReverse = true,
            RepeatBehavior = new RepeatBehavior(32),
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        }.AtFps(20));

        _desktopWindowManager.SetFloating(true, _note.PinMode);
        ShowWithoutFocus();
        UpdateReminderBadge();
        SaveNoteState(); // right away: at startup this runs before the window has loaded, where RequestSave does nothing
    }

    /// <summary>The banner sits at the top of the note body: the text, tasks or copy rows move down below it meanwhile.</summary>
    private void MakeRoomForBanner(bool show)
    {
        double top = 0;
        if (show)
        {
            ReminderBanner.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            top = ReminderBanner.DesiredSize.Height + 8;
        }
        foreach (var container in new FrameworkElement[] { TextModeContainer, ChecklistModeContainer, CopyModeContainer })
        {
            container.Margin = new Thickness(0, top, 0, 0);
        }
        RefreshSkinArtAfterLayout();
    }

    private int SnoozeMinutes => Math.Clamp(_settingsService.Settings.SnoozeMinutes, 1, 240);

    private void BtnReminderSnooze_Click(object sender, RoutedEventArgs e)
    {
        var reminder = _note.Reminder ?? new NoteReminder();
        reminder.SnoozeUntil = DateTime.Now.AddMinutes(SnoozeMinutes);
        _note.Reminder = reminder;
        EndReminding();
        App.Instance?.NotifyScheduleChanged();
    }

    private void BtnReminderDone_Click(object sender, RoutedEventArgs e) => EndReminding();

    private void EndReminding()
    {
        IsReminding = false;
        ReminderGlow.BeginAnimation(System.Windows.Media.Effects.DropShadowEffect.OpacityProperty, null);
        ReminderBanner.Visibility = Visibility.Collapsed;
        MakeRoomForBanner(false);
        _desktopWindowManager.SetFloating(IsFloating, _note.PinMode);
        UpdateReminderBadge();
        RequestSave(isTyping: false);
    }

    /// <summary>Bell and time in the footer while a reminder is set.</summary>
    private void UpdateReminderBadge()
    {
        if (ReminderBadge == null) return;
        if (NoteSchedule.NextDue(_note.Reminder) is { } due)
        {
            var now = DateTime.Now;
            ReminderBadge.Visibility = Visibility.Visible;
            TxtReminderBadge.Text = ReminderText.Short(due, now);
            ReminderBadge.ToolTip = LocalizationService.T("Tooltip_ReminderBadge", ReminderText.Describe(_note.Reminder!, now));
        }
        else
        {
            ReminderBadge.Visibility = Visibility.Collapsed;
        }
    }

    // ---------------------------------------------------------------- daily checklists

    /// <summary>"Repeat Daily" in the ⋯ menu of a checklist.</summary>
    private void ToggleRepeatDaily()
    {
        _note.RepeatDaily = !_note.RepeatDaily;
        if (_note.RepeatDaily)
        {
            _note.DailyDay = NoteSchedule.DayOf(DateTime.Now, _settingsService.Settings.DayStartHour);
            _note.Streak = 0;
            ShowStatus("repeat", LocalizationService.T("Status_RepeatDaily", DayStartText), _inkEmerald);
        }
        UpdateStreakBadge();
        RequestSave(isTyping: false);
    }

    private string DayStartText => ReminderText.Time(DateTime.Today.AddHours(Math.Clamp(_settingsService.Settings.DayStartHour, 0, 23)));

    /// <summary>A new day has started: untick every task of a "Repeat Daily" checklist and carry the streak on.</summary>
    public void ApplyDailyReset(DateTime now)
    {
        if (!_note.RepeatDaily) return;
        _note.Checklist = new List<TodoCheckItem>(_checklistItems); // the ticks as they are on screen
        if (!NoteSchedule.ResetDaily(_note, now, _settingsService.Settings.DayStartHour)) return;
        _checklistItems.Clear();
        foreach (var item in _note.Checklist) _checklistItems.Add(item);
        UpdateChecklistProgress();
        SaveNoteState(); // a real edit: after the night's pause yesterday's ticks are kept as an earlier version
    }

    /// <summary>Repeat icon, or a flame with the streak once there is one.</summary>
    private void UpdateStreakBadge()
    {
        if (StreakBadge == null) return;
        bool show = _note.RepeatDaily && _note.ViewMode == NoteViewMode.Checklist;
        StreakBadge.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;
        bool allDone = _checklistItems.Count > 0 && _checklistItems.All(i => i.IsDone);
        int streak = _note.Streak + (allDone ? 1 : 0);
        IconStreak.IconKey = streak > 0 ? "flame" : "repeat";
        IconStreak.Foreground = streak > 0 ? _inkAmber : _inkMuted;
        TxtStreak.Text = streak > 0 ? streak.ToString() : "";
        StreakBadge.ToolTip = LocalizationService.T("Tooltip_Streak", DayStartText, streak);
    }

    /// <summary>Called by the app's clock: day names in the footer change at midnight.</summary>
    public void RefreshTimeBadges()
    {
        UpdateReminderBadge();
        UpdateStreakBadge();
    }

    private string LinkedAppDisplayName => string.IsNullOrWhiteSpace(_note.LinkedAppName)
        ? Path.GetFileNameWithoutExtension(_note.LinkedApp)
        : _note.LinkedAppName;

    private static string ShortName(string text, int max) => text.Length <= max ? text : text.Substring(0, max - 1).TrimEnd() + "…";

    /// <summary>Shows the note on top without taking the focus from the program in front (app-linked notes).</summary>
    public void ShowWithoutFocus()
    {
        if (!IsVisible)
        {
            ShowActivated = false;
            try { Show(); }
            finally { ShowActivated = true; }
        }
        _desktopWindowManager.RaiseWithoutActivating();
    }

    /// <summary>"Show Only With" in the ⋯ menu: Always, then every program with an open window (filled when opened).</summary>
    private MenuItem BuildAppLinkMenu()
    {
        var sub = AppMenu.Sub(LocalizationService.T("Menu_ShowOnlyWith"), "app-window");
        sub.ToolTip = LocalizationService.T("Tooltip_ShowOnlyWith");
        sub.Items.Add(AppMenu.Item(LocalizationService.T("Menu_LinkAlways"), null, () => SetAppLink(null), isChecked: !_note.IsAppLinked));
        sub.Items.Add(AppMenu.Item(LocalizationService.T("Menu_ChooseProgram"), "search", ChooseProgram));
        sub.Items.Add(AppMenu.Separator());
        // looking at every window takes a moment, so only when the submenu is opened
        var loading = AppMenu.Item("…", null, null, MenuTone.Muted, isEnabled: false);
        sub.Items.Add(loading);
        bool filled = false;
        sub.SubmenuOpened += (s, e) =>
        {
            if (filled || !ReferenceEquals(e.OriginalSource, sub)) return;
            filled = true;
            sub.Items.Remove(loading);

            var programs = ProgramWindows.ListOpenPrograms();
            if (_note.IsAppLinked && !programs.Any(p => AppLink.Matches(_note.LinkedApp, p.ExeName)))
            {
                programs.Insert(0, new OpenProgram(AppLink.Normalize(_note.LinkedApp), LinkedAppDisplayName)); // linked, not running now
            }
            if (programs.Count == 0)
            {
                sub.Items.Add(AppMenu.Item(LocalizationService.T("Menu_NoOtherPrograms"), null, null, MenuTone.Muted, isEnabled: false));
            }
            foreach (var program in programs)
            {
                var item = AppMenu.Item(program.DisplayName.Replace("_", "__"), null, () => SetAppLink(program),
                    isChecked: AppLink.Matches(_note.LinkedApp, program.ExeName));
                item.ToolTip = program.ExeName;
                sub.Items.Add(item);
            }
        };
        return sub;
    }

    /// <summary>"Choose a Program…": search open and installed programs, or browse for one.</summary>
    private void ChooseProgram()
    {
        var picker = new ProgramPickerDialog(_currentSkin, _note.LinkedApp) { Owner = this };
        if (picker.ShowDialog() == true && picker.Chosen != null) SetAppLink(picker.Chosen);
    }

    private void SetAppLink(OpenProgram? program)
    {
        _note.LinkedApp = program == null ? "" : AppLink.Normalize(program.ExeName);
        _note.LinkedAppName = program?.DisplayName ?? "";
        UpdatePinModeUI(_note.PinMode);
        RequestSave(isTyping: false);
        if (program != null)
        {
            ShowStatus("app-window", LocalizationService.T("Status_LinkedTo", ShortName(LinkedAppDisplayName, 22)), _inkEmerald);
        }
    }

    private void UpdateLockUI(bool isLocked)
    {
        _note.IsLocked = isLocked;
        UpdateWaxSeal(animate: _isLoaded); // living Medieval notes: the seal is pressed on (or lifted off) when locking
        if (SketchCanvas != null && _isLoaded) ApplySketchTool(); // a locked drawing can't be changed
        if (TxtTitle != null) TxtTitle.IsReadOnly = isLocked;
        if (TxtContent != null) TxtContent.IsReadOnly = isLocked;
        // checklist tasks and copy rows: text read-only, delete buttons off (ticking tasks off stays possible)
        Resources["NoteItemsReadOnly"] = isLocked;
        Resources["NoteItemsEditable"] = !isLocked;
        if (TxtNewTask != null) TxtNewTask.IsEnabled = !isLocked;
        if (TxtNewCopyItem != null) TxtNewCopyItem.IsEnabled = !isLocked;
        if (ResizeOverlayGrid != null)
        {
            ResizeOverlayGrid.IsHitTestVisible = !isLocked;
        }

        if (IconLock != null)
        {
            IconLock.IconKey = isLocked ? "lock" : "unlock";
            IconLock.Foreground = isLocked ? _inkAmber : _inkMuted;
        }
        if (LockBadge != null)
        {
            LockBadge.Visibility = isLocked ? Visibility.Visible : Visibility.Collapsed;
        }
        // A locked note cannot be deleted; the tooltip says why (shown although the button is disabled)
        if (BtnClose != null)
        {
            BtnClose.IsEnabled = !isLocked;
            ToolTipService.SetShowOnDisabled(BtnClose, true);
            BtnClose.ToolTip = LocalizationService.T(isLocked ? "Tooltip_UnlockToDelete" : "Tooltip_DeleteNote");
        }
        if (BtnLock != null)
        {
            BtnLock.ToolTip = isLocked ? LocalizationService.T("Tooltip_UnlockNote") : LocalizationService.T("Tooltip_LockNote");
        }
    }

    private void UpdateModifiedTime()
    {
        var elapsed = DateTime.Now - _note.ModifiedAt;
        if (elapsed.TotalMinutes < 1)
        {
            TxtModifiedTime.Text = LocalizationService.T("Time_JustNow");
        }
        else if (elapsed.TotalMinutes < 60)
        {
            TxtModifiedTime.Text = LocalizationService.T("Time_MinutesAgo", (int)elapsed.TotalMinutes);
        }
        else if (elapsed.TotalHours < 24)
        {
            TxtModifiedTime.Text = LocalizationService.T("Time_HoursAgo", (int)elapsed.TotalHours);
        }
        else
        {
            TxtModifiedTime.Text = _note.ModifiedAt.ToString("MMM d");
        }
    }

    private void ShowTypingIndicator()
    {
        if (!_isLoaded) return;
        _savedStatusResetTimer?.Stop();

        TxtModifiedTime.Visibility = Visibility.Collapsed;
        TypingIndicatorContainer.Visibility = Visibility.Visible;
        IconTypingStatus.IconKey = "pen-line";
        IconTypingStatus.Foreground = _currentGlowBrush;
        TxtTypingStatus.Text = LocalizationService.T("Status_Typing");
        TxtTypingStatus.Foreground = _currentGlowBrush;
    }

    private void ShowSavedIndicator() => ShowStatus("check", LocalizationService.T("Status_Saved"), _inkEmerald);

    /// <summary>A short message in the footer (e.g. "Saved"), replaced by the modified time again after a moment.</summary>
    private void ShowStatus(string iconKey, string text, Brush brush)
    {
        if (!_isLoaded) return;
        _savedStatusResetTimer?.Stop();

        TxtModifiedTime.Visibility = Visibility.Collapsed;
        TypingIndicatorContainer.Visibility = Visibility.Visible;
        IconTypingStatus.IconKey = iconKey;
        IconTypingStatus.Foreground = brush;
        TxtTypingStatus.Text = text;
        TxtTypingStatus.Foreground = brush;

        _savedStatusResetTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(1200)
        };
        _savedStatusResetTimer.Tick += (s, e) =>
        {
            _savedStatusResetTimer.Stop();
            TypingIndicatorContainer.Visibility = Visibility.Collapsed;
            TxtModifiedTime.Visibility = Visibility.Visible;
            UpdateModifiedTime();
        };
        _savedStatusResetTimer.Start();
    }

    /// <summary>The save failed (file locked, read-only, disk full ...): say so instead of "Saved" and try again shortly.</summary>
    private void ShowSaveFailedIndicator()
    {
        if (!_isLoaded) return;
        _savedStatusResetTimer?.Stop();
        var danger = TryFindResource("SkinDangerBrush") as Brush ?? Brushes.OrangeRed;

        TxtModifiedTime.Visibility = Visibility.Collapsed;
        TypingIndicatorContainer.Visibility = Visibility.Visible;
        IconTypingStatus.IconKey = "refresh-cw";
        IconTypingStatus.Foreground = danger;
        TxtTypingStatus.Text = LocalizationService.T("Status_SaveFailed");
        TxtTypingStatus.Foreground = danger;
    }

    private DispatcherTimer? _saveRetryTimer;

    private void ScheduleSaveRetry()
    {
        if (_saveRetryTimer == null)
        {
            _saveRetryTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            _saveRetryTimer.Tick += (s, e) =>
            {
                _saveRetryTimer.Stop();
                SaveNoteState();
            };
        }
        _saveRetryTimer.Stop();
        _saveRetryTimer.Start();
    }

    /// <summary>Writes any change still waiting on the save debounce or a retry (called on app exit).</summary>
    public void FlushPendingSave()
    {
        if (_saveDebounceTimer?.IsEnabled == true || _saveRetryTimer?.IsEnabled == true)
        {
            _saveDebounceTimer?.Stop();
            _saveRetryTimer?.Stop();
            SaveNoteState();
        }
    }

    private void RequestSave(bool isTyping = true)
    {
        if (!_isLoaded) return;
        if (isTyping)
        {
            ShowTypingIndicator();
        }
        _saveDebounceTimer?.Stop();
        _saveDebounceTimer?.Start();
    }

    /// <summary>Moves the window to a position in physical pixels (the saved position follows via LocationChanged).</summary>
    public void MoveToScreenPosition(int x, int y)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        Win32Api.SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, Win32Api.SWP_NOSIZE | Win32Api.SWP_NOZORDER | Win32Api.SWP_NOACTIVATE);
    }

    public Win32Api.RECT GetWindowScreenRect()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero && Win32Api.GetWindowRect(hwnd, out var rect))
        {
            return rect;
        }

        var source = PresentationSource.FromVisual(this);
        if (source?.CompositionTarget != null)
        {
            var matrix = source.CompositionTarget.TransformToDevice;
            var topLeft = matrix.Transform(new Point(Left, Top));
            var bottomRight = matrix.Transform(new Point(Left + Width, Top + Height));
            return new Win32Api.RECT((int)topLeft.X, (int)topLeft.Y, (int)bottomRight.X, (int)bottomRight.Y);
        }

        return new Win32Api.RECT(
            (int)Left,
            (int)Top,
            (int)(Left + Width),
            (int)(Top + Height)
        );
    }

    /// <summary>Writes the note. Returns false when the save failed (the note then says so and retries).</summary>
    public bool SaveNoteState()
    {
        _note.Title = TxtTitle.Text;
        _note.Content = TxtContent.Text;
        _note.Checklist = new List<TodoCheckItem>(_checklistItems);
        _note.CopyList = new List<CopySnippetItem>(_copyItems);
        _note.Sketch = SketchData.ToBase64(SketchCanvas.Strokes);
        _note.IsChecklistMode = (_note.ViewMode == NoteViewMode.Checklist);
        _note.X = Left;
        _note.Y = Top;
        _note.Width = Width;
        _note.Height = Height;
        _note.Opacity = _userConfiguredOpacity;
        // _note.FontSize is the unscaled size; it is changed only in SetFontSize().
        // Clicking into a note and out again, or moving it, used to make it "modified just now"
        string content = ContentFingerprint();
        bool edited = content != _savedContent;
        if (edited)
        {
            // The first edit after a pause: keep the note as it was before this round of edits ("Earlier Versions")
            if (_lastSavedVersion != null && DateTime.Now - _note.ModifiedAt >= NoteHistoryService.EditPause)
            {
                NoteHistoryService.AddVersion(_note.Id, _lastSavedVersion);
            }
            _note.ModifiedAt = DateTime.Now;
            _savedContent = content;
            _lastSavedVersion = TakeVersion();
        }
        StampStyleChange(); // colour, theme, lock, reminder... changed: ChangedAt (sync)

        if (_storageService.UpdateNote(_note))
        {
            _saveRetryTimer?.Stop();
            ShowSavedIndicator();
            if (edited && _isLoaded) GlitchIfLiving(); // living Cyberpunk: a glitch when an edit is saved
            return true;
        }
        ShowSaveFailedIndicator();
        ScheduleSaveRetry();
        return false;
    }

    /// <summary>
    /// Brings back an earlier version. The note as it is right now is kept as a version first, so the restore itself
    /// can be undone from the same list.
    /// </summary>
    private void RestoreVersion(NoteVersion version)
    {
        if (_note.IsLocked) return;
        SaveNoteState(); // edits still waiting for the save debounce belong to the current version
        NoteHistoryService.AddVersion(_note.Id, TakeVersion());

        TxtTitle.Text = version.Title;
        TxtContent.Text = version.Content;
        _checklistItems.Clear();
        foreach (var item in version.Checklist) _checklistItems.Add(new TodoCheckItem { Text = item.Text, IsDone = item.IsDone });
        _copyItems.Clear();
        foreach (var item in version.CopyList) _copyItems.Add(new CopySnippetItem { Text = item.Text });
        SetSketchStrokes(SketchData.FromBase64(version.Sketch));
        UpdateViewMode(version.ViewMode);

        if (SaveNoteState())
        {
            ShowStatus("undo-2", LocalizationService.T("Status_VersionRestored"), _inkEmerald);
        }
    }

    /// <summary>"Earlier Versions" in the ⋯ menu: when, the start of the text, the whole version as a tooltip; click restores.</summary>
    private MenuItem BuildHistoryMenu()
    {
        var sub = AppMenu.Sub(LocalizationService.T("Menu_EarlierVersions"), "undo-2");
        if (_note.IsLocked)
        {
            // restoring changes the text, which a locked note does not allow
            sub.IsEnabled = false;
            ToolTipService.SetShowOnDisabled(sub, true);
            sub.ToolTip = LocalizationService.T("History_Locked");
            return sub;
        }

        var versions = NoteHistoryService.GetVersions(_note.Id);
        if (versions.Count == 0)
        {
            sub.Items.Add(AppMenu.Item(LocalizationService.T("Menu_NoEarlierVersions"), null, null, MenuTone.Muted, isEnabled: false));
            return sub;
        }
        foreach (var version in versions)
        {
            var item = AppMenu.Item($"{VersionTime(version.SavedAt)}   {VersionPreview(version)}", null, () => RestoreVersion(version));
            item.ToolTip = VersionText(version);
            sub.Items.Add(item);
        }
        return sub;
    }

    private static string VersionTime(DateTime at)
    {
        var culture = System.Globalization.CultureInfo.GetCultureInfo(LocalizationService.Instance.CurrentLanguage == "de" ? "de-DE" : "en-US");
        string time = at.ToString("t", culture);
        if (at.Date == DateTime.Today) return LocalizationService.T("History_Today", time);
        if (at.Date == DateTime.Today.AddDays(-1)) return LocalizationService.T("History_Yesterday", time);
        return at.ToString("d MMM", culture) + " " + time;
    }

    /// <summary>The start of the version's text, on one line (underscores doubled: a single one would be read as an access key).</summary>
    private static string VersionPreview(NoteVersion v)
    {
        string text = v.ViewMode switch
        {
            NoteViewMode.Checklist => string.Join(", ", v.Checklist.Select(i => i.Text)),
            NoteViewMode.CopyCompartments => string.Join(" | ", v.CopyList.Select(i => i.Text)),
            _ => v.Content,
        };
        if (string.IsNullOrWhiteSpace(text)) text = v.Title;
        text = string.Join(" ", (text ?? "").Split(new[] { '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries)).Trim();
        if (text.Length == 0) return LocalizationService.T("History_Empty");
        if (text.Length > 40) text = text.Substring(0, 39).TrimEnd() + "…";
        return text.Replace("_", "__");
    }

    /// <summary>The whole version for the tooltip (title, then text, tasks or copy rows).</summary>
    private static string VersionText(NoteVersion v)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(v.Title)) sb.AppendLine(v.Title.Trim()).AppendLine();
        switch (v.ViewMode)
        {
            case NoteViewMode.Checklist:
                foreach (var item in v.Checklist) sb.AppendLine((item.IsDone ? "☑ " : "☐ ") + item.Text);
                break;
            case NoteViewMode.CopyCompartments:
                foreach (var item in v.CopyList) sb.AppendLine(item.Text);
                break;
            default:
                sb.Append(v.Content);
                break;
        }
        string text = sb.ToString().TrimEnd();
        if (text.Length == 0) return LocalizationService.T("History_Empty");
        return text.Length <= 700 ? text : text.Substring(0, 700) + "…";
    }

    // Window Dragging
    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed && !_note.IsLocked)
        {
            _desktopWindowManager.BringToFront();
            _desktopWindowManager.StartDrag();
            try
            {
                DragMove();
            }
            catch { }
            _desktopWindowManager.EndDrag();
            RequestSave(isTyping: false);
        }
    }

    private void OnWindowPositionChanged(object? sender, EventArgs e)
    {
        RequestSave(isTyping: false);
    }

    private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateSkinGeometry();
        RequestSave(isTyping: false);
    }

    // User interactions / Text Input
    private void TxtTitle_TextChanged(object sender, TextChangedEventArgs e)
    {
        TxtTitlePlaceholder.Visibility = string.IsNullOrEmpty(TxtTitle.Text) ? Visibility.Visible : Visibility.Collapsed;
        RequestSave(isTyping: true);
        if (_currentSkin.ArtShowsTitle) RepaintArtForTitle();
    }

    private DispatcherTimer? _titleArtTimer;

    /// <summary>The Blueprint title block and the Ink &amp; Washi seal show the title: repaint once typing pauses.</summary>
    private void RepaintArtForTitle()
    {
        if (_titleArtTimer == null)
        {
            _titleArtTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            _titleArtTimer.Tick += (s, e) =>
            {
                _titleArtTimer.Stop();
                UpdateSkinGeometry();
            };
        }
        _titleArtTimer.Stop();
        _titleArtTimer.Start();
    }

    // ---------------------------------------------------------------- Terminal: blinking block cursor

    private DispatcherTimer? _cursorTimer;

    /// <summary>The footer's block cursor blinks only while the note has focus; otherwise it stays lit and nothing runs.</summary>
    private void UpdateBlockCursor()
    {
        if (BlockCursor == null) return;
        bool show = _currentSkin.BlockCursor;
        BlockCursor.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        BlockCursor.Opacity = 1;
        if (show && IsActive)
        {
            if (_cursorTimer == null)
            {
                _cursorTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(530) };
                _cursorTimer.Tick += (s, e) => BlockCursor.Opacity = BlockCursor.Opacity > 0.5 ? 0 : 1;
            }
            _cursorTimer.Start();
        }
        else
        {
            _cursorTimer?.Stop();
        }
    }

    private void TxtContent_TextChanged(object sender, TextChangedEventArgs e)
    {
        TxtContentPlaceholder.Visibility = string.IsNullOrEmpty(TxtContent.Text) ? Visibility.Visible : Visibility.Collapsed;
        RequestSave(isTyping: true);
    }

    private void TxtTitle_GotFocus(object sender, RoutedEventArgs e)
    {
        _desktopWindowManager.BringToFront();
        TxtTitlePlaceholder.Visibility = Visibility.Collapsed;
    }

    private void TxtTitle_LostFocus(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(TxtTitle.Text))
        {
            TxtTitlePlaceholder.Visibility = Visibility.Visible;
        }
        SaveNoteState();
    }

    private void TxtContent_GotFocus(object sender, RoutedEventArgs e)
    {
        _desktopWindowManager.BringToFront();
        TxtContentPlaceholder.Visibility = Visibility.Collapsed;
    }

    private void TxtContent_LostFocus(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(TxtContent.Text))
        {
            TxtContentPlaceholder.Visibility = Visibility.Visible;
        }
        SaveNoteState();
    }

    private void Input_GotFocus(object sender, RoutedEventArgs e)
    {
        _desktopWindowManager.BringToFront();
    }

    private void Input_LostFocus(object sender, RoutedEventArgs e)
    {
        SaveNoteState();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.C)
        {
            CopyAllContent();
            e.Handled = true;
        }
    }

    // Header Mode Buttons
    private void BtnTextMode_Click(object sender, RoutedEventArgs e)
    {
        UpdateViewMode(NoteViewMode.Text);
        RequestSave();
    }

    private void BtnChecklistMode_Click(object sender, RoutedEventArgs e)
    {
        if (_checklistItems.Count == 0 && !string.IsNullOrWhiteSpace(TxtContent.Text))
        {
            var lines = TxtContent.Text.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var line in lines)
            {
                if (!string.IsNullOrWhiteSpace(line))
                {
                    _checklistItems.Add(new TodoCheckItem { Text = line.Trim(), IsDone = false });
                }
            }
        }
        UpdateViewMode(NoteViewMode.Checklist);
        RequestSave();
    }

    private void BtnCopyMode_Click(object sender, RoutedEventArgs e)
    {
        if (_copyItems.Count == 0 && !string.IsNullOrWhiteSpace(TxtContent.Text))
        {
            var lines = TxtContent.Text.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var line in lines)
            {
                if (!string.IsNullOrWhiteSpace(line))
                {
                    _copyItems.Add(new CopySnippetItem { Text = line.Trim() });
                }
            }
        }
        UpdateViewMode(NoteViewMode.CopyCompartments);
        RequestSave();
    }

    // Header Action Buttons
    private void BtnNewNote_Click(object sender, RoutedEventArgs e)
    {
        // Smart placement: spawn docked to the right of current note
        double screenRight = SystemParameters.WorkArea.Right;
        double screenBottom = SystemParameters.WorkArea.Bottom;

        double targetX = Left + Width + 14;
        double targetY = Top;

        // If it goes off-screen to the right, place to the left or cascade downward
        if (targetX + Width > screenRight)
        {
            if (Left - Width - 14 >= SystemParameters.WorkArea.Left)
            {
                targetX = Left - Width - 14;
            }
            else
            {
                targetX = Math.Max(SystemParameters.WorkArea.Left + 20, Left + 30);
                targetY = Top + 35;
                if (targetY + Height > screenBottom)
                {
                    targetY = Math.Max(SystemParameters.WorkArea.Top + 20, Top - 35);
                }
            }
        }

        var newNote = new NoteItem
        {
            Id = Guid.NewGuid(),
            Title = "",
            Content = "",
            X = targetX,
            Y = targetY,
            Width = Width,
            Height = Height,
            ColorKey = _note.ColorKey,
            SkinKey = _note.SkinKey,
            RuneKey = _note.RuneKey,
            PinMode = _note.PinMode,
            ViewMode = _note.ViewMode,
            FontSize = _note.FontSize,
            Opacity = _note.Opacity,
            CreatedAt = DateTime.Now,
            ModifiedAt = DateTime.Now
        };
        _storageService.AddNote(newNote);
        _onSpawnNewNote(newNote);
    }

    private void BtnPinMode_Click(object sender, RoutedEventArgs e)
    {
        var nextMode = _note.PinMode == NotePinMode.DesktopStuck ? NotePinMode.AlwaysOnTop : NotePinMode.DesktopStuck;
        UpdatePinModeUI(nextMode);
        RequestSave();
    }

    private void BtnColorPicker_Click(object sender, RoutedEventArgs e)
    {
        ColorPopup.IsOpen = !ColorPopup.IsOpen;
    }

    private void ColorPopup_Opened(object? sender, EventArgs e)
    {
        // Parse current theme into HSV
        UpdateSkinButtons();
        UpdateColorPopupSections();

        var theme = NoteColorTheme.Get(_note.ColorKey);
        try
        {
            var color = (Color)ColorConverter.ConvertFromString(theme.PrimaryHex);
            RgbToHsv(color, out _currentHue, out _currentSat, out _currentVal);
        }
        catch
        {
            _currentHue = 25.0;
            _currentSat = 0.90;
            _currentVal = 0.95;
        }

        _suppressTransparencyEvents = true;
        try
        {
            if (SliderActiveOpacity != null)
            {
                SliderActiveOpacity.Value = Math.Round(_userConfiguredOpacity * 100);
            }
            if (TxtActiveOpacityPercent != null)
            {
                TxtActiveOpacityPercent.Text = $"{(int)Math.Round(_userConfiguredOpacity * 100)}%";
            }
            if (ChkUnfocusedDim != null)
            {
                ChkUnfocusedDim.IsChecked = _settingsService.Settings.EnableUnfocusedTransparency;
            }
            if (SliderUnfocusedOpacity != null)
            {
                SliderUnfocusedOpacity.Value = Math.Round(_settingsService.Settings.UnfocusedOpacity * 100);
                SliderUnfocusedOpacity.IsEnabled = _settingsService.Settings.EnableUnfocusedTransparency;
            }
            if (TxtUnfocusedOpacityPercent != null)
            {
                TxtUnfocusedOpacityPercent.Text = $"{(int)Math.Round(_settingsService.Settings.UnfocusedOpacity * 100)}%";
            }
            if (UnfocusedOpacityControlsPanel != null)
            {
                UnfocusedOpacityControlsPanel.Opacity = _settingsService.Settings.EnableUnfocusedTransparency ? 1.0 : 0.4;
            }
        }
        finally
        {
            _suppressTransparencyEvents = false;
        }

        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            UpdateSatValDisplay();
            UpdateHueDisplay();
            UpdateColorFromHsv();
        });
    }

    private void SkinButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string skinKey)
        {
            ApplySkin(skinKey);
            UpdateSkinButtons();
            UpdateColorPopupSections();
            RequestSave(isTyping: false);
        }
    }

    private void ColorSwatch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string colorKey)
        {
            ApplyTheme(colorKey);
            ColorPopup.IsOpen = false;
            RequestSave(isTyping: false);
        }
    }

    // 2D Saturation / Value Picker Events
    private void SatValPicker_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            _isDraggingSatVal = true;
            SatValPickerGrid.CaptureMouse();
            UpdateSatValFromPoint(e.GetPosition(SatValPickerGrid));
        }
    }

    private void SatValPicker_MouseMove(object sender, MouseEventArgs e)
    {
        if (_isDraggingSatVal && e.LeftButton == MouseButtonState.Pressed)
        {
            UpdateSatValFromPoint(e.GetPosition(SatValPickerGrid));
        }
    }

    private void SatValPicker_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_isDraggingSatVal)
        {
            _isDraggingSatVal = false;
            SatValPickerGrid.ReleaseMouseCapture();
        }
    }

    private void UpdateSatValFromPoint(Point p)
    {
        double w = Math.Max(1, SatValPickerGrid.ActualWidth);
        double h = Math.Max(1, SatValPickerGrid.ActualHeight);

        _currentSat = Math.Clamp(p.X / w, 0.0, 1.0);
        _currentVal = Math.Clamp(1.0 - (p.Y / h), 0.0, 1.0);

        UpdateSatValDisplay();
        UpdateColorFromHsv();
    }

    private void UpdateSatValDisplay()
    {
        double w = Math.Max(1, SatValPickerGrid.ActualWidth);
        double h = Math.Max(1, SatValPickerGrid.ActualHeight);

        Canvas.SetLeft(SatValThumb, _currentSat * w);
        Canvas.SetTop(SatValThumb, (1.0 - _currentVal) * h);

        var pureHueColor = HsvToRgb(_currentHue, 1.0, 1.0);
        HueBaseRect.Fill = new SolidColorBrush(pureHueColor);
    }

    // Hue Bar Events
    private void HueBar_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            _isDraggingHue = true;
            HueBarGrid.CaptureMouse();
            UpdateHueFromPoint(e.GetPosition(HueBarGrid));
        }
    }

    private void HueBar_MouseMove(object sender, MouseEventArgs e)
    {
        if (_isDraggingHue && e.LeftButton == MouseButtonState.Pressed)
        {
            UpdateHueFromPoint(e.GetPosition(HueBarGrid));
        }
    }

    private void HueBar_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_isDraggingHue)
        {
            _isDraggingHue = false;
            HueBarGrid.ReleaseMouseCapture();
        }
    }

    private void UpdateHueFromPoint(Point p)
    {
        double w = Math.Max(1, HueBarGrid.ActualWidth);
        double ratio = Math.Clamp(p.X / w, 0.0, 1.0);
        _currentHue = ratio * 360.0;
        if (_currentHue >= 360.0) _currentHue = 0.0;

        UpdateHueDisplay();
        UpdateSatValDisplay();
        UpdateColorFromHsv();
    }

    private void UpdateHueDisplay()
    {
        double w = Math.Max(1, HueBarGrid.ActualWidth);
        Canvas.SetLeft(HueThumb, (_currentHue / 360.0) * w);
    }

    private void UpdateColorFromHsv()
    {
        var color = HsvToRgb(_currentHue, _currentSat, _currentVal);
        string hex = $"#{color.R:X2}{color.G:X2}{color.B:X2}";

        _suppressHexChanged = true;
        if (TxtCustomHex != null) TxtCustomHex.Text = hex;
        _suppressHexChanged = false;

        if (CustomColorPreview != null)
        {
            CustomColorPreview.Background = new SolidColorBrush(color);
        }
    }

    private void TxtCustomHex_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressHexChanged || CustomColorPreview == null || TxtCustomHex == null) return;
        string hex = TxtCustomHex.Text.Trim();
        if (!hex.StartsWith("#")) hex = "#" + hex;
        if (hex.Length == 7)
        {
            try
            {
                var color = (Color)ColorConverter.ConvertFromString(hex);
                CustomColorPreview.Background = new SolidColorBrush(color);
                RgbToHsv(color, out _currentHue, out _currentSat, out _currentVal);
                UpdateSatValDisplay();
                UpdateHueDisplay();
            }
            catch { }
        }
    }

    private void BtnApplyCustomColor_Click(object sender, RoutedEventArgs e)
    {
        string hex = TxtCustomHex.Text.Trim();
        if (!hex.StartsWith("#")) hex = "#" + hex;
        ApplyTheme(hex);
        ColorPopup.IsOpen = false;
        RequestSave(isTyping: false);
    }

    private static Color HsvToRgb(double hue, double saturation, double value)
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

    private static void RgbToHsv(Color color, out double hue, out double saturation, out double value)
    {
        double r = color.R / 255.0;
        double g = color.G / 255.0;
        double b = color.B / 255.0;

        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double delta = max - min;

        value = max;
        saturation = max == 0 ? 0 : delta / max;

        if (delta == 0)
        {
            hue = 0;
        }
        else if (max == r)
        {
            hue = (60 * ((g - b) / delta) + 360) % 360;
        }
        else if (max == g)
        {
            hue = (60 * ((b - r) / delta) + 120) % 360;
        }
        else
        {
            hue = (60 * ((r - g) / delta) + 240) % 360;
        }
    }

    private void BtnLock_Click(object sender, RoutedEventArgs e)
    {
        UpdateLockUI(!_note.IsLocked);
        RequestSave(isTyping: false);
    }

    private void BtnMore_Click(object sender, RoutedEventArgs e)
    {
        var settings = _settingsService.Settings;
        var menu = AppMenu.Create();

        // Font size
        var fontMenu = AppMenu.Sub(LocalizationService.T("Menu_FontSize", $"{_note.FontSize:F0}"), "type");
        fontMenu.Items.Add(AppMenu.Item(LocalizationService.T("Menu_IncreaseFontSize"), "plus", () => AdjustFontSize(2)));
        fontMenu.Items.Add(AppMenu.Item(LocalizationService.T("Menu_DecreaseFontSize"), "minus", () => AdjustFontSize(-2)));
        fontMenu.Items.Add(AppMenu.Item(LocalizationService.T("Menu_ResetFontSize"), "undo-2", () => SetFontSize(16)));
        menu.Items.Add(fontMenu);

        // Opacity
        var opacityMenu = AppMenu.Sub(LocalizationService.T("Menu_OpacityHeader", (int)(_userConfiguredOpacity * 100)), "eye");
        foreach (var (key, value) in new[] { ("Menu_Opacity100", 1.0), ("Menu_Opacity90", 0.9), ("Menu_Opacity80", 0.8), ("Menu_Opacity65", 0.65), ("Menu_Opacity50", 0.5) })
        {
            double v = value;
            opacityMenu.Items.Add(AppMenu.Item(LocalizationService.T(key), null, () => SetNoteOpacity(v), isChecked: Math.Abs(_userConfiguredOpacity - v) < 0.01));
        }
        opacityMenu.Items.Add(AppMenu.Separator());
        bool isDimEnabled = settings.EnableUnfocusedTransparency;
        opacityMenu.Items.Add(AppMenu.Item(
            LocalizationService.T(isDimEnabled ? "Menu_DimUnfocusedEnabled" : "Menu_DimUnfocusedDisabled"), null, () =>
            {
                settings.EnableUnfocusedTransparency = !isDimEnabled;
                _settingsService.Save();
                App.Instance?.NotifyTransparencySettingsChanged();
            }, isChecked: isDimEnabled));
        menu.Items.Add(opacityMenu);
        if (App.Instance?.BuildAllNotesMenu(_note.Id) is { } allNotes) menu.Items.Insert(0, allNotes);
        menu.Items.Add(BuildAppLinkMenu());
        menu.Items.Add(BuildReminderMenu());
        if (_note.ViewMode == NoteViewMode.Checklist)
        {
            var repeat = AppMenu.Item(LocalizationService.T("Menu_RepeatDaily"), "repeat", ToggleRepeatDaily, isChecked: _note.RepeatDaily);
            repeat.ToolTip = LocalizationService.T("Tooltip_RepeatDaily", DayStartText);
            menu.Items.Add(repeat);
        }

        // Text proofing
        var proofingMenu = AppMenu.Sub(LocalizationService.T("Menu_Proofing"), "spell-check");
        bool isSpellCheck = settings.EnableSpellCheck;
        proofingMenu.Items.Add(AppMenu.Item(
            LocalizationService.T(isSpellCheck ? "Menu_SpellCheckEnabled" : "Menu_SpellCheckDisabled"), null, () =>
            {
                settings.EnableSpellCheck = !isSpellCheck;
                _settingsService.Save();
                App.Instance?.NotifyProofingSettingsChanged();
            }, isChecked: isSpellCheck));

        bool isAutocorrect = settings.EnableAutocorrect;
        proofingMenu.Items.Add(AppMenu.Item(
            LocalizationService.T(isAutocorrect ? "Menu_AutocorrectEnabled" : "Menu_AutocorrectDisabled"), null, () =>
            {
                settings.EnableAutocorrect = !isAutocorrect;
                _settingsService.Save();
            }, isChecked: isAutocorrect));

        bool isAutoCap = settings.AutoCapitalizeSentences;
        proofingMenu.Items.Add(AppMenu.Item(
            LocalizationService.T(isAutoCap ? "Menu_AutoCapitalizeEnabled" : "Menu_AutoCapitalizeDisabled"), null, () =>
            {
                settings.AutoCapitalizeSentences = !isAutoCap;
                _settingsService.Save();
            }, isChecked: isAutoCap));

        bool isSymbols = settings.SmartSymbolReplacements;
        proofingMenu.Items.Add(AppMenu.Item(
            LocalizationService.T(isSymbols ? "Menu_SmartSymbolsEnabled" : "Menu_SmartSymbolsDisabled"), null, () =>
            {
                settings.SmartSymbolReplacements = !isSymbols;
                _settingsService.Save();
            }, isChecked: isSymbols));

        proofingMenu.Items.Add(AppMenu.Separator());

        var activeLangOption = TextProofingService.SupportedLanguages.FirstOrDefault(l => l.Code.Equals(settings.ProofingLanguage, StringComparison.OrdinalIgnoreCase))
            ?? TextProofingService.SupportedLanguages[0];
        var langSubmenu = AppMenu.Sub(LocalizationService.T("Menu_ProofingLang", activeLangOption.DisplayName), "languages");
        foreach (var lang in TextProofingService.SupportedLanguages)
        {
            bool isSelected = string.Equals(lang.Code, settings.ProofingLanguage, StringComparison.OrdinalIgnoreCase);
            langSubmenu.Items.Add(AppMenu.Item(lang.DisplayName, null, () =>
            {
                settings.ProofingLanguage = lang.Code;
                _settingsService.Save();
                App.Instance?.NotifyProofingSettingsChanged();
            }, isChecked: isSelected));
        }
        proofingMenu.Items.Add(langSubmenu);
        menu.Items.Add(proofingMenu);

        menu.Items.Add(AppMenu.Separator());

        menu.Items.Add(AppMenu.Item(LocalizationService.T("Menu_CopyAllContent"), "copy", CopyAllContent));
        menu.Items.Add(AppMenu.Item(LocalizationService.T("Menu_CopyAsPicture"), "clipboard", CopyAsPicture));
        menu.Items.Add(AppMenu.Item(LocalizationService.T("Menu_ExportMarkdown"), "download", ExportNoteAsMarkdown));
        menu.Items.Add(AppMenu.Item(LocalizationService.T("Menu_DuplicateNote"), "layers", () =>
        {
            var clone = _note.Clone();
            _storageService.AddNote(clone);
            _onSpawnNewNote(clone);
        }));
        menu.Items.Add(BuildHistoryMenu());

        menu.Items.Add(AppMenu.Separator());

        if (_note.ViewMode == NoteViewMode.Checklist && !_note.IsLocked)
        {
            menu.Items.Add(AppMenu.Item(LocalizationService.T("Menu_ClearCompletedTasks"), "check-check", ClearCompletedTasks));
            menu.Items.Add(AppMenu.Separator());
        }

        menu.Items.Add(AppMenu.Item(LocalizationService.T("Tray_Settings"), "settings", OpenSettings));
        menu.Items.Add(AppMenu.Item(LocalizationService.T("Tray_CheckUpdates", UpdateService.CurrentVersion), "refresh-cw", () =>
        {
            _ = UpdateService.CheckForUpdatesAsync(isManualCheck: true);
        }));

        menu.Items.Add(AppMenu.Separator());
        menu.Items.Add(AppMenu.Item(LocalizationService.T("Menu_DeleteNote"), "trash-2", DeleteNote, MenuTone.Danger, isEnabled: !_note.IsLocked));

        SkinMenus.Apply(menu, _currentSkin);
        menu.PlacementTarget = BtnMore;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    /// <summary>
    /// Same settings dialog and the same "apply everything" step as the tray menu. This used to have its own, smaller
    /// callback, so e.g. switching global hotkeys off from a note had no effect until the next start.
    /// </summary>
    private void OpenSettings() => App.Instance?.OpenSettingsDialog(this);

    private void AdjustFontSize(double delta)
    {
        double newSize = Math.Clamp(_note.FontSize + delta, 10, 32);
        SetFontSize(newSize);
    }

    private void SetFontSize(double size)
    {
        _note.FontSize = size;
        ApplyFontSizes();
        RequestSave();
    }

    private void SliderActiveOpacity_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressTransparencyEvents || !_isLoaded) return;

        double val = Math.Clamp(SliderActiveOpacity.Value / 100.0, 0.3, 1.0);
        _userConfiguredOpacity = val;
        _note.Opacity = val;

        if (TxtActiveOpacityPercent != null)
        {
            TxtActiveOpacityPercent.Text = $"{(int)SliderActiveOpacity.Value}%";
        }

        ApplyFocusOpacity(IsActive);
        RequestSave(isTyping: false);
    }

    private void ChkUnfocusedDim_Click(object sender, RoutedEventArgs e)
    {
        if (_suppressTransparencyEvents || !_isLoaded) return;

        bool isEnabled = ChkUnfocusedDim.IsChecked == true;
        _settingsService.Settings.EnableUnfocusedTransparency = isEnabled;
        _settingsService.Save();

        if (UnfocusedOpacityControlsPanel != null)
        {
            UnfocusedOpacityControlsPanel.Opacity = isEnabled ? 1.0 : 0.4;
        }
        if (SliderUnfocusedOpacity != null)
        {
            SliderUnfocusedOpacity.IsEnabled = isEnabled;
        }

        App.Instance?.NotifyTransparencySettingsChanged();
    }

    private void SliderUnfocusedOpacity_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressTransparencyEvents || !_isLoaded) return;

        double factor = Math.Clamp(SliderUnfocusedOpacity.Value / 100.0, 0.15, 0.90);
        _settingsService.Settings.UnfocusedOpacity = factor;
        _settingsService.Save();

        if (TxtUnfocusedOpacityPercent != null)
        {
            TxtUnfocusedOpacityPercent.Text = $"{(int)SliderUnfocusedOpacity.Value}%";
        }

        App.Instance?.NotifyTransparencySettingsChanged();
    }

    private void SetNoteOpacity(double opacity)
    {
        _userConfiguredOpacity = Math.Clamp(opacity, 0.3, 1.0);
        _note.Opacity = _userConfiguredOpacity;

        if (SliderActiveOpacity != null && !_suppressTransparencyEvents)
        {
            _suppressTransparencyEvents = true;
            SliderActiveOpacity.Value = Math.Round(_userConfiguredOpacity * 100);
            if (TxtActiveOpacityPercent != null)
            {
                TxtActiveOpacityPercent.Text = $"{(int)SliderActiveOpacity.Value}%";
            }
            _suppressTransparencyEvents = false;
        }

        ApplyFocusOpacity(IsActive);
        RequestSave();
    }

    public void ApplyFocusOpacity(bool isFocused)
    {
        if (!_isLoaded) return;

        double targetOpacity;
        if (isFocused || !_settingsService.Settings.EnableUnfocusedTransparency)
        {
            targetOpacity = Math.Clamp(_userConfiguredOpacity, 0.3, 1.0);
        }
        else
        {
            double unfocusedFactor = _settingsService.Settings.UnfocusedOpacity;
            targetOpacity = Math.Clamp(_userConfiguredOpacity * unfocusedFactor, 0.25, 0.9);
        }

        var anim = new DoubleAnimation
        {
            To = targetOpacity,
            Duration = TimeSpan.FromMilliseconds(180),
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        };
        BeginAnimation(UIElement.OpacityProperty, anim);
    }

    private void Window_MouseEnter(object sender, MouseEventArgs e)
    {
        Window_MouseEnter_Living();
        if (!IsActive && _settingsService.Settings.EnableUnfocusedTransparency)
        {
            double hoverOpacity = Math.Clamp(_userConfiguredOpacity * 0.85, 0.4, 1.0);
            var anim = new DoubleAnimation
            {
                To = hoverOpacity,
                Duration = TimeSpan.FromMilliseconds(120),
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
            BeginAnimation(UIElement.OpacityProperty, anim);
        }
    }

    private void Window_MouseLeave(object sender, MouseEventArgs e)
    {
        Window_MouseLeave_Living();
        if (!IsActive && _settingsService.Settings.EnableUnfocusedTransparency)
        {
            ApplyFocusOpacity(false);
        }
    }

    private void ResizeEdge_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed && !_note.IsLocked)
        {
            if (sender is FrameworkElement fe && Enum.TryParse<ResizeDirection>(fe.Tag?.ToString(), out var dir))
            {
                e.Handled = true;
                StartWindowResize(dir);
            }
        }
    }

    private void StartWindowResize(ResizeDirection direction)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        _desktopWindowManager.BringToFront();
        Win32Api.ReleaseCapture();
        Win32Api.SendMessage(hwnd, Win32Api.WM_SYSCOMMAND, (IntPtr)(Win32Api.SC_SIZE + (int)direction), IntPtr.Zero);
    }

    public void CopyAllContent()
    {
        if (_note.ViewMode == NoteViewMode.Sketch)
        {
            CopyAsPicture(); // a drawing is copied as a picture
            return;
        }
        try
        {
            string bodyText;
            if (_note.ViewMode == NoteViewMode.Checklist)
            {
                bodyText = GetChecklistAsText();
            }
            else if (_note.ViewMode == NoteViewMode.CopyCompartments)
            {
                bodyText = GetCopyListAsText();
            }
            else
            {
                bodyText = TxtContent.Text ?? "";
            }

            string fullText = string.IsNullOrWhiteSpace(TxtTitle.Text) ? bodyText : $"# {TxtTitle.Text.Trim()}\n\n{bodyText}";
            Clipboard.SetText(string.IsNullOrEmpty(fullText) ? " " : fullText);
        }
        catch
        {
            try
            {
                Clipboard.SetDataObject(TxtContent.Text ?? "", true);
            }
            catch { }
        }
    }

    /// <summary>
    /// Puts a picture of the note, in its theme, on the clipboard (for chats, mails, documents): PNG, which keeps the
    /// transparent edges of shaped themes and is what most current apps paste, plus a plain bitmap on white for older
    /// programs. Rendered at least at 2x so it stays sharp.
    /// </summary>
    private void CopyAsPicture()
    {
        // after the menu has closed, so no hover highlight ends up in the picture
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            try
            {
                double w = RootGrid.ActualWidth, h = RootGrid.ActualHeight;
                if (w < 1 || h < 1) return;

                // Show the note at rest: the "..." button can still look pressed from opening the menu (toggling
                // IsEnabled releases that), and a passing "Saved" message gives way to the modified time.
                BtnMore.IsEnabled = false;
                BtnMore.IsEnabled = true;
                _savedStatusResetTimer?.Stop();
                TypingIndicatorContainer.Visibility = Visibility.Collapsed;
                TxtModifiedTime.Visibility = Visibility.Visible;
                UpdateModifiedTime();
                RootGrid.UpdateLayout();

                double scale = Math.Max(2.0, VisualTreeHelper.GetDpi(this).DpiScaleX);
                var picture = new RenderTargetBitmap((int)Math.Ceiling(w * scale), (int)Math.Ceiling(h * scale),
                    96 * scale, 96 * scale, PixelFormats.Pbgra32);
                picture.Render(RootGrid);
                picture.Freeze();

                var png = new MemoryStream();
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(picture));
                encoder.Save(png);

                var data = new DataObject();
                data.SetData("PNG", png);
                data.SetImage(OnWhite(picture));
                SetClipboardWhenFree(data, attemptsLeft: 20);
            }
            catch (Exception ex)
            {
                AppLog.Error("Copying a note as a picture", ex);
            }
        }));
    }

    /// <summary>
    /// Windows' clipboard history or a clipboard manager can hold the clipboard for a moment, especially while it
    /// reads a large picture: try again every 150 ms (up to 3 s) without freezing the note.
    /// </summary>
    private void SetClipboardWhenFree(DataObject data, int attemptsLeft)
    {
        try
        {
            Clipboard.SetDataObject(data, true);
            ShowStatus("check", LocalizationService.T("Status_PictureCopied"), _inkEmerald);
        }
        catch (System.Runtime.InteropServices.COMException) when (attemptsLeft > 1)
        {
            var retry = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            retry.Tick += (s, e) =>
            {
                retry.Stop();
                SetClipboardWhenFree(data, attemptsLeft - 1);
            };
            retry.Start();
        }
        catch (Exception ex)
        {
            AppLog.Error("Copying a note as a picture", ex);
            ShowStatus("x", LocalizationService.T("Status_ClipboardBusy"), TryFindResource("SkinDangerBrush") as Brush ?? Brushes.OrangeRed);
        }
    }

    private static BitmapSource OnWhite(BitmapSource source)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var area = new Rect(0, 0, source.Width, source.Height);
            dc.DrawRectangle(Brushes.White, null, area);
            dc.DrawImage(source, area);
        }
        var flat = new RenderTargetBitmap(source.PixelWidth, source.PixelHeight, source.DpiX, source.DpiY, PixelFormats.Pbgra32);
        flat.Render(visual);
        flat.Freeze();
        return flat;
    }

    private string GetChecklistAsText()
    {
        var sb = new StringBuilder();
        foreach (var item in _checklistItems)
        {
            sb.AppendLine($"- [{(item.IsDone ? "x" : " ")}] {item.Text}");
        }
        return sb.ToString();
    }

    private string GetCopyListAsText()
    {
        var sb = new StringBuilder();
        foreach (var item in _copyItems)
        {
            sb.AppendLine(item.Text);
        }
        return sb.ToString();
    }

    private void ExportNoteAsMarkdown()
    {
        try
        {
            var sfd = new SaveFileDialog
            {
                Filter = LocalizationService.T("Export_Filter"),
                FileName = NoteExport.SuggestFileName(TxtTitle.Text)
            };
            if (sfd.ShowDialog(this) == true)
            {
                // What is on screen right now (the saved note can lag up to 400 ms behind typing)
                string title = TxtTitle.Text ?? "";
                string text = _note.ViewMode switch
                {
                    NoteViewMode.Checklist => GetChecklistAsText(),
                    NoteViewMode.CopyCompartments => GetCopyListAsText(),
                    NoteViewMode.Sketch => "",
                    _ => TxtContent.Text ?? ""
                };
                if (_note.ViewMode == NoteViewMode.Sketch)
                {
                    // the drawing goes next to the Markdown file as a PNG with the same name
                    string png = Path.ChangeExtension(sfd.FileName, ".png");
                    SaveSketchPng(png);
                    text = $"![{LocalizationService.T("Export_DrawingAlt")}]({Uri.EscapeDataString(Path.GetFileName(png))})\n";
                }
                string fullDoc = string.IsNullOrWhiteSpace(title) ? text : $"# {title.Trim()}\n\n{text}";
                File.WriteAllText(sfd.FileName, fullDoc);
            }
        }
        catch (Exception ex)
        {
            ModernMessageBox.Show(
                LocalizationService.T("Export_Failed", ex.Message),
                LocalizationService.T("Export_DialogTitle"),
                ModernMessageButtons.OK,
                ModernMessageIcon.Warning,
                LocalizationService.T("Export_Heading")
            );
        }
    }

    private void ClearCompletedTasks()
    {
        if (_note.IsLocked) return;
        for (int i = _checklistItems.Count - 1; i >= 0; i--)
        {
            if (_checklistItems[i].IsDone)
            {
                _checklistItems.RemoveAt(i);
            }
        }
        RequestSave();
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e)
    {
        DeleteNote();
    }

    private void DeleteNote()
    {
        if (_note.IsLocked) return; // locked notes are protected from deletion
        SaveNoteState();
        if (!_storageService.DeleteNote(_note.Id, permanent: false))
        {
            // The trash copy could not be written, so the note was kept: never close it without a copy somewhere
            ModernMessageBox.Show(LocalizationService.T("Delete_FailedMsg"), "SmartNotes", ModernMessageButtons.OK,
                ModernMessageIcon.Warning, LocalizationService.T("Delete_FailedTitle"), this);
            return;
        }
        _onClosedCallback(this);
        Close();
        MemoryOptimizer.TrimMemory();
    }

    // Checklist Item Events
    private void NewTaskContainer_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _desktopWindowManager.BringToFront();
        TxtNewTask.Focus();
        e.Handled = true;
    }

    private void TxtNewTask_GotFocus(object sender, RoutedEventArgs e)
    {
        _desktopWindowManager.BringToFront();
        TxtNewTaskPlaceholder.Visibility = Visibility.Collapsed;
    }

    private void TxtNewTask_LostFocus(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(TxtNewTask.Text))
        {
            TxtNewTaskPlaceholder.Visibility = Visibility.Visible;
        }
    }

    private void TxtNewTask_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            AddNewTask();
            e.Handled = true;
        }
    }

    private void TxtNewTask_TextChanged(object sender, TextChangedEventArgs e)
    {
        TxtNewTaskPlaceholder.Visibility = string.IsNullOrEmpty(TxtNewTask.Text) ? Visibility.Visible : Visibility.Collapsed;
        if (!string.IsNullOrEmpty(TxtNewTask.Text))
        {
            ShowTypingIndicator();
        }
    }

    private void BtnAddTask_Click(object sender, RoutedEventArgs e)
    {
        AddNewTask();
    }

    private void AddNewTask()
    {
        string text = TxtNewTask.Text.Trim();
        if (!string.IsNullOrEmpty(text))
        {
            var item = new TodoCheckItem { Text = text, IsDone = false };
            _checklistItems.Add(item);
            TxtNewTask.Text = "";
            TxtNewTaskPlaceholder.Visibility = Visibility.Visible;
            TxtNewTask.Focus();
            RequestSave(isTyping: false);
        }
    }

    /// <summary>
    /// A task was ticked or unticked. Checked/Unchecked instead of Click: they also fire for keyboard and
    /// accessibility tools. Rows being created (not loaded yet) are skipped, that is no change.
    /// </summary>
    private void CheckItem_Changed(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { IsLoaded: true }) return;
        UpdateChecklistProgress();
        RequestSave(isTyping: false);
    }

    /// <summary>"3/7" in the footer of a checklist note (hidden in the other modes and for an empty list).</summary>
    private void UpdateChecklistProgress()
    {
        if (ChecklistProgress == null || TxtChecklistProgress == null) return;
        int total = _checklistItems.Count;
        int done = _checklistItems.Count(i => i.IsDone);
        ChecklistProgress.Visibility = _note.ViewMode == NoteViewMode.Checklist && total > 0 ? Visibility.Visible : Visibility.Collapsed;
        TxtChecklistProgress.Text = $"{done}/{total}";
        ChecklistProgress.ToolTip = LocalizationService.T("Checklist_ProgressTooltip", done, total);
        UpdateStreakBadge();
    }

    private void TaskText_Changed(object sender, TextChangedEventArgs e)
    {
        RequestSave(isTyping: true);
    }

    private void BtnDeleteTask_Click(object sender, RoutedEventArgs e)
    {
        if (_note.IsLocked) return;
        if (sender is Button btn && btn.DataContext is TodoCheckItem item)
        {
            _checklistItems.Remove(item);
            RequestSave(isTyping: false);
        }
    }

    // ---- Drag rows to reorder (checklist tasks and copy items) ----
    // A row is lifted into a floating ghost that can leave the note and springs back into its slot on release;
    // see ListItemDragController. Released outside the note, the order is left unchanged.
    private ListItemDragController<TodoCheckItem>? _checklistDrag;
    private ListItemDragController<CopySnippetItem>? _copyDrag;

    private void SetupItemDrag()
    {
        if (_checklistDrag != null) return;
        _checklistDrag = new ListItemDragController<TodoCheckItem>(ChecklistItemsControl, ChecklistScroll,
            () => _checklistItems, () => !_note.IsLocked, () => RequestSave(isTyping: false));
        _copyDrag = new ListItemDragController<CopySnippetItem>(CopyItemsControl, CopyScroll,
            () => _copyItems, () => !_note.IsLocked, () => RequestSave(isTyping: false));
    }

    // Copy Compartment Item Events
    private void NewCopyItemContainer_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _desktopWindowManager.BringToFront();
        TxtNewCopyItem.Focus();
        e.Handled = true;
    }

    private void TxtNewCopyItem_GotFocus(object sender, RoutedEventArgs e)
    {
        _desktopWindowManager.BringToFront();
        TxtNewCopyItemPlaceholder.Visibility = Visibility.Collapsed;
    }

    private void TxtNewCopyItem_LostFocus(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(TxtNewCopyItem.Text))
        {
            TxtNewCopyItemPlaceholder.Visibility = Visibility.Visible;
        }
    }

    private void BtnCopyRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.DataContext is CopySnippetItem item)
        {
            try
            {
                Clipboard.SetText(string.IsNullOrEmpty(item.Text) ? " " : item.Text);

                // Animate the button's LucideIcon to checkmark
                if (btn.Content is LucideIcon icon)
                {
                    string oldKey = icon.IconKey;
                    Brush oldBrush = icon.Foreground;
                    icon.IconKey = "check";
                    icon.Foreground = EmeraldBrush;
                    btn.ToolTip = LocalizationService.T("Tooltip_Copied");

                    var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
                    timer.Tick += (s, ev) =>
                    {
                        timer.Stop();
                        icon.IconKey = oldKey;
                        icon.Foreground = oldBrush;
                        btn.SetResourceReference(ToolTipProperty, "StrCopyRow");
                    };
                    timer.Start();
                }
            }
            catch
            {
                try
                {
                    Clipboard.SetDataObject(item.Text ?? "", true);
                }
                catch { }
            }
        }
    }

    private void CopyItemText_Changed(object sender, TextChangedEventArgs e)
    {
        RequestSave(isTyping: true);
    }

    private void BtnDeleteCopyItem_Click(object sender, RoutedEventArgs e)
    {
        if (_note.IsLocked) return;
        if (sender is Button btn && btn.DataContext is CopySnippetItem item)
        {
            _copyItems.Remove(item);
            RequestSave(isTyping: false);
        }
    }

    private void TxtNewCopyItem_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            AddNewCopyItem();
            e.Handled = true;
        }
    }

    private void TxtNewCopyItem_TextChanged(object sender, TextChangedEventArgs e)
    {
        TxtNewCopyItemPlaceholder.Visibility = string.IsNullOrEmpty(TxtNewCopyItem.Text) ? Visibility.Visible : Visibility.Collapsed;
        if (!string.IsNullOrEmpty(TxtNewCopyItem.Text))
        {
            ShowTypingIndicator();
        }
    }

    private void BtnAddCopyItem_Click(object sender, RoutedEventArgs e)
    {
        AddNewCopyItem();
    }

    private void AddNewCopyItem()
    {
        string text = TxtNewCopyItem.Text.Trim();
        if (!string.IsNullOrEmpty(text))
        {
            var item = new CopySnippetItem { Text = text };
            _copyItems.Add(item);
            TxtNewCopyItem.Text = "";
            TxtNewCopyItemPlaceholder.Visibility = Visibility.Visible;
            TxtNewCopyItem.Focus();
            RequestSave(isTyping: false);
        }
    }

    // --- VERSION 2.0: TEXT PROOFING & AUTOCORRECT ENGINE ---

    private AutocorrectUndoItem? _lastAutocorrect;

    public void ApplyProofingSettings()
    {
        var proofing = TextProofingService.Instance;
        var settings = _settingsService.Settings;

        string langCode = settings.ProofingLanguage;
        if (string.IsNullOrWhiteSpace(langCode) || langCode.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            langCode = System.Globalization.CultureInfo.CurrentUICulture.IetfLanguageTag;
        }

        try
        {
            this.Language = XmlLanguage.GetLanguage(langCode);
        }
        catch
        {
            this.Language = XmlLanguage.GetLanguage("en-US");
        }

        proofing.ApplyProofingToTextBox(TxtContent, settings);
        proofing.ApplyProofingToTextBox(TxtTitle, settings);
        proofing.ApplyProofingToTextBox(TxtNewTask, settings);
        proofing.ApplyProofingToTextBox(TxtNewCopyItem, settings);
        foreach (var list in new DependencyObject[] { ChecklistItemsControl, CopyItemsControl })
        {
            foreach (var row in FindDescendants<TextBox>(list)) proofing.ApplyProofingToTextBox(row, settings);
        }
    }

    /// <summary>Task and copy rows are created by templates: give each the same spell check settings as the note.</summary>
    private void ItemTextBox_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox tb) TextProofingService.Instance.ApplyProofingToTextBox(tb, _settingsService.Settings);
    }

    private static IEnumerable<T> FindDescendants<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in FindDescendants<T>(child)) yield return nested;
        }
    }

    private void TextBox_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) return;

        if (sender is TextBox tb)
        {
            char c = e.Text.Length > 0 ? e.Text[0] : ' ';
            if (c == ' ' || c == '.' || c == ',' || c == '!' || c == '?' || c == ';' || c == ':')
            {
                if (TextProofingService.Instance.TryAutocorrect(tb, c, _settingsService.Settings, out var undo))
                {
                    _lastAutocorrect = undo;
                    RequestSave(isTyping: true);
                }
            }
        }
    }

    private void TextBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) return;

        if (sender is TextBox tb)
        {
            if (e.Key == Key.Back)
            {
                if (TextProofingService.TryUndoAutocorrect(tb, _lastAutocorrect))
                {
                    _lastAutocorrect = null;
                    e.Handled = true;
                    RequestSave(isTyping: true);
                    return;
                }
                _lastAutocorrect = null;
            }
            else if (e.Key == Key.Space || e.Key == Key.Return || e.Key == Key.Tab)
            {
                char delim = (e.Key == Key.Return) ? '\n' : ' ';
                if (TextProofingService.Instance.TryAutocorrect(tb, delim, _settingsService.Settings, out var undo))
                {
                    _lastAutocorrect = undo;
                    RequestSave(isTyping: true);
                }
            }
        }
    }

    private void TextBox_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is TextBox tb)
        {
            tb.Focus();
            Point mousePos = e.GetPosition(tb);
            int charIdx = tb.GetCharacterIndexFromPoint(mousePos, snapToText: true);
            if (charIdx >= 0)
            {
                tb.CaretIndex = charIdx;
            }
        }
    }

    private void TextBox_PreviewMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not TextBox tb) return;
        e.Handled = true; // Intercepts tunneling right-click to completely suppress WPF's default white menu!

        ShowObsidianContextMenu(tb, e.GetPosition(tb));
    }

    private void TextBox_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not TextBox tb) return;
        e.Handled = true; // Suppress any fallback system menu
    }

    private void ShowObsidianContextMenu(TextBox tb, Point mousePos)
    {
        var menu = new ContextMenu();
        if (Application.Current.TryFindResource(typeof(ContextMenu)) is Style cmStyle)
        {
            menu.Style = cmStyle;
        }

        var settings = _settingsService.Settings;

        // 1. Spelling Suggestions if right-clicked on or adjacent to an error
        int charIndex = tb.GetCharacterIndexFromPoint(mousePos, snapToText: true);
        SpellingError? error = null;
        int targetIndex = -1;

        if (charIndex >= 0)
        {
            error = tb.GetSpellingError(charIndex);
            if (error != null)
            {
                targetIndex = charIndex;
            }
            else if (charIndex > 0)
            {
                error = tb.GetSpellingError(charIndex - 1);
                if (error != null)
                {
                    targetIndex = charIndex - 1;
                }
            }
        }

        if (error == null && tb.CaretIndex >= 0)
        {
            error = tb.GetSpellingError(tb.CaretIndex);
            if (error != null)
            {
                targetIndex = tb.CaretIndex;
            }
            else if (tb.CaretIndex > 0)
            {
                error = tb.GetSpellingError(tb.CaretIndex - 1);
                if (error != null)
                {
                    targetIndex = tb.CaretIndex - 1;
                }
            }
        }

        if (error != null && targetIndex >= 0)
        {
            var headerItem = new MenuItem
            {
                Header = LocalizationService.T("Menu_SpellingSuggestions"),
                IsEnabled = false,
                FontWeight = FontWeights.Bold,
                FontSize = 11.5,
                Foreground = AccentChromeBrush,
                Opacity = 1.0,
                Padding = new Thickness(9, 4, 9, 2)
            };
            menu.Items.Add(headerItem);
            
            var suggestions = error.Suggestions.Take(5).ToList();

            if (suggestions.Count > 0)
            {
                foreach (var suggestion in suggestions)
                {
                    var suggItem = new MenuItem
                    {
                        Header = suggestion,
                        FontWeight = FontWeights.SemiBold,
                        FontSize = 13.5,
                        Foreground = new SolidColorBrush(Colors.White),
                        Icon = new LucideIcon { IconKey = "check", Size = 13, StrokeThickness = 2.0, Foreground = AccentChromeBrush }
                    };
                    suggItem.Click += (s, ev) =>
                    {
                        error.Correct(suggestion);
                        RequestSave(isTyping: true);
                    };
                    menu.Items.Add(suggItem);
                }
            }
            else
            {
                var noSugg = new MenuItem
                {
                    Header = LocalizationService.T("Menu_NoSuggestions"),
                    IsEnabled = false,
                    Icon = new LucideIcon { IconKey = "spell-check", Size = 13, StrokeThickness = 1.8, Foreground = MutedBrush }
                };
                menu.Items.Add(noSugg);
            }

            menu.Items.Add(new Separator());

            var ignoreItem = new MenuItem
            {
                Header = LocalizationService.T("Menu_IgnoreAll"),
                Icon = new LucideIcon { IconKey = "eye-off", Size = 14, StrokeThickness = 1.8, Foreground = MutedBrush }
            };
            ignoreItem.Click += (s, ev) =>
            {
                error.IgnoreAll();
            };
            menu.Items.Add(ignoreItem);

            menu.Items.Add(new Separator());
        }

        // 2. Standard Clipboard Actions
        var cutItem = new MenuItem
        {
            Header = LocalizationService.T("Menu_Cut"),
            InputGestureText = "Ctrl+X",
            IsEnabled = !tb.IsReadOnly && tb.SelectionLength > 0,
            Icon = new LucideIcon { IconKey = "scissors", Size = 13, StrokeThickness = 1.8, Foreground = MutedBrush }
        };
        cutItem.Click += (s, ev) => tb.Cut();
        menu.Items.Add(cutItem);

        var copyItem = new MenuItem
        {
            Header = LocalizationService.T("Menu_Copy"),
            InputGestureText = "Ctrl+C",
            IsEnabled = tb.SelectionLength > 0,
            Icon = new LucideIcon { IconKey = "copy", Size = 13, StrokeThickness = 1.8, Foreground = MutedBrush }
        };
        copyItem.Click += (s, ev) => tb.Copy();
        menu.Items.Add(copyItem);

        var pasteItem = new MenuItem
        {
            Header = LocalizationService.T("Menu_Paste"),
            InputGestureText = "Ctrl+V",
            IsEnabled = !tb.IsReadOnly && Clipboard.ContainsText(),
            Icon = new LucideIcon { IconKey = "clipboard", Size = 13, StrokeThickness = 1.8, Foreground = MutedBrush }
        };
        pasteItem.Click += (s, ev) => tb.Paste();
        menu.Items.Add(pasteItem);

        var selectAllItem = new MenuItem
        {
            Header = LocalizationService.T("Menu_SelectAll"),
            InputGestureText = "Ctrl+A",
            IsEnabled = tb.Text.Length > 0,
            Icon = new LucideIcon { IconKey = "square", Size = 13, StrokeThickness = 1.8, Foreground = MutedBrush }
        };
        selectAllItem.Click += (s, ev) => tb.SelectAll();
        menu.Items.Add(selectAllItem);

        menu.Items.Add(new Separator());

        // 3. Text Proofing & Language Submenu
        var proofingMenu = new MenuItem
        {
            Header = LocalizationService.T("Menu_Proofing"),
            Icon = new LucideIcon { IconKey = "globe", Size = 14, StrokeThickness = 1.9, Foreground = AccentChromeBrush }
        };

        // Spell Check Toggle
        var spellCheckToggle = new MenuItem
        {
            Header = LocalizationService.T("Menu_SpellCheck"), IsChecked = settings.EnableSpellCheck
        };
        spellCheckToggle.Click += (s, ev) =>
        {
            settings.EnableSpellCheck = !settings.EnableSpellCheck;
            _settingsService.Save();
            App.Instance?.NotifyProofingSettingsChanged();
        };
        proofingMenu.Items.Add(spellCheckToggle);

        // Autocorrect Toggle
        var autocorrectToggle = new MenuItem
        {
            Header = LocalizationService.T("Menu_Autocorrect"), IsChecked = settings.EnableAutocorrect
        };
        autocorrectToggle.Click += (s, ev) =>
        {
            settings.EnableAutocorrect = !settings.EnableAutocorrect;
            _settingsService.Save();
        };
        proofingMenu.Items.Add(autocorrectToggle);

        // Sentence Capitalization Toggle
        var autoCapToggle = new MenuItem
        {
            Header = LocalizationService.T("Menu_AutoCapitalize"), IsChecked = settings.AutoCapitalizeSentences
        };
        autoCapToggle.Click += (s, ev) =>
        {
            settings.AutoCapitalizeSentences = !settings.AutoCapitalizeSentences;
            _settingsService.Save();
        };
        proofingMenu.Items.Add(autoCapToggle);

        // Smart Symbols Toggle
        var smartSymToggle = new MenuItem
        {
            Header = LocalizationService.T("Menu_SmartSymbols"), IsChecked = settings.SmartSymbolReplacements
        };
        smartSymToggle.Click += (s, ev) =>
        {
            settings.SmartSymbolReplacements = !settings.SmartSymbolReplacements;
            _settingsService.Save();
        };
        proofingMenu.Items.Add(smartSymToggle);

        proofingMenu.Items.Add(new Separator());

        // Language Selection Submenu
        var activeLangOption = TextProofingService.SupportedLanguages.FirstOrDefault(l => l.Code.Equals(settings.ProofingLanguage, StringComparison.OrdinalIgnoreCase))
            ?? TextProofingService.SupportedLanguages[0];

        var langSubmenu = new MenuItem
        {
            Header = $"{LocalizationService.T("Menu_Language")} ({activeLangOption.DisplayName})",
            Icon = new LucideIcon { IconKey = "languages", Size = 13, StrokeThickness = 1.8, Foreground = MutedBrush }
        };

        foreach (var lang in TextProofingService.SupportedLanguages)
        {
            bool isSelected = string.Equals(lang.Code, settings.ProofingLanguage, StringComparison.OrdinalIgnoreCase);
            var langItem = new MenuItem
            {
                Header = lang.DisplayName, IsChecked = isSelected,
                FontWeight = isSelected ? FontWeights.Bold : FontWeights.Normal
            };
            langItem.Click += (s, ev) =>
            {
                settings.ProofingLanguage = lang.Code;
                _settingsService.Save();
                App.Instance?.NotifyProofingSettingsChanged();
            };
            langSubmenu.Items.Add(langItem);
        }
        proofingMenu.Items.Add(langSubmenu);

        menu.Items.Add(proofingMenu);

        SkinMenus.Apply(menu, _currentSkin);
        tb.ContextMenu = menu;
        menu.PlacementTarget = tb;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        menu.IsOpen = true;
    }
}
