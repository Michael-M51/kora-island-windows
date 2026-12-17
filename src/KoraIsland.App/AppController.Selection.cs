using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using KoraIsland.App.Platform;
using KoraIsland.App.Services;
using KoraIsland.Core;

namespace KoraIsland.App;

/// <summary>
/// The translate shortcut: reads the text selected in any app, drops the island down with a card that says what
/// the translator is doing, streams the translation in as it's written, then offers Copy and Replace.
/// </summary>
internal sealed partial class AppController
{
    private static readonly TimeSpan LiveDoneLingers = TimeSpan.FromSeconds(30), LiveFailedLingers = TimeSpan.FromSeconds(8);
    private CancellationTokenSource? _liveCancel;
    private IntPtr _liveTarget;
    private DateTimeOffset _liveEndedAt, _ignoreClipboardUntil;
    private bool _liveRefreshQueued;

    /// <summary>The card on the island; null when none is showing.</summary>
    public LiveTranslation? Live { get; private set; }
    /// <summary>What the translator is doing, in a few words: "Starting the translator…".</summary>
    public string LiveStage { get; private set; } = "";
    public string TranslateShortcut => Settings.Hotkeys.GetValueOrDefault(LiveTranslation.ShortcutAction, "");

    public async Task TranslateSelectionAsync()
    {
        if (!Settings.TranslationEnabled || !TranslatorInstalled) { OpenSettings("Translation"); return; }
        var app = Native.GetForegroundWindow();
        CancelLive();
        // The card shows on the dropped-down island, so an opened island folds up first.
        if (State.Expanded) Collapse(restoreFocus: false);
        var cancel = new CancellationTokenSource();
        _liveCancel = cancel;
        _liveTarget = app;
        ShowLive(LiveTranslation.Start("", "", TranslationTarget.Code), "Reading the selection…");
        PreemptClipTranslation();
        await CompleteLiveJobAsync(cancel, () => RunLiveAsync(app, cancel));
    }

    public async Task ChangeLiveTargetAsync(string code)
    {
        if (!TranslatorReady || Live is not { Original.Length: > 0 } live || TranslationLanguages.Find(code) is not { } target
            || target.Code == live.Target) return;
        Settings = Settings with { TranslationTarget = target.Code };
        CancelLive();
        var cancel = new CancellationTokenSource();
        _liveCancel = cancel;
        ShowLive(LiveTranslation.Start(live.Original, live.Source, target.Code), "Translating…");
        PreemptClipTranslation();
        var translation = CompleteLiveJobAsync(cancel, () => TranslateLiveTextAsync(live.Original, target, cancel));
        TranslatorChanged?.Invoke();
        try { await PersistAsync(); }
        catch (Exception e)
        {
            AppLog.Write("Translator.TargetSave", e);
            ShowError("The language changed, but couldn't be saved. Choose it again next time.");
        }
        await translation;
    }

    private async Task CompleteLiveJobAsync(CancellationTokenSource cancel, Func<Task> run)
    {
        try { await run(); }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException) { }
        catch (TranslatorException e) { AppLog.Write("Translator.Selection", e); if (_liveCancel == cancel) EndLive(Live!.Fail(e.Message)); }
        catch (Exception e)
        {
            // Whatever went wrong, the card must not stay on "Translating" forever.
            AppLog.Write("Translator.Selection", e);
            if (_liveCancel == cancel) EndLive(Live!.Fail("The translator stopped unexpectedly. Try again."));
        }
        finally { _ = PumpTranslationsAsync(); } // clip translations waited for this one
    }

    private async Task RunLiveAsync(IntPtr app, CancellationTokenSource cancel)
    {
        var target = TranslationTarget;
        var selection = await SelectionReader.ReadAsync(TranslationGate.MaxManualLength);
        cancel.Token.ThrowIfCancellationRequested();
        // An app that says nothing is selected gets no Ctrl+C: in a terminal that would stop the running program.
        var text = selection.Shared ? selection.Text : await CopySelectionAsync(app);
        cancel.Token.ThrowIfCancellationRequested();
        var key = TranslateShortcut.Length > 0 ? TranslateShortcut : "the translate shortcut";
        if (text is null) { EndLive(Live!.Fail($"Select some text first, then press {key}.")); return; }
        var original = text.Trim();
        switch (TranslationGate.CheckManual(original))
        {
            case TranslationSkip.TooLong: EndLive(Live!.Fail($"That's too long to translate at once. The limit is {TranslationGate.MaxManualLength:N0} characters.")); return;
            case TranslationSkip.NotProse: EndLive(Live!.Fail("There are no words in the selection to translate.")); return;
        }
        await TranslateLiveTextAsync(original, target, cancel);
    }

    private async Task TranslateLiveTextAsync(string original, TranslationLanguage target, CancellationTokenSource cancel)
    {
        var guess = _languageDetector.Detect(original);
        var source = guess is { Probability: >= 0.4 } ? TranslationLanguages.Find(guess.Code) : null;
        if (guess is { Probability: >= 0.8 } && TranslationGate.Check(original, guess, target) == TranslationSkip.AlreadyTarget)
        { EndLive(LiveTranslation.Start(original, source?.Code ?? "", target.Code).Fail($"This is already in {target.Name}.")); return; }

        Live = LiveTranslation.Start(original, source?.Code ?? "", target.Code);
        LiveStage = _translatorServer.Running ? $"Translating from {source?.Name ?? "the selection"}…" : "Starting the translator…";
        Refresh();
        var reply = await _translatorServer.CompleteAsync(TranslationPrompt.Build(original, source, target), TranslationGate.MaxReplyTokens(original), cancel.Token,
            soFar => _dispatcher.InvokeAsync(() => StreamLive(cancel, soFar)));
        cancel.Token.ThrowIfCancellationRequested();
        var translation = TranslationPrompt.Clean(reply.Text);
        if (translation.Length == 0) throw new TranslatorException("The translator returned nothing. Try again.");
        var quality = reply.Truncated ? TranslationQuality.Check : TranslationConfidence.Assess(original, reply.Logprobs);
        EndLive(Live!.Finish(translation, quality));
    }

    public void CopyLive()
    {
        if (Live is not { Status: TranslationStatus.Done } live) return;
        if (!CopyTranslatedText(live.Text)) return;
        Alerts.Push("translation-copy", "Translation copied", "", "⧉", 30, TimeSpan.FromSeconds(2), State.Module);
        DismissLive();
    }

    /// <summary>Pastes the translation over the selection in the app it came from.</summary>
    public async Task ReplaceWithLiveAsync()
    {
        if (Live is not { Status: TranslationStatus.Done } live) return;
        if (Dictation.Active) { ShowError("Finish dictating first; Kora Voice is using the clipboard."); return; }
        if (!CopyTranslatedText(live.Text)) return;
        DismissLive();
        if (await PasteService.PasteAsync(_liveTarget) != PasteService.Result.Pasted)
            Alerts.Push("clip-paste", "Translation copied", "Press Ctrl+V where you want it.", "⧉", 40, TimeSpan.FromSeconds(5), State.Module);
        Refresh();
    }

    public void DismissLive()
    {
        CancelLive();
        Live = null; LiveStage = "";
        UpdateLivePreview(); Refresh();
    }

    private void CancelLive()
    {
        _liveCancel?.Cancel(); _liveCancel?.Dispose(); _liveCancel = null;
    }

    private void ShowLive(LiveTranslation live, string stage)
    {
        Live = live; LiveStage = stage;
        UpdateLivePreview(); Refresh();
    }

    private void StreamLive(CancellationTokenSource owner, string soFar)
    {
        if (_liveCancel != owner || Live is not { Status: TranslationStatus.Working } live) return;
        Live = live.Stream(TranslationPrompt.Clean(soFar));
        LiveStage = "Translating…";
        // Tokens arrive faster than the island needs to redraw; a few frames a second reads as live.
        if (_liveRefreshQueued) return;
        _liveRefreshQueued = true;
        _dispatcher.InvokeAsync(async () => { await Task.Delay(60); _liveRefreshQueued = false; Refresh(); }, DispatcherPriority.Background);
    }

    private void EndLive(LiveTranslation live)
    {
        Live = live; _liveEndedAt = DateTimeOffset.UtcNow;
        LiveStage = live.Status == TranslationStatus.Failed ? "" : live.Quality switch
        {
            TranslationQuality.Check => "Check this one: the translator wasn't sure.",
            TranslationQuality.ShortPhrase => "Short phrases can mean several things.",
            _ => "",
        };
        UpdateLivePreview(); Refresh();
    }

    /// <summary>A finished card leaves on its own after a while, unless the pointer is on it.</summary>
    private void ExpireLive()
    {
        if (Live is not { Status: not TranslationStatus.Working } live || _window?.IsMouseOver == true || _window?.TranslationLanguageMenuOpen == true) return;
        var lingers = live.Status == TranslationStatus.Done ? LiveDoneLingers : LiveFailedLingers;
        if (DateTimeOffset.UtcNow - _liveEndedAt >= lingers) DismissLive();
    }

    /// <summary>
    /// For apps that don't share their selection: copy it, read it, and put every clipboard format back as it was.
    /// Kora's own clipboard history ignores both changes. Skipped when the clipboard can't be saved in full, in
    /// terminals (Ctrl+C stops the running program there) and while Kora Voice is pasting.
    /// </summary>
    private async Task<string?> CopySelectionAsync(IntPtr app)
    {
        var island = _window is null ? IntPtr.Zero : new System.Windows.Interop.WindowInteropHelper(_window).Handle;
        if (app == IntPtr.Zero || app == island || Dictation.Active || IsTerminal(app) || ClipboardReader.OwnedBy("KoraVoice")) return null;
        if (ClipboardReader.Snapshot() is not { } saved) return null;
        uint before = GetClipboardSequenceNumber();
        _ignoreClipboardUntil = DateTimeOffset.UtcNow.AddSeconds(5);
        try
        {
            if (await PasteService.CopyAsync(app) != PasteService.Result.Pasted) return null;
            for (int i = 0; i < 40 && GetClipboardSequenceNumber() == before; i++) await Task.Delay(25);
            if (GetClipboardSequenceNumber() == before) return null; // nothing was selected
            string? text = null;
            for (int i = 0; i < 5 && text is null; i++)
            {
                try { text = Clipboard.ContainsText() ? Clipboard.GetText() : ""; }
                catch (COMException) { await Task.Delay(30); }
            }
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }
        finally
        {
            if (GetClipboardSequenceNumber() != before) RestoreClipboard(saved);
            _ignoreClipboardUntil = DateTimeOffset.UtcNow.AddMilliseconds(500);
        }
    }

    private static void RestoreClipboard(DataObject saved)
    {
        try
        {
            if (saved.GetFormats(autoConvert: false).Length == 0) Clipboard.Clear();
            else Clipboard.SetDataObject(saved, copy: true);
        }
        catch (Exception e) { AppLog.Write("Translator.RestoreClipboard", e); }
    }

    /// <summary>Console windows and Windows Terminal, where Ctrl+C interrupts instead of copying.</summary>
    private static bool IsTerminal(IntPtr window)
    {
        var name = new System.Text.StringBuilder(64);
        return GetClassName(window, name, name.Capacity) > 0
            && name.ToString() is "ConsoleWindowClass" or "CASCADIA_HOSTING_WINDOW_CLASS" or "PseudoConsoleWindow" or "mintty";
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, System.Text.StringBuilder name, int capacity);
    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
}
