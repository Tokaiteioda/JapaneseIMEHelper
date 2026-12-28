using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;

internal static partial class Detector
{
    private const string PredictionId = "IME_Prediction_Window";
    private const string NumberId = "TEMPLATE_PART_CandidateItemIndex";
    private static readonly string TextInputPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Windows), "SystemApps",
        "MicrosoftWindows.Client.CBS_cw5n1h2txyewy", "TextInputHost.exe");


    private static IntPtr HitImeWindow(Rect anchor)
    {
        double[] columns={anchor.Left+8,anchor.Right+16,anchor.Left-30,anchor.Left-85,anchor.Left+64};
        double[] rows={anchor.Bottom+26,anchor.Bottom+60,anchor.Top-24,anchor.Top-60,anchor.Bottom+110};
        uint rejected=0;
        // Probe no further than the cursor neighborhood. No desktop UIA traversal.
        foreach(double y in rows)
        foreach(double x in columns)
        {
            var hit=WindowFromPoint(new NativePoint((int)x,(int)y));
            uint pid;
            if(hit==IntPtr.Zero || !IsWindowVisible(hit) || GetWindowThreadProcessId(hit,out pid)==0) continue;
            if(pid==rejected) continue;
            if(IsHost(pid)) return hit;
            rejected=pid;
        }
        return IntPtr.Zero;
    }

    private static bool IsHost(uint pid)
    {
        return string.Equals(AccessPolicy.Image(pid,false),TextInputPath,StringComparison.OrdinalIgnoreCase);
    }

    private static bool NearComposition(Rect popup, Rect composition)
    {
        return !popup.IsEmpty && popup.Width > 1 && popup.Height > 1 &&
               popup.Left < composition.Right + 100 && popup.Right > composition.Left - 100 &&
               popup.Top < composition.Bottom + 110 && popup.Bottom > composition.Top - 100;
    }

    private static bool ReadVisibleRows(AutomationElement list, Rect menu, out int mask, out bool active)
    {
        mask = 0;
        active = false;
        var rows = list.FindAll(TreeScope.Children,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem));
        if (rows.Count < 1 || rows.Count > 9)
            return false;

        int focusCount = 0;
        foreach (AutomationElement row in rows)
        {
            var info = row.Current;
            if (info.IsOffscreen)
                continue;
            if (!info.IsEnabled || info.BoundingRectangle.IsEmpty || !menu.Contains(info.BoundingRectangle))
                return false;

            var index = TreeWalker.RawViewWalker.GetFirstChild(row);
            if (index == null)
                return false;

            var label = index.Current;
            if (label.AutomationId != NumberId || label.ControlType != ControlType.Text || label.IsOffscreen ||
                !info.BoundingRectangle.Contains(label.BoundingRectangle))
                return false;

            // Only the dedicated index label is read. No candidate text is queried or retained.
            string number = label.Name.Normalize(NormalizationForm.FormKC).Trim();
            if (number.Length != 1 || number[0] < '1' || number[0] > '9')
                return false;

            int bit = 1 << (number[0] - '0');
            if ((mask & bit) != 0)
                return false;

            mask |= bit;
            object hasFocus = row.GetCurrentPropertyValue(AutomationElement.HasKeyboardFocusProperty, true);
            if (!(hasFocus is bool))
                return false;
            if ((bool)hasFocus)
                focusCount++;
        }

        active = focusCount == 1;
        return mask != 0 && focusCount <= 1;
    }

}
