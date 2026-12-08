using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace UltimateUpdater.Views.Behaviors;

/// <summary>Taskbar button helpers for the main window. The progress bar itself is a binding on the window's TaskbarItemInfo; this adds the one thing WPF has no property for, the flash.</summary>
public static class TaskbarProgress
{
    private const uint FlashTray = 0x2;
    private const uint FlashTimerNoForeground = 0xC;

    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo
    {
        public uint Size;
        public IntPtr Window;
        public uint Flags;
        public uint Count;
        public uint Timeout;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlashWindowEx(ref FlashInfo info);

    /// <summary>Flashes the taskbar button until the window comes to the front. Does nothing while the window is not yet shown (no handle).</summary>
    public static void Flash(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
            return;

        var info = new FlashInfo
        {
            Size = (uint)Marshal.SizeOf<FlashInfo>(),
            Window = handle,
            Flags = FlashTray | FlashTimerNoForeground,
            Count = uint.MaxValue,
            Timeout = 0,
        };
        FlashWindowEx(ref info);
    }
}
