using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.IO.MemoryMappedFiles;

internal static partial class KeyboardWorker
{
    [DllImport("user32")] private static extern uint SendInput(uint count, Input[] data, int size);

    [StructLayout(LayoutKind.Sequential)] private struct Input
    {
        public uint Type;
        public InputUnion Data;
    }
    [StructLayout(LayoutKind.Explicit)] private struct InputUnion
    {
        [FieldOffset(0)] public KeyInput Key;
        [FieldOffset(0)] public MouseInput Mouse;
    }
    [StructLayout(LayoutKind.Sequential)] private struct KeyInput
    {
        public ushort Vk, Scan;
        public uint Flags, Time;
        public UIntPtr Extra;
    }
    [StructLayout(LayoutKind.Sequential)] private struct MouseInput
    {
        public int X, Y;
        public uint Data, Flags, Time;
        public UIntPtr Extra;
    }

    private static bool StillValid(Request action)
    {
        return Within(action.CapturedAt, 170) && ContextUnchanged(action);
    }

    private static bool ContextUnchanged(Request action)
    {
        return running && action.Permit.Epoch == Interlocked.Read(ref epoch)
            && !ModifiersOrMouse() && SameContext(action.Permit.Snapshot);
    }

    private static int Complete(Request action)
    {
        Snapshot before = action.Permit.Snapshot;
        if (!StillValid(action))
            return 21;
        var now = Detector.Read(before.Foreground, before.Focus);
        int bit = 1 << action.Digit;
        if (!StillValid(action)) return 21;
        if (now == null || now.Activated || now.Popup != before.Popup || (now.DigitMask & bit) == 0)
        {
            // A second field in a Chromium window can have the same HWND.
            if (Detector.OriginalEditorStillFocused(before) && StillValid(action))
                return SendDigits(action,19);
            return 21;
        }
        if (!before.SameEditor(now) || !StillValid(action))
            return 21;

        if (!SendPair(0x0F)) return 11;
        Publish(8);
        if (delayMs != 0) Thread.Sleep(delayMs);
        var clock = Stopwatch.StartNew();
        do
        {
            if (!StillValid(action)) return 21;
            var activated = Detector.Read(before.Foreground, before.Focus);
            if (activated != null && activated.Activated && activated.Popup == before.Popup
                && before.SameEditor(activated) && (activated.DigitMask & bit) != 0
                && clock.ElapsedMilliseconds < 95 && StillValid(action))
                return SendDigits(action,9);
            Thread.Sleep(6);
        } while (clock.ElapsedMilliseconds < 95);
        return 21;
    }

    private static int SendDigits(Request action,int result)
    {
        int next=Interlocked.Exchange(ref action.FollowingScan,-1);
        if(next<0 || !StillValid(action)) return 21;
        return SendPair(action.Scan,(ushort)next) ? result : 11;
    }

    private static bool SendPair(ushort scan,ushort following=0)
    {
        var data = new Input[following==0 ? 2 : 4];
        for(int i=0;i<data.Length;i++)
        {
            data[i].Type=1;
            data[i].Data.Key=new KeyInput { Scan=i<2?scan:following, Flags=(i%2==0)?8u:10u, Extra=new UIntPtr(Marker) };
        }
        int inputSize = Marshal.SizeOf(typeof(Input));
        uint sent = SendInput((uint)data.Length, data, inputSize);
        if ((sent & 1)!=0 && sent<data.Length)
            SendInput(1, new[] { data[sent] }, inputSize);
        return sent == data.Length;
    }
}
