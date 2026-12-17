using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows;
using Forms = System.Windows.Forms;

namespace KoraIsland.App.Services;
internal sealed class TrayService : IDisposable
{
    private readonly Forms.NotifyIcon _tray;
    private readonly Forms.ContextMenuStrip _menu;
    private readonly Icon _icon;
    public TrayService(AppController app)
    {
        _icon = CreateIcon();
        _menu = new Forms.ContextMenuStrip();
        _menu.Items.Add("Open Kora Island", null, (_, _) => app.Reveal());
        _menu.Items.Add("Show / hide", null, (_, _) => app.ToggleVisibility());
        _menu.Items.Add("Hide for 15 minutes", null, (_, _) => app.HideTemporarily());
        var pause = new Forms.ToolStripMenuItem("Pause alerts");
        pause.Click += (_, _) => { app.ToggleAlerts(); pause.Checked = app.AlertsPaused; };
        _menu.Items.Add(pause);
        var companionSeparator = new Forms.ToolStripSeparator();
        var companions = new Forms.ToolStripMenuItem("Companions");
        companions.DropDownItems.Add("Open", null, (_, _) => { app.Companions.Reveal(); app.Open(KoraIsland.Core.IslandModule.Companions); });
        companions.DropDownItems.Add("Return home / exit play", null, (_, _) => app.Companions.ReturnHome());
        companions.DropDownItems.Add("Hide for now", null, (_, _) => app.Companions.HideForNow());
        companions.Visible = companionSeparator.Visible = app.Settings.CompanionsEnabled;
        _menu.Items.Add(companionSeparator);
        _menu.Items.Add(companions);
        _menu.Opening += (_, _) => companions.Visible = companionSeparator.Visible = app.Settings.CompanionsEnabled;
        var stopDrop = new Forms.ToolStripMenuItem("Stop Drop") { Visible = app.Settings.DropEnabled };
        stopDrop.Click += async (_, _) => await app.GuardAsync(async () =>
        {
            if (await app.SaveSettingsAsync(app.Settings with { DropEnabled = false }) is { } error) app.ShowError(error);
        });
        _menu.Items.Add(stopDrop);
        _menu.Opening += (_, _) => stopDrop.Visible = app.Settings.DropEnabled;
        _menu.Items.Add(new Forms.ToolStripSeparator());
        _menu.Items.Add("Settings…", null, (_, _) => app.OpenSettings());
        _menu.Items.Add("Restart", null, async (_, _) => await app.GuardAsync(app.RestartAsync));
        _menu.Items.Add("Exit", null, async (_, _) => await app.ExitAsync());
        _tray = new Forms.NotifyIcon { Text = "Kora Island", Icon = _icon, ContextMenuStrip = _menu, Visible = true };
        _tray.DoubleClick += (_, _) => app.Reveal();
    }
    public void Notify(string title, string detail) => _tray.ShowBalloonTip(8000, title, detail, Forms.ToolTipIcon.Info);
    private static Icon CreateIcon()
    {
        // Original geometric app mark; no embedded font or borrowed product artwork.
        using var bitmap = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var dark = new SolidBrush(Color.FromArgb(20, 23, 27));
            using var mint = new SolidBrush(Color.FromArgb(177, 231, 199));
            g.FillEllipse(dark, 1, 1, 30, 30);
            g.FillRectangle(dark, 1, 12, 30, 8);
            g.FillRectangle(mint, 8, 11, 3, 10);
            g.FillRectangle(mint, 14, 8, 3, 16);
            g.FillRectangle(mint, 20, 13, 3, 6);
        }
        var handle = bitmap.GetHicon();
        try { using var borrowed = Icon.FromHandle(handle); return (Icon)borrowed.Clone(); }
        finally { DestroyIcon(handle); }
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);
    public void Dispose() { _tray.Visible = false; _tray.Dispose(); _menu.Dispose(); _icon.Dispose(); }
}
