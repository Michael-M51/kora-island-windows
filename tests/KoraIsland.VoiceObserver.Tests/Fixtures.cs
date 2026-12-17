using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using WpfTextBox = System.Windows.Controls.TextBox;

namespace KoraIsland.VoiceObserver.Tests;

internal sealed class Fixture : IDisposable
{
    internal static int FocusWaitMs { get; set; } = 500;
    private const uint SetSelection = 0x00B1, ReplaceSelection = 0x00C2;
    private readonly Thread _thread;
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Action<Action> _post = null!;
    private Action _close = null!, _focusFirst = null!, _focusSecond = null!;
    private nint _edit;
    private bool _activationSucceeded;
    public nint Hwnd { get; private set; }
    public int Pid => Environment.ProcessId;
    public ulong Started => (ulong)Process.GetCurrentProcess().StartTime.ToUniversalTime().ToFileTimeUtc();

    public Fixture(bool wpf = false, string initial = "", bool password = false, bool readOnly = false)
    {
        _thread = new Thread(() =>
        {
            try
            {
                if (wpf) RunWpf(initial, readOnly);
                else RunForms(initial, password, readOnly);
            }
            catch { _ready.TrySetException(new ScenarioFailure("fixture_start_failed")); }
        }) { IsBackground = true };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        _ready.Task.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
        Invoke(_focusFirst);
        if (FocusWaitMs > 500 && Native.GetForegroundWindow() != Hwnd) Console.WriteLine("fixture_waiting_for_focus");
        var focusWait = Stopwatch.StartNew();
        while (Native.GetForegroundWindow() != Hwnd && focusWait.ElapsedMilliseconds < FocusWaitMs) Thread.Sleep(25);
        try
        {
            if (Native.GetForegroundWindow() != Hwnd)
                Console.WriteLine($"fixture_focus foreground_present={(Native.GetForegroundWindow() != 0 ? 1 : 0)} activation_ok={(_activationSucceeded ? 1 : 0)}");
            Program.Check(Native.GetForegroundWindow() == Hwnd, "fixture_not_foreground");
            var focused = AutomationElement.FocusedElement;
            Program.Check(focused is not null && focused.Current.ProcessId == Pid, "fixture_wrong_focus_process");
            var current = focused!;
            bool target = false;
            for (int i = 0; i < 64; i++)
            {
                var parent = TreeWalker.ControlViewWalker.GetParent(current);
                if (parent is null) break;
                if (Automation.Compare(parent, AutomationElement.RootElement))
                { target = current.Current.NativeWindowHandle == Hwnd.ToInt64(); break; }
                current = parent;
            }
            Program.Check(target, "fixture_root_identity_mismatch");
        }
        catch { Dispose(); throw; }
    }

    private void RunForms(string initial, bool password, bool readOnly)
    {
        using var window = new Forms.Form { Text = "Observer test fixture", Width = 520, Height = 240, ShowInTaskbar = true };
        var first = new Forms.TextBox { Multiline = !password, WordWrap = false, UseSystemPasswordChar = password,
            ReadOnly = readOnly, Text = initial, Width = 460, Height = 95, Left = 15, Top = 15, MaxLength = int.MaxValue };
        var second = new Forms.TextBox { Width = 460, Left = 15, Top = 130 };
        window.Controls.Add(first); window.Controls.Add(second);
        window.Shown += (_, _) =>
        {
            Hwnd = window.Handle; _edit = first.Handle;
            _post = action => window.BeginInvoke(action);
            _close = () => window.Close();
            _focusFirst = () => { window.Activate(); _activationSucceeded = Native.SetForegroundWindow(Hwnd); first.Focus(); first.Select(initial.Length, 0); };
            _focusSecond = () => { Native.SetForegroundWindow(Hwnd); second.Focus(); };
            _focusFirst(); _ready.TrySetResult();
        };
        Forms.Application.Run(window);
    }

    private void RunWpf(string initial, bool readOnly)
    {
        var first = new WpfTextBox { Text = initial, IsReadOnly = readOnly, AcceptsReturn = true, Height = 95 };
        var second = new WpfTextBox { Height = 28, Margin = new Thickness(0, 10, 0, 0) };
        var stack = new System.Windows.Controls.StackPanel { Margin = new Thickness(15) };
        stack.Children.Add(first); stack.Children.Add(second);
        var window = new Window { Title = "Observer WPF test fixture", Content = stack, Width = 520, Height = 240, ShowInTaskbar = true };
        window.Closed += (_, _) => Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Send);
        window.Loaded += (_, _) =>
        {
            Hwnd = new WindowInteropHelper(window).Handle; _edit = Hwnd;
            // WPF text boxes have no child HWND. Translate the same native edit
            // messages at this owned fixture's window into its text-box edits.
            HwndSource.FromHwnd(Hwnd).AddHook((nint hwnd, int message, nint wParam, nint lParam, ref bool handled) =>
            {
                if (message == SetSelection)
                {
                    first.Select((int)wParam, (int)lParam - (int)wParam); handled = true;
                }
                else if (message == ReplaceSelection)
                {
                    var start = first.SelectionStart;
                    var value = Marshal.PtrToStringUni(lParam) ?? "";
                    first.SelectedText = value; first.Select(start + value.Length, 0); handled = true;
                }
                return 0;
            });
            _post = action => window.Dispatcher.BeginInvoke(action);
            _close = () => window.Close();
            _focusFirst = () => { window.Activate(); _activationSucceeded = Native.SetForegroundWindow(Hwnd); first.Focus(); first.Select(initial.Length, 0); };
            _focusSecond = () => { Native.SetForegroundWindow(Hwnd); second.Focus(); };
            _focusFirst(); _ready.TrySetResult();
        };
        window.Show(); Dispatcher.Run();
    }

    public void Select(int start, int end) => Invoke(() => Native.SendMessage(Hwnd: _edit, SetSelection, start, end));
    public void Replace(int start, int end, string value) => Invoke(() =>
    {
        Native.SendMessage(_edit, SetSelection, start, end);
        var memory = Marshal.StringToHGlobalUni(value);
        try { Native.SendMessage(_edit, ReplaceSelection, 1, memory); }
        finally { Marshal.FreeHGlobal(memory); }
    });
    public void FocusSecond() => Invoke(_focusSecond);
    public void HangForFiveSeconds(ManualResetEventSlim entered) => _post(() => { entered.Set(); Thread.Sleep(5000); });
    private void Invoke(Action action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _post(() => { try { action(); completion.SetResult(); } catch { completion.SetException(new ScenarioFailure("fixture_action_failed")); } });
        completion.Task.WaitAsync(TimeSpan.FromSeconds(8)).GetAwaiter().GetResult();
    }
    public void Dispose()
    {
        if (_thread.IsAlive) { Invoke(_close); if (!_thread.Join(8000)) throw new ScenarioFailure("fixture_exit_failed"); }
    }
}

internal static class Native
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageW")]
    internal static extern nint SendMessage(nint Hwnd, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] internal static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] internal static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(nint hwnd, out int pid);
}
