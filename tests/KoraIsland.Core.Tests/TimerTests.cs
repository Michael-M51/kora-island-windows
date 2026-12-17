using System;
using System.Collections.Generic;
using System.Linq;
using KoraIsland.Core;

static class TimerTests
{
    private static void Equal<T>(T expected, T actual)
    { if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"Expected {expected}; received {actual}"); }
    private static void True(bool value) { if (!value) throw new Exception("Expected true"); }
    private sealed class Clock(DateTimeOffset now) : TimeProvider { public DateTimeOffset Now = now; public override DateTimeOffset GetUtcNow() => Now; }
    private static readonly DateTimeOffset Origin = new(2026, 10, 2, 9, 0, 0, TimeSpan.Zero);

    public static void Register(Action<string, Action> test)
    {
        test("timer input reads minutes, units and clock forms", () =>
        {
            Equal(TimeSpan.FromMinutes(25), TimerInput.Parse("25")); Equal(TimeSpan.FromSeconds(90), TimerInput.Parse("90s"));
            Equal(TimeSpan.FromMinutes(90), TimerInput.Parse("1h30m")); Equal(TimeSpan.FromMinutes(90), TimerInput.Parse("1h 30m"));
            Equal(new TimeSpan(0, 4, 30), TimerInput.Parse("4:30")); Equal(TimeSpan.FromHours(1), TimerInput.Parse("1:00:00"));
            Equal(TimeSpan.FromMinutes(2.5), TimerInput.Parse("2.5"));
        });
        test("timer input rejects nonsense and out-of-range durations", () =>
        {
            True(TimerInput.Parse("") is null); True(TimerInput.Parse("abc") is null); True(TimerInput.Parse("0") is null);
            True(TimerInput.Parse("25:") is null); True(TimerInput.Parse("4:75") is null); True(TimerInput.Parse("25h") is null); True(TimerInput.Parse("-5") is null);
        });
        test("unsupported pasted numerals in timers return a validation error", () =>
        {
            True(TimerInput.Parse("９０s") is null);
            True(TimerInput.Parse("١:٢٣") is null);
        });
        test("timer text rounds up and never goes negative", () =>
        {
            Equal("4:05", TimerInput.Format(new TimeSpan(0, 4, 5))); Equal("1:02:03", TimerInput.Format(new TimeSpan(1, 2, 3)));
            Equal("0:00", TimerInput.Format(TimeSpan.FromSeconds(-3))); Equal("0:01", TimerInput.Format(TimeSpan.FromMilliseconds(200)));
        });
        test("a timer counts down from elapsed time and finishes once", () =>
        {
            var clock = new Clock(Origin); var board = new TimerBoard(clock); var tea = board.Start(TimeSpan.FromMinutes(3), "Tea")!;
            clock.Now += TimeSpan.FromSeconds(100); Equal(TimeSpan.FromSeconds(80), board.Get(tea.Id)!.RemainingAt(clock.Now)); Equal(0, board.Advance().Count);
            clock.Now += TimeSpan.FromSeconds(80); var done = board.Advance(); Equal("Tea", done.Single().Label); Equal(TimerState.Done, board.Get(tea.Id)!.State); Equal(0, board.Advance().Count);
        });
        test("pause keeps remaining time and resume uses a new deadline", () =>
        {
            var clock = new Clock(Origin); var board = new TimerBoard(clock); var t = board.Start(TimeSpan.FromMinutes(10), "")!;
            clock.Now += TimeSpan.FromMinutes(4); True(board.Pause(t.Id)); clock.Now += TimeSpan.FromHours(2);
            Equal(TimeSpan.FromMinutes(6), board.Get(t.Id)!.RemainingAt(clock.Now)); Equal(0, board.Advance().Count); True(board.Resume(t.Id));
            Equal(clock.Now + TimeSpan.FromMinutes(6), board.Get(t.Id)!.DeadlineUtc);
        });
        test("restart, add a minute and remove", () =>
        {
            var clock = new Clock(Origin); var board = new TimerBoard(clock); var t = board.Start(TimeSpan.FromMinutes(5), "")!;
            clock.Now += TimeSpan.FromMinutes(5); board.Advance(); True(board.Restart(t.Id)); Equal(TimerState.Running, board.Get(t.Id)!.State);
            Equal(clock.Now + TimeSpan.FromMinutes(5), board.Get(t.Id)!.DeadlineUtc); True(board.Add(t.Id, TimeSpan.FromMinutes(1)));
            Equal(clock.Now + TimeSpan.FromMinutes(6), board.Get(t.Id)!.DeadlineUtc); True(board.Add(t.Id, TimeSpan.FromMinutes(-10)));
            Equal(clock.Now + TimerInput.Min, board.Get(t.Id)!.DeadlineUtc); True(board.Remove(t.Id)); True(board.Get(t.Id) is null);
        });
        test("at most three timers, nearest first with stable tie", () =>
        {
            var board = new TimerBoard(new Clock(Origin)); var a = board.Start(TimeSpan.FromMinutes(5), "a")!;
            var b = board.Start(TimeSpan.FromMinutes(2), "b")!; var c = board.Start(TimeSpan.FromMinutes(2), "c")!;
            True(board.Start(TimeSpan.FromMinutes(1), "d") is null); Equal(b.Id, board.Nearest!.Id); Equal(Origin + TimeSpan.FromMinutes(2), board.NextDeadline);
            board.Pause(b.Id); Equal(c.Id, board.Nearest!.Id); board.Remove(b.Id); board.Remove(c.Id); board.Pause(a.Id); True(board.Nearest is null); True(board.NextDeadline is null);
        });
        test("countdown follows the next deadline, falls back to paused and clears on completion", () =>
        {
            var clock = new Clock(Origin); var board = new TimerBoard(clock);
            var focus = board.Start(TimeSpan.FromMinutes(25), "Focus", FocusPhase.Work)!;
            var tea = board.Start(TimeSpan.FromMinutes(2), "Tea")!;
            Equal(tea.Id, board.Countdown!.Id);
            board.Pause(tea.Id); Equal(focus.Id, board.Countdown!.Id);
            clock.Now += TimeSpan.FromMinutes(25); board.Advance();
            Equal(tea.Id, board.Countdown!.Id); True(board.NextDeadline is null);
            board.Resume(tea.Id); clock.Now += TimeSpan.FromMinutes(2); board.Advance();
            True(board.Countdown is null);
        });
        test("labels are trimmed and bounded", () =>
        {
            var board = new TimerBoard(new Clock(Origin)); Equal(new string('x', TimerBoard.MaxLabel), board.Start(TimeSpan.FromMinutes(1), new string('x', 80) + "  ")!.Label);
            True(board.Start(TimeSpan.Zero, "") is null);
        });
        test("focus suggests a break, then a long break after the fourth work session", () =>
        {
            var focus = new FocusCycle(25, 5, 15, 4); Equal((FocusPhase.Break, TimeSpan.FromMinutes(5)), focus.Next(FocusPhase.Work));
            var suggestions = new List<FocusPhase>();
            for (int i = 0; i < 4; i++) { focus.Completed(FocusPhase.Work); suggestions.Add(focus.Next(FocusPhase.Work).Phase); focus.Completed(FocusPhase.Break); }
            Equal("Break,Break,Break,LongBreak", string.Join(",", suggestions)); Equal(FocusPhase.Work, focus.Next(FocusPhase.LongBreak).Phase);
        });
        test("pausing keeps the focus slot and completing releases it", () =>
        {
            var clock = new Clock(Origin);
            var board = new TimerBoard(clock);
            var work = board.Start(TimeSpan.FromMinutes(25), "Focus", FocusPhase.Work)!;
            True(board.Pause(work.Id));
            True(board.Start(TimeSpan.FromMinutes(5), "Break", FocusPhase.Break) is null);
            True(board.Resume(work.Id));
            clock.Now += work.Duration;
            board.Advance();
            var rest = board.Start(TimeSpan.FromMinutes(5), "Break", FocusPhase.Break)!;
            True(!board.Restart(work.Id));
            True(board.Restart(rest.Id));
        });
        test("only one focus timer runs at a time", () =>
        {
            var board = new TimerBoard(new Clock(Origin)); True(board.Start(TimeSpan.FromMinutes(25), "Focus", FocusPhase.Work) is not null);
            True(board.Start(TimeSpan.FromMinutes(5), "Break", FocusPhase.Break) is null); True(board.Start(TimeSpan.FromMinutes(5), "Tea") is not null);
        });
        test("restored timers that expired while closed finish once and retain their deadline", () =>
        {
            var clock = new Clock(Origin); var board = new TimerBoard(clock); board.Start(TimeSpan.FromMinutes(10), "long"); board.Start(TimeSpan.FromMinutes(1), "short");
            var saved = board.Snapshot(completedWork: 2); clock.Now += TimeSpan.FromMinutes(3); var restored = new TimerBoard(clock, saved.Timers); var done = restored.Advance();
            Equal("short", done.Single().Label); Equal(TimeSpan.FromMinutes(2), clock.Now - done.Single().DeadlineUtc!.Value);
            Equal(TimeSpan.FromMinutes(7), restored.Items.Single(t => t.Label == "long").RemainingAt(clock.Now)); Equal(2, saved.CompletedWork);
        });
        test("snapshots round-trip through json and invalid entries are dropped", () =>
        {
            var board = new TimerBoard(new Clock(Origin)); board.Start(TimeSpan.FromMinutes(1), "a");
            var json = System.Text.Json.JsonSerializer.Serialize(board.Snapshot(0)); var back = System.Text.Json.JsonSerializer.Deserialize<TimersSnapshot>(json)!;
            Equal("a", new TimerBoard(new Clock(Origin), back.Timers).Items.Single().Label);
            var bad = new TimerEntry("x", "", TimeSpan.FromDays(3), TimerState.Running, Origin, TimeSpan.Zero, FocusPhase.None, Origin);
            Equal(0, new TimerBoard(new Clock(Origin), new[] { bad }).Items.Count);
        });
    }
}
