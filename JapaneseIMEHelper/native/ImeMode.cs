using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;

internal static partial class Detector
{
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
    private static extern IntPtr SendMessageTimeout(
        IntPtr window, uint message, UIntPtr command, IntPtr parameter,
        uint flags, uint milliseconds, out UIntPtr result);

    [DllImport("imm32.dll")]
    private static extern IntPtr ImmGetDefaultIMEWnd(IntPtr window);


    private static bool JapaneseLayout(uint thread)
    {
        return (GetKeyboardLayout(thread).ToInt64() & 0xffffffff)==0x04110411;
    }
    // Compatibility corroboration only. No assumption of a foreign HIMC or TSF context.
    private static bool JapaneseMode(IntPtr focus,uint thread)
    {
        if (!JapaneseLayout(thread)) return false;
        IntPtr window=ImmGetDefaultIMEWnd(focus);
        return window!=IntPtr.Zero && ImeValue(window,5,1) && ImeValue(window,1,9);
    }

    private static bool ImeValue(IntPtr window, uint command, ulong expected)
    {
        UIntPtr result;
        return SendMessageTimeout(window, 0x0283, new UIntPtr(command), IntPtr.Zero,
                   0x0001 | 0x0002 | 0x0020, 30, out result) != IntPtr.Zero &&
               result.ToUInt64() == expected;
    }

}
