using System;
using System.IO;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

// Resolved on the worker, never on the keyboard callback.
internal static class AccessPolicy
{
    private static bool allApps;
    private static readonly HashSet<string> Allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Blocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private static readonly string Config = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.ini");
    private static uint ownLevel;
    [DllImport("kernel32", CharSet=CharSet.Unicode)] private static extern uint GetPrivateProfileString(
        string section, string key, string fallback, StringBuilder output, int count, string file);
    [DllImport("kernel32")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32")] private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32")] private static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32", CharSet=CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder value, ref int size);
    [DllImport("advapi32")] private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32")] private static extern bool GetTokenInformation(IntPtr token, int type, IntPtr buffer, int size, out int used);
    [DllImport("advapi32")] private static extern IntPtr GetSidSubAuthorityCount(IntPtr sid);
    [DllImport("advapi32")] private static extern IntPtr GetSidSubAuthority(IntPtr sid, uint index);

    private static string Setting(string name, string fallback)
    {
        var b = new StringBuilder(32768);
        if (GetPrivateProfileString("Selection",name,fallback,b,b.Capacity,Config) >= b.Capacity-1)
            throw new InvalidDataException();
        return b.ToString();
    }

    internal static bool Load()
    {
        if (!File.Exists(Config) || !Integrity(GetCurrentProcess(),out ownLevel)) return false;
        allApps = Setting("AllApps","0") == "1";
        foreach (var name in Setting("AllowList","").Split(',')) Allowed.Add(name.Trim());
        foreach (var name in Setting("BlockList","").Split(',')) Blocked.Add(name.Trim());
        Diagnostics.Enabled = Setting("Diagnostics","0") == "1";
        return true;
    }

    private static bool Integrity(IntPtr process,out uint level)
    {
        level = 0;
        IntPtr token;
        if (!OpenProcessToken(process,8,out token)) return false;
        try
        {
            int length;
            GetTokenInformation(token,25,IntPtr.Zero,0,out length);
            if (length<=0 || length>4096) return false;
            IntPtr buf = Marshal.AllocHGlobal(length);
            try
            {
                if (!GetTokenInformation(token,25,buf,length,out length)) return false;
                var sid = Marshal.ReadIntPtr(buf);
                int n = Marshal.ReadByte(GetSidSubAuthorityCount(sid));
                if (n==0) return false;
                level = (uint)Marshal.ReadInt32(GetSidSubAuthority(sid,(uint)(n-1)));
                return true;
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        finally { CloseHandle(token); }
    }

    internal static string Image(uint pid, bool checkLevel)
    {
        if (pid==0) return null;
        var h=OpenProcess(0x1000,false,pid);
        if(h==IntPtr.Zero) return null;
        try
        {
            uint level;
            if(checkLevel && (!Integrity(h,out level) || level>ownLevel || level>=0x3000)) return null;
            var b=new StringBuilder(1024);
            int size=b.Capacity;
            return QueryFullProcessImageName(h,0,b,ref size) ? b.ToString() : null;
        }
        finally { CloseHandle(h); }
    }

    // A restriction belongs to the enclosing app. Exclusions apply to either owner.
    internal static int Check(uint app, uint field)
    {
        string top=Path.GetFileName(Image(app,true));
        if (string.IsNullOrEmpty(top)) return 20;
        if (Blocked.Contains(top) || (!allApps && !Allowed.Contains(top))) return 1;
        if (field!=app)
        {
            string child=Path.GetFileName(Image(field,true));
            if (string.IsNullOrEmpty(child)) return 20;
            if (Blocked.Contains(child)) return 1;
        }
        return 0;
    }
}
