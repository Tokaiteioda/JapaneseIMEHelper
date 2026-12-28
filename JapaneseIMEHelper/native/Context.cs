using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;

internal static partial class Detector
{
    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
        public NativePoint(int x, int y) { X = x; Y = y; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public uint Size;
        public uint Flags;
        public IntPtr Active;
        public IntPtr Focus;
        public IntPtr Capture;
        public IntPtr MenuOwner;
        public IntPtr MoveSize;
        public IntPtr Caret;
        public int CaretLeft;
        public int CaretTop;
        public int CaretRight;
        public int CaretBottom;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(NativePoint point);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    [DllImport("user32.dll")]
    private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo gui);
    [DllImport("user32.dll")]
    private static extern IntPtr GetKeyboardLayout(uint thread);
    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")]
    private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);

    [DllImport("user32")] private static extern IntPtr GetAncestor(IntPtr window, uint flags);
    [DllImport("user32")] private static extern bool ClientToScreen(IntPtr hwnd, ref NativePoint point);

    internal static bool IsForegroundEvent(IntPtr hwnd)
    {
        return hwnd==IntPtr.Zero || GetAncestor(hwnd,2)==GetForegroundWindow();
    }

    internal static bool ReadContext(out IntPtr foreground, out IntPtr focus)
    {
        foreground=GetForegroundWindow();
        focus=IntPtr.Zero;
        uint pid;
        uint tid=GetWindowThreadProcessId(foreground,out pid);
        if (tid==0) return false;
        var gui=new GuiThreadInfo { Size=(uint)Marshal.SizeOf(typeof(GuiThreadInfo)) };
        if (!GetGUIThreadInfo(tid,ref gui) || (gui.Flags & GuiUnavailableFlags)!=0 ||
            gui.Focus==IntPtr.Zero || GetAncestor(gui.Focus,2)!=foreground) return false;
        focus=gui.Focus;
        uint ft=GetWindowThreadProcessId(focus,out pid);
        return ft!=0 && JapaneseLayout(ft) && foreground==GetForegroundWindow();
    }

    private static bool FocusMatches(IntPtr foreground,IntPtr focus)
    {
        IntPtr top,field;
        return ReadContext(out top,out field) && top==foreground && field==focus;
    }

    private static bool SystemCaret(IntPtr focus,out Rect rect)
    {
        rect=Rect.Empty;
        uint pid;
        uint tid=GetWindowThreadProcessId(focus,out pid);
        var gui=new GuiThreadInfo { Size=(uint)Marshal.SizeOf(typeof(GuiThreadInfo)) };
        if (tid==0 || !GetGUIThreadInfo(tid,ref gui) || gui.Focus!=focus || gui.Caret!=focus) return false;
        var start=new NativePoint(gui.CaretLeft,gui.CaretTop);
        var end=new NativePoint(gui.CaretRight,gui.CaretBottom);
        if (!ClientToScreen(focus,ref start) || !ClientToScreen(focus,ref end) ||
            end.Y<=start.Y || end.Y-start.Y>300) return false;
        rect=new Rect(start.X,start.Y,Math.Max(1,end.X-start.X),end.Y-start.Y);
        return true;
    }
}
