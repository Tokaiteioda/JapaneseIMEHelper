using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;

internal static partial class Detector
{
    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoCreateInstance(
        ref Guid classId, IntPtr outer, uint context, ref Guid interfaceId, out IntPtr instance);
    [DllImport("oleaut32.dll")]
    private static extern uint SafeArrayGetDim(IntPtr array);
    [DllImport("oleaut32.dll")]
    private static extern int SafeArrayGetLBound(IntPtr array, uint dimension, out int low);
    [DllImport("oleaut32.dll")]
    private static extern int SafeArrayGetUBound(IntPtr array, uint dimension, out int high);
    [DllImport("oleaut32.dll")]
    private static extern int SafeArrayAccessData(IntPtr array, out IntPtr data);
    [DllImport("oleaut32.dll")]
    private static extern int SafeArrayUnaccessData(IntPtr array);
    [DllImport("oleaut32.dll")]
    private static extern int SafeArrayDestroy(IntPtr array);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int FocusedElement(IntPtr automation, out IntPtr element);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int ReadId(IntPtr element, out IntPtr runtimeId);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int PropertyEx(IntPtr element, int property, int ignoreDefault,
        [MarshalAs(UnmanagedType.Struct)] out object value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int PatternAs(IntPtr element, int id, ref Guid patternId, out IntPtr pattern);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int Composition(IntPtr pattern, out IntPtr range);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int Endpoints(IntPtr range, int a, IntPtr reference, int b, out int difference);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int BoundingRectangles(IntPtr range, out IntPtr rectangles);

    internal static bool OriginalEditorStillFocused(Snapshot before)
    {
        uint process;
        uint thread = GetWindowThreadProcessId(before.Focus, out process);
        if (thread==0 || process!=before.Owner || !FocusMatches(before.Foreground, before.Focus)) return false;
        IntPtr automation = IntPtr.Zero, element = IntPtr.Zero;
        try
        {
            Guid clsid = AutomationClass, iid = AutomationInterface;
            if (CoCreateInstance(ref clsid, IntPtr.Zero, 1, ref iid, out automation) != 0)
                return false;
            var focused = (FocusedElement)Method(automation, 8, typeof(FocusedElement));
            if (focused(automation, out element) != 0 || element == IntPtr.Zero)
                return false;
            int[] current;
            return IsEditor(element, process, out current) && SameIdentity(before.EditorId, current);
        }
        finally { Release(element); Release(automation); }
    }


    // Always validate the focused accessibility node before trying either fallback.
    private static bool EditorAnchor(IntPtr focus,uint process,out int[] editorId,out Rect rectangle,out int source)
    {
        editorId=null;
        source=0;
        rectangle=Rect.Empty;
        IntPtr automation=IntPtr.Zero, element=IntPtr.Zero;
        try
        {
            Guid clsid=AutomationClass, iid=AutomationInterface;
            if (CoCreateInstance(ref clsid,IntPtr.Zero,1,ref iid,out automation)!=0 || automation==IntPtr.Zero) return false;
            var focused=(FocusedElement)Method(automation,8,typeof(FocusedElement));
            if(focused(automation,out element)!=0 || element==IntPtr.Zero || !IsEditor(element,process,out editorId)) return false;
            if(CompositionBounds(element,out rectangle)) { source=1; return true; }
            // Only while the last ordinary key was a Roman letter. The detector
            // still requires a live, near, system-hosted numbered prediction menu.
            if(SystemCaret(focus,out rectangle)) { source=2; return true; }
            if(SelectionAnchor(process,editorId,out rectangle)) { source=3; return true; }
            return false;
        }
        finally { Release(element); Release(automation); }
    }

    private static bool SelectionAnchor(uint process,int[] id,out Rect rect)
    {
        rect=Rect.Empty;
        var e=AutomationElement.FocusedElement;
        object p;
        if(e==null || e.Current.ProcessId!=(int)process || !SameIdentity(id,e.GetRuntimeId()) ||
           !e.Current.HasKeyboardFocus || e.Current.IsPassword || !e.TryGetCurrentPattern(TextPattern.Pattern,out p)) return false;
        var ranges=((TextPattern)p).GetSelection();
        if(ranges==null || ranges.Length!=1) return false;
        var range=ranges[0];
        if (range.CompareEndpoints(System.Windows.Automation.Text.TextPatternRangeEndpoint.Start,range,
                System.Windows.Automation.Text.TextPatternRangeEndpoint.End)!=0) return false;
        var rr=range.GetBoundingRectangles();
        if(rr.Length==0)
        {
            range.ExpandToEnclosingUnit(System.Windows.Automation.Text.TextUnit.Character);
            rr=range.GetBoundingRectangles();
        }
        if(rr.Length!=1 || rr[0].IsEmpty || rr[0].Height<2 || rr[0].Height>300 || rr[0].Width>180) return false;
        rect=rr[0];
        return true;
    }

    private static bool CompositionBounds(IntPtr element,out Rect rectangle)
    {
        rectangle=Rect.Empty;
        IntPtr pattern=IntPtr.Zero,range=IntPtr.Zero;
        try
        {
            Guid patternIid=TextEditInterface;
            LastStatus = 15;
            var patternAs = (PatternAs)Method(element, 14, typeof(PatternAs));
            if (patternAs(element, TextEditPattern, ref patternIid, out pattern) != 0 || pattern == IntPtr.Zero)
                return false;

            LastStatus = 4;
            var composition = (Composition)Method(pattern, 9, typeof(Composition));
            if (composition(pattern, out range) != 0 || range == IntPtr.Zero)
                return false;

            var endpoints = (Endpoints)Method(range, 5, typeof(Endpoints));
            int difference;
            if (endpoints(range, 0, range, 1, out difference) != 0 || difference >= 0)
                return false;
            LastStatus = 16;
            return CaptureRectangle(range, out rectangle);
        }
        finally
        {
            Release(range);
            Release(pattern);
        }
    }

    private static bool IsEditor(IntPtr element, uint process, out int[] id)
    {
        id = null;
        var get = (PropertyEx)Method(element, 11, typeof(PropertyEx));
        object pid, type, password, enabled, focused, offscreen;
        // IsOffscreen may use its UIA default; no document text is requested.
        if (get(element, 30002, 1, out pid) != 0 || !object.Equals(pid, (int)process) ||
            get(element, 30003, 1, out type) != 0 || !(object.Equals(type, 50004) || object.Equals(type, 50030)) ||
            get(element, 30019, 1, out password) != 0 || !object.Equals(password, false) ||
            get(element, 30010, 1, out enabled) != 0 || !object.Equals(enabled, true) ||
            get(element, 30008, 1, out focused) != 0 || !object.Equals(focused, true) ||
            get(element, 30022, 0, out offscreen) != 0 || !object.Equals(offscreen, false))
            return false;

        var runtimeId = (ReadId)Method(element, 4, typeof(ReadId));
        IntPtr array;
        int result = runtimeId(element, out array);
        if (array == IntPtr.Zero)
            return false;
        try
        {
            int low, high;
            IntPtr data;
            if (result != 0 || SafeArrayGetDim(array) != 1 ||
                SafeArrayGetLBound(array, 1, out low) != 0 || SafeArrayGetUBound(array, 1, out high) != 0 ||
                high < low || high - low >= 64 || SafeArrayAccessData(array, out data) != 0)
                return false;
            try
            {
                id = new int[high - low + 1];
                Marshal.Copy(data, id, 0, id.Length);
            }
            finally { SafeArrayUnaccessData(array); }
            return true;
        }
        finally { SafeArrayDestroy(array); }
    }

    internal static bool SameIdentity(int[] first, int[] second)
    {
        if (first == null || second == null || first.Length != second.Length)
            return false;
        for (int i = 0; i < first.Length; i++)
            if (first[i] != second[i]) return false;
        return true;
    }

    private static bool CaptureRectangle(IntPtr range, out Rect rectangle)
    {
        rectangle = Rect.Empty;
        var bounds = (BoundingRectangles)Method(range, 10, typeof(BoundingRectangles));
        IntPtr array;
        int result = bounds(range, out array);
        if (array == IntPtr.Zero)
            return false;

        try
        {
            int low;
            int high;
            IntPtr data;
            if (result != 0 || SafeArrayGetDim(array) != 1 ||
                SafeArrayGetLBound(array, 1, out low) != 0 ||
                SafeArrayGetUBound(array, 1, out high) != 0 || high - low + 1 != 4 ||
                SafeArrayAccessData(array, out data) != 0)
                return false;

            var values = new double[4];
            try
            {
                Marshal.Copy(data, values, 0, values.Length);
            }
            finally
            {
                SafeArrayUnaccessData(array);
            }

            foreach (double value in values)
                if (double.IsNaN(value) || double.IsInfinity(value) || Math.Abs(value) > 100000)
                    return false;

            if (values[2] <= 0 || values[3] <= 0)
                return false;

            rectangle = new Rect(values[0], values[1], values[2], values[3]);
            return true;
        }
        finally
        {
            SafeArrayDestroy(array);
        }
    }

    private static Delegate Method(IntPtr instance, int slot, Type type)
    {
        IntPtr methods = Marshal.ReadIntPtr(instance);
        IntPtr address = Marshal.ReadIntPtr(methods, slot * IntPtr.Size);
        return Marshal.GetDelegateForFunctionPointer(address, type);
    }

    private static void Release(IntPtr reference)
    {
        if (reference != IntPtr.Zero)
            Marshal.Release(reference);
    }
}
