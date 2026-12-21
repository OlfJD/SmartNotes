using System;
using System.Collections.Generic;
using System.Globalization;

namespace SmartNotes.Core.Services;

public class LocalizationService
{
    private static readonly Lazy<LocalizationService> _instance = new(() => new LocalizationService());
    public static LocalizationService Instance => _instance.Value;

    public string CurrentLanguage { get; private set; } = "en";

    public event Action? LanguageChanged;

    public static readonly IReadOnlyList<(string Code, string DisplayName)> SupportedLanguages = new List<(string, string)>
    {
        ("en", "English (Default)"),
        ("de", "Deutsch (German)")
    };

    private readonly Dictionary<string, Dictionary<string, string>> _strings = new(StringComparer.OrdinalIgnoreCase);

    public LocalizationService()
    {
        InitializeStrings();
    }

    public void SetLanguage(string langCode)
    {
        if (string.IsNullOrWhiteSpace(langCode)) langCode = "en";
        langCode = langCode.Split('-')[0].ToLowerInvariant();
        if (langCode != "de" && langCode != "en")
        {
            langCode = "en";
        }

        if (CurrentLanguage != langCode)
        {
            CurrentLanguage = langCode;
            LanguageChanged?.Invoke();
        }
    }

    public string Get(string key, params object[] args)
    {
        if (_strings.TryGetValue(CurrentLanguage, out var dict) && dict.TryGetValue(key, out var val))
        {
            return args.Length > 0 ? string.Format(val, args) : val;
        }

        // Fallback to English
        if (_strings.TryGetValue("en", out var enDict) && enDict.TryGetValue(key, out var enVal))
        {
            return args.Length > 0 ? string.Format(enVal, args) : enVal;
        }

        return key;
    }

    public static string T(string key, params object[] args) => Instance.Get(key, args);

    /// <summary>Plural ending for the "{0} note{1}" strings: English "notes", German "Notizen" (was "Notizn").</summary>
    public static string PluralSuffix(int count) => count == 1 ? "" : (Instance.CurrentLanguage == "de" ? "en" : "s");

    private void InitializeStrings()
    {
        // ---------------- ENGLISH (en) ----------------
        var en = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            // General App & Settings Header
            ["App_Title"] = "SmartNotes",
            ["App_VersionBadge"] = "SmartNotes v{0}",
            ["Settings_Title"] = "Settings",

            // Navigation
            ["Nav_General"] = "General",
            ["Nav_Appearance"] = "Appearance",
            ["Nav_Hotkeys"] = "Shortcuts",
            ["Nav_Proofing"] = "Spelling & typing",
            ["Nav_Trash"] = "Trash",
            ["Nav_Performance"] = "Memory",

            // Footer
            ["Btn_Save"] = "Save",
            ["Btn_Cancel"] = "Cancel",

            // General Panel (Desktop & System)
            ["General_AppLangTitle"] = "Language",
            ["General_StartupTitle"] = "Start with Windows",
            ["General_StartupDesc"] = "Your notes are there as soon as you sign in.",
            ["General_DesktopStuckTitle"] = "New notes stick to the desktop",
            ["General_DesktopStuckDesc"] = "They start behind your open windows. When this is off, they start in front. Each note's pin button switches it.",
            ["General_TransparencyDesc"] = "They turn see-through while you work in other windows.",

            // Note Appearance Panel
            ["Appearance_DefaultSkinTitle"] = "Theme for new notes",
            ["Appearance_DefaultSkinDesc"] = "Notes you already have keep theirs. Their palette button changes it.",
            ["Appearance_SkinFontsTitle"] = "Fonts",
            ["Appearance_SkinFontsDesc"] = "Title and text of each theme, in all notes that use it.",
            ["Appearance_FontTitleColumn"] = "Title",
            ["Appearance_FontTextColumn"] = "Text",
            ["Appearance_DefaultFontSizeTitle"] = "Text size",
            ["Appearance_PreviewTitle"] = "New note",
            ["Appearance_PreviewBody"] = "This is what your new notes look like.",

            // Hotkeys Panel
            ["Hotkeys_ToggleTitle"] = "Shortcuts everywhere in Windows",
            ["Hotkeys_ToggleDesc"] = "They work even while another program is in front.",
            ["Hotkeys_NewNote"] = "New note",
            ["Hotkeys_NewNoteDesc"] = "Opens an empty note, ready to type",
            ["Hotkeys_ToggleNotes"] = "Show or hide all notes",
            ["Hotkeys_ToggleNotesDesc"] = "Clears the desktop, for example before you share your screen",

            // Proofing Panel
            ["Proofing_SpellCheckTitle"] = "Check spelling",
            ["Proofing_SpellCheckDesc"] = "Mistakes are underlined in red. Right-click one for suggestions.",
            ["Proofing_DictTitle"] = "Language of your notes",
            ["Proofing_AutocorrectTitle"] = "Correct typos as you type",
            ["Proofing_AutocorrectDesc"] = "“teh” becomes “the”. Backspace right after it brings your word back.",
            ["Proofing_AutoCapTitle"] = "Capitalize sentences",
            ["Proofing_AutoCapDesc"] = "In English, also “i” on its own.",
            ["Proofing_SmartSymbolsTitle"] = "Turn typed signs into symbols",
            ["Proofing_SmartSymbolsDesc"] = "-> becomes →,  -- becomes —,  != becomes ≠,  (c) becomes ©",
            ["Proofing_CustomRulesBtn"] = "Your own corrections",
            ["Proofing_CustomRulesDesc"] = "Short forms that are written out, like “omw” for “on my way”. Opens the list in Notepad.",
            ["Proofing_CustomRulesEdit"] = "Edit…",
            ["Proofing_StatusSupported"] = "Windows has a dictionary for it.",
            ["Proofing_StatusNotSupported"] = "Windows has no dictionary for {0} yet. Add the language in Windows Settings › Time & language.",

            // Trash Panel
            ["Trash_RetentionTitle"] = "Deleted notes are kept for 48 hours",
            ["Trash_RetentionDesc"] = "After that they are gone for good. To bring one back, right-click the SmartNotes icon next to the clock.",
            ["Trash_CountFormat"] = "{0} note{1} in the trash",
            ["Trash_OpenExplorerBtn"] = "Open folder",
            ["Trash_EmptyBtn"] = "Empty trash",
            ["Trash_ConfirmTitle"] = "Delete {0} note{1} for good?",
            ["Trash_ConfirmText"] = "This can't be undone.",
            ["Trash_ConfirmBtn"] = "Delete",

            // Performance Panel
            ["Perf_AutoTrimTitle"] = "Free unused memory",
            ["Perf_AutoTrimDesc"] = "Every 3 minutes while SmartNotes has nothing to do.",
            ["Perf_WorkingSetTitle"] = "Memory in use",
            ["Perf_TrimNowBtn"] = "Free now",
            ["Perf_TrimmedStatus"] = "{0:F0} MB, {1:F0} MB freed",
            ["Perf_HealthyStatus"] = "{0:F0} MB",

            // Sticky Note Pin Indicators & Modes
            ["Pin_StuckToDesktop"] = "Stuck to Desktop",
            ["Pin_AlwaysOnTop"] = "Always on Top",
            ["Pin_Normal"] = "Normal Window",
            ["Tooltip_Pin_StuckToDesktop"] = "Mode: Stuck to Desktop (Behind all apps). Click to Float Always on Top",
            ["Tooltip_Pin_AlwaysOnTop"] = "Mode: Always on Top (Floating). Click to Stick to Desktop",
            ["Tooltip_Pin_Normal"] = "Mode: Normal Window. Click to Stick to Desktop",

            // Sticky Note Tooltips & Placeholders
            ["Tooltip_NewNote"] = "Create new sticky note",
            ["Tooltip_LockNote"] = "Lock note (prevent editing)",
            ["Tooltip_UnlockNote"] = "Unlock note (allow editing)",
            ["Tooltip_TextMode"] = "Switch to Plain Text Mode",
            ["Tooltip_ActiveTextMode"] = "Active: Plain Text Mode",
            ["Tooltip_ChecklistMode"] = "Switch to Checklist Mode",
            ["Tooltip_ActiveChecklistMode"] = "Active: Checklist Mode",
            ["Tooltip_CopyMode"] = "Switch to Copy Compartments Mode",
            ["Tooltip_ActiveCopyMode"] = "Active: Copy Compartments Mode",
            ["Tooltip_ColorPalette"] = "Colors, Themes & Transparency",
            ["Tooltip_DeleteNote"] = "Move note to trash (48h safety retention)",
            ["Tooltip_MoreOptions"] = "More options...",
            ["Tooltip_AddTask"] = "Add task",
            ["Tooltip_DeleteTask"] = "Delete task",
            ["Tooltip_AddSnippet"] = "Add text snippet",
            ["Tooltip_CopySnippet"] = "Copy this line to clipboard",
            ["Tooltip_Copied"] = "Copied! ✓",
            ["Tooltip_DeleteSnippet"] = "Delete item",
            ["Tooltip_DragToReorder"] = "Drag to reorder",
            ["Tooltip_UnlockToDelete"] = "Locked: unlock the note to delete it",
            ["Checklist_ProgressTooltip"] = "{0} of {1} tasks done",
            ["Menu_CopyAsPicture"] = "Copy as Picture",
            ["Menu_EarlierVersions"] = "Earlier Versions",
            ["Menu_NoEarlierVersions"] = "No earlier versions yet",
            ["History_Today"] = "Today {0}",
            ["History_Yesterday"] = "Yesterday {0}",
            ["History_Empty"] = "(empty)",
            ["History_Locked"] = "Locked: unlock the note to restore an earlier version",
            ["Status_VersionRestored"] = "Version restored",
            // App-linked notes
            ["Menu_ShowOnlyWith"] = "Show Only With",
            ["Tooltip_ShowOnlyWith"] = "The note shows on top only while this program is in front, and hides otherwise. Win+Alt+A still brings it forward.",
            ["Menu_LinkAlways"] = "Always (not linked)",
            ["Menu_NoOtherPrograms"] = "No other program has a window open",
            ["Link_Footer"] = "Only with {0}",
            ["Tooltip_Pin_Linked"] = "Linked to {0}: shown only while it is in front. Change this in ⋯ > Show Only With.",
            ["Status_LinkedTo"] = "Only with {0} now",
            // Reminders
            ["Menu_RemindMe"] = "Remind Me",
            ["Menu_RemindInOneHour"] = "In 1 Hour",
            ["Menu_RemindThisEvening"] = "This Evening ({0})",
            ["Menu_RemindTomorrowMorning"] = "Tomorrow Morning ({0})",
            ["Menu_RemindPickTime"] = "Pick a Time…",
            ["Reminder_Remove"] = "Remove Reminder",
            ["Reminder_Title"] = "Remind Me",
            ["Reminder_Day"] = "Day",
            ["Reminder_Time"] = "Time",
            ["Reminder_Repeat"] = "Repeat",
            ["Reminder_Set"] = "Set Reminder",
            ["Reminder_Today"] = "Today",
            ["Reminder_TomorrowDay"] = "Tomorrow",
            ["Reminder_Tomorrow"] = "Tomorrow {0}",
            ["Reminder_Summary"] = "Reminds you {0}",
            ["Reminder_Banner"] = "Reminder · {0}",
            ["Reminder_SnoozeButton"] = "{0} min",
            ["Tooltip_ReminderSnooze"] = "Remind me again in {0} minutes",
            ["Tooltip_ReminderDone"] = "Done",
            ["Tooltip_ReminderBadge"] = "Reminder: {0}",
            ["Status_ReminderSet"] = "Reminder: {0}",
            ["Balloon_Reminder"] = "Reminder: {0}",
            ["Repeat_None"] = "Never",
            ["Repeat_Daily"] = "every day",
            ["Repeat_Weekdays"] = "Monday to Friday",
            ["Repeat_Weekly"] = "every week",
            ["Repeat_Monthly"] = "every month",
            // Daily checklists
            ["Menu_RepeatDaily"] = "Repeat Daily",
            ["Tooltip_RepeatDaily"] = "Every task is unticked when a new day starts ({0}), and the footer counts the days in a row with every task done.",
            ["Status_RepeatDaily"] = "Unticks every day at {0}",
            ["Tooltip_Streak"] = "Repeats daily: tasks untick every day at {0}. Days in a row with every task done: {1}",
            ["Status_PictureCopied"] = "Picture copied",
            ["Status_Copied"] = "Copied",
            ["Status_ClipboardBusy"] = "Clipboard busy, try again",
            ["Hotkeys_BringFront"] = "Bring all notes to the front",
            ["Hotkeys_BringFrontDesc"] = "Shows every note above your open windows. Click any other window to send them back.",
            ["Hotkeys_TakenBalloon"] = "Already used by another program: {0}. SmartNotes can't use that shortcut right now.",
            ["Update_ErrorCheck"] = "Update check failed: {0}",
            ["Update_FolderReadOnly"] = "SmartNotes can't update itself here because Windows doesn't allow changes to its folder (for example under Program Files). The download page opens so you can get the new version.",
            ["Update_ChecksumMismatch"] = "the download does not match the checksum published on GitHub",
            ["Proofing_OpenFileFailed"] = "Could not open {0}: {1}",
            ["FontSize_12"] = "12 pt (Compact)",
            ["FontSize_14"] = "14 pt (Small)",
            ["FontSize_16"] = "16 pt (Default)",
            ["FontSize_18"] = "18 pt (Large)",
            ["FontSize_20"] = "20 pt (Extra Large)",
            ["Placeholder_Title"] = "Title (optional)...",
            ["Placeholder_Content"] = "Take a note...",
            ["Placeholder_NewChecklist"] = "Add new task (Press Enter)...",
            ["Placeholder_NewSnippet"] = "Add new copy item (Press Enter)...",

            // Context Menu & More Options Menu
            ["Menu_SpellingSuggestions"] = "SPELLING SUGGESTIONS",
            ["Menu_NoSuggestions"] = "(No spelling suggestions)",
            ["Menu_IgnoreAll"] = "Ignore All Occurrences",
            ["Menu_Cut"] = "Cut",
            ["Menu_Copy"] = "Copy",
            ["Menu_Paste"] = "Paste",
            ["Menu_SelectAll"] = "Select All",
            ["Menu_Proofing"] = "Text Proofing & Language",
            ["Menu_SpellCheck"] = "Spell Check",
            ["Menu_SpellCheckEnabled"] = "Spell Check Underlines (Enabled)",
            ["Menu_SpellCheckDisabled"] = "Spell Check Underlines (Disabled)",
            ["Menu_Autocorrect"] = "Autocorrect Common Typos",
            ["Menu_AutocorrectEnabled"] = "Autocorrect Common Typos (Enabled)",
            ["Menu_AutocorrectDisabled"] = "Autocorrect Common Typos (Disabled)",
            ["Menu_AutoCapitalize"] = "Auto-Capitalize Sentences",
            ["Menu_AutoCapitalizeEnabled"] = "Auto-Capitalize Sentences (Enabled)",
            ["Menu_AutoCapitalizeDisabled"] = "Auto-Capitalize Sentences (Disabled)",
            ["Menu_SmartSymbols"] = "Smart Symbols: -> to →",
            ["Menu_SmartSymbolsEnabled"] = "Smart Symbols: -> to → (Enabled)",
            ["Menu_SmartSymbolsDisabled"] = "Smart Symbols (Disabled)",
            ["Menu_ProofingLang"] = "Proofing Language ({0})",
            ["Menu_Language"] = "Language",
            ["Menu_FontSize"] = "Font Size ({0}pt)",
            ["Menu_IncreaseFontSize"] = "Increase Font Size (+)",
            ["Menu_DecreaseFontSize"] = "Decrease Font Size (-)",
            ["Menu_ResetFontSize"] = "Reset Font Size (16pt)",
            ["Menu_OpacityHeader"] = "Opacity ({0}%)",
            ["Menu_Opacity100"] = "100% Solid",
            ["Menu_Opacity90"] = "90% Crisp",
            ["Menu_Opacity80"] = "80% Glass",
            ["Menu_Opacity65"] = "65% Translucent",
            ["Menu_Opacity50"] = "50% Stealth",
            ["Menu_DimUnfocusedEnabled"] = "Dim When Unfocused (Enabled)",
            ["Menu_DimUnfocusedDisabled"] = "Dim When Unfocused (Disabled)",
            ["Menu_CopyAllContent"] = "Copy All Content (Ctrl+Shift+C)",
            ["Menu_ExportMarkdown"] = "Export as Markdown (.md)",
            ["Menu_DuplicateNote"] = "Duplicate Note",
            ["Menu_ClearCompletedTasks"] = "Clear Completed Tasks",
            ["Menu_DeleteNote"] = "Delete Note",

            // Color Palette & Transparency Popup
            ["ColorPopup_NoteStyle"] = "Theme",
            ["Skin_Classic"] = "Classic",
            ["Skin_Cyberpunk"] = "Cyberpunk",
            ["Skin_EldenRing"] = "Elden Ring",
            ["Skin_Astral"] = "Astral",
            ["Skin_Terminal"] = "Terminal",
            ["Reminder_RemoveShort"] = "Remove",
            ["Pin_StuckInFront"] = "In front for now",
            ["Tooltip_StuckInFront"] = "Stuck to the desktop: it goes back behind your programs when you click another window.",
            ["Menu_ChooseProgram"] = "Choose a Program…",
            ["Picker_Search"] = "Search programs",
            ["Picker_Browse"] = "Browse…",
            ["Picker_Link"] = "Link",
            ["Picker_Open"] = "open",
            ["Picker_Loading"] = "Looking for installed programs…",
            ["Picker_Count"] = "{0} programs",
            ["Picker_FileFilter"] = "Programs (*.exe;*.lnk)|*.exe;*.lnk",
            ["Tooltip_SketchSize"] = "{0} size",
            ["Sketch_SizeHeader"] = "{0} size",
            ["Menu_AllNotes"] = "All Notes",
            ["Menu_TidyUp"] = "Tidy Up Notes",
            ["Snippet_Checklist"] = "Checklist ({0}/{1} done): {2}",
            ["Snippet_CopyList"] = "Copy list ({0}): {1}",
            ["Snippet_Drawing"] = "(Drawing)",
            ["Snippet_EmptyDrawing"] = "(Empty drawing)",
            ["Snippet_Empty"] = "(Empty note)",
            ["Note_CopyTitle"] = "{0} (Copy)",
            ["Tooltip_Shortcut"] = "Shortcut: {0}",
            ["Toast_Close"] = "Close",
            ["Toast_ReminderTitle"] = "Reminder",
            ["Toast_ShowNote"] = "Show Note",
            ["Hotkeys_ToastTitle"] = "Keyboard shortcuts",
            ["Hotkeys_MovedBalloon"] = "Another program already uses {0}, so SmartNotes switched to the key after the arrow. Settings › Shortcuts shows them.",
            ["Sync_Title"] = "Sync Folder",
            ["Sync_Desc"] = "The same notes on your PCs through a folder you already sync (OneDrive, Dropbox, a NAS). No account: each PC writes its own file there, your notes also stay on this PC.",
            ["Sync_Choose"] = "Choose Folder…",
            ["Sync_TurnOff"] = "Turn Off",
            ["Sync_Off"] = "Off",
            ["Sync_OffDesc"] = "Notes stay on this PC only.",
            ["Sync_AfterSave"] = "Starts when you save. Your notes are backed up first.",
            ["Sync_Status"] = "Last checked {0} · other PCs in the folder: {1}",
            ["Sync_Problem"] = "Can't reach the folder right now ({0}). SmartNotes keeps trying every minute.",
            ["Sync_PickerTitle"] = "Choose a folder that your PCs sync (OneDrive, Dropbox, a NAS)",
            ["Sync_NotDataFolder"] = "Choose a folder outside SmartNotes' own data folder.",
            ["Tooltip_SketchMode"] = "Switch to Sketch Mode (draw with a pen or the mouse)",
            ["Tooltip_ActiveSketchMode"] = "Active: Sketch Mode",
            ["Tooltip_SketchPen"] = "Pen",
            ["Tooltip_SketchHighlighter"] = "Highlighter",
            ["Tooltip_SketchEraser"] = "Eraser",
            ["Tooltip_SketchClear"] = "Clear the drawing (it stays in Earlier Versions)",
            ["Status_SketchCleared"] = "Cleared, kept in Earlier Versions",
            ["Export_DrawingAlt"] = "Drawing",
            ["Appearance_LivingTitle"] = "Living Themes",
            ["Appearance_LivingDesc"] = "Small animations while a note is focused or under the mouse: shooting stars in Astral, a breathing rune in Elden Ring, a glitch on save in Cyberpunk, a wax seal on locked Medieval notes, glowing Deep Sea creatures.",
            ["Skin_Blueprint"] = "Blueprint",
            ["Skin_InkWashi"] = "Ink & Washi",
            ["Skin_DeepSea"] = "Deep Sea",
            ["ColorPopup_Creature"] = "Creature",
            ["Skin_Medieval"] = "Medieval",
            ["Skin_Paper"] = "Paper Sticky",
            ["ColorPopup_Color"] = "Color",
            ["ColorPopup_GreatRunes"] = "Great Runes",
            ["ColorPopup_Constellation"] = "Constellation",
            ["Constellation_Auto"] = "Automatic (picked per note)",
            ["ColorPopup_CustomColor"] = "Your own color",
            ["ColorPopup_NoteOpacity"] = "Opacity of this note",
            ["ColorPopup_DimUnfocused"] = "Fade all notes while not in use",
            ["ColorPopup_UnfocusedOpacity"] = "Fade to",

            // Theme Preset Swatch Names
            ["Theme_Amber"] = "Radiant Amber",
            ["Theme_Emerald"] = "Neon Emerald",
            ["Theme_Violet"] = "Cyber Violet",
            ["Theme_Cyan"] = "Electric Cyan",
            ["Theme_Rose"] = "Coral Rose",
            ["Theme_Obsidian"] = "Stealth Obsidian",
            ["Theme_Gold"] = "Classic Sticky Gold",
            ["Theme_Mint"] = "Fresh Mint",

            // Timestamps & Status
            ["Time_JustNow"] = "Just now",
            ["Time_MinutesAgo"] = "{0}m ago",
            ["Time_HoursAgo"] = "{0}h ago",
            ["Status_Typing"] = "Typing...",
            ["Status_Saved"] = "Saved",
            ["Status_SaveFailed"] = "Not saved, retrying...",
            ["Delete_FailedTitle"] = "Note kept",
            ["Delete_FailedMsg"] = "The note could not be moved to the trash, so it was not deleted. Details are in startup.log in the SmartNotes data folder.",
            ["Startup_FailedTitle"] = "SmartNotes could not start",
            ["Startup_FailedMsg"] = "Something went wrong while starting SmartNotes. Your notes were not changed.\n\n{0}\n\nDetails are in {1}",
            ["Status_Locked"] = "LOCKED",

            // Note Export
            ["Export_Filter"] = "Markdown File (*.md)|*.md|Text File (*.txt)|*.txt",
            ["Export_Failed"] = "Failed to export note: {0}",
            ["Export_DialogTitle"] = "SmartNotes Export",
            ["Export_Heading"] = "Export Notice",

            // Tray Menu
            ["Tray_NewNote"] = "New Sticky Note",
            ["Tray_BringAllToFront"] = "Bring All Notes to Front",
            ["Tray_ShowAll"] = "Show All Desktop Notes",
            ["Tray_HideAll"] = "Hide All Desktop Notes",
            ["Tray_Arrange"] = "Arrange Notes on Desktop",
            ["Tray_Trash"] = "Trash & 48h Recovery",
            ["Tray_RestoreNote"] = "Restore: \"{0}\" ({1})",
            ["Tray_RestoreAll"] = "Restore All Notes",
            ["Tray_EmptyTrash"] = "Empty Trash Now",
            ["Tray_OpenTrashFolder"] = "Open Trash Folder in Explorer...",
            ["Tray_NoTrashNotes"] = "(No recently deleted notes)",
            ["Tray_Startup"] = "Start with Windows",
            ["Tray_Settings"] = "Settings & Preferences...",
            ["Tray_OptimizeRam"] = "Optimize Memory (RAM)",
            ["Tray_CheckUpdates"] = "Check for Updates... (v{0})",
            ["Tray_Exit"] = "Exit SmartNotes",
            ["Tray_RamOptimizedBalloon"] = "RAM working set trimmed to {0:F1} MB (Freed {1:F1} MB)!",
            ["Tray_TimeLeftHours"] = "{0}h left",
            ["Tray_TimeLeftMinutes"] = "{0}m left",
            ["Tray_TooltipCount"] = "SmartNotes - {0} sticky note{1} on desktop",

            // Balloon Notifications
            ["Balloon_NotesArranged"] = "Sticky notes arranged neatly on your desktop!",
            ["Balloon_NoteRestored"] = "Restored note \"{0}\" to desktop!",
            ["Balloon_NotesRestoredCount"] = "Restored {0} note{1} to desktop!",
            ["Balloon_TrashEmptied"] = "Trash folder emptied.",
            ["Balloon_BroughtToFront"] = "Sticky notes active and brought to front!",

            // Updater Messages
            ["Update_DialogTitle"] = "SmartNotes Updater",
            ["Update_UpToDateTitle"] = "SmartNotes is Up to Date!",
            ["Update_UpToDateMsg"] = "You are running the newest release (v{0}). No new updates found at this time.",
            ["Update_AvailableTitle"] = "New Version Available!",
            ["Update_AvailableMsg"] = "• Installed Version: v{0}\n• Latest Version: v{1}\n\nWould you like to download and install this update now?",
            ["Update_ToastTitle"] = "SmartNotes Update Available",
            ["Update_ToastMsg"] = "v{0} is ready to install!",
            ["Update_ErrorNetwork"] = "Unable to contact GitHub Releases right now. Please check your internet connection.",
            ["Update_ErrorApply"] = "Failed to auto-apply update: {0}\nOpening release page in your browser...",
            ["Update_ManualRequired"] = "Manual Update Required",
            ["Update_ConnectionNotice"] = "Connection Notice",

            // ModernMessageBox Buttons
            ["MsgBox_GotIt"] = "Got It",
            ["MsgBox_OK"] = "OK",
            ["MsgBox_Cancel"] = "Cancel",
            ["MsgBox_Yes"] = "Yes",
            ["MsgBox_YesUpdate"] = "Yes, Update",
            ["MsgBox_No"] = "No"
        };

        // ---------------- GERMAN (de) ----------------
        var de = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            // General App & Settings Header
            ["App_Title"] = "SmartNotes",
            ["App_VersionBadge"] = "SmartNotes v{0}",
            ["Settings_Title"] = "Einstellungen",

            // Navigation
            ["Nav_General"] = "Allgemein",
            ["Nav_Appearance"] = "Aussehen",
            ["Nav_Hotkeys"] = "Tastenkürzel",
            ["Nav_Proofing"] = "Rechtschreibung",
            ["Nav_Trash"] = "Papierkorb",
            ["Nav_Performance"] = "Arbeitsspeicher",

            // Footer
            ["Btn_Save"] = "Speichern",
            ["Btn_Cancel"] = "Abbrechen",

            // General Panel (Desktop & System)
            ["General_AppLangTitle"] = "Sprache",
            ["General_StartupTitle"] = "Mit Windows starten",
            ["General_StartupDesc"] = "Die Notizen sind gleich nach dem Anmelden da.",
            ["General_DesktopStuckTitle"] = "Neue Notizen am Desktop fixieren",
            ["General_DesktopStuckDesc"] = "Sie liegen hinter den geöffneten Fenstern. Ausgeschaltet liegen sie davor. Der Pin-Knopf einer Notiz schaltet sie um.",
            ["General_TransparencyDesc"] = "Sie werden durchscheinend, solange in anderen Fenstern gearbeitet wird.",

            // Note Appearance Panel
            ["Appearance_DefaultSkinTitle"] = "Design für neue Notizen",
            ["Appearance_DefaultSkinDesc"] = "Vorhandene Notizen behalten ihres. Ihr Paletten-Knopf ändert es.",
            ["Appearance_SkinFontsTitle"] = "Schriftarten",
            ["Appearance_SkinFontsDesc"] = "Titel und Text je Design, in allen Notizen mit diesem Design.",
            ["Appearance_FontTitleColumn"] = "Titel",
            ["Appearance_FontTextColumn"] = "Text",
            ["Appearance_DefaultFontSizeTitle"] = "Schriftgröße",
            ["Appearance_PreviewTitle"] = "Neue Notiz",
            ["Appearance_PreviewBody"] = "So sehen neue Notizen aus.",

            // Hotkeys Panel
            ["Hotkeys_ToggleTitle"] = "Tastenkürzel überall in Windows",
            ["Hotkeys_ToggleDesc"] = "Sie funktionieren auch, während ein anderes Programm im Vordergrund ist.",
            ["Hotkeys_NewNote"] = "Neue Notiz",
            ["Hotkeys_NewNoteDesc"] = "Öffnet eine leere Notiz, bereit zum Schreiben",
            ["Hotkeys_ToggleNotes"] = "Alle Notizen ein- oder ausblenden",
            ["Hotkeys_ToggleNotesDesc"] = "Räumt den Desktop frei, zum Beispiel vor dem Teilen des Bildschirms",

            // Proofing Panel
            ["Proofing_SpellCheckTitle"] = "Rechtschreibung prüfen",
            ["Proofing_SpellCheckDesc"] = "Fehler werden rot unterstrichen. Ein Rechtsklick zeigt Vorschläge.",
            ["Proofing_DictTitle"] = "Sprache der Notizen",
            ["Proofing_AutocorrectTitle"] = "Tippfehler beim Schreiben korrigieren",
            ["Proofing_AutocorrectDesc"] = "„dsa“ wird „das“. Die Rücktaste direkt danach stellt das Wort wieder her.",
            ["Proofing_AutoCapTitle"] = "Satzanfänge großschreiben",
            ["Proofing_AutoCapDesc"] = "Im Englischen auch das einzelne „i“.",
            ["Proofing_SmartSymbolsTitle"] = "Getippte Zeichen in Symbole umwandeln",
            ["Proofing_SmartSymbolsDesc"] = "-> wird →,  -- wird —,  != wird ≠,  (c) wird ©",
            ["Proofing_CustomRulesBtn"] = "Eigene Korrekturen",
            ["Proofing_CustomRulesDesc"] = "Kürzel, die ausgeschrieben werden, wie „mfg“ für „Mit freundlichen Grüßen“. Öffnet die Liste im Editor.",
            ["Proofing_CustomRulesEdit"] = "Bearbeiten…",
            ["Proofing_StatusSupported"] = "Windows hat ein Wörterbuch dafür.",
            ["Proofing_StatusNotSupported"] = "Windows hat noch kein Wörterbuch für {0}. Die Sprache lässt sich in den Windows-Einstellungen unter „Zeit und Sprache“ hinzufügen.",

            // Trash Panel
            ["Trash_RetentionTitle"] = "Gelöschte Notizen bleiben 48 Stunden",
            ["Trash_RetentionDesc"] = "Danach sind sie endgültig weg. Zurückholen geht mit einem Rechtsklick auf das SmartNotes-Symbol neben der Uhr.",
            ["Trash_CountFormat"] = "{0} Notiz{1} im Papierkorb",
            ["Trash_OpenExplorerBtn"] = "Ordner öffnen",
            ["Trash_EmptyBtn"] = "Papierkorb leeren",
            ["Trash_ConfirmTitle"] = "{0} Notiz{1} endgültig löschen?",
            ["Trash_ConfirmText"] = "Das lässt sich nicht rückgängig machen.",
            ["Trash_ConfirmBtn"] = "Löschen",

            // Performance Panel
            ["Perf_AutoTrimTitle"] = "Ungenutzten Speicher freigeben",
            ["Perf_AutoTrimDesc"] = "Alle 3 Minuten, solange SmartNotes nichts zu tun hat.",
            ["Perf_WorkingSetTitle"] = "Belegter Speicher",
            ["Perf_TrimNowBtn"] = "Jetzt freigeben",
            ["Perf_TrimmedStatus"] = "{0:F0} MB, {1:F0} MB freigegeben",
            ["Perf_HealthyStatus"] = "{0:F0} MB",

            // Sticky Note Pin Indicators & Modes
            ["Pin_StuckToDesktop"] = "Am Desktop fixiert",
            ["Pin_AlwaysOnTop"] = "Immer im Vordergrund",
            ["Pin_Normal"] = "Normales Fenster",
            ["Tooltip_Pin_StuckToDesktop"] = "Modus: Am Desktop fixiert (Hinter allen Fenstern). Klicken für 'Immer im Vordergrund'",
            ["Tooltip_Pin_AlwaysOnTop"] = "Modus: Immer im Vordergrund (Schwebend). Klicken für 'Am Desktop fixieren'",
            ["Tooltip_Pin_Normal"] = "Modus: Normales Fenster. Klicken für 'Am Desktop fixieren'",

            // Sticky Note Tooltips & Placeholders
            ["Tooltip_NewNote"] = "Neue Notiz erstellen",
            ["Tooltip_LockNote"] = "Notiz sperren (Bearbeitung verhindern)",
            ["Tooltip_UnlockNote"] = "Notiz entsperren",
            ["Tooltip_TextMode"] = "Zu Text-Modus wechseln",
            ["Tooltip_ActiveTextMode"] = "Aktiv: Text-Modus",
            ["Tooltip_ChecklistMode"] = "Zu Checklisten-Modus wechseln",
            ["Tooltip_ActiveChecklistMode"] = "Aktiv: Checklisten-Modus",
            ["Tooltip_CopyMode"] = "Zu Textbausteine-Modus wechseln",
            ["Tooltip_ActiveCopyMode"] = "Aktiv: Textbausteine-Modus",
            ["Tooltip_ColorPalette"] = "Farben, Design & Transparenz",
            ["Tooltip_DeleteNote"] = "In den Papierkorb verschieben (48h Aufbewahrung)",
            ["Tooltip_MoreOptions"] = "Weitere Optionen...",
            ["Tooltip_AddTask"] = "Aufgabe hinzufügen",
            ["Tooltip_DeleteTask"] = "Aufgabe löschen",
            ["Tooltip_AddSnippet"] = "Textbaustein hinzufügen",
            ["Tooltip_CopySnippet"] = "Zeile in Zwischenablage kopieren",
            ["Tooltip_Copied"] = "Kopiert! ✓",
            ["Tooltip_DeleteSnippet"] = "Eintrag löschen",
            ["Tooltip_DragToReorder"] = "Ziehen zum Sortieren",
            ["Tooltip_UnlockToDelete"] = "Gesperrt: Notiz zum Löschen erst entsperren",
            ["Checklist_ProgressTooltip"] = "{0} von {1} Aufgaben erledigt",
            ["Menu_CopyAsPicture"] = "Als Bild kopieren",
            ["Menu_EarlierVersions"] = "Frühere Versionen",
            ["Menu_NoEarlierVersions"] = "Noch keine früheren Versionen",
            ["History_Today"] = "Heute {0}",
            ["History_Yesterday"] = "Gestern {0}",
            ["History_Empty"] = "(leer)",
            ["History_Locked"] = "Gesperrt: Notiz zum Wiederherstellen erst entsperren",
            ["Status_VersionRestored"] = "Version wiederhergestellt",
            // App-linked notes
            ["Menu_ShowOnlyWith"] = "Nur zeigen mit",
            ["Tooltip_ShowOnlyWith"] = "Die Notiz erscheint nur über diesem Programm, solange es im Vordergrund ist, und ist sonst ausgeblendet. Win+Alt+A holt sie trotzdem nach vorne.",
            ["Menu_LinkAlways"] = "Immer (nicht verknüpft)",
            ["Menu_NoOtherPrograms"] = "Kein anderes Programm hat ein Fenster offen",
            ["Link_Footer"] = "Nur mit {0}",
            ["Tooltip_Pin_Linked"] = "Mit {0} verknüpft: nur sichtbar, solange es im Vordergrund ist. Ändern unter ⋯ > Nur zeigen mit.",
            ["Status_LinkedTo"] = "Jetzt nur mit {0}",
            // Reminders
            ["Menu_RemindMe"] = "Erinnern",
            ["Menu_RemindInOneHour"] = "In 1 Stunde",
            ["Menu_RemindThisEvening"] = "Heute Abend ({0})",
            ["Menu_RemindTomorrowMorning"] = "Morgen früh ({0})",
            ["Menu_RemindPickTime"] = "Zeitpunkt wählen…",
            ["Reminder_Remove"] = "Erinnerung entfernen",
            ["Reminder_Title"] = "Erinnern",
            ["Reminder_Day"] = "Tag",
            ["Reminder_Time"] = "Uhrzeit",
            ["Reminder_Repeat"] = "Wiederholen",
            ["Reminder_Set"] = "Erinnerung setzen",
            ["Reminder_Today"] = "Heute",
            ["Reminder_TomorrowDay"] = "Morgen",
            ["Reminder_Tomorrow"] = "Morgen {0}",
            ["Reminder_Summary"] = "Erinnert dich {0}",
            ["Reminder_Banner"] = "Erinnerung · {0}",
            ["Reminder_SnoozeButton"] = "{0} Min.",
            ["Tooltip_ReminderSnooze"] = "In {0} Minuten noch einmal erinnern",
            ["Tooltip_ReminderDone"] = "Erledigt",
            ["Tooltip_ReminderBadge"] = "Erinnerung: {0}",
            ["Status_ReminderSet"] = "Erinnerung: {0}",
            ["Balloon_Reminder"] = "Erinnerung: {0}",
            ["Repeat_None"] = "Nie",
            ["Repeat_Daily"] = "jeden Tag",
            ["Repeat_Weekdays"] = "Montag bis Freitag",
            ["Repeat_Weekly"] = "jede Woche",
            ["Repeat_Monthly"] = "jeden Monat",
            // Daily checklists
            ["Menu_RepeatDaily"] = "Täglich wiederholen",
            ["Tooltip_RepeatDaily"] = "Alle Häkchen werden entfernt, wenn ein neuer Tag beginnt ({0}), und die Fußzeile zählt die Tage in Folge, an denen alles erledigt war.",
            ["Status_RepeatDaily"] = "Häkchen verschwinden täglich um {0}",
            ["Tooltip_Streak"] = "Täglich wiederholen: Häkchen werden jeden Tag um {0} entfernt. Tage in Folge, an denen alles erledigt war: {1}",
            ["Status_PictureCopied"] = "Bild kopiert",
            ["Status_Copied"] = "Kopiert",
            ["Status_ClipboardBusy"] = "Zwischenablage belegt, bitte erneut versuchen",
            ["Hotkeys_BringFront"] = "Alle Notizen nach vorne holen",
            ["Hotkeys_BringFrontDesc"] = "Zeigt alle Notizen über den geöffneten Fenstern. Ein Klick auf ein anderes Fenster schickt sie zurück.",
            ["Hotkeys_TakenBalloon"] = "Von einem anderen Programm belegt: {0}. SmartNotes kann dieses Tastenkürzel gerade nicht nutzen.",
            ["Update_ErrorCheck"] = "Update-Prüfung fehlgeschlagen: {0}",
            ["Update_FolderReadOnly"] = "SmartNotes kann sich hier nicht selbst aktualisieren, weil Windows keine Änderungen in seinem Ordner erlaubt (zum Beispiel unter Programme). Die Download-Seite wird geöffnet, damit Sie die neue Version holen können.",
            ["Update_ChecksumMismatch"] = "der Download stimmt nicht mit der auf GitHub veröffentlichten Prüfsumme überein",
            ["Proofing_OpenFileFailed"] = "{0} konnte nicht geöffnet werden: {1}",
            ["FontSize_12"] = "12 pt (Kompakt)",
            ["FontSize_14"] = "14 pt (Klein)",
            ["FontSize_16"] = "16 pt (Standard)",
            ["FontSize_18"] = "18 pt (Groß)",
            ["FontSize_20"] = "20 pt (Sehr groß)",
            ["Placeholder_Title"] = "Titel (optional)...",
            ["Placeholder_Content"] = "Notiz schreiben...",
            ["Placeholder_NewChecklist"] = "Neue Aufgabe (Eingabetaste)...",
            ["Placeholder_NewSnippet"] = "Neuer Textbaustein (Eingabetaste)...",

            // Context Menu & More Options Menu
            ["Menu_SpellingSuggestions"] = "VORSCHLÄGE ZUR RECHTSCHREIBUNG",
            ["Menu_NoSuggestions"] = "(Keine Korrekturvorschläge)",
            ["Menu_IgnoreAll"] = "Alle Vorkommnisse ignorieren",
            ["Menu_Cut"] = "Ausschneiden",
            ["Menu_Copy"] = "Kopieren",
            ["Menu_Paste"] = "Einfügen",
            ["Menu_SelectAll"] = "Alles auswählen",
            ["Menu_Proofing"] = "Rechtschreibung & Sprache",
            ["Menu_SpellCheck"] = "Rechtschreibprüfung",
            ["Menu_SpellCheckEnabled"] = "Rechtschreibprüfung (Aktiviert)",
            ["Menu_SpellCheckDisabled"] = "Rechtschreibprüfung (Deaktiviert)",
            ["Menu_Autocorrect"] = "Häufige Tippfehler korrigieren",
            ["Menu_AutocorrectEnabled"] = "Häufige Tippfehler korrigieren (Aktiviert)",
            ["Menu_AutocorrectDisabled"] = "Häufige Tippfehler korrigieren (Deaktiviert)",
            ["Menu_AutoCapitalize"] = "Satzanfänge großschreiben",
            ["Menu_AutoCapitalizeEnabled"] = "Satzanfänge großschreiben (Aktiviert)",
            ["Menu_AutoCapitalizeDisabled"] = "Satzanfänge großschreiben (Deaktiviert)",
            ["Menu_SmartSymbols"] = "Sonderzeichen: -> zu →",
            ["Menu_SmartSymbolsEnabled"] = "Sonderzeichen: -> zu → (Aktiviert)",
            ["Menu_SmartSymbolsDisabled"] = "Sonderzeichen (Deaktiviert)",
            ["Menu_ProofingLang"] = "Wörterbuch-Sprache ({0})",
            ["Menu_Language"] = "Sprache",
            ["Menu_FontSize"] = "Schriftgröße ({0}pt)",
            ["Menu_IncreaseFontSize"] = "Schriftgröße vergrößern (+)",
            ["Menu_DecreaseFontSize"] = "Schriftgröße verkleinern (-)",
            ["Menu_ResetFontSize"] = "Schriftgröße zurücksetzen (16pt)",
            ["Menu_OpacityHeader"] = "Deckkraft ({0}%)",
            ["Menu_Opacity100"] = "100% Vollständig sichtbar",
            ["Menu_Opacity90"] = "90% Klar",
            ["Menu_Opacity80"] = "80% Glas",
            ["Menu_Opacity65"] = "65% Durchscheinend",
            ["Menu_Opacity50"] = "50% Dezent",
            ["Menu_DimUnfocusedEnabled"] = "Bei Inaktivität abdunkeln (Aktiviert)",
            ["Menu_DimUnfocusedDisabled"] = "Bei Inaktivität abdunkeln (Deaktiviert)",
            ["Menu_CopyAllContent"] = "Gesamten Inhalt kopieren (Strg+Umschalt+C)",
            ["Menu_ExportMarkdown"] = "Als Markdown exportieren (.md)",
            ["Menu_DuplicateNote"] = "Notiz duplizieren",
            ["Menu_ClearCompletedTasks"] = "Erledigte Aufgaben entfernen",
            ["Menu_DeleteNote"] = "Notiz löschen",

            // Color Palette & Transparency Popup
            ["ColorPopup_NoteStyle"] = "Design",
            ["Skin_Classic"] = "Klassisch",
            ["Skin_Cyberpunk"] = "Cyberpunk",
            ["Skin_EldenRing"] = "Elden Ring",
            ["Skin_Astral"] = "Astral",
            ["Skin_Terminal"] = "Terminal",
            ["Reminder_RemoveShort"] = "Entfernen",
            ["Pin_StuckInFront"] = "Gerade im Vordergrund",
            ["Tooltip_StuckInFront"] = "Am Desktop fixiert: Sie geht hinter deine Programme zurück, sobald du ein anderes Fenster anklickst.",
            ["Menu_ChooseProgram"] = "Programm wählen…",
            ["Picker_Search"] = "Programme suchen",
            ["Picker_Browse"] = "Durchsuchen…",
            ["Picker_Link"] = "Verknüpfen",
            ["Picker_Open"] = "offen",
            ["Picker_Loading"] = "Installierte Programme werden gesucht…",
            ["Picker_Count"] = "{0} Programme",
            ["Picker_FileFilter"] = "Programme (*.exe;*.lnk)|*.exe;*.lnk",
            ["Tooltip_SketchSize"] = "Größe: {0}",
            ["Sketch_SizeHeader"] = "Größe: {0}",
            ["Menu_AllNotes"] = "Alle Notizen",
            ["Menu_TidyUp"] = "Notizen aufräumen",
            ["Snippet_Checklist"] = "Checkliste ({0}/{1} erledigt): {2}",
            ["Snippet_CopyList"] = "Kopierliste ({0}): {1}",
            ["Snippet_Drawing"] = "(Zeichnung)",
            ["Snippet_EmptyDrawing"] = "(Leere Zeichnung)",
            ["Snippet_Empty"] = "(Leere Notiz)",
            ["Note_CopyTitle"] = "{0} (Kopie)",
            ["Tooltip_Shortcut"] = "Tastenkürzel: {0}",
            ["Toast_Close"] = "Schließen",
            ["Toast_ReminderTitle"] = "Erinnerung",
            ["Toast_ShowNote"] = "Notiz zeigen",
            ["Hotkeys_ToastTitle"] = "Tastenkürzel",
            ["Hotkeys_MovedBalloon"] = "Ein anderes Programm nutzt bereits {0}, daher nimmt SmartNotes die Taste nach dem Pfeil. Einstellungen › Tastenkürzel zeigt sie.",
            ["Sync_Title"] = "Sync-Ordner",
            ["Sync_Desc"] = "Dieselben Notizen auf deinen PCs über einen Ordner, den du schon synchronisierst (OneDrive, Dropbox, ein NAS). Kein Konto: Jeder PC schreibt dort seine eigene Datei, deine Notizen bleiben auch auf diesem PC.",
            ["Sync_Choose"] = "Ordner wählen…",
            ["Sync_TurnOff"] = "Ausschalten",
            ["Sync_Off"] = "Aus",
            ["Sync_OffDesc"] = "Notizen bleiben nur auf diesem PC.",
            ["Sync_AfterSave"] = "Startet beim Speichern. Deine Notizen werden vorher gesichert.",
            ["Sync_Status"] = "Zuletzt geprüft {0} · andere PCs im Ordner: {1}",
            ["Sync_Problem"] = "Der Ordner ist gerade nicht erreichbar ({0}). SmartNotes versucht es jede Minute wieder.",
            ["Sync_PickerTitle"] = "Wähle einen Ordner, den deine PCs synchronisieren (OneDrive, Dropbox, ein NAS)",
            ["Sync_NotDataFolder"] = "Wähle einen Ordner außerhalb des SmartNotes-Datenordners.",
            ["Tooltip_SketchMode"] = "Zu Zeichenmodus wechseln (mit Stift oder Maus zeichnen)",
            ["Tooltip_ActiveSketchMode"] = "Aktiv: Zeichenmodus",
            ["Tooltip_SketchPen"] = "Stift",
            ["Tooltip_SketchHighlighter"] = "Textmarker",
            ["Tooltip_SketchEraser"] = "Radierer",
            ["Tooltip_SketchClear"] = "Zeichnung leeren (bleibt in Frühere Versionen)",
            ["Status_SketchCleared"] = "Geleert, in Frühere Versionen gesichert",
            ["Export_DrawingAlt"] = "Zeichnung",
            ["Appearance_LivingTitle"] = "Lebendige Designs",
            ["Appearance_LivingDesc"] = "Kleine Animationen, solange eine Notiz aktiv ist oder die Maus darüber steht: Sternschnuppen bei Astral, eine atmende Rune bei Elden Ring, ein Glitch beim Speichern in Cyberpunk, ein Wachssiegel auf gesperrten Mittelalter-Notizen, leuchtende Tiefseewesen.",
            ["Skin_Blueprint"] = "Blaupause",
            ["Skin_InkWashi"] = "Tusche & Washi",
            ["Skin_DeepSea"] = "Tiefsee",
            ["ColorPopup_Creature"] = "Tiefseewesen",
            ["Skin_Medieval"] = "Mittelalter",
            ["Skin_Paper"] = "Haftnotiz",
            ["ColorPopup_Color"] = "Farbe",
            ["ColorPopup_GreatRunes"] = "Große Runen",
            ["ColorPopup_Constellation"] = "Sternbild",
            ["Constellation_Auto"] = "Automatisch (je Notiz)",
            ["ColorPopup_CustomColor"] = "Eigene Farbe",
            ["ColorPopup_NoteOpacity"] = "Deckkraft dieser Notiz",
            ["ColorPopup_DimUnfocused"] = "Alle Notizen verblassen, wenn unbenutzt",
            ["ColorPopup_UnfocusedOpacity"] = "Verblassen auf",

            // Theme Preset Swatch Names
            ["Theme_Amber"] = "Strahlendes Bernstein",
            ["Theme_Emerald"] = "Neon-Smaragd",
            ["Theme_Violet"] = "Cyber-Violett",
            ["Theme_Cyan"] = "Elektrisches Cyan",
            ["Theme_Rose"] = "Korallen-Rosa",
            ["Theme_Obsidian"] = "Obsidian-Blau",
            ["Theme_Gold"] = "Klassisches Notiz-Gold",
            ["Theme_Mint"] = "Frische Minze",

            // Timestamps & Status
            ["Time_JustNow"] = "Gerade eben",
            ["Time_MinutesAgo"] = "Vor {0} Min.",
            ["Time_HoursAgo"] = "Vor {0} Std.",
            ["Status_Typing"] = "Schreibt...",
            ["Status_Saved"] = "Gespeichert",
            ["Status_SaveFailed"] = "Nicht gespeichert, neuer Versuch...",
            ["Delete_FailedTitle"] = "Notiz behalten",
            ["Delete_FailedMsg"] = "Die Notiz konnte nicht in den Papierkorb verschoben werden und wurde deshalb nicht gelöscht. Details stehen in startup.log im SmartNotes-Datenordner.",
            ["Startup_FailedTitle"] = "SmartNotes konnte nicht starten",
            ["Startup_FailedMsg"] = "Beim Start von SmartNotes ist ein Fehler aufgetreten. Ihre Notizen wurden nicht verändert.\n\n{0}\n\nDetails stehen in {1}",
            ["Status_Locked"] = "GESPERRT",

            // Note Export
            ["Export_Filter"] = "Markdown-Datei (*.md)|*.md|Textdatei (*.txt)|*.txt",
            ["Export_Failed"] = "Notiz konnte nicht exportiert werden: {0}",
            ["Export_DialogTitle"] = "SmartNotes Export",
            ["Export_Heading"] = "Export-Hinweis",

            // Tray Menu
            ["Tray_NewNote"] = "Neue Notiz",
            ["Tray_BringAllToFront"] = "Alle Notizen in den Vordergrund",
            ["Tray_ShowAll"] = "Alle Notizen anzeigen",
            ["Tray_HideAll"] = "Alle Notizen ausblenden",
            ["Tray_Arrange"] = "Notizen auf Desktop anordnen",
            ["Tray_Trash"] = "Papierkorb (48h Wiederherstellung)",
            ["Tray_RestoreNote"] = "Wiederherstellen: \"{0}\" ({1})",
            ["Tray_RestoreAll"] = "Alle Notizen wiederherstellen",
            ["Tray_EmptyTrash"] = "Papierkorb jetzt leeren",
            ["Tray_OpenTrashFolder"] = "Papierkorb im Explorer öffnen...",
            ["Tray_NoTrashNotes"] = "(Keine kürzlich gelöschten Notizen)",
            ["Tray_Startup"] = "Mit Windows starten",
            ["Tray_Settings"] = "Einstellungen & Optionen...",
            ["Tray_OptimizeRam"] = "Arbeitsspeicher optimieren (RAM)",
            ["Tray_CheckUpdates"] = "Nach Updates suchen... (v{0})",
            ["Tray_Exit"] = "SmartNotes beenden",
            ["Tray_RamOptimizedBalloon"] = "RAM-Arbeitsspeicher auf {0:F1} MB reduziert ({1:F1} MB freigegeben)!",
            ["Tray_TimeLeftHours"] = "Noch {0} Std.",
            ["Tray_TimeLeftMinutes"] = "Noch {0} Min.",
            ["Tray_TooltipCount"] = "SmartNotes - {0} Notiz{1} auf dem Desktop",

            // Balloon Notifications
            ["Balloon_NotesArranged"] = "Notizen übersichtlich auf dem Desktop angeordnet!",
            ["Balloon_NoteRestored"] = "Notiz \"{0}\" auf dem Desktop wiederhergestellt!",
            ["Balloon_NotesRestoredCount"] = "{0} Notiz{1} auf dem Desktop wiederhergestellt!",
            ["Balloon_TrashEmptied"] = "Papierkorb wurde geleert.",
            ["Balloon_BroughtToFront"] = "Notizen aktiviert und in den Vordergrund geholt!",

            // Updater Messages
            ["Update_DialogTitle"] = "SmartNotes Updater",
            ["Update_UpToDateTitle"] = "SmartNotes ist auf dem neuesten Stand!",
            ["Update_UpToDateMsg"] = "Sie verwenden die neueste Version (v{0}). Keine neuen Updates verfügbar.",
            ["Update_AvailableTitle"] = "Neue Version verfügbar!",
            ["Update_AvailableMsg"] = "• Installierte Version: v{0}\n• Neueste Version: v{1}\n\nMöchten Sie dieses Update jetzt herunterladen und installieren?",
            ["Update_ToastTitle"] = "SmartNotes Update verfügbar",
            ["Update_ToastMsg"] = "Version v{0} steht zur Installation bereit!",
            ["Update_ErrorNetwork"] = "GitHub Releases kann derzeit nicht erreicht werden. Bitte überprüfen Sie Ihre Internetverbindung.",
            ["Update_ErrorApply"] = "Automatisches Update fehlgeschlagen: {0}\nDie Release-Seite wird im Browser geöffnet...",
            ["Update_ManualRequired"] = "Manuelles Update erforderlich",
            ["Update_ConnectionNotice"] = "Verbindungshinweis",

            // ModernMessageBox Buttons
            ["MsgBox_GotIt"] = "Verstanden",
            ["MsgBox_OK"] = "OK",
            ["MsgBox_Cancel"] = "Abbrechen",
            ["MsgBox_Yes"] = "Ja",
            ["MsgBox_YesUpdate"] = "Ja, Jetzt aktualisieren",
            ["MsgBox_No"] = "Nein"
        };

        _strings["en"] = en;
        _strings["de"] = de;
    }
}
