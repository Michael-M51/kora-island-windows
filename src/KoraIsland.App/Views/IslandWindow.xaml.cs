using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using KoraIsland.App.Platform;
using KoraIsland.App.Services;
using KoraIsland.Core;

namespace KoraIsland.App.Views;
public partial class IslandWindow : Window
{
    private readonly AppController _app;
    private readonly DispatcherTimer _hover, _leave, _meter, _notesSave;
    private readonly System.Windows.Shapes.Rectangle[] _bars;
    private readonly System.Windows.Shapes.Rectangle[] _spectrum;
    private readonly RimEffect _rim;
    private readonly LiquidGlassLayer _glass;
    private readonly GpuMemoryMeter _gpuMemory = new();
    private readonly DispatcherTimer _gpuTimer;
    private bool _samplingGpu, _sampledGpu, _gpuPressure, _plainGlass;
    private readonly SolidColorBrush _plainSurface = new(Color.FromArgb(180, 54, 56, 60));
    private readonly EqualizerStrip _equalizer;
    private const double SpectrumHeight = 22;
    private const double PeekWidth = 104, PeekHeight = 6, BarHeight = 14;
    private IntPtr _hwnd, _previousForeground;
    internal IntPtr PreviousForeground => _previousForeground;
    private IslandModule? _lastSelectedTab;
    private HwndSource? _source;
    private HotkeyService? _hotkey;
    private bool _interactive, _placing, _closed, _dragging, _ready;
    private Point _dragStart;
    private int _wheel, _hwheel;
    // The island animates inside the window: Morph runs 0 → 1 while the frame goes from _from to _to. The window holds
    // still at IslandMotion.Envelope meanwhile and shrinks to the island afterwards.
    private static readonly DependencyProperty MorphProperty = DependencyProperty.Register(nameof(Morph), typeof(double), typeof(IslandWindow),
        new PropertyMetadata(1.0, (d, e) => ((IslandWindow)d).OnMorph((double)e.NewValue)));
    private double Morph { get => (double)GetValue(MorphProperty); set => SetValue(MorphProperty, value); }
    private Size _from = new(224, 40), _to = new(224, 40);
    private double _tintFrom, _tintTo, _tintNow, _regionRadius = IslandMotion.Radius(40);
    private int _morphId;
    private bool _morphing;
    private System.Windows.Media.Imaging.BitmapSource? _outgoing;
    internal IslandWindow(AppController app)
    {
        _app = app; InitializeComponent(); DataContext = app.ViewModel; WeatherView.Attach(app); VoiceView.Attach(app);
        TimersHost.Content = new TimersPanel(app);
        DropHost.Content = new DropPanel(app);
        ControlsHost.Content = new ControlsPanel(app);
        ClipboardHost.Content = new ClipboardPanel(app);
        foreach (var panel in new FrameworkElement[] { WeatherView, ClipboardHost, DropHost, ControlsHost })
            _ = new DragScroll(panel, () => !ReducedMotion);
        InitializeTabDrag();
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("KORA_ISLAND_DATA_DIR"))) ShowInTaskbar = true;
        _rim = new RimEffect(EffectRim, () => _app.Audio.Peak);
        _glass = new LiquidGlassLayer(this, IslandSurface, GlassLayer, GlassBackdrop);
        _plainSurface.Freeze();
        _gpuTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromSeconds(2) };
        _gpuTimer.Tick += (_, _) => SampleGpu();
        _equalizer = new EqualizerStrip(EqualizerBars, () => _app.Audio.Current.Muted,
            () => _app.Settings.MediaEnabled && _app.Media.Current.Available ? _app.Media.Current.Artwork : null, Dispatcher);
        _app.Displays.ForegroundChanged += _glass.Nudge;
        _app.Displays.ForegroundChanged += RaiseCountdown;
        _hover = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(app.Settings.HoverDelayMs) };
        _hover.Tick += (_, _) => { _hover.Stop(); if (IsMouseOver && !Countdown.IsMouseOver) _app.SetPreview(true); };
        _leave = new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
        _leave.Tick += (_, _) =>
        {
            if (IsMouseOver || _dragging || Mouse.Captured is not null || SourceSelector.IsDropDownOpen || TranslationLanguageMenuOpen || OwnedWindows.Cast<Window>().Any(w => w.IsVisible)) return;
            _leave.Stop(); _app.Collapse();
        };
        _app.LayoutRequested += RenderMode;
        _bars = new[] { Bar0, Bar1, Bar2, Bar3 };
        _spectrum = Enumerable.Range(0, CaptureMeter.BandCount).Select(_ => new System.Windows.Shapes.Rectangle
        {
            Width = 3, Height = 2, RadiusX = 1.5, RadiusY = 1.5, Margin = new Thickness(0, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center
        }).ToArray();
        foreach (var band in _spectrum) { band.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Glow"); HudSpectrum.Children.Add(band); }
        _meter = new DispatcherTimer(DispatcherPriority.Render, Dispatcher) { Interval = TimeSpan.FromMilliseconds(50) };
        _meter.Tick += (_, _) => DrawBars();
        _notesSave = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(700) };
        _notesSave.Tick += async (_, _) =>
        {
            _notesSave.Stop();
            string snapshot = _app.Notes;
            try
            {
                await _app.SaveNotesAsync();
                if (snapshot == _app.Notes) NotesStatus.Text = "Saved on this PC";
            }
            catch (Exception error)
            {
                AppLog.Write("Notes.Save", error);
                NotesStatus.Text = "Couldn’t save changes";
            }
        };
        NotesBox.IsReadOnly = _app.NotesReadOnly;
        if (NotesBox.IsReadOnly) NotesStatus.Text = "Read only";
        NotesBox.Text = _app.Notes;
        NotesBox.TextChanged += (_, _) => { _app.Notes = NotesBox.Text; NotesStatus.Text = "Saving…"; _notesSave.Stop(); _notesSave.Start(); };
        SeekSlider.LostMouseCapture += (_, _) => Dispatcher.InvokeAsync(() =>
        {
            if (!SeekSlider.IsMouseCaptureWithin && Mouse.LeftButton != MouseButtonState.Pressed)
            { _app.ViewModel.Seeking = false; _app.Refresh(); }
        }, DispatcherPriority.Background);
    }
    private void Window_SourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        _source = HwndSource.FromHwnd(_hwnd); _source?.AddHook(WndProc);
        SetActivation(false);
        _hotkey = new HotkeyService(_hwnd);
        if (!SetShortcuts(_app.Settings, out var error)) _app.ShowError(error);
        if (!Native.AddClipboardFormatListener(_hwnd)) AppLog.Write("Clipboard.Listen");
        Place(); UpdateRegion();
    }
    private void Window_Loaded(object sender, RoutedEventArgs e) { _ready = true; ApplySettings(); }
    /// <summary>Registers every shortcut in <paramref name="settings"/>; false with the problems if any failed.</summary>
    internal bool SetShortcuts(AppSettings settings, out string error)
    {
        var problems = _hotkey?.RegisterAll(HotkeyService.From(settings)) ?? Array.Empty<string>();
        error = string.Join(" ", problems);
        return problems.Count == 0;
    }
    /// <summary>While a shortcut is being recorded in Settings, Kora's own shortcuts must not swallow the keys.</summary>
    internal void SuspendShortcuts(bool suspend)
    {
        if (suspend) _hotkey?.UnregisterAll(); else SetShortcuts(_app.Settings, out _);
    }
    private IntPtr WndProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == Native.WmMouseActivate && !_interactive)
        { handled = true; return new IntPtr(Native.MaNoActivate); }
        if (message == Native.WmHotKey && _hotkey?.ActionFor(wParam.ToInt32()) is { } action)
        { handled = true; _app.RunShortcut(action); }
        if (message is Native.WmDisplayChange or Native.WmDpiChanged)
            Dispatcher.InvokeAsync(() => { Place(); UpdateRegion(); _app.UpdateSuppression(); _app.Brightness.Invalidate(); }, DispatcherPriority.Loaded);
        if (message == Native.WmMouseHWheel && !_app.State.Expanded)
        {
            // Tilt wheel or two-finger sideways swipe: right skips forward, left goes back.
            HorizontalSwipe((short)((wParam.ToInt64() >> 16) & 0xFFFF)); handled = true;
        }
        if (message == Native.WmClipboardUpdate)
            Dispatcher.InvokeAsync(_app.CaptureClipboard, DispatcherPriority.Background);
        if (message == Native.WmPowerBroadcast)
            Dispatcher.InvokeAsync(() => { _app.Battery.Refresh(); _app.Audio.Refresh(); _app.ResumeTimersAfterSleep(); _app.Refresh(); _app.Brightness.Invalidate(); });
        return IntPtr.Zero;
    }
    internal void ApplySettings()
    {
        _glass.TintColor = ((SolidColorBrush)FindResource("GlassTint")).Color;
        _hover.Interval = TimeSpan.FromMilliseconds(_app.Settings.HoverDelayMs);
        RefreshCountdown();
        RenderMode(); Place();
    }
    /// <summary>The accent's animation rests while nothing shows it: the island hidden or over a fullscreen app, and Settings closed.</summary>
    private void PauseAccent(bool unseen) => ThemeManager.Pause(unseen && !_app.SettingsOpen);
    private void RenderMode()
    {
        if (_closed) return;
        if (!_app.ViewModel.LiveCard) LiveLanguagePopup.IsOpen = false;
        bool hidden = _app.State.Mode == IslandMode.Hidden;
        IslandFrame.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
        if (hidden)
        {
            _gpuTimer.Stop(); _sampledGpu = false; _hover.Stop(); _leave.Stop();
            _rim.Show("None", false); _glass.Show(false, animate: false);
            _equalizer.Show(false, false, _app.Settings);
            FinishMorph(); ReleaseOutgoing(); PauseAccent(true);
            if (!_app.ShowCountdown) { Hide(); return; }
            // Keep only the running countdown in the topmost window.
            Width = PeekWidth; Height = BelowIsland;
            if (!IsVisible && _ready) Show();
            Place(); UpdateRegion();
            return;
        }
        if (!IsVisible && _ready) Show();
        bool expanded = _app.State.Mode == IslandMode.Expanded;
        bool preview = _app.State.Mode == IslandMode.Preview;
        bool peek = _app.State.Mode == IslandMode.Peek;
        double width = peek ? PeekWidth : expanded ? _app.Settings.ExpandedWidth : preview ? Math.Min(360, _app.Settings.ExpandedWidth) : _app.Settings.CompactWidth;
        double height = peek ? PeekHeight : expanded ? _app.State.Module switch
        {
            IslandModule.Media => 400,
            // Room for now, the hourly strip and the week; other places scroll.
            IslandModule.Weather => _app.ViewModel.WeatherHeight,
            IslandModule.Shelf => 426,
            IslandModule.Clipboard => 426,
            IslandModule.Notes => 340,
            IslandModule.Dictation => 520,
            IslandModule.Timers => 540,
            IslandModule.Drop => 560,
            IslandModule.Controls => 560,
            _ => 456
        } : preview ? (_app.ViewModel.LiveCard ? _liveCardHeight = LiveCardHeight(width) : _app.ViewModel.PreviewHeight) : 40;
        RefreshLandscape();
        // The notch is a bare sliver: no text, slightly translucent so it does not distract from video or games.
        IslandContent.Visibility = peek ? Visibility.Hidden : Visibility.Visible;
        Tween.To(IslandSurface, OpacityProperty, peek ? 0.75 : 1, ReducedMotion ? 0 : 200);
        _equalizer.Show(_app.Settings.Equalizer && (peek || _app.State.Mode is IslandMode.Idle or IslandMode.Activity or IslandMode.Alert), peek, _app.Settings);
        UpdateMeter();
        bool reduced = ReducedMotion;
        Clock.Configure(_app.Settings.Clock24Hour, !reduced);
        // Outline lighting stays off over fullscreen apps and with reduced motion.
        _rim.Show(reduced || _app.State.Suppressed ? "None" : _app.Settings.GlowEffect, _app.Settings.Theme is "Stone" or "Paper");
        PauseAccent(_app.State.Suppressed);
        UpdateGlass();
        // More tint as more text shows, so it stays readable.
        MorphTo(width, height, expanded ? 0.46 : preview ? 0.38 : 0.3, reduced);
        Place(); UpdateRegion();
    }
    private bool CanUseGlass => ThemeManager.GlassActive && !_app.State.Suppressed
        && _app.State.Mode is IslandMode.Preview or IslandMode.Expanded;

    private void UpdateGlass()
    {
        bool eligible = CanUseGlass;
        if (eligible && !_gpuTimer.IsEnabled)
        {
            _gpuTimer.Start();
            SampleGpu();
        }
        else if (!eligible)
        {
            _gpuTimer.Stop();
            _sampledGpu = false;
        }

        bool plain = ThemeManager.GlassActive && (!eligible || !_sampledGpu || _gpuPressure);
        if (plain != _plainGlass)
        {
            _plainGlass = plain;
            if (plain) IslandSurface.Background = _plainSurface;
            else IslandSurface.SetResourceReference(Border.BackgroundProperty, "IslandBackground");
            GlassSheenOverlay.Visibility = plain ? Visibility.Collapsed : Visibility.Visible;
        }
        _glass.Show(eligible && !plain, animate: !plain && !ReducedMotion);
    }

    private async void SampleGpu()
    {
        if (_samplingGpu || _closed) return;
        _samplingGpu = true;
        try
        {
            var fraction = await System.Threading.Tasks.Task.Run(_gpuMemory.ReadFraction);
            if (_closed || !CanUseGlass) return;
            bool pressure = fraction is { } used ? GpuMemoryMeter.UnderPressure(_gpuPressure, used) : _gpuPressure;
            bool changed = !_sampledGpu || pressure != _gpuPressure;
            _gpuPressure = pressure;
            _sampledGpu = true;
            if (changed) UpdateGlass();
        }
        finally
        {
            _samplingGpu = false;
            if (_closed) _gpuMemory.Dispose();
        }
    }

    private bool ReducedMotion => _app.Settings.ReducedMotion || !SystemParameters.ClientAreaAnimation;
    /// <summary>
    /// Takes the island to <paramref name="width"/> × <paramref name="height"/>. The window is made big enough for the
    /// whole trip up front and shrunk to fit afterwards; the island itself, its corners and its glass tint move in one
    /// animation (<see cref="Morph"/>), so nothing but the island changes size while it plays.
    /// </summary>
    private void MorphTo(double width, double height, double tint, bool instant)
    {
        Size from = new(IslandFrame.Width, IslandFrame.Height);
        _morphId++;
        // Clearing a running animation drops Morph back to 0, which draws the island at _from: make that where it is now.
        _from = _to = from; _tintFrom = _tintTo = _tintNow;
        BeginAnimation(MorphProperty, null);
        // Laid out once for the size it is heading for; the growing island reveals it.
        IslandContent.Width = Math.Max(0, width - 2); IslandContent.Height = Math.Max(0, height - 2);
        if (instant || !IsVisible || !_ready || (Math.Abs(from.Width - width) <= 0.5 && Math.Abs(from.Height - height) <= 0.5))
        {
            ReleaseOutgoing();
            _to = new Size(width, height); _tintTo = tint;
            Settle(); return;
        }
        _to = new Size(width, height); _tintTo = tint;
        _regionRadius = Math.Min(IslandMotion.Radius(from.Height), IslandMotion.Radius(height));
        var window = IslandMotion.Envelope(from.Width, from.Height, width, height);
        Width = window.Width; Height = window.Height + BelowIsland;
        _morphing = true;
        SetValue(MorphProperty, 0.0);
        // Growing overshoots slightly like a spring; shrinking settles without bounce. Unhurried on purpose.
        bool grow = width > from.Width || height > from.Height;
        IEasingFunction ease = grow ? new BackEase { Amplitude = 0.22, EasingMode = EasingMode.EaseOut } : new CubicEase { EasingMode = EasingMode.EaseOut };
        int id = _morphId;
        var animation = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(grow ? 440 : 320)) { EasingFunction = ease, FillBehavior = FillBehavior.HoldEnd };
        animation.Completed += (_, _) => { if (id == _morphId) FinishMorph(); };
        BeginAnimation(MorphProperty, animation);
        // What is in the island now was laid out for its new size: bring it in as the island opens, over what it replaces.
        Tween.To(IslandContent, OpacityProperty, 1, 180, from: 0, delayMs: 40);
        ShowOutgoing();
    }
    /// <summary>
    /// Called just before the island's content changes: keeps a picture of what is showing, so the change can fade
    /// from the old content to the new instead of cutting to it.
    /// </summary>
    internal void HoldOutgoing()
    {
        _outgoing = null;
        if (!IsVisible || !_ready || ReducedMotion || IslandContent.Visibility != Visibility.Visible
            || IslandContent.ActualWidth < 1 || IslandContent.ActualHeight < 1) return;
        try
        {
            double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX, w = IslandContent.ActualWidth, h = IslandContent.ActualHeight;
            var picture = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(w * dpi), (int)Math.Ceiling(h * dpi), 96 * dpi, 96 * dpi, PixelFormats.Pbgra32);
            // Through a brush at an absolute position: rendering the element directly would shift it by its offset in the island.
            var frame = new DrawingVisual();
            using (var dc = frame.RenderOpen())
                dc.DrawRectangle(new VisualBrush(IslandContent) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top,
                    ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, w, h), ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, w, h) },
                    null, new Rect(0, 0, w, h));
            picture.Render(frame); picture.Freeze(); _outgoing = picture;
        }
        catch (Exception error) { AppLog.Write("Island.Outgoing", error); _outgoing = null; }
    }
    private void ShowOutgoing()
    {
        if (_outgoing is not { } picture) return;
        _outgoing = null;
        Outgoing.Source = picture; Outgoing.Visibility = Visibility.Visible;
        Tween.To(Outgoing, OpacityProperty, 0, 150, from: 1, ease: new QuadraticEase { EasingMode = EasingMode.EaseOut }, done: ReleaseOutgoing);
    }
    private void ReleaseOutgoing()
    {
        _outgoing = null; Outgoing.Visibility = Visibility.Collapsed; Outgoing.Source = null;
        Tween.To(Outgoing, OpacityProperty, 1, 0);
    }
    /// <summary>Ends a morph where it was heading: the island at its target, the window fitted to it.</summary>
    private void FinishMorph()
    {
        if (!_morphing) return;
        _morphId++;
        SetValue(MorphProperty, 1.0); BeginAnimation(MorphProperty, null);
        Settle();
    }
    private void Settle()
    {
        _morphing = false;
        SetFrame(_to.Width, _to.Height);
        _glass.Tint = _tintNow = _tintTo;
        Tween.To(IslandContent, OpacityProperty, 1, 0);
        _regionRadius = IslandMotion.Radius(_to.Height);
        Width = _to.Width; Height = _to.Height + BelowIsland;
        UpdateRegion();
    }
    private void OnMorph(double progress)
    {
        SetFrame(IslandMotion.Lerp(_from.Width, _to.Width, progress), IslandMotion.Lerp(_from.Height, _to.Height, progress));
        _glass.Tint = _tintNow = Math.Clamp(IslandMotion.Lerp(_tintFrom, _tintTo, progress), 0, 1);
    }
    /// <summary>Sizes the island and gives it the corners that go with its height, so a short bar is a pill and a tall panel is not.</summary>
    private void SetFrame(double width, double height)
    {
        IslandFrame.Width = Math.Max(2, width); IslandFrame.Height = Math.Max(2, height);
        double radius = IslandMotion.Radius(IslandFrame.Height);
        if (Math.Abs(IslandSurface.CornerRadius.TopLeft - radius) > 0.01) IslandSurface.CornerRadius = EffectRim.CornerRadius = new CornerRadius(radius);
    }
    private void Window_SizeChanged(object sender, SizeChangedEventArgs e) { Place(); UpdateRegion(); _glass.Refresh(); }
    private void RaiseCountdown()
    {
        // A new fullscreen window can move ahead of another topmost window.
        if (IsVisible && _app.CountdownTimer?.State == TimerState.Running && Native.GetForegroundWindow() != _hwnd)
            Place();
    }
    private void Place()
    {
        if (_hwnd == IntPtr.Zero || _placing || _closed) return;
        _placing = true;
        try
        {
            var display = _app.Displays.Select(_app.Settings.MonitorId);
            if (display is null || !Native.GetWindowRect(_hwnd, out var rect)) return;
            // Over a fullscreen app the notch, and the island it drops into, hug the physical top edge.
            // Keeping both at y=0 means the pointer on the notch is still inside the revealed island.
            bool edge = _app.State.NotchMode;
            var point = Placement.TopCenter(edge ? display.Bounds : display.WorkArea, rect.Right - rect.Left, rect.Bottom - rect.Top,
                display.Scale, _app.Settings.HorizontalOffset, edge ? 0 : _app.Settings.TopOffset);
            Native.SetWindowPos(_hwnd, Native.HwndTopmost, point.X, point.Y, 0, 0, Native.SwpNoSize | Native.SwpNoActivate);
            _glass.Anchor();
        }
        finally { _placing = false; }
    }
    private double BelowIsland => (EqualizerBars.Visibility == Visibility.Visible ? EqualizerStrip.Room(_app.Settings) : 0)
        + (Countdown.Visibility == Visibility.Visible ? Countdown.Height + Countdown.Margin.Top : 0);
    private void UpdateRegion()
    {
        if (_hwnd == IntPtr.Zero || _closed || !Native.GetWindowRect(_hwnd, out var rect)) return;
        double scale = Math.Max(96, Native.GetDpiForWindow(_hwnd)) / 96.0;
        int diameter = (int)Math.Round(_regionRadius * 2 * scale);
        int width = rect.Right - rect.Left, height = rect.Bottom - rect.Top, room = Math.Min(height, (int)Math.Ceiling(BelowIsland * scale));
        var region = Native.CreateRoundRectRgn(0, 0, width + 1, height - room + 1, diameter, diameter);
        // The layered window lets clicks through clear pixels around the countdown and between bars.
        if (room > 0 && region != IntPtr.Zero)
        {
            var strip = Native.CreateRectRgn(0, height - room, width, height);
            if (strip != IntPtr.Zero) { Native.CombineRgn(region, region, strip, Native.RgnOr); Native.DeleteObject(strip); }
        }
        if (region != IntPtr.Zero && Native.SetWindowRgn(_hwnd, region, true) == 0) Native.DeleteObject(region);
        // On success Windows owns HRGN. Nothing outside this rounded native region receives input.
    }
    private void SetActivation(bool enabled)
    {
        _interactive = enabled;
        if (_hwnd == IntPtr.Zero) return;
        long style = Native.GetWindowLongPtr(_hwnd, Native.GwlExStyle).ToInt64();
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("KORA_ISLAND_DATA_DIR")))
        { style |= Native.WsExAppWindow; style &= ~Native.WsExToolWindow; }
        else { style |= Native.WsExToolWindow; style &= ~Native.WsExAppWindow; }
        style = enabled ? style & ~Native.WsExNoActivate : style | Native.WsExNoActivate;
        Native.SetWindowLongPtr(_hwnd, Native.GwlExStyle, new IntPtr(style));
    }
    internal void EnableInteraction()
    {
        var foreground = Native.GetForegroundWindow();
        if (foreground != _hwnd) _previousForeground = foreground;
        SetActivation(true); Activate(); Native.SetForegroundWindow(_hwnd);
    }
    internal void EndInteraction(bool restoreFocus = true)
    {
        if (_app.SettingsOpen) return;
        SetActivation(false);
        if (restoreFocus && Native.GetForegroundWindow() == _hwnd && _previousForeground != IntPtr.Zero && Native.IsWindow(_previousForeground))
            Native.SetForegroundWindow(_previousForeground);
        _previousForeground = IntPtr.Zero;
    }
    private void Preview_Click(object sender, MouseButtonEventArgs e)
    {
        // The translation card is read and scrolled in place; opening the island would put it away.
        if (_app.ViewModel.LiveCard) return;
        _app.OpenCurrent();
    }
    private void LiveClose_Click(object sender, RoutedEventArgs e) => _app.DismissLive();
    private double _liveCardHeight;
    /// <summary>Grows the card as the translation streams in a line at a time; nothing happens while a line fills.</summary>
    internal void ResizeLiveCard()
    {
        if (_app.State.Mode != IslandMode.Preview || Math.Abs(LiveCardHeight(Math.Min(360, _app.Settings.ExpandedWidth)) - _liveCardHeight) < 0.5) return;
        RenderMode();
    }
    /// <summary>
    /// Just tall enough for the translation, so a short phrase gets a short card: the header, the text measured at
    /// the card's width (up to six lines; longer text scrolls), and the buttons once it's done.
    /// </summary>
    private double LiveCardHeight(double width)
    {
        const double top = 40, bottom = 12, label = 22, gap = 12, lineHeight = 20, buttons = 36;
        var text = _app.ViewModel.LiveText;
        double lines = 0;
        if (text.Length > 0)
        {
            var measured = new FormattedText(text, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(LiveTextBlock.FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), LiveTextBlock.FontSize, Brushes.White,
                VisualTreeHelper.GetDpi(this).PixelsPerDip) { MaxTextWidth = Math.Max(100, width - 36), LineHeight = lineHeight };
            lines = Math.Clamp(Math.Ceiling(measured.Height / lineHeight), 1, 6);
        }
        return top + label + (lines > 0 ? gap + lines * lineHeight : 4) + buttons + bottom;
    }
    private void LiveCopy_Click(object sender, RoutedEventArgs e) => _app.CopyLive();
    private void LiveReplace_Click(object sender, RoutedEventArgs e) => _ = _app.GuardAsync(_app.ReplaceWithLiveAsync);
    private void Header_Click(object sender, RoutedEventArgs e)
    { if (_app.State.Expanded) _app.Collapse(); else _app.OpenCurrent(); }
    private void SongHighlight_Changed(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Template.FindName("SongHighlight", button) is not Border highlight) return;
        bool active = button.IsMouseOver || button.IsKeyboardFocused;
        Tween.To(highlight, OpacityProperty, active ? 0.16 : 0, _app.ViewModel.MotionEnabled ? 140 : 0);
    }
    private bool _openingPlayer;
    private async void Song_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true; // The rest of the compact header still opens the island.
        if (_openingPlayer || !_app.Settings.MediaEnabled || !_app.Media.Current.Available) return;
        _openingPlayer = true;
        _hover.Stop();
        try
        {
            if (await MusicPlayer.OpenAsync(_app.Settings.MusicPlayer, _app.Media.Current.SourceAppId))
                _app.Collapse(restoreFocus: false);
            else
                _app.ShowError("Couldn't open the player. Choose an app in Settings → Modules → Music player.");
        }
        finally { _openingPlayer = false; }
    }
    private void Countdown_Click(object sender, RoutedEventArgs e) => _app.Open(IslandModule.Timers);
    private void Window_MouseEnter(object sender, MouseEventArgs e)
    {
        _leave.Stop();
        if (_app.State.Expanded) return;
        _hover.Stop();
        _hover.Interval = TimeSpan.FromMilliseconds(_app.State.Mode == IslandMode.Peek ? 150 : _app.Settings.HoverDelayMs);
        _hover.Start();
    }
    private void Window_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (TranslationLanguageMenuOpen || _app.ViewModel.LiveCard) return;
        if (_app.State.Expanded) return;
        e.Handled = true;
        // Shift+wheel is the usual sideways scroll on a mouse without a tilt wheel.
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) { HorizontalSwipe(-e.Delta); return; }
        // Precision touchpads send small deltas; step once per standard 120-unit notch.
        _wheel += e.Delta;
        int notches = _wheel / Mouse.MouseWheelDeltaForOneLine;
        if (notches == 0) return;
        _wheel -= notches * Mouse.MouseWheelDeltaForOneLine;
        _app.NudgeVolume(notches);
    }
    private void HorizontalSwipe(int delta)
    {
        _hwheel += delta;
        if (Math.Abs(_hwheel) < Mouse.MouseWheelDeltaForOneLine) return;
        _app.Skip(Math.Sign(_hwheel)); _hwheel = 0;
    }
    internal void UpdateMeter()
    {
        if (_closed) return;
        bool hud = _app.Dictation.Active && _app.State.Mode == IslandMode.Preview;
        bool player = _app.State.Mode == IslandMode.Expanded && _app.State.Module == IslandModule.Media
            && !_app.State.Suppressed && _app.Settings.MediaEnabled && _app.Media.Current is { Available: true, Playing: true }
            && _app.Settings.Equalizer && _app.Audio.Current.Available && !ReducedMotion;
        if (player != (PlayerMeter.Visibility == Visibility.Visible))
        {
            PlayerMeter.Visibility = player ? Visibility.Visible : Visibility.Collapsed;
            if (!player) PlayerMeter.Clear();
        }
        bool run = IsVisible && (hud || player || (_app.State.Mode is IslandMode.Activity or IslandMode.Idle) && _app.ViewModel.BarsVisibility == Visibility.Visible
            && (_app.Dictation.Active || _app.Media.Current.Playing));
        if (run == _meter.IsEnabled) return;
        if (run) _meter.Start(); else { _meter.Stop(); DrawBars(); }
    }
    private void DrawBars()
    {
        if (PlayerMeter.IsVisible && _meter.IsEnabled)
        {
            PlayerMeter.Sample(_app.Audio.Peak);
            return;
        }
        double phase = Environment.TickCount64 / 1000.0;
        var dictation = _app.Dictation;
        // Listening shows your mic from Kora Voice; transcribing shows a gentle working shimmer; otherwise the speaker output.
        var heights = !_meter.IsEnabled ? AudioLevels.Bars(0, phase)
            : dictation.State == DictationState.Listening && dictation.Active ? dictation.Levels.Select(x => AudioLevels.MinBar + (1 - AudioLevels.MinBar) * Math.Sqrt(x)).ToArray()
            : dictation.Active ? AudioLevels.Bars(0.3, phase)
            : AudioLevels.Bars(_app.Audio.Peak, phase);
        for (int i = 0; i < _bars.Length; i++) _bars[i].Height = Math.Round(heights[i] * BarHeight);
        if (dictation.Active && _app.State.Mode == IslandMode.Preview) DrawHud(dictation);
    }
    /// <summary>The recording pill, drawn at the meter rate: spectrum, level, status and elapsed time.</summary>
    private void DrawHud(DictationService dictation)
    {
        var meter = dictation.Meter;
        for (int i = 0; i < _spectrum.Length; i++) _spectrum[i].Height = Math.Max(2, Math.Round(meter.Bands[i] * SpectrumHeight));
        HudLevel.Text = meter.LevelPercent + "%";
        HudStatus.Text = meter.Audibility switch
        {
            Audibility.Quiet => "Quiet", Audibility.Detected => "Input detected", Audibility.Loud => "Loud", _ => "Measuring"
        };
        HudStatus.Opacity = meter.Audibility is Audibility.Quiet or Audibility.Measuring ? 0.6 : 1;
        HudTimer.Text = HudFormat.Elapsed(DateTimeOffset.UtcNow - dictation.ListeningSince);
    }
    private void HudCancel_Click(object sender, RoutedEventArgs e) => _app.Dictation.Cancel();
    private void RefreshLandscape()
    {
        bool showMark = _app.State.Mode is not (IslandMode.Peek or IslandMode.Hidden) && _app.ViewModel.LakeMark;
        LakeMark.Visibility = showMark ? Visibility.Visible : Visibility.Collapsed;
        if (showMark) LakeMark.Background = IslandLandscape.Artwork(IslandLandscape.IsNight(_app.Settings.Landscape, DateTime.Now.Hour));
        if (_app.ViewModel.PreviewLake)
        {
            var timer = _app.CountdownTimer;
            if (timer is not null) HoverLake.ShowTimer(_app, timer, DateTimeOffset.UtcNow);
            else HoverLake.ShowIdle(_app);
        }
        if (_app.State.Mode != IslandMode.Expanded) return;
        if (_app.State.Module == IslandModule.Media)
        {
            if (_app.ViewModel.LakePlayerVisibility == Visibility.Visible) PlayerLake.ShowIdle(_app);
            else AlbumLake.Background = _app.ViewModel.HasLandscape
                ? IslandLandscape.Artwork(IslandLandscape.IsNight(_app.Settings.Landscape, DateTime.Now.Hour)) : null;
        }
        if (_app.State.Module == IslandModule.Weather) WeatherView.RefreshScene();
    }
    private void RefreshCountdown() => Countdown.Configure(_app.ShowCountdown ? _app.CountdownTimer : null, !ReducedMotion);
    internal void RefreshPanels()
    {
        RefreshCountdown();
        RefreshLandscape();
        if (!_app.ViewModel.LiveCard) LiveLanguagePopup.IsOpen = false;
        if (TimersHost.Content is TimersPanel timers && TimersHost.IsVisible) timers.Refresh();
        if (DropHost.Content is DropPanel drop && DropHost.IsVisible) drop.Refresh();
        if (ControlsHost.Content is ControlsPanel controls && ControlsHost.IsVisible) controls.Refresh();
        if (ClipboardHost.Content is ClipboardPanel clips && ClipboardHost.IsVisible) clips.Refresh();
        if (_lastSelectedTab == _app.State.Module) return;
        _lastSelectedTab = _app.State.Module;
        Dispatcher.InvokeAsync(() =>
        {
            foreach (ToggleButton tab in ModuleTabs.Children)
                if (tab.IsChecked == true) tab.BringIntoView();
        }, DispatcherPriority.Loaded);
    }
    internal void FocusClipboardSearch() => Dispatcher.InvokeAsync(() =>
    {
        if (ClipboardHost.Content is ClipboardPanel panel && _app.State.Module == IslandModule.Clipboard) panel.FocusSearch();
    }, DispatcherPriority.Input);
    internal void RefreshMixerPanel()
    {
        if (ControlsHost.IsVisible && ControlsHost.Content is ControlsPanel panel) panel.UpdateMixer();
    }
    private void ModuleScroll_Wheel(object sender, MouseWheelEventArgs e)
    {
        if (ModuleScroll.ScrollableWidth <= 0) return;
        ModuleScroll.ScrollToHorizontalOffset(ModuleScroll.HorizontalOffset - e.Delta / 3.0);
        e.Handled = true;
    }
    private void ShelfSend_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: ShelfEntry entry } anchor)
            _app.ShowDropTargets(anchor, new[] { entry.Path }, null);
    }
    private void Window_MouseLeave(object sender, MouseEventArgs e) { _hover.Stop(); StartLeave(); }
    /// <summary>A hover preview closes quickly; a clicked-open island waits longer (or, at 0, until closed).</summary>
    private void StartLeave()
    {
        _leave.Stop();
        if (!_app.State.Expanded) { _leave.Interval = TimeSpan.FromMilliseconds(_app.Settings.CollapseDelayMs); _leave.Start(); }
        else if (_app.Settings.ExpandedCloseSeconds > 0) { _leave.Interval = TimeSpan.FromSeconds(_app.Settings.ExpandedCloseSeconds); _leave.Start(); }
    }    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (TranslationLanguageMenuOpen)
        {
            if (e.Key == Key.Escape) { LiveLanguagePopup.IsOpen = false; e.Handled = true; }
            return;
        }
        if (e.Key == Key.Escape && ModuleScroll.IsMouseCaptured)
        {
            ModuleScroll.ReleaseMouseCapture();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape) { SourceSelector.IsDropDownOpen = false; _app.Collapse(); e.Handled = true; }
    }
    private void Module_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string name } && Enum.TryParse<IslandModule>(name, out var module))
        {
            _app.Open(module);
            if (module == IslandModule.Shelf) _ = _app.GuardAsync(_app.RefreshShelfAsync);
        }
    }
    private void Settings_Click(object sender, RoutedEventArgs e) => _app.OpenSettings();
    private async void Source_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_app.ViewModel.Synchronizing || !_interactive) return;
        if (SourceSelector.SelectedItem is MediaSource source && source.Id != _app.Media.SelectedId)
            await _app.GuardAsync(() => _app.Media.SelectAsync(source));
    }
    private async void Play_Click(object sender, RoutedEventArgs e) => await _app.GuardAsync(() => _app.Media.ControlAsync("toggle"));
    private async void Previous_Click(object sender, RoutedEventArgs e) => await _app.GuardAsync(() => _app.Media.ControlAsync("previous"));
    private async void Next_Click(object sender, RoutedEventArgs e) => await _app.GuardAsync(() => _app.Media.ControlAsync("next"));
    private void Seek_Down(object sender, MouseButtonEventArgs e) => _app.ViewModel.Seeking = true;
    private async void Seek_Up(object sender, MouseButtonEventArgs e)
    {
        double value = SeekSlider.Value; _app.ViewModel.Seeking = false;
        await _app.GuardAsync(() => _app.Media.ControlAsync("seek", value));
    }
    private async void Seek_KeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Left or Key.Right or Key.Home or Key.End or Key.PageUp or Key.PageDown)
            await _app.GuardAsync(() => _app.Media.ControlAsync("seek", SeekSlider.Value));
    }
    private static bool HasFiles(DragEventArgs e) => e.Data.GetDataPresent(DataFormats.FileDrop, false);
    private void Window_DragEnter(object sender, DragEventArgs e)
    { if (HasFiles(e) && _app.Settings.ShelfEnabled) { _hover.Stop(); _leave.Stop(); _app.Open(IslandModule.Shelf, activate: false); } }
    private void Window_DragOver(object sender, DragEventArgs e)
    { e.Effects = HasFiles(e) && _app.Settings.ShelfEnabled ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; }
    private async void Window_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (HasFiles(e) && e.Data.GetData(DataFormats.FileDrop, false) is string[] paths)
        { e.Effects = DragDropEffects.Copy; await _app.GuardAsync(() => _app.AddFilesAsync(paths)); }
    }
    private void Shelf_Down(object sender, MouseButtonEventArgs e) => _dragStart = e.GetPosition(ShelfList);
    private void Shelf_Move(object sender, MouseEventArgs e)
    {
        if (_dragging || e.LeftButton != MouseButtonState.Pressed || ShelfList.SelectedItems.Count == 0) return;
        var point = e.GetPosition(ShelfList);
        if (Math.Abs(point.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(point.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        for (DependencyObject? node = e.OriginalSource as DependencyObject; node is not null && node != ShelfList;)
        {
            if (node is ButtonBase) return;
            node = node is Visual ? VisualTreeHelper.GetParent(node) : null;
        }
        var paths = ShelfList.SelectedItems.Cast<ShelfEntry>().Where(x => x.Exists).Select(x => x.Path).ToArray();
        if (paths.Length == 0) { _app.ShowError("Those files are missing or inaccessible. Refresh the shelf."); return; }
        _dragging = true;
        try
        {
            var data = new DataObject(); data.SetData(DataFormats.FileDrop, paths);
            DragDrop.DoDragDrop(ShelfList, data, DragDropEffects.Copy);
        }
        catch (Exception error) { AppLog.Write("Shelf.Drag", error); _app.ShowError("The file drag could not be started."); }
        finally { _dragging = false; StartLeave(); }
    }
    private void ShelfOpen_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: ShelfEntry entry }) return;
        if (!entry.Exists) { _app.ShowError("That file is missing or inaccessible."); return; }
        try
        {
            var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            Process.Start(new ProcessStartInfo(explorer) { UseShellExecute = true, Arguments = "/select,\"" + entry.Path.Replace("\"", "") + "\"" });
        }
        catch (Exception error) { AppLog.Write("Shelf.Explorer", error); _app.ShowError("Explorer could not reveal that file."); }
    }
    private void CopyPaths(string[] paths)
    {
        try { Clipboard.SetText(string.Join(Environment.NewLine, paths)); }
        catch (Exception error) { AppLog.Write("Shelf.Clipboard", error); _app.ShowError("The clipboard is busy. Try again."); }
    }
    private void ShelfCopy_Click(object sender, RoutedEventArgs e)
    { if (sender is FrameworkElement { Tag: ShelfEntry entry }) CopyPaths(new[] { entry.Path }); }
    private void ShelfCopyAll_Click(object sender, RoutedEventArgs e) => CopyPaths(_app.Shelf.Items.Select(x => x.Path).ToArray());
    private async void ShelfRemove_Click(object sender, RoutedEventArgs e)
    { if (sender is FrameworkElement { Tag: ShelfEntry entry }) await _app.GuardAsync(() => _app.RemoveFileAsync(entry.Path)); }
    private async void ShelfClear_Click(object sender, RoutedEventArgs e) => await _app.GuardAsync(_app.ClearShelfAsync);
    private async void ShelfRefresh_Click(object sender, RoutedEventArgs e) => await _app.GuardAsync(_app.RefreshShelfAsync);
    private void Window_Closing(object? sender, CancelEventArgs e)
    { if (!_app.IsExiting) { e.Cancel = true; _app.ToggleVisibility(); } }
    private void Window_Closed(object? sender, EventArgs e)
    {
        _closed = true; _gpuTimer.Stop(); if (!_samplingGpu) _gpuMemory.Dispose(); _hover.Stop(); _leave.Stop(); _meter.Stop(); _notesSave.Stop(); _rim.Show("None", false); _equalizer.Dispose(); _app.Displays.ForegroundChanged -= _glass.Nudge; _glass.Dispose(); _hotkey?.Dispose(); _source?.RemoveHook(WndProc);
        if (_hwnd != IntPtr.Zero) Native.RemoveClipboardFormatListener(_hwnd);
        _app.LayoutRequested -= RenderMode;
        _app.Displays.ForegroundChanged -= RaiseCountdown;
    }
}
