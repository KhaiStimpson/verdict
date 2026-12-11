using System.Runtime.InteropServices;

namespace DumpDebugger.Host;

internal static class NativeMethods
{
    private const uint SpiGetHighContrast = 0x0042;
    private const uint HcfHighContrastOn = 0x1;

    [StructLayout(LayoutKind.Sequential)]
    private struct HighContrast
    {
        public uint Size;
        public uint Flags;
        public IntPtr DefaultScheme;
    }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint param, ref HighContrast value, uint winIni);

    /// <summary>
    /// Whether a Windows contrast theme is on. AccessibilitySettings isn't available to an
    /// unpackaged WinUI app, so this asks the system directly.
    /// </summary>
    public static bool IsHighContrastOn()
    {
        var hc = new HighContrast { Size = (uint)Marshal.SizeOf<HighContrast>() };
        return SystemParametersInfo(SpiGetHighContrast, hc.Size, ref hc, 0) && (hc.Flags & HcfHighContrastOn) != 0;
    }
}
