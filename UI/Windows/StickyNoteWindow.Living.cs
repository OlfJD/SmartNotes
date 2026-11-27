using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using SmartNotes.Core.Models;
using SmartNotes.UI.Controls;
using SmartNotes.UI.Skins;
using Path = System.Windows.Shapes.Path;
using Image = System.Windows.Controls.Image;
using Rectangle = System.Windows.Shapes.Rectangle;

namespace SmartNotes.UI.Windows;

/// <summary>
/// Living themes (on by default; Settings > Note Appearance turns them off): small animations that run only while the
/// note is focused or under the mouse, so an idle desktop costs nothing. Every animation has a capped frame rate
/// (Anim.AtFps): a note is a layered window that WPF repaints whole for each frame.
///   Astral: now and then a shooting star crosses the sky.
///   Elden Ring: the Great Rune slowly breathes.
///   Deep Sea: the bubbles rise, the creature floats (a jellyfish pulses upward and sinks, an anglerfish hovers and
///     drifts, a nautilus bobs and rocks) and its light breathes. With living themes on, the painted body leaves the
///     bubbles and the creature out and they are layers of their own, moved by one 15 fps clock; when the note is left
///     alone everything stays where it is (and goes on from there next time), so nothing keeps running.
///   Cyberpunk: a short glitch now and then, and whenever an edit is saved.
///   Medieval: a wax seal is pressed onto the scroll when the note is locked (and stays while it is locked).
/// </summary>
public partial class StickyNoteWindow
{
    private bool _hovered;
    private DispatcherTimer? _shootingStarTimer;
    private Ellipse? _breathingGlow;
    private Image? _waxSeal;
    private readonly Random _livingRandom = new();

    private bool LivingOn => _settingsService.Settings.LivingThemes;
    private bool LivingActive => LivingOn && (IsActive || _hovered) && IsVisible;

    /// <summary>Starts or stops the ambient animations; call when focus, hover, skin, size or the setting changes.</summary>
    public void UpdateLiving()
    {
        if (LivingLayer == null) return;
        bool active = LivingActive;
        string skin = _currentSkin.Key;
        // now-and-then events: a shooting star (Astral), a glitch (Cyberpunk)
        if (active && skin is NoteSkin.AstralKey or NoteSkin.CyberpunkKey)
        {
            if (_shootingStarTimer == null)
            {
                _shootingStarTimer = new DispatcherTimer();
                _shootingStarTimer.Tick += (s, e) =>
                {
                    _shootingStarTimer.Interval = TimeSpan.FromSeconds(3 + _livingRandom.NextDouble() * 5);
                    if (!LivingActive) _shootingStarTimer.Stop();
                    else if (_currentSkin.Key == NoteSkin.AstralKey) LaunchShootingStar();
                    else if (_currentSkin.Key == NoteSkin.CyberpunkKey) GlitchIfLiving();
                    else _shootingStarTimer.Stop();
                };
            }
            if (!_shootingStarTimer.IsEnabled)
            {
                _shootingStarTimer.Interval = TimeSpan.FromSeconds(0.8);
                _shootingStarTimer.Start();
            }
        }
        else
        {
            _shootingStarTimer?.Stop();
        }

        // Deep Sea: bubbles and the creature as moving layers (before the glow, which goes into the creature's layer)
        UpdateSeaLife(active);

        // breathing glow over the rune or the creature
        if (active && BreathingGlowPlacement() is { } glow)
        {
            ShowBreathingGlow(glow.Centre, glow.Radius);
        }
        else
        {
            HideBreathingGlow();
        }

        UpdateWaxSeal(animate: false);
    }

    private DispatcherTimer? _hoverCheck;

    private void Window_MouseEnter_Living()
    {
        _hovered = true;
        UpdateLiving();
        // WPF only notices the mouse leaving when it moves: a window that slides over the note (Alt+Tab) would leave
        // the note "hovered" and its animation running behind that window. So check what is under the cursor.
        if (_hoverCheck == null)
        {
            _hoverCheck = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            _hoverCheck.Tick += (s, e) =>
            {
                if (_hovered && IsUnderCursor()) return;
                _hoverCheck.Stop();
                if (!_hovered) return;
                _hovered = false;
                UpdateLiving();
            };
        }
        _hoverCheck.Start();
    }

    private bool IsUnderCursor()
    {
        if (!Core.Native.Win32Api.GetCursorPos(out var p)) return false;
        var under = Core.Native.Win32Api.GetAncestor(Core.Native.Win32Api.WindowFromPoint(p), Core.Native.Win32Api.GA_ROOT);
        return under == new System.Windows.Interop.WindowInteropHelper(this).Handle;
    }

    private void Window_MouseLeave_Living()
    {
        _hovered = false;
        _hoverCheck?.Stop();
        UpdateLiving();
    }

    // ---------------------------------------------------------------- Astral: shooting star

    private void LaunchShootingStar()
    {
        double w = RootGrid.ActualWidth, h = RootGrid.ActualHeight;
        if (w < 200 || h < 160) return;
        double top = _currentSkin.ContentInset.Top + 50, bottom = h - 60;
        if (bottom - top < 30) return;

        double length = 50 + _livingRandom.NextDouble() * 40;
        double angle = (18 + _livingRandom.NextDouble() * 22) * Math.PI / 180;   // falling to the left
        var dir = new Vector(-Math.Cos(angle), Math.Sin(angle));
        var start = new Point(w * (0.55 + _livingRandom.NextDouble() * 0.4), top + _livingRandom.NextDouble() * (bottom - top) * 0.5);
        double travel = 90 + _livingRandom.NextDouble() * 70;

        var glow = _currentTheme.GlowBrush.Color;
        var tail = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 0),
            GradientStops =
            {
                new GradientStop(Color.FromArgb(0, glow.R, glow.G, glow.B), 0),
                new GradientStop(Color.FromArgb(150, glow.R, glow.G, glow.B), 0.7),
                new GradientStop(Colors.White, 1),
            }
        };
        var star = new Path
        {
            Data = new LineGeometry(new Point(0, 0), new Point(length, 0)),
            Stroke = tail,
            StrokeThickness = 1.6,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Opacity = 0,
        };
        // the line is drawn pointing right; turn it so its bright end leads along dir
        var move = new TranslateTransform(start.X, start.Y);
        star.RenderTransform = new TransformGroup
        {
            Children = { new TranslateTransform(-length, 0), new RotateTransform(Math.Atan2(dir.Y, dir.X) * 180 / Math.PI), move }
        };
        LivingLayer.Children.Add(star);

        var duration = TimeSpan.FromSeconds(0.75);
        move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(start.X, start.X + dir.X * travel, duration) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn } }.AtFps(30));
        move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(start.Y, start.Y + dir.Y * travel, duration) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn } }.AtFps(30));
        var fade = new DoubleAnimationUsingKeyFrames { Duration = duration }.AtFps(30);
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromPercent(0)));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromPercent(0.25)));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromPercent(1)));
        fade.Completed += (s, e) => LivingLayer.Children.Remove(star);
        star.BeginAnimation(OpacityProperty, fade);
    }

    // ---------------------------------------------------------------- Elden Ring rune, Deep Sea creature: breathing glow

    private (Point Centre, double Radius)? BreathingGlowPlacement()
    {
        double w = RootGrid.ActualWidth, h = RootGrid.ActualHeight;
        if (_currentSkin.Key == NoteSkin.EldenRingKey && EldenRingArt.RunePlacement(w, h, RuneBottomReserve(h)) is { } rune)
        {
            return (rune.Centre, rune.Box * 0.42);
        }
        if (_currentSkin.Key == NoteSkin.DeepSeaKey && DeepSeaArt.CreaturePlacement(w, h, RuneBottomReserve(h)) is { } creature)
        {
            string tag = _note.Id.ToString("N").Substring(0, 4).ToUpperInvariant();
            string which = DeepSeaArt.Resolve(_note.GetEmblem(NoteSkin.DeepSeaKey), tag);
            return (DeepSeaArt.GlowPoint(which, creature.Origin, creature.Box), creature.Box * (which == "Anglerfish" ? 0.2 : 0.38));
        }
        return null;
    }

    private void ShowBreathingGlow(Point centre, double radius)
    {
        var c = _currentTheme.GlowBrush.Color;
        // over a floating creature the glow floats with it: it goes into the creature's layer
        Panel parent = LivingLayer;
        if (_creatureLayer != null && _currentSkin.Key == NoteSkin.DeepSeaKey)
        {
            parent = _creatureLayer;
            centre = new Point(centre.X - _creatureOrigin.X, centre.Y - _creatureOrigin.Y);
        }
        if (_breathingGlow != null && VisualTreeHelper.GetParent(_breathingGlow) != parent) HideBreathingGlow();
        if (_breathingGlow == null)
        {
            _breathingGlow = new Ellipse { IsHitTestVisible = false, Opacity = 0 };
            parent.Children.Add(_breathingGlow);
            if (parent == _creatureLayer)
            {
                ApplySeaFrame(); // the sea's own clock sets its brightness, in step with the rest of the scene
            }
            else
            {
                _breathingGlow.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 0.55, TimeSpan.FromSeconds(2.2))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
                }.AtFps(12)); // a slow breath needs few frames: each one repaints the whole (layered) window
            }
        }
        _breathingGlow.Fill = new RadialGradientBrush
        {
            GradientStops =
            {
                new GradientStop(Color.FromArgb(150, c.R, c.G, c.B), 0),
                new GradientStop(Color.FromArgb(50, c.R, c.G, c.B), 0.5),
                new GradientStop(Color.FromArgb(0, c.R, c.G, c.B), 1),
            }
        };
        _breathingGlow.Width = _breathingGlow.Height = radius * 2;
        Canvas.SetLeft(_breathingGlow, centre.X - radius);
        Canvas.SetTop(_breathingGlow, centre.Y - radius);
    }

    private void HideBreathingGlow()
    {
        if (_breathingGlow == null) return;
        _breathingGlow.BeginAnimation(OpacityProperty, null); // no animation left running
        (VisualTreeHelper.GetParent(_breathingGlow) as Panel)?.Children.Remove(_breathingGlow);
        _breathingGlow = null;
    }

    // ---------------------------------------------------------------- Deep Sea: rising bubbles, floating creature

    // One clock for the whole scene (bubbles, creature, its glow): separate WPF animations would each pick their own
    // frame times, and every frame of any of them repaints the whole layered window. 15 fps is plenty for slow water.
    private const int SeaFps = 15;

    private Canvas? _creatureLayer;
    private Point _creatureOrigin;
    private TranslateTransform? _creatureMove;
    private ScaleTransform? _creatureSquash;
    private RotateTransform? _creatureRock;
    private string _creatureKind = "";
    private readonly List<SeaBubble> _bubbles = new();
    private string _seaLifeFor = ""; // size, creature and colour the layers were built for
    private DispatcherTimer? _seaClock;
    private double _seaTime;         // seconds of movement so far; only counts while the note is in use
    private DateTime _seaLastTick;

    /// <param name="Full">Its opacity in mid-water (dimmed like the vignette would at its place).</param>
    /// <param name="Phase">Where on its way up it starts (0 = bottom, 1 = surface): where the painter puts it.</param>
    private sealed record SeaBubble(FrameworkElement Element, TranslateTransform Move, double Travel, double Duration, double Full, double Phase, double Wobble);

    private void UpdateSeaLife(bool active)
    {
        double w = RootGrid.ActualWidth, h = RootGrid.ActualHeight;
        bool want = LivingOn && _currentSkin.Key == NoteSkin.DeepSeaKey && SkinArtHost.Drawing != null;
        string tag = _note.Id.ToString("N").Substring(0, 4).ToUpperInvariant();
        string creature = DeepSeaArt.Resolve(_note.GetEmblem(NoteSkin.DeepSeaKey), tag);
        string key = want ? $"{w:0}x{h:0}|{RuneBottomReserve(h):0}|{creature}|{_currentTheme.GlowBrush.Color}|{_currentTheme.BgBrush.Color}" : "";
        if (key != _seaLifeFor)
        {
            RemoveSeaLife();
            _seaLifeFor = key;
            if (want) BuildSeaLife(w, h, tag, creature);
        }
        if (!want) return;
        if (active) StartSeaLife();
        else StopSeaLife();
    }

    private void BuildSeaLife(double w, double h, string tag, string creature)
    {
        // the creature (with its glow, added later) in a layer of its own, dimmed like the vignette would
        if (DeepSeaArt.CreaturePlacement(w, h, RuneBottomReserve(h)) is { } place)
        {
            var (origin, box) = place;
            _creatureOrigin = origin;
            _creatureKind = creature;
            var body = new DrawingHost
            {
                Drawing = DeepSeaArt.CreatureDrawing(creature, box, _currentTheme, tag),
                IsHitTestVisible = false,
                // moved, squeezed and rocked as a picture instead of drawing its gradients again (measured a little cheaper)
                CacheMode = new BitmapCache { EnableClearType = false },
            };
            _creatureMove = new TranslateTransform();
            _creatureSquash = new ScaleTransform(1, 1, box * 0.55, box * 0.06);  // jellyfish: from the top of the bell
            _creatureRock = new RotateTransform(0, box * 0.55, box * 0.52);      // nautilus: around the shell
            _creatureLayer = new Canvas
            {
                IsHitTestVisible = false,
                Opacity = DeepSeaArt.VignetteVisibility(w, h, new Point(origin.X + box / 2, origin.Y + box / 2)),
                RenderTransform = new TransformGroup { Children = { _creatureSquash, _creatureRock, _creatureMove } },
            };
            _creatureLayer.Children.Add(body);
            Canvas.SetLeft(_creatureLayer, origin.X);
            Canvas.SetTop(_creatureLayer, origin.Y);
            LivingLayer.Children.Insert(0, _creatureLayer);
        }

        // the bubbles: each sits where the painter would put it and later rises from the bottom of the column to the surface
        var glow = _currentTheme.GlowBrush.Color;
        double floor = h - 24, surface = DeepSeaArt.Surface + 8;
        foreach (var (c, r) in DeepSeaArt.Bubbles(w, h, tag))
        {
            var group = new DrawingGroup();
            using (var dc = group.Open()) DeepSeaArt.DrawBubble(dc, new Point(0, 0), r, glow);
            group.Freeze();
            double travel = floor - surface;
            if (travel < 40) continue;
            var move = new TranslateTransform();
            var bubble = new DrawingHost { Drawing = group, IsHitTestVisible = false, RenderTransform = move };
            Canvas.SetLeft(bubble, c.X);
            Canvas.SetTop(bubble, floor);
            LivingLayer.Children.Add(bubble);
            // bigger bubbles rise faster: about 25-45 px a second
            _bubbles.Add(new SeaBubble(bubble, move, travel, travel / (25 + r * 5), DeepSeaArt.VignetteVisibility(w, h, c),
                Math.Clamp((floor - c.Y) / travel, 0, 1), 1.8 + _livingRandom.NextDouble() * 1.6));
        }
        _seaTime = 0;
        ApplySeaFrame(); // the picture at rest: everything where the painter would put it
    }

    private void StartSeaLife()
    {
        if (_seaClock == null)
        {
            _seaClock = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromSeconds(1.0 / SeaFps) };
            _seaClock.Tick += (s, e) =>
            {
                var now = DateTime.UtcNow;
                _seaTime += Math.Min(0.2, (now - _seaLastTick).TotalSeconds); // a stall doesn't make things jump
                _seaLastTick = now;
                ApplySeaFrame();
            };
        }
        if (_seaClock.IsEnabled) return;
        _seaLastTick = DateTime.UtcNow;
        _seaClock.Start();
    }

    /// <summary>Stops the clock: everything stays where it is and goes on from there next time.</summary>
    private void StopSeaLife() => _seaClock?.Stop();

    /// <summary>Puts the bubbles, the creature and its glow where they are at <see cref="_seaTime"/>.</summary>
    private void ApplySeaFrame()
    {
        double t = _seaTime;
        foreach (var b in _bubbles)
        {
            double p = (b.Phase + t / b.Duration) % 1;
            b.Move.Y = -p * b.Travel;
            b.Move.X = 1.8 * Math.Sin(2 * Math.PI * t / b.Wobble);
            // fades in leaving the bottom, out at the surface
            double fade = p < 0.12 ? p / 0.12 : p > 0.85 ? (1 - p) / 0.15 : 1;
            b.Element.Opacity = b.Full * fade;
        }

        if (_creatureMove != null && _creatureSquash != null && _creatureRock != null)
        {
            switch (_creatureKind)
            {
                case "Jellyfish":
                {
                    // a pulse every 3.4 s: the bell squeezes and the jellyfish shoots up a little, then sinks slowly
                    double u = t % 3.4 / 3.4;
                    _creatureMove.Y = u < 0.22 ? -6 * EaseOut(u / 0.22) : -6 * (1 - EaseInOut((u - 0.22) / 0.78));
                    _creatureSquash.ScaleY = u < 0.08 ? 1 - 0.07 * EaseInOut(u / 0.08)
                        : u < 0.24 ? 0.93 + 0.10 * EaseInOut((u - 0.08) / 0.16)
                        : u < 0.5 ? 1.03 - 0.03 * EaseInOut((u - 0.24) / 0.26)
                        : 1;
                    break;
                }
                case "Anglerfish":
                    // hovers in place, drifting slowly forward and back
                    _creatureMove.Y = 2.5 * Math.Sin(2 * Math.PI * t / 4.6);
                    _creatureMove.X = 3.5 * Math.Sin(2 * Math.PI * t / 7.2);
                    break;
                default: // Nautilus: bobs and rocks
                    _creatureMove.Y = 3 * Math.Sin(2 * Math.PI * t / 5.2);
                    _creatureRock.Angle = 3 * Math.Sin(2 * Math.PI * t / 6.6);
                    break;
            }
        }

        // the creature's light breathes (4.4 s), in the same frames as everything else
        if (_breathingGlow != null && _creatureLayer != null && VisualTreeHelper.GetParent(_breathingGlow) == _creatureLayer)
        {
            _breathingGlow.Opacity = 0.55 * (0.5 - 0.5 * Math.Cos(2 * Math.PI * t / 4.4));
        }
    }

    private static double EaseOut(double x) => 1 - (1 - x) * (1 - x);
    private static double EaseInOut(double x) => 0.5 - 0.5 * Math.Cos(Math.PI * Math.Clamp(x, 0, 1));

    private void RemoveSeaLife()
    {
        _seaClock?.Stop();
        if (_breathingGlow != null && _creatureLayer != null && VisualTreeHelper.GetParent(_breathingGlow) == _creatureLayer) HideBreathingGlow();
        foreach (var b in _bubbles) LivingLayer.Children.Remove(b.Element);
        _bubbles.Clear();
        if (_creatureLayer != null) LivingLayer.Children.Remove(_creatureLayer);
        _creatureLayer = null;
        _creatureMove = null;
        _creatureSquash = null;
        _creatureRock = null;
    }

    // ---------------------------------------------------------------- Cyberpunk: glitch when an edit is saved

    private void GlitchIfLiving()
    {
        if (!LivingOn || _currentSkin.Key != NoteSkin.CyberpunkKey || !IsVisible || LivingOverlay == null) return;
        double w = RootGrid.ActualWidth, h = RootGrid.ActualHeight;
        if (w < 100 || h < 100) return;

        // the content jumps sideways for a few frames
        var shift = ContentGrid.RenderTransform as TranslateTransform;
        if (shift == null) ContentGrid.RenderTransform = shift = new TranslateTransform();
        var jitter = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(220) }.AtFps(30);
        foreach (var (x, t) in new[] { (0.0, 0.0), (-3.0, 0.15), (2.5, 0.35), (-1.5, 0.55), (1.0, 0.75), (0.0, 1.0) })
            jitter.KeyFrames.Add(new DiscreteDoubleKeyFrame(x, KeyTime.FromPercent(t)));
        shift.BeginAnimation(TranslateTransform.XProperty, jitter);

        // and a few slices of the accent colour flicker across it
        var accent = _currentTheme.GlowBrush.Color;
        for (int i = 0; i < 4; i++)
        {
            var slice = new Rectangle
            {
                Width = w * (0.25 + _livingRandom.NextDouble() * 0.5),
                Height = 1 + _livingRandom.NextDouble() * 3,
                Fill = new SolidColorBrush(Color.FromArgb((byte)(90 + _livingRandom.Next(80)), accent.R, accent.G, accent.B)),
                Opacity = 0,
            };
            Canvas.SetLeft(slice, _livingRandom.NextDouble() * (w - slice.Width));
            Canvas.SetTop(slice, 20 + _livingRandom.NextDouble() * (h - 40));
            LivingOverlay.Children.Add(slice);
            var flicker = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(180 + i * 25), BeginTime = TimeSpan.FromMilliseconds(i * 20) }.AtFps(30);
            flicker.KeyFrames.Add(new DiscreteDoubleKeyFrame(1, KeyTime.FromPercent(0)));
            flicker.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromPercent(0.4)));
            flicker.KeyFrames.Add(new DiscreteDoubleKeyFrame(1, KeyTime.FromPercent(0.6)));
            flicker.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromPercent(1)));
            flicker.Completed += (s, e) => LivingOverlay.Children.Remove(slice);
            slice.BeginAnimation(OpacityProperty, flicker);
        }
    }

    // ---------------------------------------------------------------- Medieval: wax seal on a locked note

    /// <summary>While a Medieval note is locked (and living themes are on) a wax seal sits on the lower rod;
    /// <paramref name="animate"/> presses it on, or lifts it off, instead of just showing or hiding it.</summary>
    private void UpdateWaxSeal(bool animate)
    {
        if (LivingOverlay == null) return;
        bool want = LivingOn && _note.IsLocked && _currentSkin.Key == NoteSkin.MedievalKey;
        if (want)
        {
            double w = RootGrid.ActualWidth, h = RootGrid.ActualHeight;
            if (w < 160 || h < 120) return;
            const double size = 40;
            if (_waxSeal == null)
            {
                _waxSeal = new Image { Width = size, Height = size, IsHitTestVisible = false, RenderTransformOrigin = new Point(0.5, 0.5) };
                LivingOverlay.Children.Add(_waxSeal);
            }
            else
            {
                animate = false; // already pressed on
            }
            _waxSeal.Source = WaxSealArt.Render(_currentTheme.PrimaryBrush.Color, TxtTitle.Text, (int)Math.Round(size * Math.Max(1, VisualTreeHelper.GetDpi(this).PixelsPerDip)));
            // on the lower rod, below the footer text
            Canvas.SetLeft(_waxSeal, w / 2 - size / 2);
            Canvas.SetTop(_waxSeal, h - 12 - size / 2);
            if (animate)
            {
                var press = new ScaleTransform(1.7, 1.7);
                _waxSeal.RenderTransform = new TransformGroup { Children = { press, new RotateTransform(-8 + _livingRandom.NextDouble() * 16) } };
                var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.35 };
                press.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.7, 1, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease }.AtFps(40));
                press.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.7, 1, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease }.AtFps(40));
                _waxSeal.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)).AtFps(40));
            }
        }
        else if (_waxSeal != null)
        {
            var seal = _waxSeal;
            _waxSeal = null;
            if (animate)
            {
                var lift = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(200)).AtFps(30);
                lift.Completed += (s, e) => LivingOverlay.Children.Remove(seal);
                seal.BeginAnimation(OpacityProperty, lift);
            }
            else
            {
                LivingOverlay.Children.Remove(seal);
            }
        }
    }
}
