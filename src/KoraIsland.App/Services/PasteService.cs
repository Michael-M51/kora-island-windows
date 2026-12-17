using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using KoraIsland.App.Platform;

namespace KoraIsland.App.Services;

internal static class PasteService
{
    internal enum Result { Pasted, FocusMoved, TargetGone, Elevated, KeysHeld, SendFailed }
    private const uint ProcessQueryLimitedInformation = 0x1000, TokenQuery = 0x0008;
    private const int TokenElevation = 20;
    private const uint KeyUp = 0x0002;

    /// <summary>Waits for the original target and released modifiers, then sends one Ctrl+V.</summary>
    public static Task<Result> PasteAsync(IntPtr target) => SendCtrlAsync(target, 0x56, keyWaits: 25);

    /// <summary>Sends one Ctrl+C to the app with the selection, once the shortcut's own keys are let go.</summary>
    public static Task<Result> CopyAsync(IntPtr target) => SendCtrlAsync(target, 0x43, keyWaits: 75);

    private static async Task<Result> SendCtrlAsync(IntPtr target, ushort letter, int keyWaits)
    {
        if (target == IntPtr.Zero || !Native.IsWindow(target)) return Result.TargetGone;
        if (!Environment.IsPrivilegedProcess && IsElevated(target)) return Result.Elevated;
        for (int i = 0; i < 15 && Native.GetForegroundWindow() != target; i++) await Task.Delay(20);
        if (!Native.IsWindow(target)) return Result.TargetGone;
        if (Native.GetForegroundWindow() != target) return Result.FocusMoved;
        for (int i = 0; i < keyWaits && ModifierDown(); i++) await Task.Delay(20);
        if (ModifierDown()) return Result.KeysHeld;
        if (!Native.IsWindow(target)) return Result.TargetGone;
        if (Native.GetForegroundWindow() != target) return Result.FocusMoved;
        var inputs = new[] { Key(0x11, false), Key(letter, false), Key(letter, true), Key(0x11, true) };
        return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>()) == inputs.Length ? Result.Pasted : Result.SendFailed;
    }

    private static bool ModifierDown() => new[] { 0x10, 0x11, 0x12, 0x5B, 0x5C }.Any(vk => (GetAsyncKeyState(vk) & 0x8000) != 0);
    private static Input Key(ushort vk, bool up) => new() { Type = 1, Keyboard = new KeyboardInput { VirtualKey = vk, Flags = up ? KeyUp : 0 } };

    /// <summary>On any token-query failure, assume elevated and let the user paste manually.</summary>
    private static bool IsElevated(IntPtr hwnd)
    {
        uint pid;
        if (Native.GetWindowThreadProcessId(hwnd, out pid) == 0 || pid == 0) return true;
        var process = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (process == IntPtr.Zero) return true;
        try
        {
            if (!OpenProcessToken(process, TokenQuery, out var token)) return true;
            try
            {
                if (!GetTokenInformation(token, TokenElevation, out var elevation, sizeof(uint), out var needed) || needed < sizeof(uint)) return true;
                return elevation != 0;
            }
            finally { CloseHandle(token); }
        }
        finally { CloseHandle(process); }
    }

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct Input
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public KeyboardInput Keyboard;
    }
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct KeyboardInput
    {
        [FieldOffset(0)] public ushort VirtualKey;
        [FieldOffset(2)] public ushort ScanCode;
        [FieldOffset(4)] public uint Flags;
        [FieldOffset(8)] public uint Time;
        [FieldOffset(16)] public UIntPtr ExtraInfo;
    }

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int virtualKey);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, Input[] inputs, int size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint processId);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("advapi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetTokenInformation(IntPtr token, int informationClass, out uint information, uint informationLength, out uint returnLength);
}
