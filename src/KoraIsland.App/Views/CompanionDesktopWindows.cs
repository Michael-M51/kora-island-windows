using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using KoraIsland.App.Platform;
using KoraIsland.App.Services;
using KoraIsland.Core;

namespace KoraIsland.App.Views;

internal abstract class CompanionPassiveWindow : Window
{
    private const long Transparent = 0x20;
    protected IntPtr Handle;
    private HwndSource? _source;
    private bool _playing;
    private bool _managedClosing, _userClosePending;
    private IntPtr _previousForeground;
    protected readonly CompanionService Service;
    internal bool CaptureExcluded { get; private set; }
    internal IntPtr NativeHandle => Handle;
    protected CompanionPassiveWindow(CompanionService service)
    {
        Service = service;
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true; Background = Brushes.Transparent;
        ShowActivated = false; ShowInTaskbar = false; Topmost = true;
        UseLayoutRounding = true; SnapsToDevicePixels = true;
        SourceInitialized += (_, _) =>
        {
            Handle = new WindowInteropHelper(this).Handle;
            _source = HwndSource.FromHwnd(Handle); _source?.AddHook(Messages);
            ApplyInputStyle();
            CaptureExcluded = Native.SetWindowDisplayAffinity(Handle, Native.WdaExcludeFromCapture);
            AppLog.Write(CaptureExcluded ? "Companions.CaptureExclusionEnabled" : "Companions.CaptureExclusionUnavailable");
        };
        Closed += (_, _) => { _managedClosing = true; _source?.RemoveHook(Messages); _source = null; };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { Service.EndPlay(); e.Handled = true; } };
    }
    internal void CloseManaged()
    {
        if (_managedClosing) return;
        _managedClosing = true;
        SetPlayMode(false);
        Close();
    }
    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_managedClosing || Service.IsClosing) return;
        e.Cancel = true;
        if (_userClosePending) return;
        _userClosePending = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _userClosePending = false;
            if (!_managedClosing && !Service.IsClosing) OnUserClose();
        }));
    }
    protected virtual void OnUserClose() => Service.EndPlay();
    internal void SetPlayMode(bool value)
    {
        if (_playing == value) return;
        if (value) _previousForeground = Native.GetForegroundWindow();
        else if (Handle != IntPtr.Zero && Native.GetForegroundWindow() == Handle && Native.IsWindow(_previousForeground))
            Native.SetForegroundWindow(_previousForeground);
        _playing = value; ApplyInputStyle();
        Cursor = value ? Cursors.Hand : Cursors.Arrow;
    }
    private void ApplyInputStyle()
    {
        if (Handle == IntPtr.Zero) return;
        long style = Native.GetWindowLongPtr(Handle, Native.GwlExStyle).ToInt64();
        style |= Native.WsExToolWindow;
        style &= ~Native.WsExAppWindow;
        style = _playing ? style & ~(Transparent | Native.WsExNoActivate) : style | Transparent | Native.WsExNoActivate;
        Native.SetWindowLongPtr(Handle, Native.GwlExStyle, new IntPtr(style));
        Native.SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, Native.SwpNoActivate | Native.SwpNoZOrder | Native.SwpNoSize | 2 | 0x20);
    }
    private IntPtr Messages(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (!_playing && message == Native.WmMouseActivate) { handled = true; return new(Native.MaNoActivate); }
        if (!_playing && message == 0x84) { handled = true; return new(-1); }
        if (message is Native.WmDpiChanged or Native.WmDisplayChange or Native.WmPowerBroadcast)
            Dispatcher.InvokeAsync(Service.ResumeAfterDisplayOrSleep);
        return IntPtr.Zero;
    }
    protected void MovePhysical(double centerX, double centerY, double scale, bool show = true)
    {
        if (!IsVisible && show) Show();
        if (Handle == IntPtr.Zero && !show) new WindowInteropHelper(this).EnsureHandle();
        if (Handle == IntPtr.Zero) return;
        int width = (int)Math.Round(Width * scale), height = (int)Math.Round(Height * scale);
        Native.SetWindowPos(Handle, Native.HwndTopmost, (int)Math.Round(centerX - width / 2.0),
            (int)Math.Round(centerY - height / 2.0), width, height, Native.SwpNoActivate);
    }
}

internal sealed class CompanionVisitorWindow : CompanionPassiveWindow
{
    private readonly VisitorSprite _sprite;
    private Point _down;
    private bool _dragging;
    internal CompanionVisitorWindow(CompanionService service) : base(service)
    {
        Title = "Kora companion visitor"; Width = Height = 64;
        _sprite = new VisitorSprite(service); Content = _sprite;
        RenderOptions.SetBitmapScalingMode(_sprite, BitmapScalingMode.NearestNeighbor);
        RenderOptions.SetEdgeMode(_sprite, EdgeMode.Aliased);
        _sprite.MouseLeftButtonDown += (_, e) =>
        {
            if (!Service.Playing) return;
            _down = e.GetPosition(_sprite); _dragging = false;
            _sprite.CaptureMouse(); e.Handled = true;
        };
        _sprite.MouseMove += (_, e) =>
        {
            if (!_sprite.IsMouseCaptured || !Service.Playing) return;
            if ((e.GetPosition(_sprite) - _down).Length > 3) _dragging = true;
            if (_dragging && Native.GetCursorPos(out var p)) Service.DragVisitor(p.X, p.Y);
        };
        _sprite.MouseLeftButtonUp += (_, e) =>
        {
            if (!_sprite.IsMouseCaptured) return;
            _sprite.ReleaseMouseCapture();
            if (!_dragging) Service.Pet();
            e.Handled = true;
        };
        IsVisibleChanged += (_, _) => { if (!IsVisible && _sprite.IsMouseCaptured) _sprite.ReleaseMouseCapture(); };
    }
    internal void Present(CompanionPetState state, double physicalX, double physicalY, double scale, bool beside)
    {
        if (!Service.Playing && _sprite.IsMouseCaptured) { _sprite.ReleaseMouseCapture(); _dragging = false; }
        SetPlayMode(Service.Runtime.PlayingPetId == state.Pet.Id && state.IsDesktop);
        _sprite.Pet = state; _sprite.Beside = beside;
        Opacity = Service.ReducedMotion ? 1 : state.Activity switch
        {
            CompanionActivity.Leaving => Math.Clamp(state.ActivitySeconds / 0.8, 0, 1),
            CompanionActivity.Returning => Math.Clamp(1 - state.ActivitySeconds / 0.8, 0, 1),
            _ => 1
        };
        MovePhysical(physicalX, physicalY, scale); _sprite.InvalidateVisual();
    }
    protected override void OnUserClose() => Service.ReturnHome();
    private sealed class VisitorSprite(CompanionService service) : FrameworkElement
    {
        internal CompanionPetState? Pet;
        internal bool Beside;
        protected override void OnRender(DrawingContext drawing)
        {
            if (Pet is null) return;
            double size = Beside ? 32 : service.Collection.Settings.Size switch { "Large" => 64, "Medium" => 56, _ => 48 };
            if (service.Playing && Pet.IsDesktop)
                drawing.DrawRoundedRectangle(null, new Pen((Brush)FindResource("Accent"), 1), new Rect(3, 3, ActualWidth - 6, ActualHeight - 6), 8, 8);
            CompanionSprites.DrawPet(drawing, Pet, new Rect((ActualWidth - size) / 2, (ActualHeight - size) / 2, size, size),
                service.ElapsedSeconds, service.ReducedMotion || service.Suppressed, VisualTreeHelper.GetDpi(this));
        }
    }
}

internal sealed class CompanionHabitatWindow : CompanionPassiveWindow
{
    private readonly CompanionScene _scene;
    private Guid _habitatId;
    internal CompanionHabitatWindow(CompanionService service, Guid habitatId) : base(service)
    {
        Title = "Kora pinned habitat"; Width = 320; Height = 160;
        _habitatId = habitatId;
        _scene = new CompanionScene(); Content = _scene;
        _scene.SceneClick += (x, y) => { if (Service.Playing) Service.GuidePlayTarget(x, y); };
        Loaded += (_, _) => Service.AttachScene(_scene, _habitatId);
        Closed += (_, _) => Service.DetachScene(_scene);
    }
    internal void SetHabitat(Guid id)
    { if (_habitatId == id) return; _habitatId = id; Service.AttachScene(_scene, id); }
    protected override void OnUserClose()
    {
        Service.EndPlay();
        Service.SetPinned(false);
    }
    internal void Place(PixelRect work, double scale, double horizontalOffset, double topOffset)
    {
        double width = Width * scale, height = Height * scale;
        double centerX = work.Left + work.Width / 2.0 + (horizontalOffset - 208 - Width / 2 - 16) * scale;
        double centerY = work.Top + (topOffset + 86) * scale + height / 2;
        centerX = Math.Clamp(centerX, work.Left + width / 2, Math.Max(work.Left + width / 2, work.Right - width / 2));
        centerY = Math.Clamp(centerY, work.Top + height / 2, Math.Max(work.Top + height / 2, work.Bottom - height / 2));
        MovePhysical(centerX, centerY, scale, show: false);
    }
}

internal sealed class CompanionPlayToyWindow : CompanionPassiveWindow
{
    private readonly System.Windows.Controls.Image _image;
    internal CompanionPlayToyWindow(CompanionService service) : base(service)
    {
        Title = "Kora companion play toy"; Width = Height = 32;
        _image = new System.Windows.Controls.Image { Width = 24, Height = 24, Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.NearestNeighbor);
        Content = _image;
    }
    internal void Present(PetSpecies species, double x, double y, double scale)
    {
        _image.Source = CompanionArt.DecorationIcon(species switch { PetSpecies.Cat => "yarn", PetSpecies.Turtle => "leaves", _ => "ball" });
        SetPlayMode(false); MovePhysical(x, y, scale);
    }
}
