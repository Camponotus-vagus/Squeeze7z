using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Squeeze7z;

/// <summary>The few Win32 calls the app needs, and opening things in other programs.</summary>
internal static class Native
{
    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint window);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool FlashWindowEx(ref FlashInfo info);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHParseDisplayName(string name, nint context, out nint item, uint attributes, nint result);

    [DllImport("shell32.dll")]
    private static extern int SHOpenFolderAndSelectItems(nint folder, uint count, nint items, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo
    {
        public uint Size;
        public nint Window;
        public uint Flags;
        public uint Count;
        public uint Timeout;
    }

    /// <summary>Keeps the PC (not the display) awake. To be called on the UI thread, which owns the state.</summary>
    public static void KeepAwake(bool on) => SetThreadExecutionState(on ? 0x80000001 : 0x80000000);

    public static double Scale(nint window) => Math.Max(96, GetDpiForWindow(window)) / 96.0;

    /// <summary>Flashes the taskbar button until the window is used, unless it is in front already.</summary>
    public static void RequestAttention(nint window)
    {
        if (GetForegroundWindow() == window) return;
        var info = new FlashInfo { Size = (uint)Marshal.SizeOf<FlashInfo>(), Window = window, Flags = 2 | 12, Count = 3 };
        FlashWindowEx(ref info);
    }

    public static void ShowInExplorer(string path)
    {
        if (!Path.Exists(path)) path = Path.GetDirectoryName(path) ?? path;
        if (SHParseDisplayName(path, 0, out var item, 0, 0) != 0) return;
        SHOpenFolderAndSelectItems(item, 0, 0, 0);
        Marshal.FreeCoTaskMem(item);
    }

    /// <summary>Opens a web page or a file with its default program.</summary>
    public static void Open(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose(); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException) { }
    }
}
