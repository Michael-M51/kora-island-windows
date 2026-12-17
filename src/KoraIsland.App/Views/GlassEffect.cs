using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Media3D;
using KoraIsland.App.Services;

namespace KoraIsland.App.Views;

/// <summary>
/// The Liquid Glass pixel shader (LiquidGlass.hlsl). It is compiled on first use with the D3D compiler that ships with
/// Windows, so the repo keeps readable HLSL and the build needs no SDK tools. <see cref="Shader"/> is null if that fails.
/// </summary>
internal sealed class GlassEffect : ShaderEffect
{
    public static readonly DependencyProperty InputProperty = RegisterPixelShaderSamplerProperty(nameof(Input), typeof(GlassEffect), 0);
    /// <summary>Layer width and height (DIPs), the margin around the island, and its corner radius.</summary>
    public static readonly DependencyProperty GeometryProperty = Constant(nameof(Geometry), typeof(Point4D), new Point4D(), 0);
    /// <summary>Refraction (DIPs), bevel width (DIPs), dispersion (0–1), tint amount (0–1).</summary>
    public static readonly DependencyProperty OpticsProperty = Constant(nameof(Optics), typeof(Point4D), new Point4D(30, 24, 0.14, 0.4), 1);
    public static readonly DependencyProperty TintProperty = Constant(nameof(Tint), typeof(Color), Color.FromRgb(0x3A, 0x42, 0x52), 2);
    /// <summary>Specular strength, saturation and presence: how much of the glass shows, so it can fade in and out.</summary>
    public static readonly DependencyProperty FinishProperty = Constant(nameof(Finish), typeof(Point4D), new Point4D(0.7, 1.3, 1, 0), 3);

    /// <summary>1 / layer width and 1 / layer height, so the shader multiplies instead of divides.</summary>
    public static readonly DependencyProperty InverseProperty = Constant(nameof(Inverse), typeof(Point4D), new Point4D(), 4);

    private static readonly Lazy<PixelShader?> Compiled = new(Compile);
    public static PixelShader? Shader => Compiled.Value;

    public GlassEffect()
    {
        PixelShader = Shader ?? throw new InvalidOperationException("The Liquid Glass shader is unavailable.");
        UpdateShaderValue(InputProperty); UpdateShaderValue(GeometryProperty); UpdateShaderValue(OpticsProperty);
        UpdateShaderValue(TintProperty); UpdateShaderValue(FinishProperty); UpdateShaderValue(InverseProperty);
    }
    public Brush Input { get => (Brush)GetValue(InputProperty); set => SetValue(InputProperty, value); }
    public Point4D Geometry { get => (Point4D)GetValue(GeometryProperty); set => SetValue(GeometryProperty, value); }
    public Point4D Optics { get => (Point4D)GetValue(OpticsProperty); set => SetValue(OpticsProperty, value); }
    public Color Tint { get => (Color)GetValue(TintProperty); set => SetValue(TintProperty, value); }
    public Point4D Finish { get => (Point4D)GetValue(FinishProperty); set => SetValue(FinishProperty, value); }
    public Point4D Inverse { get => (Point4D)GetValue(InverseProperty); set => SetValue(InverseProperty, value); }

    private static DependencyProperty Constant(string name, Type type, object value, int register) =>
        DependencyProperty.Register(name, type, typeof(GlassEffect), new UIPropertyMetadata(value, PixelShaderConstantCallback(register)));

    private static PixelShader? Compile()
    {
        try
        {
            using var stream = typeof(GlassEffect).Assembly.GetManifestResourceStream("KoraIsland.App.Views.LiquidGlass.hlsl")
                ?? throw new FileNotFoundException("LiquidGlass.hlsl is not embedded.");
            var source = new StreamReader(stream).ReadToEnd();
            var bytes = Encoding.ASCII.GetBytes(source);
            int hr = D3DCompile(bytes, bytes.Length, "LiquidGlass.hlsl", IntPtr.Zero, IntPtr.Zero, "main", "ps_2_0",
                OptimizationLevel3, 0, out var code, out var errors);
            if (hr < 0 || code is null)
            {
                AppLog.Write("Glass.Compile", new InvalidOperationException(errors is null ? $"HRESULT {hr:X8}" : Text(errors)));
                return null;
            }
            var bytecode = new byte[(int)code.GetBufferSize()];
            Marshal.Copy(code.GetBufferPointer(), bytecode, 0, bytecode.Length);
            var shader = new PixelShader();
            shader.SetStreamSource(new MemoryStream(bytecode));
            shader.Freeze();
            return shader;
        }
        catch (Exception error) { AppLog.Write("Glass.Compile", error); return null; }
    }
    private static string Text(ID3DBlob blob) => Marshal.PtrToStringAnsi(blob.GetBufferPointer(), (int)blob.GetBufferSize()).TrimEnd('\0');

    private const uint OptimizationLevel3 = 1 << 15;
    [DllImport("d3dcompiler_47.dll", CharSet = CharSet.Ansi)]
    private static extern int D3DCompile(byte[] source, nint length, string name, IntPtr defines, IntPtr include,
        string entry, string target, uint flags, uint effectFlags, out ID3DBlob? code, out ID3DBlob? errors);
    [ComImport, Guid("8BA5FB08-5195-40E2-AC58-0D989C3A0102"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ID3DBlob
    {
        [PreserveSig] IntPtr GetBufferPointer();
        [PreserveSig] nint GetBufferSize();
    }
}
