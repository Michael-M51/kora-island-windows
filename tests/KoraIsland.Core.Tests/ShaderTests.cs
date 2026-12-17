using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

/// <summary>
/// The Liquid Glass shader is compiled on the user's PC the first time it is needed. If it stops fitting ps_2_0 (64
/// arithmetic instructions) the island quietly falls back to a plain translucent surface, so catch that here.
/// </summary>
static class ShaderTests
{
    public static void Register(Action<string, Action> test)
    {
        test("the liquid glass shader compiles for ps_2_0", () =>
        {
            if (!OperatingSystem.IsWindows()) return;
            string? folder = AppContext.BaseDirectory;
            string path = "";
            while (folder is not null && !File.Exists(path = Path.Combine(folder, "src", "KoraIsland.App", "Views", "LiquidGlass.hlsl"))) folder = Path.GetDirectoryName(folder);
            if (folder is null) throw new Exception("LiquidGlass.hlsl was not found above " + AppContext.BaseDirectory);
            var source = Encoding.ASCII.GetBytes(File.ReadAllText(path));
            int hr = D3DCompile(source, source.Length, "LiquidGlass.hlsl", IntPtr.Zero, IntPtr.Zero, "main", "ps_2_0", 1u << 15, 0, out var code, out var errors);
            if (hr < 0 || code == IntPtr.Zero)
            {
                string message = errors == IntPtr.Zero ? $"HRESULT {hr:X8}" : Marshal.PtrToStringAnsi(Blob(errors)) ?? "";
                throw new Exception(message);
            }
            Marshal.Release(code);
            if (errors != IntPtr.Zero) Marshal.Release(errors);
        });
    }

    // ID3DBlob::GetBufferPointer is the fourth entry of the COM vtable (after IUnknown's three).
    private delegate IntPtr GetBufferPointer(IntPtr self);
    private static IntPtr Blob(IntPtr blob)
    {
        IntPtr table = Marshal.ReadIntPtr(blob);
        var get = Marshal.GetDelegateForFunctionPointer<GetBufferPointer>(Marshal.ReadIntPtr(table, 3 * IntPtr.Size));
        return get(blob);
    }

    [DllImport("d3dcompiler_47.dll", CharSet = CharSet.Ansi)]
    private static extern int D3DCompile(byte[] source, nint length, string name, IntPtr defines, IntPtr include,
        string entry, string target, uint flags, uint effectFlags, out IntPtr code, out IntPtr errors);
}
