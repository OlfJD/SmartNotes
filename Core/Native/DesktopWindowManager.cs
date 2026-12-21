using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using SmartNotes.Core.Models;
using SmartNotes.UI.Windows;

namespace SmartNotes.Core.Native;

public class DesktopWindowManager
{
    private class ClusterMemberInfo
    {
        public StickyNoteWindow Window { get; set; } = null!;
        public IntPtr Hwnd { get; set; }
        public int StartX { get; set; }
        public int StartY { get; set; }
        public int CurrentX { get; set; }
        public int CurrentY { get; set; }
    }

    private readonly Window _window;
    private IntPtr _hwnd = IntPtr.Zero;
    private HwndSource? _hwndSource;
    private NotePinMode _currentPinMode = NotePinMode.DesktopStuck;
    private bool _isInteracting = false;

    private bool _isModalMove = false;
    private Win32Api.POINT _dragStartCursor;
    private Win32Api.POINT _dragStartWinPos;

    private List<Win32Api.RECT> _workAreas = new(); // read once per drag

    private readonly List<ClusterMemberInfo> _activeClusterSiblings = new();
    private readonly HashSet<Guid> _clusterNoteIds = new();

    public NotePinMode PinMode => _currentPinMode;

    private bool _raised;

    /// <summary>A Desktop Stuck note that is in front of other programs right now (while it is used, or after Bring All
    /// to Front); it goes back to the bottom when another program takes the focus.</summary>
    public bool IsRaised => _raised;

    /// <summary>The note went in front of the programs, or back behind them.</summary>
    public event Action? RaisedChanged;

    private void SetRaised(bool raised)
    {
        if (_currentPinMode != NotePinMode.DesktopStuck || _floating) raised = false;
        if (_raised == raised) return;
        _raised = raised;
        RaisedChanged?.Invoke();
    }

    public DesktopWindowManager(Window window)
    {
        _window = window;
        _window.SourceInitialized += OnSourceInitialized;
        _window.Closed += OnWindowClosed;
    }

    public void StartDrag()
    {
        _isModalMove = true;
        _workAreas = ScreenPlacement.WorkAreas();
        Win32Api.GetCursorPos(out _dragStartCursor);

        if (_hwnd != IntPtr.Zero && Win32Api.GetWindowRect(_hwnd, out var winRect))
        {
            _dragStartWinPos = new Win32Api.POINT(winRect.left, winRect.top);
        }
        else
        {
            _dragStartWinPos = new Win32Api.POINT((int)_window.Left, (int)_window.Top);
        }

        _activeClusterSiblings.Clear();
        _clusterNoteIds.Clear();

        // Check if breakaway modifier key is held (Alt or Ctrl) to drag only this single note
        bool isBreakaway = (Keyboard.Modifiers & (ModifierKeys.Alt | ModifierKeys.Control)) != 0
            || (Win32Api.GetAsyncKeyState(Win32Api.VK_MENU) < 0)
            || (Win32Api.GetAsyncKeyState(Win32Api.VK_CONTROL) < 0);

        if (!isBreakaway && _window is StickyNoteWindow rootNote && App.Instance != null)
        {
            var allWindows = App.Instance.ActiveNoteWindows;
            var cluster = NoteClusterEngine.GetConnectedCluster(rootNote, allWindows);

            if (cluster.Count > 1)
            {
                // Only the highest point (top-most) note of the stack acts as the handle to drag the entire cluster!
                var stackLeader = NoteClusterEngine.GetStackLeader(cluster);

                if (rootNote == stackLeader)
                {
                    foreach (var win in cluster)
                    {
                        _clusterNoteIds.Add(win.Note.Id);
                        if (win != rootNote)
                        {
                            var hwnd = new WindowInteropHelper(win).Handle;
                            if (hwnd != IntPtr.Zero && Win32Api.GetWindowRect(hwnd, out var sibRect))
                            {
                                _activeClusterSiblings.Add(new ClusterMemberInfo
                                {
                                    Window = win,
                                    Hwnd = hwnd,
                                    StartX = sibRect.left,
                                    StartY = sibRect.top,
                                    CurrentX = sibRect.left,
                                    CurrentY = sibRect.top
                                });
                            }
                        }
                    }
                    return;
                }
            }

            // If not the leader, or single note: drag ONLY this individual note normally!
            _clusterNoteIds.Add(rootNote.Note.Id);
        }
        else if (_window is StickyNoteWindow rootSingle)
        {
            _clusterNoteIds.Add(rootSingle.Note.Id);
        }
    }

    public void EndDrag()
    {
        _isModalMove = false;

        if (_activeClusterSiblings.Count > 0)
        {
            foreach (var sibling in _activeClusterSiblings)
            {
                try
                {
                    var source = PresentationSource.FromVisual(sibling.Window);
                    if (source?.CompositionTarget != null)
                    {
                        var matrix = source.CompositionTarget.TransformFromDevice;
                        var dipPoint = matrix.Transform(new Point(sibling.CurrentX, sibling.CurrentY));
                        sibling.Window.Left = dipPoint.X;
                        sibling.Window.Top = dipPoint.Y;
                    }
                    else
                    {
                        sibling.Window.Left = sibling.CurrentX;
                        sibling.Window.Top = sibling.CurrentY;
                    }
                    sibling.Window.SaveNoteState();
                }
                catch { }
            }
            _activeClusterSiblings.Clear();
        }
        _clusterNoteIds.Clear();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(_window).Handle;
        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WndProc);

        ApplyToolWindowStyle();
        ApplyPinMode(_currentPinMode);
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        if (_hwndSource != null)
        {
            _hwndSource.RemoveHook(WndProc);
            _hwndSource = null;
        }
    }

    public void SetInteracting(bool interacting)
    {
        _isInteracting = interacting;
        if (!interacting) LowerAfterDeactivate();
    }

    private bool _lowerPending;

    /// <summary>
    /// A Desktop Stuck note lost focus. Once the switch has settled, send it back to the bottom, but only when
    /// focus really left SmartNotes. Moving between our own notes (clicking note 1, then note 2; Bring All to Front)
    /// must keep them where they are, or a note drops behind the raised Show Desktop window or behind other apps
    /// (GitHub issues #1 and #3). When the desktop itself took focus, ShowDesktopWatcher places the notes.
    /// </summary>
    private void LowerAfterDeactivate()
    {
        _isInteracting = false;
        if (_currentPinMode != NotePinMode.DesktopStuck || _lowerPending) return;
        _lowerPending = true;
        _window.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _lowerPending = false;
            if (_currentPinMode != NotePinMode.DesktopStuck || _window.IsActive) return;
            if (ForegroundKeepsNotesUp()) return;
            SendToDesktopBottom();
        });
    }

    private static bool ForegroundKeepsNotesUp()
    {
        IntPtr fg = Win32Api.GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;
        Win32Api.GetWindowThreadProcessId(fg, out uint pid);
        if (pid == (uint)Environment.ProcessId) return true;
        return ShowDesktopWatcher.IsDesktopWindow(Win32Api.GetAncestor(fg, Win32Api.GA_ROOT));
    }

    private static readonly uint WmBringToFront = Win32Api.RegisterWindowMessage("SmartNotes_BringToFront_Broadcast_987654");

    public void BringToFront()
    {
        _isInteracting = true;
        if (_hwnd == IntPtr.Zero) return;

        if (_currentPinMode == NotePinMode.AlwaysOnTop)
        {
            _window.Topmost = true;
            Win32Api.SetWindowPos(_hwnd, Win32Api.HWND_TOPMOST, 0, 0, 0, 0,
                Win32Api.SWP_NOMOVE | Win32Api.SWP_NOSIZE | Win32Api.SWP_SHOWWINDOW);
        }
        else
        {
            _window.Topmost = false;
            Win32Api.SetWindowPos(_hwnd, Win32Api.HWND_TOP, 0, 0, 0, 0,
                Win32Api.SWP_NOMOVE | Win32Api.SWP_NOSIZE | Win32Api.SWP_SHOWWINDOW);
        }

        Win32Api.SetForegroundWindow(_hwnd);
        SetRaised(true);

        try
        {
            _window.Activate();
            _window.Focus();
        }
        catch { }
    }

    /// <summary>Puts the note on top of the normal windows (or the topmost band) without taking focus.</summary>
    public void RaiseWithoutActivating()
    {
        if (_hwnd == IntPtr.Zero) return;
        _isInteracting = true;
        bool onTop = _currentPinMode == NotePinMode.AlwaysOnTop;
        _window.Topmost = onTop;
        Win32Api.SetWindowPos(_hwnd, onTop ? Win32Api.HWND_TOPMOST : Win32Api.HWND_TOP, 0, 0, 0, 0,
            Win32Api.SWP_NOMOVE | Win32Api.SWP_NOSIZE | Win32Api.SWP_NOACTIVATE | Win32Api.SWP_SHOWWINDOW);
        SetRaised(true);
    }

    private bool _floating;

    /// <summary>
    /// Floating: on top of everything (topmost) without ever taking the focus when it appears. Used by app-linked notes
    /// (over their program, see AppLink) and by a note whose reminder is ringing. Otherwise the note's own pin mode applies.
    /// </summary>
    public void SetFloating(bool floating, NotePinMode savedMode)
    {
        _floating = floating;
        ApplyPinMode(floating ? NotePinMode.AlwaysOnTop : savedMode);
    }

    /// <summary>SWP_SHOWWINDOW, but never for a note that was hidden: with it, a note hidden while it had the focus (Hide All,
    /// a linked note) came back as soon as the lost focus sent it to the bottom, and Settings > Save showed all hidden notes.</summary>
    private uint ShowFlag => _window.IsLoaded && !_window.IsVisible ? 0 : Win32Api.SWP_SHOWWINDOW;

    public void ApplyPinMode(NotePinMode pinMode)
    {
        _currentPinMode = pinMode;
        SetRaised(false);
        if (_hwnd == IntPtr.Zero) return;

        switch (pinMode)
        {
            case NotePinMode.DesktopStuck:
                _window.Topmost = false;
                _isInteracting = false;
                Win32Api.SetWindowPos(_hwnd, Win32Api.HWND_BOTTOM, 0, 0, 0, 0,
                    Win32Api.SWP_NOMOVE | Win32Api.SWP_NOSIZE | Win32Api.SWP_NOACTIVATE | ShowFlag);
                break;

            case NotePinMode.AlwaysOnTop:
                _window.Topmost = true;
                _isInteracting = true;
                Win32Api.SetWindowPos(_hwnd, Win32Api.HWND_TOPMOST, 0, 0, 0, 0,
                    Win32Api.SWP_NOMOVE | Win32Api.SWP_NOSIZE | ShowFlag | (_floating || ShowFlag == 0 ? Win32Api.SWP_NOACTIVATE : 0));
                break;

            case NotePinMode.Normal:
                _window.Topmost = false;
                _isInteracting = true;
                Win32Api.SetWindowPos(_hwnd, Win32Api.HWND_NOTOPMOST, 0, 0, 0, 0,
                    Win32Api.SWP_NOMOVE | Win32Api.SWP_NOSIZE | ShowFlag | (ShowFlag == 0 ? Win32Api.SWP_NOACTIVATE : 0));
                break;
        }
    }

    public void SendToDesktopBottom()
    {
        if (_hwnd == IntPtr.Zero) return;
        SetRaised(false);
        if (_currentPinMode == NotePinMode.DesktopStuck)
        {
            _isInteracting = false;
            Win32Api.SetWindowPos(_hwnd, Win32Api.HWND_BOTTOM, 0, 0, 0, 0,
                Win32Api.SWP_NOMOVE | Win32Api.SWP_NOSIZE | Win32Api.SWP_NOACTIVATE | ShowFlag);
        }
    }

    private void ApplyToolWindowStyle()
    {
        if (_hwnd == IntPtr.Zero) return;
        int exStyle = Win32Api.GetWindowLong(_hwnd, Win32Api.GWL_EXSTYLE);
        // Add WS_EX_TOOLWINDOW so it doesn't clutter taskbar / Alt+Tab
        exStyle |= Win32Api.WS_EX_TOOLWINDOW;
        Win32Api.SetWindowLong(_hwnd, Win32Api.GWL_EXSTYLE, exStyle);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_SYSCOMMAND = 0x0112;
        const int SC_KEYMENU = 0xF100;

        // A monitor was plugged in or out, or the screens were rearranged: make sure no note is left off-screen
        if (msg == Win32Api.WM_DISPLAYCHANGE)
        {
            App.Instance?.ScheduleNotesOntoScreens();
        }

        // Suppress Alt+Space system menu
        if (msg == WM_SYSCOMMAND && ((int)wParam & 0xFFF0) == SC_KEYMENU)
        {
            handled = true;
            return IntPtr.Zero;
        }

        if (msg == WmBringToFront)
        {
            _window.Dispatcher.Invoke(() =>
            {
                _window.Show();
                BringToFront();
            });
            handled = true;
            return IntPtr.Zero;
        }

        if (msg == Win32Api.WM_ENTERSIZEMOVE)
        {
            // not again when the press already started it: Windows gets here only after the pointer has moved a little, and
            // measured from there, a note dragged quickly trailed behind the pointer
            if (!_isModalMove) StartDrag();
        }
        else if (msg == Win32Api.WM_EXITSIZEMOVE)
        {
            EndDrag();
        }
        else if (msg == Win32Api.WM_MOVING)
        {
            try
            {
                var currentRect = Marshal.PtrToStructure<Win32Api.RECT>(lParam);

                var excludedIds = _clusterNoteIds.Count > 0 
                    ? _clusterNoteIds 
                    : (_window is UI.Windows.StickyNoteWindow sn ? new HashSet<Guid> { sn.Note.Id } : new HashSet<Guid>());

                var otherRects = App.Instance?.GetOtherNoteRects(excludedIds) ?? new List<Win32Api.RECT>();

                Win32Api.RECT baseRect;
                Win32Api.POINT over; // the note snaps to the edges of the screen this point is on
                if (_isModalMove && Win32Api.GetCursorPos(out var curCursor))
                {
                    int rawLeft = _dragStartWinPos.x + (curCursor.x - _dragStartCursor.x);
                    int rawTop = _dragStartWinPos.y + (curCursor.y - _dragStartCursor.y);
                    baseRect = new Win32Api.RECT(rawLeft, rawTop, rawLeft + currentRect.Width, rawTop + currentRect.Height);
                    over = curCursor;
                }
                else
                {
                    baseRect = currentRect;
                    over = new Win32Api.POINT(currentRect.left + currentRect.Width / 2, currentRect.top + currentRect.Height / 2);
                }
                // in pixels, like everything else here (SystemParameters.WorkArea is the main screen in scaled units)
                var screenRect = ScreenPlacement.AreaAt(over.x, over.y, _workAreas) ?? baseRect;

                // snap the visible body (shaped skins draw inside their window), then move the window by the same amount
                var inset = _window is StickyNoteWindow note ? note.VisualInsetPx : default;
                var snapped = ScreenRects.Inflate(
                    MagneticSnapEngine.CalculateSnap(ScreenRects.Deflate(baseRect, inset), otherRects, screenRect, threshold: 22), inset);

                int deltaX = snapped.left - _dragStartWinPos.x;
                int deltaY = snapped.top - _dragStartWinPos.y;

                bool isBreakawayLive = (Win32Api.GetAsyncKeyState(Win32Api.VK_MENU) < 0)
                    || (Win32Api.GetAsyncKeyState(Win32Api.VK_CONTROL) < 0);

                if (!isBreakawayLive)
                {
                    // Move all sibling windows in the docked cluster synchronously
                    foreach (var sibling in _activeClusterSiblings)
                    {
                        sibling.CurrentX = sibling.StartX + deltaX;
                        sibling.CurrentY = sibling.StartY + deltaY;

                        Win32Api.SetWindowPos(
                            sibling.Hwnd,
                            IntPtr.Zero,
                            sibling.CurrentX,
                            sibling.CurrentY,
                            0, 0,
                            Win32Api.SWP_NOSIZE | Win32Api.SWP_NOZORDER | Win32Api.SWP_NOACTIVATE | Win32Api.SWP_SHOWWINDOW
                        );
                    }
                }
                else if (_activeClusterSiblings.Count > 0)
                {
                    // If broken away mid-drag with Alt/Ctrl, restore siblings to original positions
                    foreach (var sibling in _activeClusterSiblings)
                    {
                        sibling.CurrentX = sibling.StartX;
                        sibling.CurrentY = sibling.StartY;
                        Win32Api.SetWindowPos(
                            sibling.Hwnd,
                            IntPtr.Zero,
                            sibling.StartX,
                            sibling.StartY,
                            0, 0,
                            Win32Api.SWP_NOSIZE | Win32Api.SWP_NOZORDER | Win32Api.SWP_NOACTIVATE | Win32Api.SWP_SHOWWINDOW
                        );
                    }
                    _activeClusterSiblings.Clear();
                }

                Marshal.StructureToPtr(snapped, lParam, false);
                handled = true;
                return (IntPtr)1;
            }
            catch { }
        }
        else if (_currentPinMode == NotePinMode.DesktopStuck)
        {
            if (msg == Win32Api.WM_ACTIVATE)
            {
                int wa = (int)(wParam.ToInt64() & 0xFFFF);
                if (wa == Win32Api.WA_INACTIVE) LowerAfterDeactivate();
            }
            else if (msg == Win32Api.WM_KILLFOCUS)
            {
                LowerAfterDeactivate();
            }
            else if (msg == Win32Api.WM_ACTIVATEAPP)
            {
                if (wParam == IntPtr.Zero) LowerAfterDeactivate();
            }
        }

        return IntPtr.Zero;
    }
}
