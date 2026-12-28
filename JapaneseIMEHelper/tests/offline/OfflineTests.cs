using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

internal static class Diagnostics
{
    internal static void Count(int state, int source) { }
    internal static void Flush() { }
}

internal static class AccessPolicy
{
    internal static bool Load() { throw new InvalidOperationException("No worker entry point in offline tests"); }
}

internal static partial class Detector
{
    internal static int LastStatus;
    internal static int LastSource = 1;
    internal static Snapshot Current;
    internal static bool OriginalStillFocused = true;
    internal static IntPtr Top, Field;
    internal static int Layout;
    internal static uint GuiFlags;
    internal static bool ForeignTree, QueryFailed, ImeMissing;
    internal static uint Open, Conversion;
    internal static Action OnRead;

    private static IntPtr GetForegroundWindow() { return Top; }
    private static uint GetWindowThreadProcessId(IntPtr window, out uint pid)
    {
        pid = window == Field ? 20u : 10u;
        return window == IntPtr.Zero ? 0u : pid + 1;
    }
    private static IntPtr GetKeyboardLayout(uint thread)
    {
        // Only the child thread uses Japanese. Its enclosing UI uses English.
        return new IntPtr(thread == 21 ? Layout : 0x04090409);
    }
    private static IntPtr GetAncestor(IntPtr window, uint flags)
    {
        return window == Field && !ForeignTree ? Top : window;
    }
    private static bool GetGUIThreadInfo(uint tid, ref GuiThreadInfo info)
    {
        info.Focus = Field;
        info.Flags = GuiFlags;
        return tid == 11;
    }
    private static IntPtr ImmGetDefaultIMEWnd(IntPtr window)
    {
        return ImeMissing || window != Field ? IntPtr.Zero : new IntPtr(400);
    }
    private static IntPtr SendMessageTimeout(IntPtr window, uint message, UIntPtr command, IntPtr parameter,
        uint flags, uint milliseconds, out UIntPtr result)
    {
        if (window != new IntPtr(400) || message != 0x0283 || milliseconds == 0 || milliseconds > 50)
            throw new InvalidOperationException("Unexpected mode query");
        result = new UIntPtr(command.ToUInt32() == 5 ? Open : Conversion);
        return QueryFailed ? IntPtr.Zero : new IntPtr(1);
    }

    internal static bool CheckMode() { return JapaneseMode(Field,21); }

    internal static Snapshot Read(IntPtr expectedForeground, IntPtr expectedFocus)
    {
        if (OnRead != null) OnRead();
        if (!CheckMode()) { LastStatus = 2; return null; }
        if (Current != null && (Current.Foreground != expectedForeground || Current.Focus != expectedFocus))
            return null;
        return Current;
    }

    internal static bool OriginalEditorStillFocused(Snapshot snapshot)
    {
        return OriginalStillFocused;
    }
}

internal static class OfflineTests
{
    public static int Main()
    {
        return KeyboardWorker.RunOfflineChecks();
    }
}

internal static partial class KeyboardWorker
{
    private static IntPtr outer { get { return Detector.Top; } set { Detector.Top = value; } }
    private static IntPtr editor { get { return Detector.Field; } set { Detector.Field = value; } }
    private static int layout { set { Detector.Layout = value; } }
    private static int held;
    private static readonly List<ushort> output = new List<ushort>();
    private static Action onTab;
    private static int passed, failed;
    private static int callbackCount;
    private static bool failedSend;
    private static int partialScan, pendingUp, repairCount;
    private static int burstAccepted;
    private static bool repairFails;
    private static bool quitSent;
    private static bool PostThreadMessage(uint thread, uint msg, UIntPtr w, IntPtr l)
    {
        Check(msg == Quit, "unknown thread message");
        quitSent = true;
        return true;
    }
    private static short GetAsyncKeyState(int vk) { return held == vk ? short.MinValue : (short)0; }
    private static IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data)
    {
        callbackCount++;
        return IntPtr.Zero;
    }

    // No user32 imports. Both halves of each requested pair are checked in memory.
    private static uint SendInput(uint count, Input[] data, int size)
    {
        if (count == 1)
        {
            var release = data[0].Data.Key;
            Check(pendingUp != 0 && data.Length == 1 && data[0].Type == 1 &&
                release.Scan == pendingUp && release.Flags == 10 && release.Extra.ToUInt64() == Marker,
                "partial send may only retry its own key-up");
            repairCount++;
            pendingUp = 0;
            return repairFails ? 0u : 1u;
        }
        Check((count == 2 || count == 4) && data.Length == count && size == Marshal.SizeOf(typeof(Input)), "invalid input count or stride");
        uint accepted = failedSend ? 0u : count == 4 ? (uint)burstAccepted : (partialScan == data[0].Data.Key.Scan ? 1u : count);
        for (int i = 0; i < data.Length; i+=2)
        {
            var down = data[i].Data.Key;
            var up = data[i+1].Data.Key;
            Check(data[i].Type == 1 && data[i+1].Type == 1 && down.Scan == up.Scan &&
                down.Flags == 8 && up.Flags == 10 && down.Vk == 0 && up.Vk == 0 &&
                down.Extra.ToUInt64() == Marker && up.Extra.ToUInt64() == Marker, "invalid keyboard pair");
            if (i >= accepted) continue;
            output.Add(down.Scan);
            if (accepted == i+1) pendingUp = down.Scan;
            if (down.Scan == 0x0f && onTab != null) onTab();
        }
        return accepted;
    }

    private static bool Key(int vk, int scan, bool down = true, int flags = 0, uint cookie = 0, bool sys = false)
    {
        var key = new KeyData { Vk = vk, Scan = scan, Flags = flags | (down ? 0 : 0x80), Extra = new UIntPtr(cookie) };
        IntPtr buffer = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(KeyData)));
        try
        {
            Marshal.StructureToPtr(key, buffer, false);
            int callbacks = callbackCount;
            bool consumed = OnKey(0, new IntPtr((down ? 0x100 : 0x101) + (sys ? 4 : 0)), buffer) == new IntPtr(1);
            Check(callbackCount - callbacks == (consumed ? 0 : 1), "unexpected onward dispatch count");
            return consumed;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    private static bool Digit(int number, bool down = true)
    {
        return Key(0x30 + number, number == 0 ? 0x0b : number + 1, down);
    }

    private static Snapshot Menu(bool active = false, int mask = 62, int id = 11, int popup = 300)
    {
        return new Snapshot
        {
            Foreground = outer, Focus = editor, Popup = new IntPtr(popup), DigitMask = mask,
            Activated = active, Stamp = Stopwatch.GetTimestamp(), EditorId = new[] { 1, id }, Owner = 20
        };
    }

    private static void PublishMenu(Snapshot snapshot)
    {
        Detector.Current = snapshot;
        Detector.LastStatus = snapshot == null ? 4 : (snapshot.Activated ? 6 : 7);
        RefreshPrediction();
    }

    private static void Reset()
    {
        epoch = 0;
        state = null;
        pending = null;
        inFlight = null;
        dispatching = 0;
        lastDecision = lastStage = 0;
        romanInput = false;
        quitSent = false;
        busySince = 0;
        partialScan = pendingUp = repairCount = 0;
        burstAccepted = 4;
        repairFails = false;
        lastActivity = lastPrediction = 0;
        bypassVk = 0x71;
        held = 0;
        delayMs = 0;
        maxAgeMs = 85;
        output.Clear();
        failedSend = false;
        Array.Clear(DigitPress, 0, DigitPress.Length);
        running = true;
        layout = 0x04110411;
        outer = new IntPtr(100);
        editor = new IntPtr(200);
        Detector.OriginalStillFocused = true;
        Detector.ForeignTree = Detector.QueryFailed = Detector.ImeMissing = false;
        Detector.GuiFlags = 0;
        Detector.Open = 1;
        Detector.Conversion = 9;
        Detector.OnRead = null;
        Detector.Current = null;
        onTab = delegate { Detector.Current = Menu(true); };
        // VK and physical scan codes for the six fixture letters t-o-u-k-y-o.
        int[] keys = { 0x54, 0x4f, 0x55, 0x4b, 0x59, 0x4f };
        int[] scans = { 0x14, 0x18, 0x16, 0x25, 0x15, 0x18 };
        for (int i = 0; i < keys.Length; i++)
        {
            Check(!Key(keys[i], scans[i]), "fixture letter down consumed");
            Check(!Key(keys[i], scans[i], false), "fixture letter up consumed");
        }
        PublishMenu(Menu());
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void ExpectOutput(params ushort[] expected)
    {
        Check(output.Count == expected.Length, "output pair count " + output.Count + " expected " + expected.Length);
        for (int i = 0; i < expected.Length; i++)
            Check(output[i] == expected[i], "pair " + i + " scan " + output[i] + " expected " + expected[i]);
    }

    private static void PassThrough(int digit = 1)
    {
        Check(!Digit(digit) && !Digit(digit, false), "ordinary key pair consumed");
        Check(pending == null, "unexpected transaction");
        ExpectOutput();
    }

    private static Request Accept(int number)
    {
        Check(Digit(number), "digit was not accepted");
        Request request = Interlocked.Exchange(ref pending, null);
        Check(request != null && request.Digit == number && dispatching == 1, "missing or wrong request");
        return request;
    }

    private static void Run(string name, Action test)
    {
        try
        {
            Reset();
            test();
            passed++;
            Console.WriteLine("PASS " + name);
        }
        catch (Exception e)
        {
            failed++;
            Console.WriteLine("FAIL " + name + " - " + e.Message);
        }
    }

    internal static int RunOfflineChecks()
    {
        foreach (int digit in new[] { 1, 4 })
        {
            Run("toukyo, row " + digit, delegate
            {
                var request = Accept(digit);
                Check(Digit(digit, false), "key release leaked");
                Check(Complete(request) == 9, "transaction not completed");
                ExpectOutput(15, (ushort)(digit + 1));
            });
        }
        Run("sparse visible list 1 and 4, missing 2", delegate { PublishMenu(Menu(false, 18)); PassThrough(2); });
        Run("five visible rows, 9 passes", delegate { PassThrough(9); });
        Run("no active composition or no usable prediction", delegate { PublishMenu(null); PassThrough(); });
        Run("manual Tab, already active menu", delegate { PublishMenu(Menu(true)); PassThrough(4); });
        Run("cache age over maximum", delegate
        {
            var old = Menu();
            old.Stamp -= Stopwatch.Frequency;
            PublishMenu(old);
            PassThrough();
        });
        Run("stale generation", delegate { Interlocked.Increment(ref epoch); PassThrough(); });
        Run("foreground event invalidates immediately", delegate { OnForeground(IntPtr.Zero, 3, outer, 0, 0, 0, 0); PassThrough(); });
        Run("different foreground before number", delegate { outer = new IntPtr(808); PassThrough(); });
        Run("different focus before number", delegate { editor = new IntPtr(998); PassThrough(); });
        Run("keyboard layout switched", delegate { layout = 0x04090409; PassThrough(); });
        Run("zero", delegate { PassThrough(0); });
        Run("numpad 1", delegate { Check(!Key(0x61, 0x4f) && pending == null, "numpad intercepted"); ExpectOutput(); });
        Run("wrong scan code", delegate { Check(!Key(0x31, 0x4f) && pending == null, "wrong scan accepted"); ExpectOutput(); });
        foreach (int vk in new[] { 0x10, 0x11, 0x12, 0x5b, 0x5c, 0x71, 1, 2, 4, 5, 6 })
            Run("held modifier, bypass or mouse " + vk, delegate { held = vk; PassThrough(); });
        Run("foreign injected digit", delegate { Check(!Key(0x31, 2, true, 0x10) && pending == null, "external input consumed"); ExpectOutput(); });
        Run("own marked injection does not recurse", delegate
        {
            long previous = epoch;
            Check(!Key(0x31, 2, true, 0x10, Marker) && pending == null && epoch == previous, "recursion or invalidation");
            ExpectOutput();
        });
        Run("held digit triggers once", delegate
        {
            var request = Accept(4);
            Check(Complete(request) == 9, "first press failed");
            Check(Digit(4) && Digit(4) && Digit(4, false), "repeat or up leaked");
            Check(pending == null && DigitPress[4] == 0, "repeat created another request or kept latch");
            ExpectOutput(15, 5);
        });
        Run("pass through hold cannot turn into selection", delegate
        {
            PublishMenu(null);
            Check(!Digit(4), "first down intercepted");
            PublishMenu(Menu());
            Check(!Digit(4) && !Digit(4, false) && pending == null, "repeat converted into selection");
            ExpectOutput();
        });
        Run("editor changed with same HWND before Tab", delegate
        {
            var request = Accept(1);
            Detector.Current = Menu(false, 62, 12);
            Check(Complete(request) == 21, "editor change not cancelled");
            ExpectOutput();
        });
        Run("same focus but candidate closed before Tab, replay once", delegate
        {
            var request = Accept(4);
            Detector.Current = null;
            Check(Complete(request) == 19, "original key was not restored");
            ExpectOutput(5);
        });
        Run("different text field when candidate closed before Tab", delegate
        {
            var request = Accept(4);
            Detector.Current = null;
            Detector.OriginalStillFocused = false;
            Complete(request);
            ExpectOutput();
        });
        Run("foreground changed during accepted request", delegate
        {
            var request = Accept(4);
            outer = new IntPtr(999);
            Complete(request);
            ExpectOutput();
        });
        Run("new physical input supersedes old request", delegate
        {
            var request = Accept(4);
            Key(0x41, 0x1e);
            Complete(request);
            ExpectOutput();
        });
        Run("failed Tab does not send selection", delegate
        {
            var request = Accept(4);
            failedSend = true;
            Check(Complete(request) == 11, "expected failure status");
            ExpectOutput();
        });
        Run("same HWND but new editor after Tab", delegate { TabThenCancel(delegate { Detector.Current = Menu(true, 62, 13); }); });
        Run("different native focus after Tab", delegate { TabThenCancel(delegate { editor = new IntPtr(888); }); });
        Run("popup lost after Tab", delegate { TabThenCancel(delegate { Detector.Current = null; }); });
        Run("Tab activation unconfirmed", delegate { TabThenCancel(delegate { Detector.Current = Menu(false); }); });
        Run("row 4 disappeared after Tab", delegate { TabThenCancel(delegate { Detector.Current = Menu(true, 6); }); });
        Run("different popup after Tab", delegate { TabThenCancel(delegate { Detector.Current = Menu(true, 62, 11, 301); }); });
        Run("pause or exit during Tab", delegate { TabThenCancel(delegate { running = false; }); });
        MoreChecks();
        Console.WriteLine("Passed " + passed + ", failed " + failed);
        return failed == 0 ? 0 : 1;
    }

    private static void MoreChecks()
    {
        Run("Chinese focus layout", delegate { layout = 0x08040804; PassThrough(); });
        Run("unknown layout", delegate { layout = 0; PassThrough(); });
        Run("prefers focused thread over enclosing thread", delegate
        {
            Check(Detector.CheckMode() && state != null, "wrong thread queried");
        });
        Run("Japanese Latin mode", delegate { Detector.Open = 0; PublishMenu(Menu()); PassThrough(); });
        Run("non-Hiragana conversion", delegate { Detector.Conversion = 11; PublishMenu(Menu()); PassThrough(); });
        Run("IME query timeout", delegate { Detector.QueryFailed = true; PublishMenu(Menu()); PassThrough(); });
        Run("no IME window", delegate { Detector.ImeMissing = true; PublishMenu(Menu()); PassThrough(); });
        Run("focus is outside app tree", delegate { Detector.ForeignTree = true; PassThrough(); });
        Run("native menu open", delegate { Detector.GuiFlags = 4; PassThrough(); });
        Run("no focused control", delegate { editor = IntPtr.Zero; PassThrough(); });
        Run("same HWND focus event discards cache", delegate
        {
            OnForeground(IntPtr.Zero,0x8005,editor,0,0,0,0);
            PassThrough();
        });
        Run("candidate row focus event outside app does not erase cache", delegate
        {
            OnForeground(IntPtr.Zero,0x8005,new IntPtr(300),0,0,0,0);
            Check(Complete(Accept(1)) == 9, "unexpected cancellation");
            ExpectOutput(15,2);
        });
        Run("foreground changes during read", delegate
        {
            Detector.OnRead = delegate { OnForeground(IntPtr.Zero,3,outer,0,0,0,0); };
            PublishMenu(Menu()); PassThrough();
        });
        Run("stale at publication", delegate
        {
            var m = Menu(); m.Stamp -= Stopwatch.Frequency; PublishMenu(m);
            Check(state == null && lastStage == 22, "old capture was published");
        });
        Run("stale at interception", delegate { state.Snapshot.Stamp -= Stopwatch.Frequency; PassThrough(); });
        Run("stale after interception", delegate
        {
            var request = Accept(1); Thread.Sleep(195);
            Check(Complete(request) == 21, "expired request executed"); ExpectOutput();
        });
        Run("no Roman letter after native confirmation", delegate
        {
            Check(!Key(13,28), "Enter intercepted"); PublishMenu(Menu()); PassThrough();
        });
        foreach (int vk in new[] { 9, 27, 32, 33, 34, 38, 40 })
            Run("native navigation invalidates permit " + vk, delegate
            {
                Check(!Key(vk,0) && !Key(vk,0,false), "navigation key intercepted");
                PublishMenu(Menu()); PassThrough();
            });
        Run("system key pair", delegate
        {
            Check(!Key(49,2,true,0,0,true) && !Key(49,2,false,0,0,true) && pending==null, "syskey intercepted");
            ExpectOutput();
        });
        Run("extended key", delegate { Check(!Key(49,2,true,1) && pending==null, "extended key accepted"); });
        Run("lower-integrity injection", delegate { Check(!Key(49,2,true,2) && pending==null, "injected key accepted"); });
        Run("external injected letter cannot arm selection", delegate
        {
            Key(0x54,0x14,true,0x10); PublishMenu(Menu()); PassThrough();
        });
        foreach (int vk in new[] { 0x73,0x7a,0x7b })
            Run("alternate bypass " + vk, delegate { bypassVk = held = vk; PassThrough(); });
        Run("pure digits", delegate
        {
            romanInput = false; PublishMenu(Menu());
            foreach (int d in new[] {1,2,3,4,5,6,7,8,9,0}) PassThrough(d);
        });
        Run("queued request does not run after exit", delegate
        {
            var request = Accept(1); running = false;
            Check(Complete(request) == 21, "queued request ran after exit"); ExpectOutput();
        });
        Run("selection send fails after Tab", delegate
        {
            var request = Accept(4);
            onTab = delegate { Detector.Current = Menu(true); failedSend = true; };
            Check(Complete(request) == 11, "selection send failure not reported"); ExpectOutput(15);
        });
        foreach (int scan in new[] { 15, 5 })
        foreach (bool fail in new[] { false, true })
            Run("partial scan " + scan + ", release repair failed=" + fail, delegate
            {
                partialScan = scan; repairFails = fail;
                Check(Complete(Accept(4)) == 11, "partial send failure not reported");
                Check(repairCount == 1 && pendingUp == 0, "incorrect release repair count");
                if (scan == 15) ExpectOutput(15); else ExpectOutput(15,5);
            });
        Run("owner changes after Tab", delegate { TabThenCancel(delegate
        {
            Detector.Current = Menu(true); Detector.Current.Owner = 21;
        }); });
        Run("modifier held after Tab", delegate { TabThenCancel(delegate { held = 17; }); });
        Run("layout changes after Tab", delegate { TabThenCancel(delegate { layout = 0x04090409; }); });
        Run("worker timeout while idle does not exit", delegate
        {
            Watchdog(null); Check(running && !quitSent, "idle worker stopped");
        });
        Run("watchdog stops stalled provider and disables interception", delegate
        {
            busySince = Stopwatch.GetTimestamp() - 6 * Stopwatch.Frequency;
            Watchdog(null);
            Check(!running && quitSent, "stalled provider was not stopped"); PassThrough();
        });
        Run("injected digit up does not clear a physical latch", delegate
        {
            var request = Accept(1);
            Check(!Key(49,2,false,0x10,Marker), "own release consumed");
            Check(Digit(1) && Digit(1,false), "hardware repeat or release leaked");
            Check(Complete(request) == 9, "own key-up cancelled transaction");
            ExpectOutput(15,2);
        });
        Run("invalid number does not permit second selection", delegate
        {
            PassThrough(9); PublishMenu(Menu()); PassThrough(1);
        });
        Run("editor no longer safe for replay", delegate
        {
            var request = Accept(1);
            Detector.OriginalStillFocused = false; Detector.Current = null;
            Check(Complete(request) == 21, "unsafe replay");
            ExpectOutput();
        });
        Run("ordinary physical key after cancellation cannot use old prediction", delegate
        {
            var request = Accept(4);
            Check(!Key(27,1), "Esc intercepted");
            Check(Complete(request) == 21, "Esc did not stop transaction");
            Check(Digit(4,false), "first release leaked");
            PassThrough(4);
        });
        Run("real worker exception recovery with synthetic input", WorkerRecovery);
        Run("rapid 1 then 2 before worker dispatch", RapidDigits);
        Run("second digit arrives in pre-Tab validation", delegate { DuringRead(false); });
        Run("second digit arrives in post-Tab validation", delegate { DuringRead(true); });
        Run("two rapid distinct presses of same digit", delegate
        {
            var request = Accept(1);
            Check(Digit(1,false) && Digit(1) && Digit(1,false), "second pair leaked");
            Check(Complete(request) == 9, "failed rapid repeat");
            ExpectOutput(15,2,2);
        });
        Run("second digit held while Tab is delivered", delegate
        {
            var request = Accept(1);
            Check(Digit(1,false), "first release leaked");
            onTab = delegate
            {
                Check(Digit(2) && Digit(2) && Digit(2,false), "repeat leaked");
                Detector.Current = Menu(true);
            };
            Check(Complete(request) == 9, "rapid key during Tab failed");
            ExpectOutput(15,2,3);
        });
        Run("rapid pair replay on prediction loss before Tab", delegate
        {
            var request = AcceptRapid();
            Detector.Current = null;
            Check(Complete(request) == 19, "expected one original pair of digits");
            ExpectOutput(2,3);
        });
        Run("both rapid digits cancelled on foreground loss", delegate
        {
            var request = AcceptRapid(); outer = new IntPtr(888);
            Check(Complete(request) == 21, "expected safe cancellation");
            ExpectOutput();
        });
        foreach (int accepted in new[] { 0, 1, 2, 3 })
            Run("partial rapid burst accepted events=" + accepted, delegate
            {
                burstAccepted = accepted;
                Check(Complete(AcceptRapid()) == 11, "partial burst not reported");
                Check(repairCount == (accepted & 1) && pendingUp == 0, "unexpected release repair");
                if (accepted == 0) ExpectOutput(15);
                else if (accepted <= 2) ExpectOutput(15,2);
                else ExpectOutput(15,2,3);
            });
        Run("second digit after focus change passes through", delegate
        {
            var request = Accept(1);
            editor = new IntPtr(777);
            PassThrough(2);
            Check(Complete(request) == 21, "old target received queued digits");
            ExpectOutput();
        });
        Run("second digit with Ctrl passes through", delegate
        {
            var request = Accept(1);
            held = 17;
            PassThrough(2);
            Check(Complete(request) == 21, "queued digit became a shortcut");
            ExpectOutput();
        });
        Run("second digit outside prediction passes through", delegate
        {
            Accept(1);
            PassThrough(9);
        });
        Run("second digit under expired prediction passes through", delegate
        {
            var request = Accept(1);
            request.Permit.Snapshot.Stamp -= Stopwatch.Frequency;
            PassThrough(2);
        });
        Run("second digit on closed handoff passes through", delegate
        {
            var request = Accept(1);
            Check(Complete(request) == 9, "first selection failed");
            Check(!Digit(2) && !Digit(2,false) && pending==null, "handoff reopened after send");
            ExpectOutput(15,2);
        });
        Run("both rapid digits withheld on Tab target change", delegate
        {
            var request = AcceptRapid();
            onTab = delegate { Detector.Current = Menu(true,62,12); };
            Check(Complete(request) == 21, "digits reached changed editor");
            ExpectOutput(15);
        });
        Run("second digit during bypass passes through", delegate
        {
            Accept(1); held = bypassVk; PassThrough(2);
        });
    }

    private static void DuringRead(bool afterTab)
    {
        var request = Accept(1);
        Check(Digit(1,false), "first release leaked");
        int arrivals = 0;
        Detector.OnRead = delegate
        {
            if ((output.Count > 0) != afterTab) return;
            Detector.OnRead = null;
            arrivals++;
            Check(Digit(2) && Digit(2,false), "second pair leaked");
        };
        Check(Complete(request) == 9 && arrivals == 1, "unexpected read order");
        ExpectOutput(15,2,3);
    }

    private static void WorkerRecovery()
    {
        var worker = new Thread(Work) { IsBackground = true };
        // Reset() signalled Wake when generating test letters. Drain it so the first
        // iteration is controlled and failure cannot be hidden by a second refresh.
        Wake.Reset();
        Detector.OnRead = delegate { throw new InvalidOperationException("test failure"); };
        try
        {
            Check(Digit(4) && Digit(4,false), "fixture selection was not consumed");
            Wake.Reset();
            worker.Start();
            Check(SpinWait.SpinUntil(delegate { return Volatile.Read(ref dispatching) == 0; },2000), "exception left worker busy");
            Check(Volatile.Read(ref lastStage) == 11 && state == null, "failure status missing or stale permit retained");
            Detector.OnRead = null;
            Detector.Current = Menu();
            Check(!Key(0x54,0x14), "letter intercepted after recovery");
            Check(SpinWait.SpinUntil(delegate { return Volatile.Read(ref lastStage) == 7; },2000), "no new permit after recovery");
            Check(Digit(1) && Digit(1,false), "new request was not consumed");
            Check(SpinWait.SpinUntil(delegate { return Volatile.Read(ref dispatching) == 0; },2000), "worker stuck on second transaction");
            Check(Volatile.Read(ref lastStage) == 9, "second request did not complete");
            ExpectOutput(15,2);
        }
        finally
        {
            running=false; Wake.Set();
            if (worker.IsAlive) Check(worker.Join(1000), "worker did not exit");
        }
    }

    private static Request AcceptRapid()
    {
        var request = Accept(1);
        Check(Digit(1,false), "first release leaked");
        bool secondAccepted = Digit(2);
        bool secondRelease = Digit(2,false);
        Check(secondAccepted == secondRelease, "second key half consumed");
        Check(secondAccepted, "rapid second digit arrived before first");
        return request;
    }

    private static void RapidDigits()
    {
        Check(Complete(AcceptRapid()) == 9, "rapid pair was not sent");
        ExpectOutput(15,2,3);
    }

    private static void TabThenCancel(Action afterTab)
    {
        var request = Accept(4);
        onTab = afterTab;
        Check(Complete(request) == 21, "expected cancellation status");
        ExpectOutput(15);
    }
}
