using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.IO.MemoryMappedFiles;

internal static partial class KeyboardWorker
{
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr KeyboardProc(int code, IntPtr message, IntPtr data);
    [DllImport("user32")] private static extern IntPtr SetWindowsHookEx(int id, KeyboardProc proc, IntPtr module, uint thread);
    [DllImport("user32")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
    [DllImport("user32")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32")] private static extern short GetAsyncKeyState(int vk);
    [StructLayout(LayoutKind.Sequential)] private struct KeyData
    {
        public int Vk, Scan, Flags, Time;
        public UIntPtr Extra;
    }
    private static bool Down(int vk) { return GetAsyncKeyState(vk) < 0; }

    private static bool ModifiersOrMouse()
    {
        return Down(0x10) || Down(0x11) || Down(0x12) || Down(0x5B) || Down(0x5C)
            || Down(1) || Down(2) || Down(4) || Down(5) || Down(6) || Down(bypassVk);
    }

    private static IntPtr OnKey(int code, IntPtr message, IntPtr pointer)
    {
        if (code < 0 || !running)
            return CallNextHookEx(IntPtr.Zero, code, message, pointer);

        var key = (KeyData)Marshal.PtrToStructure(pointer, typeof(KeyData));
        var kind = message.ToInt64();
        bool down = kind == 0x100 || kind == 0x104;
        bool up = kind == 0x101 || kind == 0x105;
        if (!down && !up)
            return CallNextHookEx(IntPtr.Zero, code, message, pointer);

        if ((key.Flags & 0x12) != 0)
        {
            if (key.Extra.ToUInt64() == Marker)
                return CallNextHookEx(IntPtr.Zero, code, message, pointer);
            if (down) { romanInput = false; Invalidate(); }
            return CallNextHookEx(IntPtr.Zero, code, message, pointer);
        }

        int digit = key.Vk - 0x30;
        bool topDigit = digit >= 1 && digit <= 9 && key.Scan == digit + 1 && (key.Flags & 1) == 0;
        if (topDigit)
        {
            byte tracked = DigitPress[digit];
            if (up) DigitPress[digit] = 0;
            if (tracked == 2) return new IntPtr(1);
            if (tracked == 0 && down)
            {
                DigitPress[digit] = 1;
                // The original number has not reached the editor yet. Preserve the
                // order of a rapid second number from the same fresh prediction.
                var first = Volatile.Read(ref inFlight);
                if (first != null && Volatile.Read(ref dispatching) != 0 && kind == 0x100
                    && (first.Permit.Snapshot.DigitMask & (1 << digit)) != 0
                    && Within(first.Permit.Snapshot.Stamp,maxAgeMs) && StillValid(first)
                    && Interlocked.CompareExchange(ref first.FollowingScan,key.Scan,0) == 0)
                {
                    DigitPress[digit] = 2;
                    return new IntPtr(1);
                }
                Published seen = Volatile.Read(ref state);
                bool eligible = romanInput && kind == 0x100 && !ModifiersOrMouse();
                romanInput = false;
                if (eligible)
                {
                    int why = Volatile.Read(ref lastStage);
                    if (why == 7) why = 13;
                    if (seen != null && Within(seen.Snapshot.Stamp, maxAgeMs)
                        && (seen.Snapshot.DigitMask & (1 << digit)) == 0 && SameContext(seen.Snapshot))
                        why = 12;
                    if (why != 0 && why != 1 && why != 3 && why != 2)
                        Interlocked.Exchange(ref lastDecision, why);
                }
                if (eligible && seen != null
                    && seen.Epoch == Interlocked.Read(ref epoch)
                    && Within(seen.Snapshot.Stamp, maxAgeMs)
                    && (seen.Snapshot.DigitMask & (1 << digit)) != 0
                    && SameContext(seen.Snapshot)
                    && Interlocked.CompareExchange(ref dispatching, 1, 0) == 0)
                {
                    DigitPress[digit] = 2;
                    Volatile.Write(ref state, null);
                    var request = new Request(seen, digit, (ushort)key.Scan);
                    Volatile.Write(ref inFlight, request);
                    Volatile.Write(ref pending, request);
                    Wake.Set();
                    return new IntPtr(1);
                }
            }
        }

        if (down)
        {
            Interlocked.Exchange(ref inspectNative,romanInput && (key.Vk==9 || key.Vk==38 || key.Vk==40) ? 1 : 0);
            if (key.Vk != 0x08 && key.Vk != 0x10 && key.Vk != 0xA0 && key.Vk != 0xA1)
                romanInput = key.Vk >= 0x41 && key.Vk <= 0x5A && !ModifiersOrMouse();
            Invalidate();
        }
        return CallNextHookEx(IntPtr.Zero, code, message, pointer);
    }

}
