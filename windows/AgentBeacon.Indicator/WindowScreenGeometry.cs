using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using WinForms = System.Windows.Forms;

namespace AgentBeacon.Indicator;

/// <summary>Screen work areas and no-activate placement in physical pixels.</summary>
internal static class WindowScreenGeometry
{
    public static Rect GetBounds(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (!GetWindowRect(hwnd, out var rect))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return new Rect(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
    }

    public static bool EscapePressed => (GetAsyncKeyState(0x1B) & 0x8000) != 0;
    public static bool ShiftPressed => (GetAsyncKeyState(0x10) & 0x8000) != 0;

    public static void MakeClickThrough(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        SetWindowLong(hwnd, -20, GetWindowLong(hwnd, -20) | 0x20 | 0x08000000);
    }

    public static Rect GetWorkArea(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        var screen = hwnd == IntPtr.Zero
            ? WinForms.Screen.PrimaryScreen
            : WinForms.Screen.FromHandle(hwnd);
        if (screen is null) throw new InvalidOperationException("No display available.");
        var work = screen.WorkingArea;
        return new Rect(work.Left, work.Top, work.Width, work.Height);
    }

    public static void Move(Window window, double left, double top)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        // PerMonitorV2 HWNDs accept screen pixels, including negative origins.
        if (!SetWindowPos(hwnd, IntPtr.Zero, (int)Math.Round(left), (int)Math.Round(top),
            0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hwnd, int index, int value);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter,
        int x, int y, int width, int height, uint flags);
}
