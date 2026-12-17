using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Collections.Specialized;
using System.Windows;
using KoraIsland.App.Services;
using KoraIsland.Core;

namespace KoraIsland.App;

internal sealed partial class AppController
{
    private ClipPinsStore? _clipPinsStore;
    private int _clipCapture;
    private bool _clipPinPrompt;
    private readonly object _clipSaveLock = new();
    private Task _clipSaveTask = Task.CompletedTask;
    public ClipStore Clips { get; } = new();
    public bool ClipPinPromptVisible => _clipPinPrompt;

    public void InitializeClipboard()
    {
        // Default preferences after a failed settings read must never delete a saved pin collection.
        if (_settingsStore.IsReadOnly) return;
        _clipPinsStore = new ClipPinsStore(Path.Combine(AppLog.DataDirectory, "clips.bin"));
        if (Settings.KeepPinnedClips) Clips.RestorePins(_clipPinsStore.Load());
    }

    public void ApplyClipboardSettings(AppSettings old)
    {
        if (!Settings.ClipboardEnabled)
        {
            _clipCapture++; Clips.Clear(keepPins: false); _clipPinPrompt = false;
        }
        else if (!Settings.ClipboardImages)
        {
            foreach (var image in Clips.Pinned.Concat(Clips.Recent).Where(e => e.Kind == ClipKind.Image).ToArray()) Clips.Remove(image.Id);
        }
        if (old.KeepPinnedClips != Settings.KeepPinnedClips || old.ClipboardImages != Settings.ClipboardImages || !Settings.ClipboardEnabled)
            SaveClipPins(forceDelete: !Settings.KeepPinnedClips || !Settings.ClipboardEnabled);
        Refresh(clips: true);
    }

    public void DisposeClipboard()
    {
        _clipCapture++;
    }
    public Task FlushClipboardAsync()
    {
        SaveClipPins(forceDelete: !Settings.KeepPinnedClips || !Settings.ClipboardEnabled);
        lock (_clipSaveLock) return _clipSaveTask;
    }

    public void CaptureClipboard()
    {
        // Kora Voice's delayed-render clipboard must never be read; retain the owner check before any clipboard access.
        if (!Settings.ClipboardEnabled || _disposed) return;
        // The translate shortcut's own copy of the selection, and the restore after it, aren't things you copied.
        if (DateTimeOffset.UtcNow < _ignoreClipboardUntil) return;
        int generation = ++_clipCapture;
        if (ClipboardReader.OwnedBy("KoraVoice")) return;
        if (ClipboardReader.TryRead(Settings.ClipboardImages, Settings.ClipboardFiles) is not { } capture) return;
        var now = DateTimeOffset.UtcNow;
        if (capture.Files is { } files)
        {
            if (Clips.Add(ClipEntry.ForFiles(files, now))) Refresh(clips: true);
            return;
        }
        if (capture.Text is { } text)
        {
            var entry = ClipEntry.ForText(text, capture.Html, capture.Rtf, now);
            if (Clips.Add(entry)) { Refresh(clips: true); OnTextClipCaptured(entry); }
            return;
        }
        _ = Task.Run(() => ClipboardImages.Normalize(capture.Png, capture.Dib)).ContinueWith(t => _dispatcher.InvokeAsync(() =>
        {
            if (generation != _clipCapture || !Settings.ClipboardEnabled || !Settings.ClipboardImages || !t.IsCompletedSuccessfully || t.Result is not { } image) return;
            if (Clips.Add(ClipEntry.ForImage(image.Png, image.Width, image.Height, image.Fingerprint, now))) Refresh(clips: true);
        }), TaskScheduler.Default);
    }

    public bool CopyClip(ClipEntry entry, bool plain)
    {
        try
        {
            var data = new DataObject(); data.SetData(ClipboardReader.ReplayFormat, "1");
            switch (entry.Kind)
            {
                case ClipKind.Text:
                    data.SetData(DataFormats.UnicodeText, entry.Text ?? "");
                    if (!plain && entry.Html is { } html) data.SetData(DataFormats.Html, html);
                    if (!plain && entry.Rtf is { } rtf) data.SetData(DataFormats.Rtf, rtf);
                    break;
                case ClipKind.Image:
                    data.SetData("PNG", new MemoryStream(entry.Png!)); data.SetImage(ClipboardImages.Decode(entry.Png!));
                    break;
                case ClipKind.Files:
                    var paths = (entry.Files ?? Array.Empty<string>()).Where(path => File.Exists(path) || Directory.Exists(path)).ToArray();
                    if (paths.Length == 0) { ShowError("Those files no longer exist."); return false; }
                    var list = new StringCollection(); list.AddRange(paths); data.SetFileDropList(list);
                    break;
                default: return false;
            }
            Clipboard.SetDataObject(data, copy: true);
        }
        catch (Exception e) { AppLog.Write("Clipboard.Copy", e); ShowError("The clipboard is busy. Try again."); return false; }
        Clips.Promote(entry.Id, DateTimeOffset.UtcNow); Refresh(clips: true); return true;
    }

    public async Task PasteClipAsync(ClipEntry entry, bool plain)
    {
        if (Dictation.Active) { ShowError("Finish dictating first; Kora Voice is using the clipboard."); return; }
        if (!CopyClip(entry, plain)) return;
        await PasteCopiedAsync();
    }

    /// <summary>Puts what's on the clipboard into the app you were in before opening the island.</summary>
    private async Task PasteCopiedAsync()
    {
        var target = _window?.PreviousForeground ?? IntPtr.Zero;
        Collapse(restoreFocus: true);
        var result = await PasteService.PasteAsync(target);
        if (result == PasteService.Result.Pasted) return;
        string detail = result switch
        {
            PasteService.Result.Elevated => "That app runs as administrator. Press Ctrl+V there.",
            PasteService.Result.TargetGone => "The original app closed. Press Ctrl+V where you want it.",
            PasteService.Result.FocusMoved => "The original app lost focus. Press Ctrl+V there.",
            PasteService.Result.KeysHeld => "Release the shortcut keys, then press Ctrl+V.",
            PasteService.Result.SendFailed => "Windows did not accept the paste. Press Ctrl+V.",
            _ => "Press Ctrl+V to paste."
        };
        Alerts.Push("clip-paste", "Copied", detail, "⧉", 40, TimeSpan.FromSeconds(5), IslandModule.Clipboard); Refresh();
    }

    public void PinClip(string id)
    {
        if (!Clips.Pin(id)) { ShowError("You can keep up to ten pinned clips."); return; }
        if (!Settings.AskedKeepPins) _clipPinPrompt = true;
        SaveClipPins(); Refresh(clips: true);
    }
    public void UnpinClip(string id) { Clips.Unpin(id); SaveClipPins(); Refresh(clips: true); }
    public void RemoveClip(string id) { Clips.Remove(id); PruneTranslations(); SaveClipPins(); Refresh(clips: true); }
    public void ClearClipHistory(bool keepPins = true) { Clips.Clear(keepPins); PruneTranslations(); SaveClipPins(); Refresh(clips: true); }
    public async Task ChooseKeepPinnedClipsAsync(bool keep)
    {
        _clipPinPrompt = false;
        var error = await SaveSettingsAsync(Settings with { KeepPinnedClips = keep, AskedKeepPins = true });
        if (error is not null) ShowError(error);
        if (keep) SaveClipPins(); Refresh(clips: true);
    }
    private void SaveClipPins(bool forceDelete = false)
    {
        if (_clipPinsStore is null || _clipPinsStore.IsReadOnly) return;
        var store = _clipPinsStore; var keep = Settings.KeepPinnedClips && Settings.ClipboardEnabled && !forceDelete;
        var pins = keep ? Clips.Pinned.ToArray() : Array.Empty<ClipEntry>();
        lock (_clipSaveLock)
        {
            var prior = _clipSaveTask;
            _clipSaveTask = Task.Run(async () =>
            {
                await prior.ConfigureAwait(false);
                try { await Task.Run(() => { if (keep) store.Save(pins); else store.Delete(); }).ConfigureAwait(false); }
                catch (Exception e) { AppLog.Write("Clips.SavePins", e); }
            });
        }
    }
}
