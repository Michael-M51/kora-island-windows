using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Automation.Text;

namespace KoraIsland.VoiceObserver;

internal sealed class UiaSession(Protocol protocol) : IDisposable
{
    private static long Now => (long)Stopwatch.GetElapsedTime(0).TotalMilliseconds;
    private readonly SampleReadBudget _readBudget = new();
    private AutomationElement? _element;
    private TextPattern? _pattern;
    private TextPatternRange? _span, _left, _right;
    private int[]? _runtimeId;
    private ulong _obs, _started;
    private int _pid;
    private string _text = "", _pre = "", _post = "", _lastEdited = "";
    private string? _failure;
    private long _preparedAt, _lastRead, _lastChange;
    private bool _watching, _subscribed;
    private bool _sampling;
    private int _dirty;
    private uint _reads;
    internal uint Reads => Volatile.Read(ref _reads);

    internal void Handle(Request request)
    {
        if (request.T == "prepare") { Prepare(request); return; }
        if (request.Obs != _obs || _obs == 0) { protocol.Fault(); return; }
        switch (request.T)
        {
            case "dispatching":
                if (_watching) protocol.Fault(); else ProveInsertion();
                break;
            case "finish": Finish(); break;
            case "cancel": Release(); break;
        }
    }

    private void Prepare(Request request)
    {
        if (_obs != 0) { protocol.Send("prepared", request.Obs, false, Reasons.Busy, reads: Reads); return; }
        try
        {
            var element = AutomationElement.FocusedElement;
            if (element is null) { Refuse(request, Reasons.NoFocus); return; }
            if (element.Current.ProcessId != request.Pid || !SameProcess(request.Pid, request.Pstart))
            { Refuse(request, Reasons.WrongTarget); return; }
            var current = element;
            bool target = false;
            for (int i = 0; i < 64; i++)
            {
                var parent = TreeWalker.ControlViewWalker.GetParent(current);
                if (parent is null) break;
                if (Automation.Compare(parent, AutomationElement.RootElement))
                { target = current.Current.NativeWindowHandle == request.Hwnd; break; }
                current = parent;
            }
            if (!target) { Refuse(request, Reasons.WrongTarget); return; }
            if (element.Current.IsPassword) { Refuse(request, Reasons.Password); return; }
            if (!element.Current.IsEnabled) { Refuse(request, Reasons.Unsupported); return; }
            if (!element.TryGetCurrentPattern(TextPattern.Pattern, out var raw) || raw is not TextPattern pattern)
            { Refuse(request, Reasons.NoTextPattern); return; }
            if (element.TryGetCurrentPattern(ValuePattern.Pattern, out var value) && value is ValuePattern vp && vp.Current.IsReadOnly)
            { Refuse(request, Reasons.ReadOnly); return; }
            var caret = Caret(pattern);
            if (caret is null) { Refuse(request, Reasons.NotCollapsed); return; }
            var left = caret.Clone(); left.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, -Protocol.ContextCharacters);
            var right = caret.Clone(); right.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Character, Protocol.ContextCharacters);
            var pre = Read(left, Protocol.ContextReadCap); var post = Read(right, Protocol.ContextReadCap);
            if (pre.Length > Protocol.ContextMaxUtf16 || post.Length > Protocol.ContextMaxUtf16)
            { Refuse(request, Reasons.ContextUnavailable); return; }
            _element = element; _pattern = pattern; _runtimeId = element.GetRuntimeId();
            _pid = request.Pid; _started = request.Pstart; _text = request.Text!; _pre = pre; _post = post;
            _obs = request.Obs; _preparedAt = Now;
            _subscribed = true;
            Automation.AddAutomationEventHandler(TextPattern.TextChangedEvent, element, TreeScope.Element, OnText);
            Automation.AddAutomationEventHandler(TextPattern.TextSelectionChangedEvent, element, TreeScope.Element, OnText);
            Automation.AddAutomationFocusChangedEventHandler(OnFocus);
            protocol.Send("prepared", _obs, true, reads: Reads);
        }
        catch (ElementNotAvailableException) { Refuse(request, Reasons.RangeInvalid); }
        catch (InvalidRangeException) { Refuse(request, Reasons.RangeInvalid); }
        catch { Refuse(request, Reasons.Internal); }
    }

    private void Refuse(Request request, string reason)
    {
        Release(); protocol.Send("prepared", request.Obs, false, reason, reads: Reads);
    }

    private void ProveInsertion()
    {
        long deadline = Now + Protocol.InsertProofMs;
        try
        {
            for (int poll = 0; poll < 20 && Now < deadline; poll++)
            {
                if (Identity() && Caret(_pattern!) is { } caret)
                {
                    var span = caret.Clone();
                    span.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, -_text.Length);
                    if (Read(span, _text.Length + 1) == _text)
                    {
                        var left = span.Clone(); left.MoveEndpointByRange(TextPatternRangeEndpoint.End, span, TextPatternRangeEndpoint.Start);
                        left.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, -Protocol.ContextCharacters);
                        var right = caret.Clone(); right.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Character, Protocol.ContextCharacters);
                        if (Read(left, Protocol.ContextReadCap) == _pre && Read(right, Protocol.ContextReadCap) == _post)
                        {
                            _span = span; _left = left; _right = right; _watching = true;
                            _lastEdited = _text; _lastRead = _lastChange = Now;
                            Interlocked.Exchange(ref _dirty, 0);
                            protocol.Send("inserted", _obs, true, reads: Reads); return;
                        }
                    }
                }
                int remaining = (int)Math.Max(0, deadline - Now);
                Thread.Sleep(Math.Min(Protocol.PollMs, remaining));
            }
            protocol.Send("inserted", _obs, false, Reasons.InsertionNotVerified, reads: Reads);
        }
        catch (ElementNotAvailableException) { protocol.Send("inserted", _obs, false, Reasons.RangeInvalid, reads: Reads); }
        catch (InvalidRangeException) { protocol.Send("inserted", _obs, false, Reasons.RangeInvalid, reads: Reads); }
        catch { protocol.Send("inserted", _obs, false, Reasons.Internal, reads: Reads); }
        Release();
    }

    private bool Identity()
    {
        if (_element is null) return false;
        var focus = AutomationElement.FocusedElement;
        return focus is not null && focus.Current.ProcessId == _pid
            && !focus.Current.IsPassword && focus.Current.IsEnabled
            && _runtimeId is not null && focus.GetRuntimeId().SequenceEqual(_runtimeId)
            && SameProcess(_pid, _started);
    }

    private static bool SameProcess(int pid, ulong started)
    {
        using var process = Process.GetProcessById(pid);
        return (ulong)process.StartTime.ToUniversalTime().ToFileTimeUtc() == started;
    }

    private static TextPatternRange? Caret(TextPattern pattern)
    {
        var ranges = pattern.GetSelection();
        return ranges.Length == 1 && ranges[0].CompareEndpoints(TextPatternRangeEndpoint.Start, ranges[0], TextPatternRangeEndpoint.End) == 0 ? ranges[0] : null;
    }

    private string Read(TextPatternRange range, int cap)
    {
        if (_sampling) _readBudget.Record(Now);
        _reads++;
        string text = range.GetText(cap);
        if (!Protocol.ValidUtf16(text)) throw new InvalidRangeException();
        return text;
    }

    private void OnText(object sender, AutomationEventArgs args) => Interlocked.Exchange(ref _dirty, 1);
    private void OnFocus(object sender, AutomationFocusChangedEventArgs args) => Interlocked.Exchange(ref _dirty, 1);

    internal void Tick()
    {
        if (_obs == 0) return;
        if (Now - _preparedAt >= Protocol.ObservationMs)
        {
            protocol.Send("abandoned", _obs, reason: Reasons.WindowElapsed, reads: Reads); Release(); return;
        }
        if (_watching && _failure is null && Now - _lastRead >= Protocol.SampleMs
            && (Volatile.Read(ref _dirty) != 0 || Now - _lastRead >= Protocol.FallbackMs)
            && _readBudget.CanRead(3, Now)) Sample();
    }

    private bool Sample()
    {
        if (_failure is not null) return false;
        try
        {
            if (!Identity()) { _failure = Reasons.FocusLost; return false; }
            if (_span is null || _left is null || _right is null) { _failure = Reasons.RangeInvalid; return false; }
            if (!_readBudget.CanRead(3, Now)) return false;
            _sampling = true;
            _lastRead = Now; Interlocked.Exchange(ref _dirty, 0);
            if (Read(_left, Protocol.ContextReadCap) != _pre || Read(_right, Protocol.ContextReadCap) != _post)
            { _failure = Reasons.AnchorChanged; return false; }
            var middle = _left.Clone();
            middle.MoveEndpointByRange(TextPatternRangeEndpoint.Start, _left, TextPatternRangeEndpoint.End);
            middle.MoveEndpointByRange(TextPatternRangeEndpoint.End, _right, TextPatternRangeEndpoint.Start);
            int cap = _text.Length + Protocol.EditSlackUtf16;
            string edited = Read(middle, cap);
            if (edited.Length >= cap) { _failure = Reasons.RangeInvalid; return false; }
            if (edited != _lastEdited) { _lastEdited = edited; _lastChange = Now; }
            return true;
        }
        catch (ElementNotAvailableException) { _failure = Reasons.RangeInvalid; }
        catch (InvalidRangeException) { _failure = Reasons.RangeInvalid; }
        catch { _failure = Reasons.Internal; }
        finally { _sampling = false; }
        return false;
    }

    private void Finish()
    {
        if (!_watching) { protocol.Fault(); return; }
        if (_failure is null)
        {
            // Finish is fresh, while still keeping samples at least 250 ms apart.
            int wait = (int)Math.Max(0, Protocol.SampleMs - (Now - _lastRead));
            if (wait > 0) Thread.Sleep(wait);
            if (!Sample() && _failure is null) _failure = Reasons.Timeout;
        }
        if (_failure is { } failure) protocol.Send("abandoned", _obs, reason: failure, reads: Reads);
        else protocol.Send("final", _obs, edited: _lastEdited, stableMs: (ulong)Math.Max(0, Now - _lastChange), reads: Reads);
        Release();
    }

    private void Release()
    {
        if (_subscribed)
        {
            try { Automation.RemoveAllEventHandlers(); } catch { }
        }
        _subscribed = false; _watching = false; _failure = null; _obs = 0;
        _element = null; _pattern = null; _span = _left = _right = null; _runtimeId = null;
        _pid = 0; _started = 0; _text = _pre = _post = _lastEdited = "";
        Interlocked.Exchange(ref _dirty, 0);
    }
    public void Dispose() => Release();
    private sealed class InvalidRangeException : Exception { }
}
