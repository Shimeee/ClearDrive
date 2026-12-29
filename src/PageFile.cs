using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace ClearDrive
{
    /// Windows' virtual memory file: how big it is, how much of it gets used, and where it lives. Changes apply at the next restart.
    static class PageFile
    {
        const string KEY = @"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management"; const string AUTO = @"?:\pagefile.sys";
        /// Tests point this at a made-up key, so the PC's real setting is never touched.
        public static (RegistryHive hive, string key) Where = (RegistryHive.LocalMachine, KEY); static bool Real => Where.hive == RegistryHive.LocalMachine;

        public sealed class Live { public string Path; public long Size, Used, Peak; }
        public sealed class Memo { public string[] Original, Before; public long ChangedAt; }
        public sealed class Choice { public string Title, Text, Drive; public string[] Value; public bool Now, Suggested, Slow; public long Cap; }

        [DllImport("ntdll.dll")] static extern int NtQuerySystemInformation(int cls, IntPtr buf, int len, out int need);
        [StructLayout(LayoutKind.Sequential)] struct PERF { public int cb; public IntPtr CommitTotal, CommitLimit, CommitPeak, PhysicalTotal, PhysicalAvailable, SystemCache, KernelTotal, KernelPaged, KernelNonpaged, PageSize; public int Handles, Processes, Threads; }
        [DllImport("psapi.dll", SetLastError = true)] static extern bool GetPerformanceInfo(ref PERF p, int cb);
        [DllImport("kernel32.dll")] static extern ulong GetTickCount64();

        /// The files in use right now, with the most each has held since the last restart.
        public static List<Live> InUse()
        {
            var l = new List<Live>(); int size = 64 * 1024; var b = Marshal.AllocHGlobal(size);
            try
            {
                if (NtQuerySystemInformation(18, b, size, out _) != 0) return l; long p = b.ToInt64(), page = Environment.SystemPageSize;
                while (true)
                {
                    var e = new IntPtr(p); int next = Marshal.ReadInt32(e), chars = (ushort)Marshal.ReadInt16(e, 16) / 2; var name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(e, 24), chars); if (name.StartsWith(@"\??\")) name = name.Substring(4);
                    l.Add(new Live { Path = name, Size = (uint)Marshal.ReadInt32(e, 4) * page, Used = (uint)Marshal.ReadInt32(e, 8) * page, Peak = (uint)Marshal.ReadInt32(e, 12) * page }); if (next == 0) return l; p += next;
                }
            }
            catch { return l; }
            finally { Marshal.FreeHGlobal(b); }
        }
        public static (long ram, long peak) Memory() { var p = new PERF { cb = Marshal.SizeOf(typeof(PERF)) }; if (!GetPerformanceInfo(ref p, p.cb)) return (0, 0); long page = p.PageSize.ToInt64(); return (p.PhysicalTotal.ToInt64() * page, p.CommitPeak.ToInt64() * page); }

        public static string[] Setting() { try { using var b = RegistryKey.OpenBaseKey(Where.hive, RegistryView.Registry64); using var k = b.OpenSubKey(Where.key); return (k?.GetValue("PagingFiles") as string[] ?? new string[0]).Select(s => s.Trim()).Where(s => s != "").ToArray(); } catch { return new string[0]; } }
        static bool Same(string[] a, string[] b) => a != null && b != null && a.Length == b.Length && a.Zip(b, Fs.Same).All(x => x);
        static string MemoFile => Path.Combine(Ui.Prefs.Dir, "page file.json");
        static Memo Load() { try { return new JavaScriptSerializer().Deserialize<Memo>(File.ReadAllText(MemoFile)) ?? new Memo(); } catch { return new Memo(); } }
        static DateTime Booted => DateTime.UtcNow.AddMilliseconds(-(double)GetTickCount64());
        /// A change was saved but Windows still runs with the old setting.
        public static bool NeedsRestart() { var m = Load(); return m.Before != null && new DateTime(m.ChangedAt, DateTimeKind.Utc) > Booted && !Same(m.Before, Setting()); }

        /// Returns a problem to show, or null.
        public static string Set(string[] value)
        {
            if (value == null || value.Length == 0) return "Windows needs a page file."; // never offered, never written
            try
            {
                var was = Setting(); if (was.Length == 0) return "Windows didn't say how it's set up now, so nothing was changed."; if (Same(was, value)) return null;
                // Written down before the change, so there is always a way back.
                var m = Load(); m.Original ??= was; if (m.Before == null || new DateTime(m.ChangedAt, DateTimeKind.Utc) <= Booted) m.Before = was; m.ChangedAt = DateTime.UtcNow.Ticks; File.WriteAllText(MemoFile, new JavaScriptSerializer().Serialize(m));
                using (var b = RegistryKey.OpenBaseKey(Where.hive, RegistryView.Registry64)) using (var k = b.OpenSubKey(Where.key, true)) { if (k == null) return "Windows didn't allow the change."; k.SetValue("PagingFiles", value, RegistryValueKind.MultiString); }
                if (!Same(Setting(), value)) return "Windows didn't keep the change.";
                // A file left on a drive that no longer needs one is removed while Windows starts, before it opens the new one.
                if (Real) foreach (var f in InUse()) if (!Fs.Within(f.Path, Guard.Sys) && !value.Any(v => v.StartsWith(f.Path, StringComparison.OrdinalIgnoreCase))) Native.MoveFileExW(f.Path, null, 4);
                return null;
            }
            catch (Exception e) when (e is UnauthorizedAccessException || e is System.Security.SecurityException) { return "This changes a Windows setting, so it needs admin rights."; }
            catch (Exception e) { return "Nothing was changed: " + e.Message; }
        }

        /// What can be picked on this PC. ram and peak are in bytes; peak is the most memory promised to apps since the last restart.
        public static List<Choice> Choices(long ram, long peak, List<(string root, long free, bool spins)> drives)
        {
            const long G = 1L << 30; var now = Setting(); var l = new List<Choice>(); string C = Guard.Sys + "pagefile.sys";
            void Add(Choice c) { c.Now = Same(c.Value, now); l.Add(c); }
            Add(new Choice { Title = "Let Windows decide", Text = "Grows and shrinks as needed. It can reach three times your memory, if the drive has room.", Value = new[] { AUTO } });
            // Apps close or crash when memory and page file together run out, so every limit leaves room above the busiest moment so far.
            long floor = ram < 12 * G ? 8 * G : 4 * G, need = Math.Max(floor, (long)(peak * 1.5) - ram); bool told = false;
            foreach (var gb in new[] { 4, 8, 16, 32 }) if (gb * G >= need && gb * G <= Math.Max(ram, 8 * G)) { Add(new Choice { Cap = gb * G, Title = "Limit it to " + gb + " GB on drive C", Text = "Starts at 1 GB and grows only when memory fills up.", Value = new[] { C + " 1024 " + gb * 1024 }, Suggested = !told }); told = true; if (l.Count == 4) break; }
            foreach (var d in drives.Where(d => d.free >= Math.Max(16 * G, ram / 2)).OrderBy(d => d.spins).Take(2))
                Add(new Choice { Drive = d.root.Substring(0, 2), Slow = d.spins, Cap = G, Title = "Keep 1 GB on drive C and the rest on " + d.root.Substring(0, 2), Text = d.spins ? d.root.Substring(0, 2) + " is a hard disk, so the PC gets very slow whenever memory fills up." : d.root.Substring(0, 2) + " is an SSD, so speed stays about the same. Keep it connected.", Value = new[] { C + " 1024 1024", d.root + "pagefile.sys 0 0" } });
            var m = Load(); if (now.Length > 0 && !l.Any(c => c.Now)) l.Add(new Choice { Title = "Your own setting", Text = Describe(now), Value = now, Now = true });
            if (m.Original != null && !l.Any(c => Same(c.Value, m.Original))) l.Add(new Choice { Title = "What it was before ClearDrive changed it", Text = Describe(m.Original), Value = m.Original });
            return l;
        }
        static string Describe(string[] v) => string.Join(", ", v.Select(s =>
        {
            var p = s.Split(' '); int n = p.Length; if (n < 3 || !int.TryParse(p[n - 2], out var a) || !int.TryParse(p[n - 1], out var b)) return s; var d = "Drive " + s.Substring(0, 1);
            return a == 0 && b == 0 ? d + ", size chosen by Windows" : d + ", " + Fmt.Size((long)a << 20) + " to " + Fmt.Size((long)b << 20);
        }));
    }
}
