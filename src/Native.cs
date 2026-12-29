using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace ClearDrive
{
    static class Native
    {
        public const uint FILE_LIST_DIRECTORY = 1, FILE_READ_ATTRIBUTES = 0x80, DELETE = 0x10000, SYNCHRONIZE = 0x100000;
        public const uint SHARE_ALL = 7, OPEN_EXISTING = 3;
        public const uint BACKUP_SEMANTICS = 0x02000000, OPEN_REPARSE = 0x00200000, OPEN_NO_RECALL = 0x00100000;
        public const uint ATTR_READONLY = 1, ATTR_DIR = 0x10, ATTR_REPARSE = 0x400, ATTR_RECALL_OPEN = 0x40000;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GetFileInformationByHandleEx(SafeFileHandle h, int cls, IntPtr buf, uint size);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool SetFileInformationByHandle(SafeFileHandle h, int cls, ref uint info, uint size);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool SetFileInformationByHandle(SafeFileHandle h, int cls, ref BASIC info, uint size);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern uint GetFinalPathNameByHandleW(SafeFileHandle h, StringBuilder sb, uint len, uint flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern uint GetLongPathNameW(string s, StringBuilder sb, uint len);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern uint GetFileAttributesW(string name);

        [StructLayout(LayoutKind.Sequential)]
        public struct BASIC { public long Creation, Access, Write, Change; public uint Attributes; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd; public uint wFunc; public string pFrom; public string pTo; public ushort fFlags;
            public bool fAnyOperationsAborted; public IntPtr hNameMappings; public string lpszProgressTitle;
        }
        [DllImport("kernel32.dll", SetLastError = true)] public static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] i, int ilen, byte[] o, int olen, out int got, IntPtr ov);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern bool MoveFileExW(string a, string b, uint flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern bool RemoveDirectoryW(string p);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern bool SetFileAttributesW(string p, uint a);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern bool FlushFileBuffers(SafeFileHandle h);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern SafeFileHandle OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern bool QueryFullProcessImageNameW(SafeFileHandle h, uint flags, StringBuilder s, ref int len);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern bool GetFileSecurityW(string p, uint what, byte[] sd, int len, out int need);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern bool SetFileSecurityW(string p, uint what, byte[] sd);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateJobObjectW(IntPtr sa, string name);
        [DllImport("kernel32.dll")] static extern bool SetInformationJobObject(IntPtr job, int cls, byte[] info, int len);
        [DllImport("kernel32.dll")] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
        static IntPtr job;
        /// Ends this child whenever ClearDrive ends, even if it's killed. A copy left running would fight with the recovery that follows.
        public static void Tie(IntPtr process) { if (job == IntPtr.Zero) { job = CreateJobObjectW(IntPtr.Zero, null); var i = new byte[144]; BitConverter.GetBytes(0x2000).CopyTo(i, 16); SetInformationJobObject(job, 9, i, i.Length); } AssignProcessToJobObject(job, process); }
        [DllImport("msvcrt.dll", CallingConvention = CallingConvention.Cdecl)] public static extern int memcmp(byte[] a, byte[] b, IntPtr n);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        public static extern int SHFileOperationW(ref SHFILEOPSTRUCT op);

        [StructLayout(LayoutKind.Sequential)]
        public struct SHQUERYRBINFO { public int cbSize; public long i64Size; public long i64NumItems; }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        public static extern int SHQueryRecycleBinW(string root, ref SHQUERYRBINFO info);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        public static extern int SHEmptyRecycleBinW(IntPtr hwnd, string root, uint flags);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        public static extern int SHDefExtractIconW(string file, int index, uint flags, out IntPtr large, IntPtr small, uint size);
        [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr h);
        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        public static extern int SHLoadIndirectString(string src, StringBuilder o, int len, IntPtr r);
        [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);

        [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr p, uint acc, out IntPtr tok);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool LookupPrivilegeValueW(string sys, string name, out long luid);
        [StructLayout(LayoutKind.Sequential, Pack = 4)] struct TP { public uint Count; public long Luid; public uint Attr; }
        [DllImport("advapi32.dll", SetLastError = true)] static extern bool AdjustTokenPrivileges(IntPtr tok, bool all, ref TP tp, int len, IntPtr prev, IntPtr ret);
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

        public static bool SetPrivilege(string name, bool on)
        {
            if (!OpenProcessToken(GetCurrentProcess(), 0x28, out var tok)) return false;
            try
            {
                if (!LookupPrivilegeValueW(null, name, out var luid)) return false;
                var tp = new TP { Count = 1, Luid = luid, Attr = on ? 2u : 0u };
                return AdjustTokenPrivileges(tok, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero) && Marshal.GetLastWin32Error() == 0;
            }
            finally { CloseHandle(tok); }
        }
    }

    struct Entry
    {
        public string Name; public long Length, Alloc, Created, Written, Id; public uint Attr, Tag;
        public bool IsDir => (Attr & Native.ATTR_DIR) != 0;
        public bool IsReparse => (Attr & Native.ATTR_REPARSE) != 0;
        /// Junctions, symlinks and mount points: names that stand in for something stored elsewhere.
        public bool IsLink => IsReparse && (Tag & 0x20000000) != 0;
        /// Newest of created/modified, so freshly extracted old files still count as new.
        public long Newest => Math.Max(Created, Written);
    }

    static class Fs
    {
        [ThreadStatic] static IntPtr buf;
        const int BUF = 128 * 1024;

        public static string Long(string p) => p.StartsWith(@"\\") ? p : @"\\?\" + p;

        /// Lists one folder without following links or recalling cloud files. Returns false when it can't be read.
        public static bool List(string dir, List<Entry> into)
        {
            into.Clear();
            if (buf == IntPtr.Zero) buf = Marshal.AllocHGlobal(BUF);
            using var h = Native.CreateFileW(Long(dir), Native.FILE_LIST_DIRECTORY | Native.SYNCHRONIZE, Native.SHARE_ALL, IntPtr.Zero,
                Native.OPEN_EXISTING, Native.BACKUP_SEMANTICS | Native.OPEN_NO_RECALL, IntPtr.Zero);
            if (h.IsInvalid) return false;
            while (Native.GetFileInformationByHandleEx(h, 10, buf, BUF))
            {
                long p = buf.ToInt64();
                while (true)
                {
                    var e = new IntPtr(p);
                    int next = Marshal.ReadInt32(e);
                    int len = Marshal.ReadInt32(e, 60) / 2;
                    var name = Marshal.PtrToStringUni(new IntPtr(p + 104), len);
                    if (name != "." && name != "..")
                        into.Add(new Entry
                        {
                            Name = name, Created = Marshal.ReadInt64(e, 8), Written = Marshal.ReadInt64(e, 24),
                            Length = Marshal.ReadInt64(e, 40), Alloc = Marshal.ReadInt64(e, 48),
                            Attr = (uint)Marshal.ReadInt32(e, 56), Tag = (uint)Marshal.ReadInt32(e, 64), Id = Marshal.ReadInt64(e, 96)
                        });
                    if (next == 0) break;
                    p += next;
                }
            }
            return Marshal.GetLastWin32Error() == 18; // ERROR_NO_MORE_FILES
        }

        public static bool DirExists(string p) { var a = Native.GetFileAttributesW(Long(p)); return a != 0xFFFFFFFF && (a & Native.ATTR_DIR) != 0; }
        public static bool FileExists(string p) { var a = Native.GetFileAttributesW(Long(p)); return a != 0xFFFFFFFF && (a & Native.ATTR_DIR) == 0; }
        public static bool Exists(string p) => Native.GetFileAttributesW(Long(p)) != 0xFFFFFFFF;

        /// Where the path really lives once every junction on the way is followed. Null when it can't be opened.
        public static string RealPath(string p)
        {
            using var h = Native.CreateFileW(Long(p), Native.FILE_READ_ATTRIBUTES, Native.SHARE_ALL, IntPtr.Zero, Native.OPEN_EXISTING, Native.BACKUP_SEMANTICS, IntPtr.Zero);
            if (h.IsInvalid) return null;
            var sb = new StringBuilder(32768);
            if (Native.GetFinalPathNameByHandleW(h, sb, 32768, 0) == 0) return null;
            var s = sb.ToString();
            if (s.StartsWith(@"\\?\UNC\")) return @"\\" + s.Substring(8);
            return s.StartsWith(@"\\?\") ? s.Substring(4) : s;
        }

        /// Full, long-name form. Null for anything that isn't a plain local drive path.
        public static string Clean(string p)
        {
            if (string.IsNullOrWhiteSpace(p)) return null;
            try
            {
                p = Environment.ExpandEnvironmentVariables(p.Trim().Trim('"')).Replace('/', '\\');
                if (p.StartsWith(@"\\?\")) p = p.Substring(4);
                if (p.Length < 3 || p[1] != ':' || p[2] != '\\') return null;
                if (p.IndexOf('~') >= 0)
                {
                    var sb = new StringBuilder(32768);
                    if (Native.GetLongPathNameW(p, sb, 32768) > 0) p = sb.ToString();
                }
                if (p.Length < 248) p = System.IO.Path.GetFullPath(p);
                else if (p.Contains(@"\..\") || p.Contains(@"\.\")) return null;
                return p.Length > 3 ? p.TrimEnd('\\') : p;
            }
            catch { return null; }
        }

        public static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        /// True when child is parent or lives somewhere inside it.
        public static bool Within(string child, string parent)
        {
            if (string.IsNullOrEmpty(child) || string.IsNullOrEmpty(parent)) return false;
            if (Same(child, parent)) return true;
            var pre = parent.EndsWith("\\") ? parent : parent + "\\";
            return child.StartsWith(pre, StringComparison.OrdinalIgnoreCase);
        }
    }

    static class Fmt
    {
        public static string Size(long b)
        {
            if (b < 0) b = 0;
            if (b < 1024) return b + " B";
            double v = b; int i = 0; var u = new[] { "B", "KB", "MB", "GB", "TB" };
            while (v >= 1000 && i < 4) { v /= 1024; i++; }
            var c = System.Globalization.CultureInfo.InvariantCulture;
            return v.ToString(v < 10 ? "0.0" : v < 100 && i >= 3 ? "0.0" : "0", c) + " " + u[i];
        }
        public static string N(long n) => n.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
        public static string Count(long n, string one, string many) => N(n) + " " + (n == 1 ? one : many);
        public static string Ago(DateTime d)
        {
            if (d.Year < 1990) return "Unknown";
            var t = DateTime.Now - d;
            if (t.TotalDays < 1) return "Today";
            if (t.TotalDays < 2) return "Yesterday";
            if (t.TotalDays < 31) return (int)t.TotalDays + " days ago";
            if (t.TotalDays < 365) { var m = Math.Max(1, (int)(t.TotalDays / 30.4)); return m == 1 ? "1 month ago" : m + " months ago"; }
            var y = (int)(t.TotalDays / 365); return y == 1 ? "1 year ago" : y + " years ago";
        }
    }
}
