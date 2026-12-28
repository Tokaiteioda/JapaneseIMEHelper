using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;

internal sealed class Snapshot
{
    internal IntPtr Foreground;
    internal IntPtr Focus;
    internal IntPtr Popup;
    internal uint Owner;
    internal int DigitMask;
    internal bool Activated;
    internal long Stamp;
    internal int[] EditorId;

    internal bool SameEditor(Snapshot other)
    {
        return other != null && Owner==other.Owner && Foreground == other.Foreground && Focus == other.Focus &&
            Detector.SameIdentity(EditorId, other.EditorId);
    }
}

internal static partial class Detector
{
    internal static int LastStatus { get; private set; }
    internal static int LastSource { get; private set; }
    private const int TextEditPattern = 10032;
    private const int GuiUnavailableFlags = 0x1e;
    private static readonly Guid AutomationClass = new Guid("FF48DBA4-60EF-4201-AA87-54103EEF594E");
    private static readonly Guid AutomationInterface = new Guid("30CBE57D-D9D0-452A-AB13-7AC5AC4825EE");
    private static readonly Guid TextEditInterface = new Guid("17E21576-996C-4870-99D9-BFF323380C06");
    internal static Snapshot Read(IntPtr expectedForeground, IntPtr expectedFocus)
    {
        LastSource=0;
        LastStatus = 3;
        IntPtr dpi = SetThreadDpiAwarenessContext(new IntPtr(-4));
        if (dpi == IntPtr.Zero)
            return null;

        try
        {
            return ReadPrediction(expectedForeground, expectedFocus);
        }
        catch (ElementNotAvailableException)
        {
            return null;
        }
        catch (COMException)
        {
            return null;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
        catch (ArgumentException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
        finally
        {
            SetThreadDpiAwarenessContext(dpi);
        }
    }

    private static Snapshot ReadPrediction(IntPtr foreground, IntPtr focus)
    {
        long began = Stopwatch.GetTimestamp();
        uint process,focusProcess;
        if(!FocusMatches(foreground,focus) || GetWindowThreadProcessId(foreground,out process)==0) return null;
        uint focusThread = GetWindowThreadProcessId(focus,out focusProcess);
        if (focusThread == 0) return null;
        LastStatus=AccessPolicy.Check(process,focusProcess);
        if(LastStatus!=0) return null;
        LastStatus=2;
        if(!JapaneseMode(focus,focusThread)) return null;

        LastStatus=3;
        Rect composition;
        int[] editorId;
        int source;
        if(!EditorAnchor(focus,focusProcess,out editorId,out composition,out source)) return null;
        LastSource=source;

        LastStatus = 5;
        IntPtr popup = HitImeWindow(composition);
        if (popup == IntPtr.Zero)
            return null;

        uint popupProcess;
        GetWindowThreadProcessId(popup, out popupProcess);
        if (!IsHost(popupProcess))
            return null;

        LastStatus = 17;
        var host = AutomationElement.FromHandle(popup);
        var menus = host.FindAll(TreeScope.Children,
            new OrCondition(new PropertyCondition(AutomationElement.AutomationIdProperty,PredictionId),
                new PropertyCondition(AutomationElement.AutomationIdProperty,"IME_Candidate_Window")));
        if (menus.Count != 1)
            return null;

        var menu = menus[0];
        var menuInfo = menu.Current;
        if (menuInfo.AutomationId!=PredictionId || menuInfo.ProcessId != (int)popupProcess || menuInfo.ControlType != ControlType.Menu ||
            menuInfo.IsOffscreen || !menuInfo.IsEnabled ||
            !NearComposition(menuInfo.BoundingRectangle, composition))
            return null;

        var lists = menu.FindAll(TreeScope.Children,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.List));
        if (lists.Count != 1 || lists[0].Current.IsOffscreen)
            return null;

        LastStatus = 18;
        int mask;
        bool activated;
        if (!ReadVisibleRows(lists[0], menuInfo.BoundingRectangle, out mask, out activated))
            return null;

        if (!FocusMatches(foreground, focus) || !JapaneseMode(focus, focusThread) ||
            !IsWindowVisible(popup) || menu.Current.IsOffscreen)
            return null;

        LastStatus = activated ? 6 : 7;
        return new Snapshot
        {
            Owner = focusProcess,
            EditorId = editorId,
            Foreground = foreground,
            Focus = focus,
            Popup = popup,
            DigitMask = mask,
            Activated = activated,
            Stamp = began
        };
    }

}
