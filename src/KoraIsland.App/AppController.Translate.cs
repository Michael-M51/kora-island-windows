using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using KoraIsland.App.Services;
using KoraIsland.Core;

namespace KoraIsland.App;

/// <summary>
/// Translates copied text on this PC: foreign clips as they're copied, any text clip from its Translate button.
/// One translation runs at a time, newest first. Translations live in memory with the clips and leave with them.
/// </summary>
internal sealed partial class AppController
{
    private TranslatorPackage _translatorPackage = null!;
    private TranslatorServer _translatorServer = null!;
    private readonly LanguageDetector _languageDetector = new();
    private readonly List<string> _translationQueue = new();
    private TranslationBook _translations = TranslationBook.Empty;
    private CancellationTokenSource? _translatorInstall;
    private bool _translationRunning, _clipPreempted;
    private (string Id, CancellationTokenSource Cancel)? _clipJob;

    /// <summary>Download progress while the translator installs; null otherwise.</summary>
    public TranslatorProgress? TranslatorDownload { get; private set; }
    public bool TranslatorInstalled => _translatorPackage.Installed;
    public bool TranslatorReady => Settings.TranslationEnabled && TranslatorInstalled;
    public TranslationLanguage TranslationTarget => TranslationLanguages.Resolve(Settings.TranslationTarget, CultureInfo.CurrentUICulture);
    /// <summary>Raised on the UI thread when the download or install state changes.</summary>
    public event Action? TranslatorChanged;

    private void InitializeTranslator()
    {
        _translatorPackage = new TranslatorPackage(Path.Combine(AppLog.DataDirectory, "translator"));
        _translatorServer = new TranslatorServer(_translatorPackage);
    }

    public ClipTranslation? TranslationFor(string clipId) => _translations.Get(clipId);

    /// <summary>A text clip was just copied: translate it if it's foreign prose and translation is on.</summary>
    private void OnTextClipCaptured(ClipEntry captured)
    {
        PruneTranslations();
        if (!TranslatorReady || !Settings.TranslationAuto) return;
        var entry = Clips.Pinned.Concat(Clips.Recent).FirstOrDefault(e => e.Key == captured.Key);
        if (entry?.Text is not { } text) return;
        var prior = _translations.Get(entry.Id);
        if (prior?.Status == TranslationStatus.Working ||
            prior?.Status == TranslationStatus.Done && prior.Target == TranslationTarget.Code) return;
        var guess = _languageDetector.Detect(text);
        if (TranslationGate.Check(text, guess, TranslationTarget) != TranslationSkip.None) return;
        Queue(entry.Id, TranslationLanguages.Find(guess!.Code)!.Code);
    }

    /// <summary>The Translate button: any text clip, whatever language detection thinks.</summary>
    public void TranslateClip(string clipId)
    {
        if (!Settings.TranslationEnabled) { ShowError("Turn on translation in Settings > Modules > Translation."); return; }
        if (!TranslatorInstalled) { OpenSettings("Translation"); return; }
        if (Clips.Get(clipId) is not { Kind: ClipKind.Text, Text: { } text }) return;
        switch (TranslationGate.CheckManual(text))
        {
            case TranslationSkip.TooLong: ShowError($"That clip is too long to translate. The limit is {TranslationGate.MaxManualLength:N0} characters."); return;
            case TranslationSkip.NotProse: ShowError("That clip has no words to translate."); return;
        }
        var guess = _languageDetector.Detect(text);
        var source = guess is { Probability: >= 0.4 } ? TranslationLanguages.Find(guess.Code) : null;
        Queue(clipId, source?.Code ?? "");
    }

    public void CopyTranslation(string clipId)
    {
        if (_translations.Get(clipId) is { Status: TranslationStatus.Done } t) CopyTranslatedText(t.Text);
    }

    public async Task PasteTranslationAsync(string clipId)
    {
        if (_translations.Get(clipId) is not { Status: TranslationStatus.Done } t) return;
        if (Dictation.Active) { ShowError("Finish dictating first; Kora Voice is using the clipboard."); return; }
        if (!CopyTranslatedText(t.Text)) return;
        await PasteCopiedAsync();
    }

    private bool CopyTranslatedText(string text)
    {
        try
        {
            var data = new DataObject(DataFormats.UnicodeText, text);
            data.SetData(ClipboardReader.ReplayFormat, "1");
            Clipboard.SetDataObject(data, copy: true);
            return true;
        }
        catch (Exception e) { AppLog.Write("Clipboard.Copy", e); ShowError("The clipboard is busy. Try again."); return false; }
    }

    private void Queue(string clipId, string source)
    {
        _translations = _translations.Start(clipId, source, TranslationTarget.Code);
        _translationQueue.Remove(clipId);
        // Newest first: what you just copied matters more than what's waiting.
        _translationQueue.Insert(0, clipId);
        Refresh(clips: true);
        _ = PumpTranslationsAsync();
    }

    private async Task PumpTranslationsAsync()
    {
        if (_translationRunning) return;
        _translationRunning = true;
        try
        {
            // The translate shortcut goes first: clips wait while its card is working, and pick up after.
            while (_translationQueue.Count > 0 && !_disposed && Live is not { Status: TranslationStatus.Working })
            {
                var id = _translationQueue[0];
                _translationQueue.RemoveAt(0);
                if (Clips.Get(id) is { Kind: ClipKind.Text, Text: { } text } && _translations.Get(id) is { Status: TranslationStatus.Working } job)
                    await TranslateAsync(id, text, job);
            }
        }
        finally { _translationRunning = false; }
    }

    private async Task TranslateAsync(string id, string text, ClipTranslation job)
    {
        var source = TranslationLanguages.Find(job.Source);
        var target = TranslationLanguages.Find(job.Target) ?? TranslationTarget;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        _clipJob = (id, cancel);
        try
        {
            var reply = await _translatorServer.CompleteAsync(TranslationPrompt.Build(text, source, target), TranslationGate.MaxReplyTokens(text), cancel.Token);
            var translation = TranslationPrompt.Clean(reply.Text);
            if (translation.Length == 0) throw new TranslatorException("The translator returned nothing.");
            var quality = reply.Truncated ? TranslationQuality.Check : TranslationConfidence.Assess(text, reply.Logprobs);
            _translations = _translations.Finish(id, translation, quality);
            if (!(State.Expanded && State.Module == IslandModule.Clipboard))
                Alerts.Push("translation", $"{source?.Short ?? "?"} → {target.Short}", translation, "⇄", 35, TimeSpan.FromSeconds(6), IslandModule.Clipboard);
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException)
        {
            // Put aside for the translate shortcut: back to the front of the line. Otherwise the clip is gone.
            if (_clipPreempted && !_disposed && Clips.Get(id) is not null) _translationQueue.Insert(0, id);
            else _translations = _translations.Remove(id);
        }
        catch (TranslatorException e) { AppLog.Write("Translator.Failed", e); _translations = _translations.Fail(id, e.Message); }
        catch (Exception e)
        {
            // Anything else fails this clip, never the queue behind it.
            AppLog.Write("Translator.Failed", e);
            _translations = _translations.Fail(id, "The translator stopped unexpectedly. Try again.");
        }
        finally { _clipJob = null; _clipPreempted = false; }
        Refresh(clips: true);
    }

    /// <summary>The translate shortcut wants the translator now: stop the clip being translated, to resume later.</summary>
    private void PreemptClipTranslation()
    {
        if (_clipJob is not { } running) return;
        _clipPreempted = true;
        running.Cancel.Cancel();
    }

    private void PruneTranslations()
    {
        var live = Clips.Pinned.Concat(Clips.Recent).Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
        _translations = _translations.Keep(live);
        _translationQueue.RemoveAll(id => !live.Contains(id));
        if (_clipJob is { } running && !live.Contains(running.Id)) running.Cancel.Cancel();
    }

    public async Task InstallTranslatorAsync()
    {
        if (_translatorInstall is not null) return;
        _translatorInstall = new CancellationTokenSource();
        TranslatorDownload = new TranslatorProgress("Starting", 0, TranslatorPackage.DownloadSize);
        TranslatorChanged?.Invoke();
        var progress = new Progress<TranslatorProgress>(p => { TranslatorDownload = p; TranslatorChanged?.Invoke(); });
        try
        {
            await _translatorServer.StopAsync();
            await _translatorPackage.InstallAsync(progress, _translatorInstall.Token);
            AppLog.Write("Translator.Installed");
            Alerts.Push("translator", "Translator ready", TranslateShortcut.Length > 0 ? $"Select text anywhere and press {TranslateShortcut}."
                : "Set a translate shortcut in Settings > Shortcuts.", "⇄", 50, TimeSpan.FromSeconds(8), IslandModule.Clipboard);
        }
        catch (OperationCanceledException) { }
        catch (TranslatorException e) { AppLog.Write("Translator.Install", e); ShowError(e.Message); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // Network failures arrive as TranslatorException; what's left here is the disk.
            AppLog.Write("Translator.Install", e);
            ShowError("The translator couldn't be saved to disk. Check free space and try again.");
        }
        finally
        {
            _translatorInstall.Dispose(); _translatorInstall = null;
            TranslatorDownload = null;
            TranslatorChanged?.Invoke(); Refresh(clips: true);
        }
    }

    public void CancelTranslatorInstall() => _translatorInstall?.Cancel();

    public async Task RemoveTranslatorAsync()
    {
        CancelTranslatorInstall();
        // Marked as not installed first, so nothing waiting for the translator can start it again mid-delete.
        _translatorPackage.MarkRemoved();
        if (Live is not null) DismissLive();
        _translationQueue.Clear(); _translations = TranslationBook.Empty;
        _clipJob?.Cancel.Cancel();
        await _translatorServer.StopAsync();
        try { await Task.Run(_translatorPackage.Remove); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { AppLog.Write("Translator.Remove", e); ShowError("Some translator files are in use. Try again in a moment."); }
        TranslatorChanged?.Invoke(); Refresh(clips: true);
    }

    private void ApplyTranslatorSettings(AppSettings old)
    {
        if (!Settings.TranslationEnabled || !Settings.ClipboardEnabled)
        {
            _translationQueue.Clear(); _translations = TranslationBook.Empty;
            _clipJob?.Cancel.Cancel();
        }
        if (Settings.TranslationEnabled) return;
        if (Live is not null) DismissLive();
        if (old.TranslationEnabled) _ = _translatorServer.StopAsync();
    }

    private void DisposeTranslator()
    {
        CancelLive();
        _translatorInstall?.Cancel();
        _translatorServer.Dispose();
        _languageDetector.Dispose();
    }
}
