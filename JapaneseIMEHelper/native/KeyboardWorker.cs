using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.IO.MemoryMappedFiles;

internal static partial class KeyboardWorker
{
    private const int Quit = 0x12;
    private const uint Marker = 0x4A494D45;
    private static readonly AutoResetEvent Wake = new AutoResetEvent(false);
    private static readonly byte[] DigitPress = new byte[10];
    private static readonly KeyboardProc KeyboardCallback = OnKey;
    private static readonly WinEventProc ForegroundCallback = OnForeground;
    private static volatile bool running = true;
    private static long epoch, lastActivity;
    private static Published state;
    private static Request pending;
    private static Request inFlight;
    private static int dispatching, bypassVk, delayMs, maxAgeMs;
    private static uint mainThread;
    private static MemoryMappedViewAccessor status;
    private static int lastDecision, lastStage;
    // One bit of context only. A numeric/date sequence cannot start assistance.
    private static volatile bool romanInput;
    private static int inspectNative;
    private static long lastPrediction;

    private sealed class Published
    {
        internal readonly Snapshot Snapshot;
        internal readonly long Epoch;
        internal Published(Snapshot snapshot, long generation) { Snapshot = snapshot; Epoch = generation; }
    }

    private sealed class Request
    {
        internal readonly Published Permit;
        internal readonly int Digit;
        internal readonly ushort Scan;
        internal readonly long CapturedAt;
        // Zero until a second, distinct press arrives. -1 closes the handoff.
        internal int FollowingScan;
        internal Request(Published permit, int digit, ushort scan)
        {
            Permit = permit;
            Digit = digit;
            Scan = scan;
            CapturedAt = Stopwatch.GetTimestamp();
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void WinEventProc(IntPtr hook, uint evt, IntPtr hwnd, int obj, int child, uint tid, uint time);
    [DllImport("user32")] private static extern IntPtr SetWinEventHook(uint first, uint last, IntPtr module, WinEventProc proc, uint pid, uint tid, uint flags);
    [DllImport("user32")] private static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("kernel32")] private static extern IntPtr GetModuleHandle(string name);
    [DllImport("kernel32")] private static extern uint GetCurrentThreadId();
    [DllImport("user32")] private static extern bool PostThreadMessage(uint thread, uint msg, UIntPtr w, IntPtr l);
    [DllImport("user32")] private static extern bool PeekMessage(out Message message, IntPtr window, uint first, uint last, uint remove);
    [DllImport("user32")] private static extern int GetMessage(out Message message, IntPtr window, uint first, uint last);
    [StructLayout(LayoutKind.Sequential)] private struct Message
    {
        public IntPtr Window;
        public uint Kind;
        public UIntPtr W;
        public IntPtr L;
        public uint Time;
        public int X, Y;
        public uint Private;
    }
    [MTAThread]
    public static int Main(string[] args)
    {
        int parentId;
        
        if (args.Length != 4 || !int.TryParse(args[0], out parentId)
            || !int.TryParse(args[1], out bypassVk) || bypassVk < 1 || bypassVk > 254
            || !int.TryParse(args[2], out delayMs) || delayMs < 0 || delayMs > 80
            || !int.TryParse(args[3], out maxAgeMs) || maxAgeMs < 20 || maxAgeMs > 500
            || parentId<=0)
            return 2;

        if (!AccessPolicy.Load()) return 5;
        // A quick decision is only valid briefly, including on a user-configured longer cache.
        maxAgeMs = Math.Min(maxAgeMs, 85);
        try
        {
            using (var parent = Process.GetProcessById(parentId))
            using (var stop = EventWaitHandle.OpenExisting(@"Local\JapaneseIMEHelper.Stop." + parentId))
            using (var mapping = MemoryMappedFile.CreateNew(@"Local\JapaneseIMEHelper.Status." + parentId, 16))
            using (var view = mapping.CreateViewAccessor())
            {
                status = view;
                mainThread = GetCurrentThreadId();
                Message message;
                PeekMessage(out message, IntPtr.Zero, 0, 0, 0);
                parent.Exited += delegate { Stop(); };
                parent.EnableRaisingEvents = true;
                ThreadPool.RegisterWaitForSingleObject(stop, delegate { Stop(); }, null, Timeout.Infinite, true);
                if (parent.HasExited || stop.WaitOne(0))
                    return 0;
                var contextHook = SetWinEventHook(3, 3, IntPtr.Zero, ForegroundCallback, 0, 0, 2);
                var focusHook = SetWinEventHook(0x8005,0x8005,IntPtr.Zero,ForegroundCallback,0,0,2);
                var keyHook = SetWindowsHookEx(13, KeyboardCallback, GetModuleHandle(null), 0);
                if (contextHook == IntPtr.Zero || focusHook==IntPtr.Zero || keyHook == IntPtr.Zero)
                {
                    if (focusHook!=IntPtr.Zero) UnhookWinEvent(focusHook);
                    if (contextHook != IntPtr.Zero) UnhookWinEvent(contextHook);
                    if (keyHook != IntPtr.Zero) UnhookWindowsHookEx(keyHook);
                    return 3;
                }
                var worker = new Thread(Work) { IsBackground = true, Name = "IME snapshot" };
                worker.SetApartmentState(ApartmentState.MTA);
                Interlocked.Exchange(ref lastActivity, Stopwatch.GetTimestamp());
                worker.Start();
                using (var watchdog = new Timer(Watchdog,null,1000,1000))
                try { while (GetMessage(out message, IntPtr.Zero, 0, 0) > 0) { } }
                finally
                {
                    running = false;
                    Wake.Set();
                    UnhookWindowsHookEx(keyHook);
                    UnhookWinEvent(contextHook);
                    UnhookWinEvent(focusHook);
                    worker.Join(120);
                    Diagnostics.Flush();
                }
                return 0;
            }
        }
        catch (ArgumentException) { return 4; }
        catch (WaitHandleCannotBeOpenedException) { return 4; }
    }

    private static void Stop()
    {
        running = false;
        Wake.Set();
        PostThreadMessage(mainThread, Quit, UIntPtr.Zero, IntPtr.Zero);
    }

    private static void OnForeground(IntPtr hook, uint evt, IntPtr hwnd, int obj, int child, uint tid, uint time)
    {
        // TextInputHost can announce candidate row focus. It is outside the foreground tree.
        if (evt==0x8005 && !Detector.IsForegroundEvent(hwnd)) return;
        romanInput = false;
        Interlocked.Exchange(ref inspectNative,0);
        Volatile.Write(ref lastStage, 0);
        Interlocked.Increment(ref epoch);
        Volatile.Write(ref state, null);
        Interlocked.Exchange(ref lastPrediction, 0);
        Interlocked.Exchange(ref lastActivity, Stopwatch.GetTimestamp());
        Wake.Set();
    }

    private static bool SameContext(Snapshot sample)
    {
        IntPtr foreground, focus;
        return Detector.ReadContext(out foreground, out focus) && sample.Foreground == foreground && sample.Focus == focus;
    }

    private static bool Within(long start, int ms)
    {
        return start != 0 && (Stopwatch.GetTimestamp() - start) * 1000.0 <= (double)ms * Stopwatch.Frequency;
    }

    private static void Invalidate()
    {
        Interlocked.Increment(ref epoch);
        Volatile.Write(ref state, null);
        Interlocked.Exchange(ref lastActivity, Stopwatch.GetTimestamp());
        Wake.Set();
    }

    // Only the worker publishes status. No key codes, editor IDs or user content are shared.
    private static void Publish(int current, int mask = 0)
    {
        Volatile.Write(ref lastStage, current);
        int source = (current==6 || current==7 || current==5 || current==17 || current==18) ? Detector.LastSource : 0;
        Diagnostics.Count(current,source);
        if (!running || status == null) return;
        try
        {
            status.Write(4, mask);
            status.Write(12,source);
            if ((current >= 9 && current <= 12) || current>=19) status.Write(8, current);
            status.Write(0, current);
        }
        catch (ObjectDisposedException) { }
    }

    private static long busySince;
    private static void Watchdog(object ignored)
    {
        long began=Interlocked.Read(ref busySince);
        if (running && began!=0 && !Within(began,5000) && began==Interlocked.Read(ref busySince))
            Stop(); // A blocked provider must not leave a live stale hook.
    }

    private static void Work()
    {
        while (running)
        {
            Interlocked.Exchange(ref busySince,Stopwatch.GetTimestamp());
            var action = Interlocked.Exchange(ref pending, null);
            int decision = Interlocked.Exchange(ref lastDecision, 0);
            if (decision != 0 && action == null && running && status != null)
            {
                try { status.Write(8, decision); Diagnostics.Count(decision,0); }
                catch (ObjectDisposedException) { return; }
            }
            if (action != null)
            {
                try { Publish(Complete(action)); }
                catch (Exception) { Publish(11); }
                finally
                {
                    Volatile.Write(ref inFlight, null);
                    Volatile.Write(ref state, null);
                    Interlocked.Exchange(ref dispatching, 0);
                    Interlocked.Exchange(ref lastPrediction, 0);
                    Interlocked.Exchange(ref lastActivity, Stopwatch.GetTimestamp());
                }
            }
            else
            {
                try { RefreshPrediction(); }
                catch (Exception)
                {
                    Volatile.Write(ref state, null);
                    Publish(11);
                }
            }
            Interlocked.Exchange(ref busySince,0);
            bool recent = Within(Interlocked.Read(ref lastActivity), 850);
            bool retry = Within(Interlocked.Read(ref lastPrediction), 750);
            int interval = Within(Interlocked.Read(ref lastActivity), 180) ? 18 : 45;
            int stage=Volatile.Read(ref lastStage);
            var ready = Volatile.Read(ref state);
            if (stage==7 && ready!=null)
            {
                // Age starts before UIA. Charging the full wait after both reads
                // would leave a stale gap on slower cross-process providers.
                int cost = (int)((Stopwatch.GetTimestamp()-ready.Snapshot.Stamp)*1000L/Stopwatch.Frequency);
                int period = Math.Min(interval, maxAgeMs*3/5);
                interval = Math.Max(12,period-cost);
            }
            bool watch = romanInput && stage!=1 && stage!=2 && stage!=20;
            Wake.WaitOne(watch && (recent || retry) ? interval : Timeout.Infinite);
        }
    }

    private static void RefreshPrediction()
    {
        IntPtr foreground, focus;
        long observed = Interlocked.Read(ref epoch);
        if (!Detector.ReadContext(out foreground, out focus))
        {
            Volatile.Write(ref state, null);
            Publish(2);
            return;
        }

        bool nativeOnly = Interlocked.Exchange(ref inspectNative,0)!=0 && !romanInput;
        if (!romanInput && !nativeOnly)
        {
            Volatile.Write(ref state,null);
            Publish(14);
            return;
        }
        if (nativeOnly)
        {
            // Allow a user-operated Tab or arrow to settle. Never arm from this read.
            if (Wake.WaitOne(45)) { Wake.Set(); return; }
            if (observed!=Interlocked.Read(ref epoch) || !running) return;
        }
        var sample = Detector.Read(foreground, focus);
        if (observed != Interlocked.Read(ref epoch) || Volatile.Read(ref dispatching) != 0)
            return;
        if (nativeOnly)
        {
            Volatile.Write(ref state,null);
            Publish(sample!=null && sample.Activated ? 6 : 14);
            return;
        }
        if (sample == null || sample.Activated)
        {
            Volatile.Write(ref state, null);
            Publish(Detector.LastStatus);
            return;
        }

        if (!Within(sample.Stamp,maxAgeMs))
        {
            Volatile.Write(ref state, null);
            Publish(22);
            return;
        }
        // Lose permission immediately on a miss, but retry briefly even after a long pause.
        Interlocked.Exchange(ref lastPrediction, sample.Stamp);
        Volatile.Write(ref state, new Published(sample, observed));
        Publish(7, sample.DigitMask);
    }

}
