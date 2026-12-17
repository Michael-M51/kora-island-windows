using System;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;

internal static class EditorFixture
{
    public sealed record Command(string? Text = null, bool Select = true, bool Close = false);
    public sealed record State(string Text, string Selection, long Handle);
    public static string PipeName(string profile) => "Kora-Translator-Editor-" + Path.GetFileName(profile);
    public static void Run(string profile)
    {
        using var form = new Form { Text = "Kora translator acceptance editor", Width = 550, Height = 230, Left = 120, Top = 380, TopMost = true };
        using var input = new RichTextBox { Multiline = true, Dock = DockStyle.Fill };
        form.Controls.Add(input);
        form.Shown += async (_, _) =>
        {
            try
            {
                using var pipe = new NamedPipeServerStream(PipeName(profile), PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync().WaitAsync(TimeSpan.FromSeconds(90));
                using var reader = new StreamReader(pipe);
                using var writer = new StreamWriter(pipe) { AutoFlush = true };
                while (await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(90)) is { } line)
                {
                    var command = JsonSerializer.Deserialize<Command>(line)!;
                    if (command.Close) { form.Close(); break; }
                    if (command.Text is { } text)
                    {
                        input.Text = text;
                        Focus(form.Handle); input.Focus();
                        if (command.Select) input.SelectAll(); else input.Select(0, 0);
                    }
                    await writer.WriteLineAsync(JsonSerializer.Serialize(new State(input.Text, input.SelectedText, form.Handle.ToInt64())));
                }
            }
            catch (Exception error) { Console.Error.WriteLine(error); form.Close(); }
        };
        Application.Run(form);
    }
    private static void Focus(IntPtr handle)
    {
        uint other = GetWindowThreadProcessId(GetForegroundWindow(), out _), current = GetCurrentThreadId();
        bool attached = other != current && AttachThreadInput(current, other, true);
        try { ShowWindow(handle, 9); SetForegroundWindow(handle); }
        finally { if (attached) AttachThreadInput(current, other, false); }
    }
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr handle, int command);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr handle);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr handle, out uint process);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint current, uint other, bool attach);
}
