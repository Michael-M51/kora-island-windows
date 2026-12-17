using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using KoraIsland.App.Services;
using KoraIsland.Core;

namespace KoraIsland.App.Views;

public partial class DropPanel : UserControl
{
    private readonly AppController _controller;
    private string? _url;
    private PendingDrop? _lastPending;
    internal DropPanel(AppController controller)
    {
        InitializeComponent(); _controller = controller;
        _controller.DropProgressChanged += ShowProgress;
        _controller.Drop.Stopping += ClearCode;
        IsVisibleChanged += (_, _) => { if (IsVisible) Refresh(); };
        ShowProgress(_controller.DropOutgoing);
        Refresh();
    }

    private void ClearCode()
    {
        _url = null; PairingUrl.Text = ""; Qr.Source = null;
        PairingContent.Visibility = Visibility.Collapsed;
    }

    private void ShowProgress(string value)
    {
        OutgoingCard.Visibility = value.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        OutgoingText.Text = value;
    }

    public void Refresh()
    {
        Status.Text = _controller.Drop.Status;
        FixFirewall.Visibility = _controller.Drop.Firewall == FirewallVerdict.Blocked ? Visibility.Visible : Visibility.Collapsed;
        var pending = _controller.Drop.Pending;
        if (!ReferenceEquals(pending, _lastPending)) AlwaysAccept.IsChecked = false;
        _lastPending = pending;
        PendingCard.Visibility = pending is null ? Visibility.Collapsed : Visibility.Visible;
        if (pending is not null) PendingText.Text = $"{pending.Sender.Alias} wants to send {pending.Files.Count} item{(pending.Files.Count == 1 ? "" : "s")}: {pending.Files.FirstOrDefault()?.FileName ?? "text"}";
        Tailscale.Visibility = _controller.Drop.Addresses.Any(a => a.Tailscale) ? Visibility.Visible : Visibility.Collapsed;
        Phones.Items.Clear();
        foreach (var phone in _controller.Drop.Pairing.Devices)
        {
            var row = Row(phone.Name, $"Paired {phone.PairedUtc.LocalDateTime:g}");
            row.Children.Add(SmallButton("Rename", (_, _) => RenamePhone(phone.Id, phone.Name)));
            var forget = SmallButton("Forget", (_, _) => _controller.Drop.ForgetPhone(phone.Id)); row.Children.Add(forget); Phones.Items.Add(row);
            foreach (var offer in _controller.Drop.Offers.Files(phone.Id))
            {
                var offered = Row("Shared: " + offer.Name, "Available on this phone for a limited time");
                offered.Children.Add(SmallButton("Revoke", (_, _) => _controller.Drop.RevokeOffer(phone.Id, offer.Id))); Phones.Items.Add(offered);
            }
        }
        if (Phones.Items.Count == 0) Phones.Items.Add(Empty("No phones paired yet."));
        Peers.Items.Clear();
        foreach (var peer in _controller.Drop.Peers)
        {
            var row = Row(peer.Info.Alias, peer.Info.DeviceType == "mobile" ? "Phone" : "Nearby device");
            if (peer.Info.Protocol == "http") row.Children.Add(new TextBlock { Text = "Unencrypted", Margin = new Thickness(7, 3, 7, 3), Foreground = Brushes.DarkOrange, VerticalAlignment = VerticalAlignment.Center });
            Peers.Items.Add(row);
        }
        if (Peers.Items.Count == 0) Peers.Items.Add(Empty("No LocalSend devices seen. Open LocalSend on the other device."));
        Inbox.Items.Clear();
        foreach (var item in _controller.Drop.Inbox.Items)
        {
            var detail = item.Kind == DropItemKind.Text ? (item.Text?.Length > 72 ? item.Text[..72] + "…" : item.Text ?? "") : $"{item.From} · {item.ReceivedUtc.LocalDateTime:g}";
            var row = Row(item.Kind == DropItemKind.File ? item.Name : item.Link is null ? "Text message" : "Link", item.Kind == DropItemKind.Text ? detail : $"{item.From} · {item.ReceivedUtc.LocalDateTime:g}");
            if (item.Link is not null || item.Path is not null)
                row.Children.Add(SmallButton(item.Link is not null ? "Open link" : "Open", (_, _) => _controller.OpenDropItem(item)));
            if (item.Path is not null) row.Children.Add(SmallButton("Folder", (_, _) => _controller.ShowDropItem(item)));
            if (item.Text is not null) row.Children.Add(SmallButton("Copy", (_, _) => _controller.CopyText(item.Text)));
            Inbox.Items.Add(row);
        }
        if (Inbox.Items.Count == 0) Inbox.Items.Add(Empty("Received files and text will appear here."));
    }

    private static WrapPanel Row(string title, string subtitle)
    {
        var row = new WrapPanel { Margin = new Thickness(0, 4, 0, 4) };
        var copy = new StackPanel { Width = 166, VerticalAlignment = VerticalAlignment.Center };
        copy.Children.Add(new TextBlock { Text = title, ToolTip = title, FontWeight = FontWeights.Medium, TextTrimming = TextTrimming.CharacterEllipsis });
        var detail = new TextBlock { Text = subtitle, ToolTip = subtitle, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis };
        detail.SetResourceReference(ForegroundProperty, "Muted");
        copy.Children.Add(detail); row.Children.Add(copy); return row;
    }
    private static Button SmallButton(string text, RoutedEventHandler click)
    {
        var button = new Button { Content = text, Margin = new Thickness(4, 0, 0, 0), Padding = new Thickness(7, 4, 7, 4), FontSize = 11 };
        button.Click += click; return button;
    }
    private static TextBlock Empty(string text) => new() { Text = text, Opacity = .65, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 3) };

    private async void FixFirewall_Click(object sender, RoutedEventArgs e)
    {
        if (await FirewallCheck.FixAsync()) await _controller.Drop.ApplyAsync(_controller.Settings);
        else _controller.ShowError("Windows Firewall could not be changed.");
    }
    private void Connect_Click(object sender, RoutedEventArgs e) => ShowCode(false);
    private void Tailscale_Click(object sender, RoutedEventArgs e) => ShowCode(true);
    private void ShowCode(bool tailscale)
    {
        try { _url = _controller.Drop.NewPairingUrl(tailscale); PairingUrl.Text = _url; Qr.Source = QrCodeService.Render(_url); PairingContent.Visibility = Visibility.Visible; }
        catch (InvalidOperationException) { _controller.ShowError("Turn on Drop and connect to a private network first."); }
    }
    private void CopyLink_Click(object sender, RoutedEventArgs e) { if (_url is not null) _controller.CopyText(_url); }
    private void Accept_Click(object sender, RoutedEventArgs e) => _controller.AnswerDrop(true, AlwaysAccept.IsChecked == true);
    private void Decline_Click(object sender, RoutedEventArgs e) => _controller.AnswerDrop(false, false);
    private void CancelSend_Click(object sender, RoutedEventArgs e) => _controller.CancelDropSend();
    private void RenamePhone(string id, string current)
    {
        var edit = new TextBox { Text = current, Margin = new Thickness(12), MinWidth = 220, MaxLength = 40 };
        var save = new Button { Content = "Save", Margin = new Thickness(0, 0, 12, 12), Padding = new Thickness(12, 5, 12, 5), HorizontalAlignment = HorizontalAlignment.Right };
        var panel = new StackPanel(); panel.Children.Add(new TextBlock { Text = "Name this phone", Margin = new Thickness(12, 12, 12, 0) }); panel.Children.Add(edit); panel.Children.Add(save);
        var window = new Window { Title = "Rename phone", Content = panel, SizeToContent = SizeToContent.WidthAndHeight, WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = Window.GetWindow(this), ResizeMode = ResizeMode.NoResize };
        save.Click += (_, _) => { _controller.Drop.RenamePhone(id, edit.Text); window.Close(); };
        edit.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); };
        window.ShowDialog();
    }
}
