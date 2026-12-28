using System;
using System.Diagnostics;
using System.IO;

// Optional, fixed-size totals only. No editor, key, title, candidate or event history.
internal static class Diagnostics
{
    internal static bool Enabled;
    private static readonly long[] Counts = new long[23];
    private static readonly long[] Anchors = new long[4];
    private static readonly Stopwatch Since = Stopwatch.StartNew();
    private static readonly object Sync = new object();
    private static readonly string Output = Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"diagnostics.txt");
    internal static void Count(int state,int anchor)
    {
        if (!Enabled) return;
        lock(Sync)
        {
            if (state>=0 && state<Counts.Length) Counts[state]++;
            if (state==7 && anchor>0 && anchor<4) Anchors[anchor]++;
            if (Since.ElapsedMilliseconds>=5000 || state==9 || state==11 || state==19 || state==21)
                Flush();
        }
    }
    internal static void Flush()
    {
        if(!Enabled) return;
        lock(Sync)
        {
            try
            {
                var b=new System.Text.StringBuilder("JapaneseIMEHelper v2 | current session totals\r\n");
                for (int i=0;i<Counts.Length;i++) b.AppendLine("state."+i+"="+Counts[i]);
                for (int i=1;i<Anchors.Length;i++) b.AppendLine("anchor."+i+"="+Anchors[i]);
                File.WriteAllText(Output,b.ToString());
            }
            catch (Exception) { Enabled=false; }
            Since.Restart();
        }
    }
}
