using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using KoraIsland.App.Services;
using KoraIsland.Core;
using KoraIsland.Drop;

namespace KoraIsland.App;

/// <summary>Phone and LocalSend sharing.</summary>
internal sealed partial class AppController
{
    public DropService Drop { get; private set; } = null!;
    private CancellationTokenSource? _dropSend;
    public event Action<string>? DropProgressChanged;
    public string DropOutgoing { get; private set; } = "";
    private void SetDropProgress(string value)
    {
        DropOutgoing = value;
        DropProgressChanged?.Invoke(value);
    }
    public string DropStatus => Drop.Status;

    private void InitializeDrop(Dispatcher dispatcher)
    {
        Drop = new DropService(dispatcher);
        Drop.Changed += () => { if (Drop.Pending is null) Alerts.Remove("drop-ask"); Refresh(); };
        Drop.Stopping += () => { var send = _dropSend; _dropSend = null; send?.Cancel(); SetDropProgress(""); Alerts.Remove("drop-ask"); };
        Drop.Received += item =>
        {
            if (item.Kind == DropItemKind.File && item.Path is { } path && Settings.ShelfEnabled)
                _ = GuardAsync(async () => await AddFilesAsync(new[] { path }));
            else if (Settings.DropCopyText && item.Text is { } text) CopyText(text);
            Alerts.Push("drop-received", item.Kind == DropItemKind.File ? $"Received {item.Name}" : "Text received", $"From {item.From}", "⇣", 80, TimeSpan.FromSeconds(6), IslandModule.Drop);
            Refresh();
        };
        Drop.Asking += pending => Alerts.Push("drop-ask", $"{pending.Sender.Alias} wants to send", DescribeFiles(pending.Files), "⇣", 85, TimeSpan.FromSeconds(60), IslandModule.Drop);
    }

    private static string DescribeFiles(IReadOnlyList<LocalSendFile> files) => files.Count == 1
        ? files[0].FileName
        : $"{files.Count} files · {files.Sum(f => f.Size) / 1048576.0:0.#} MB";

    public void AnswerDrop(bool accept, bool always) { Alerts.Remove("drop-ask"); Drop.Answer(accept, always); Refresh(); }
    public void OfferToPhone(string deviceId, IEnumerable<ShelfEntry> items)
    {
        foreach (var item in items.Where(i => i is { Exists: true, IsDirectory: false }))
        {
            try { var info = new FileInfo(item.Path); Drop.Offers.Offer(deviceId, item.Path, item.Name, info.Length, info.LastWriteTimeUtc); }
            catch (IOException) { }
        }
        Refresh();
    }
    public void OfferPathToPhone(string deviceId, string path)
    {
        try { var info = new FileInfo(path); if (info.Exists) Drop.Offers.Offer(deviceId, info.FullName, info.Name, info.Length, info.LastWriteTimeUtc); }
        catch (IOException) { }
        Drop.PruneTemporaryOffers();
        Refresh();
    }
    public void OfferTextToPhone(string deviceId, string text) { Drop.OfferText(deviceId, text); Refresh(); }

    /// <summary>Open a target picker for a Files or Clips Send action.</summary>
    public void ShowDropTargets(FrameworkElement anchor, IReadOnlyList<string> paths, string? text)
    {
        if (!Settings.DropEnabled) { ShowError("Turn on Drop in Settings to share with nearby devices."); return; }
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        if (Drop.Pairing.Devices.Count > 0)
        {
            var phones = new MenuItem { Header = "Paired phones" };
            foreach (var phone in Drop.Pairing.Devices)
            {
                var item = new MenuItem { Header = $"{phone.Name} · show on phone" };
                item.Click += (_, _) => { if (text is not null) OfferTextToPhone(phone.Id, text); foreach (var path in paths) OfferPathToPhone(phone.Id, path); };
                phones.Items.Add(item);
            }
            menu.Items.Add(phones);
        }
        if (Settings.DropLocalSend && Drop.Peers.Count > 0)
        {
            var nearby = new MenuItem { Header = "Nearby devices" };
            foreach (var peer in Drop.Peers)
            {
                var item = new MenuItem { Header = peer.Info.Protocol == "http" ? $"{peer.Info.Alias} · send now (unencrypted)" : $"{peer.Info.Alias} · send now" };
                item.Click += async (_, _) =>
                {
                    _dropSend?.Cancel(); _dropSend = new CancellationTokenSource();
                    var transfer = _dropSend; var token = transfer.Token;
                    try
                    {
                        SetDropProgress($"Sending to {peer.Info.Alias}…");
                        var result = text is not null ? await Drop.SendTextAsync(peer, text, token)
                            : await Drop.SendFilesAsync(peer, paths, new Progress<int>(percent =>
                            {
                                if (!ReferenceEquals(_dropSend, transfer)) return;
                                SetDropProgress($"Sending {paths.Count} file{(paths.Count == 1 ? "" : "s")} to {peer.Info.Alias} · {percent}%");
                            }), token);
                        if (!ReferenceEquals(_dropSend, transfer)) return;
                        if (result != SendResult.Sent) ShowError(result switch
                        {
                            SendResult.Declined => $"{peer.Info.Alias} declined the transfer.",
                            SendResult.Busy => $"{peer.Info.Alias} is busy with another transfer.",
                            SendResult.Unreachable => $"{peer.Info.Alias} isn't reachable. Is LocalSend open on it?",
                            _ => "The transfer could not finish."
                        });
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                    catch (Exception e)
                    {
                        AppLog.Write("Drop.Send", e);
                        if (ReferenceEquals(_dropSend, transfer)) ShowError("The transfer could not finish.");
                    }
                    finally
                    {
                        if (ReferenceEquals(_dropSend, transfer)) { _dropSend = null; SetDropProgress(""); }
                        transfer.Dispose();
                    }
                };
                nearby.Items.Add(item);
            }
            menu.Items.Add(nearby);
        }
        if (menu.Items.Count == 0) menu.Items.Add(new MenuItem { Header = "Connect a phone in Drop first", IsEnabled = false });
        menu.IsOpen = true;
        _ = Drop.AnnounceAsync();
    }

    public void ShowDropImageTargets(FrameworkElement anchor, byte[] png)
    {
        if (!Settings.DropEnabled) { ShowError("Turn on Drop in Settings to share with nearby devices."); return; }
        try { ShowDropTargets(anchor, new[] { Drop.CreateImageOffer(png) }, null); }
        catch (ArgumentException) { ShowError("This clipboard image could not be shared."); }
        catch (IOException) { ShowError("Kora could not prepare the clipboard image."); }
    }
    public void CancelDropSend() { _dropSend?.Cancel(); }

    public void OpenDropItem(DropItem item)
    {
        try
        {
            var target = item.Link?.AbsoluteUri ?? item.Path;
            if (target is null) return;
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception e) { AppLog.Write("Drop.Open", e); ShowError("This item could not be opened."); }
    }
    public void ShowDropItem(DropItem item)
    {
        if (item.Path is null) return;
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{item.Path.Replace("\"", "") }\"") { UseShellExecute = true }); }
        catch (Exception e) { AppLog.Write("Drop.Show", e); ShowError("The item could not be shown in its folder."); }
    }
}
