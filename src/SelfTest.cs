#if DEV
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace ClearDrive
{
    /// Runs only against folders it creates itself.
    static class SelfTest
    {
        static int fails; static readonly List<string> log = new();
        static void Is(bool ok, string what) { log.Add((ok ? "PASS  " : "FAIL  ") + what); if (!ok) fails++; }

        public static int Run(string baseDir, string report)
        {
            var root = Path.Combine(baseDir, "fixture-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            var outside = Path.Combine(baseDir, "outside-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(root); Directory.CreateDirectory(outside);
            try { Deleting(root, outside); } catch (Exception e) { Is(false, "deleting threw " + e); }
            try { Guards(root, outside); } catch (Exception e) { Is(false, "guards threw " + e); }
            try { AppsTest(root); } catch (Exception e) { Is(false, "apps threw " + e); }
            log.Add(fails == 0 ? "ALL PASSED" : fails + " FAILED"); File.WriteAllLines(report, log); return fails;
        }

        static void Old(string f) { File.SetCreationTimeUtc(f, DateTime.UtcNow.AddDays(-5)); File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddDays(-5)); }
        static string Mk(string p, int kb = 8, bool old = true) { Directory.CreateDirectory(Path.GetDirectoryName(p)); File.WriteAllBytes(p, new byte[kb * 1024]); if (old) Old(p); return p; }
        static void Junction(string link, string target) { var p = Process.Start(new ProcessStartInfo("cmd.exe", "/c mklink /J \"" + link + "\" \"" + target + "\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true }); p.WaitForExit(); }

        static void Deleting(string root, string outside)
        {
            var c = Path.Combine(root, "cache");
            Mk(c + @"\a\old.bin", 100); var fresh = Mk(c + @"\a\new.bin", 8, false); var ro = Mk(c + @"\ro.bin"); File.SetAttributes(ro, FileAttributes.ReadOnly);
            var locked = Mk(c + @"\locked.bin"); var precious = Mk(outside + @"\precious.txt"); Junction(c + @"\link", outside); Directory.SetCreationTimeUtc(c + @"\link", DateTime.UtcNow.AddDays(-5)); Directory.SetLastWriteTimeUtc(outside, DateTime.UtcNow.AddDays(-5));
            var deep = c; while (deep.Length < 330) deep += "\\" + new string('d', 40);
            Shell.Run("cmd.exe", "/c mkdir \"\\\\?\\" + deep + "\" & echo x> \"\\\\?\\" + deep + "\\f.txt\"", out _); Is(Fs.FileExists(deep + "\\f.txt"), "long path fixture exists (" + deep.Length + " chars)");
            Is(Directory.Exists(c + @"\link") && File.Exists(c + @"\link\precious.txt"), "junction fixture works");

            var t = new CleanTarget { Path = c, MinAgeHours = 24 }; Deleter.Measure(t);
            Is(t.Count == 3, "measure counts old files only and does not follow the junction: " + t.Count);
            var st = new DeleteStats();
            using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.Read)) Deleter.Clear(t, st, null);
            Is(st.Files == 2 && st.Bytes == t.Size - 8192, "cleared exactly what was measured, minus the locked file: " + st.Files);
            Is(!File.Exists(c + @"\a\old.bin"), "old file deleted"); Is(File.Exists(fresh), "new file kept"); Is(!File.Exists(ro), "read-only file deleted"); Is(File.Exists(locked) && st.Skipped >= 1, "locked file kept and reported");
            Is(File.Exists(precious), "file behind junction survives");
            Is(Fs.FileExists(deep + "\\f.txt"), "new long-path file kept by the age filter");
            Deleter.Clear(new CleanTarget { Path = c }, new DeleteStats(), null);
            Is(!Fs.Exists(deep) && !Fs.Exists(c + "\\link") && Directory.Exists(c), "no age limit empties the folder, long paths and link included, and keeps the folder itself"); Is(File.Exists(precious), "file behind junction still survives");
            Deleter.Clear(new CleanTarget { Path = c, RemoveSelf = true }, new DeleteStats(), null); Is(!Directory.Exists(c), "RemoveSelf removes the folder");

            var m = Path.Combine(root, "mask"); Mk(m + @"\thumbcache_1.db"); Mk(m + @"\other.db"); Mk(m + @"\sub\thumbcache_2.db");
            Deleter.Clear(new CleanTarget { Path = m, Mask = "thumbcache_*.db" }, new DeleteStats(), null);
            Is(!File.Exists(m + @"\thumbcache_1.db") && File.Exists(m + @"\other.db") && File.Exists(m + @"\sub\thumbcache_2.db"), "mask touches matching names in that folder only");

            // cleaning a root that is itself a junction, or sits behind one
            Mk(outside + @"\in\x.bin"); Junction(Path.Combine(root, "jroot"), outside); var s2 = new DeleteStats();
            Deleter.Clear(new CleanTarget { Path = Path.Combine(root, "jroot") }, s2, null); Deleter.Clear(new CleanTarget { Path = Path.Combine(root, "jroot", "in") }, s2, null);
            Is(File.Exists(outside + @"\in\x.bin") && File.Exists(precious) && s2.Skipped == 2, "refuses roots reached through a junction");

            var lk = Mk(Path.Combine(root, "app", "lockfile"), 1); var cf = Mk(Path.Combine(root, "app", "Cache", "f.bin")); var s3 = new DeleteStats();
            using (new FileStream(lk, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) Deleter.Clear(new CleanTarget { Path = Path.Combine(root, "app", "Cache"), LockFile = lk }, s3, null);
            Is(File.Exists(cf) && s3.Skipped == 1, "skips the cache of a running app"); Deleter.Clear(new CleanTarget { Path = Path.Combine(root, "app", "Cache"), LockFile = lk }, s3, null); Is(!File.Exists(cf), "clears it once the app is closed");

            var u = Mk(Path.Combine(root, "user", "mine.bin")); Junction(Path.Combine(root, "user", "j"), outside);
            Is(Deleter.User(Path.Combine(root, "user", "j"), true, IntPtr.Zero, out _) && File.Exists(precious), "permanently deleting a junction removes only the link");
            Is(Deleter.User(Path.Combine(root, "user"), true, IntPtr.Zero, out var err) && !Directory.Exists(Path.Combine(root, "user")), "permanent folder delete " + err);
            var rb = Mk(Path.Combine(root, "to-bin.txt"), 1); Is(Deleter.User(rb, false, IntPtr.Zero, out err) && !File.Exists(rb), "recycle bin delete " + err);

            // scanner: hard link counted once, junction not followed
            var sc = Path.Combine(root, "scan"); Mk(sc + @"\big.bin", 1024); Shell.Run("cmd.exe", "/c mklink /H \"" + sc + "\\hard.bin\" \"" + sc + "\\big.bin\"", out _); Junction(sc + @"\j", outside); Mk(sc + @"\s\small.bin", 16);
            var r = new Scanner().Run(sc, default); Is(r.Counted == 1024 * 1024 + 16 * 1024, "scan counts hard links once and skips junctions: " + r.Counted); Is(r.Files == 3, "scan file count " + r.Files);
        }

        static void Guards(string root, string outside)
        {
            foreach (var p in new[] { @"C:\", @"D:\", Guard.Win, Guard.Win + @"\System32\drivers", Guard.Win + @"\Temp\..\System32", Guard.PF, Guard.PF86, Guard.PF.ToUpper(), Guard.PData, Guard.Home, Guard.Local, Guard.Roaming, Guard.Home + @"\Documents", Guard.Home + @"\AppData", Guard.Sys + "Users", Guard.Sys + "pagefile.sys", Guard.PF + @"\WindowsApps\x", Guard.PData + @"\Package Cache\{x}", Guard.Sys + "Documents and Settings", @"\\server\share\x", "relative", "", @"C:\PROGRA~1", Guard.PF + @"\Common Files", Guard.Local + @"\Microsoft", Guard.Home + @"\NTUSER.DAT", Guard.PF.Replace('\\', '/') })
                Is(Guard.Blocked(p) != null, "blocked: " + p);
            Junction(Path.Combine(root, "w"), Guard.Win); Is(Guard.Blocked(Path.Combine(root, "w", "System32")) != null, "blocked: Windows reached through a junction");
            var ok = Mk(Path.Combine(root, "fine.txt")); Is(Guard.Blocked(ok) == null, "allowed: an ordinary file (" + Guard.Blocked(ok) + ")");
            foreach (var p in new[] { Guard.Win, Guard.Win + @"\System32", Guard.Win + @"\Installer", Guard.Win + @"\WinSxS", Guard.Local, Guard.Roaming, Guard.Home, Guard.Sys, Guard.PF, Guard.Sys + "Users", Guard.PData, Guard.Home + "\\Documents" }) Is(Guard.CleanRootBlocked(p) != null, "never a cleanup root: " + p);
            Directory.Delete(Path.Combine(root, "w"));
            var rules = Rules.Build();
            foreach (var t in rules.SelectMany(r => r.Targets)) { var b = Guard.CleanRootBlocked(t.Path); if (b != null && b != "missing" && !b.StartsWith("stored") && b != "can't be opened") { if (t.Mask == null || t.Path != Guard.Win) Is(false, "rule target rejected: " + t.Path + " " + b); } }
            Is(rules.Select(r => r.Id).Distinct().Count() == rules.Count, "rule ids are unique");
        }

        static void AppsTest(string root)
        {
            Is(AppStore.Norm("Discord (x64) 1.0.9") == "discord" && AppStore.Norm("Ableton Live 12 Suite") == "abletonlive12suite" && AppStore.Norm("Notepad++ (64-bit x64)") == "notepad++", "name matching: " + AppStore.Norm("Discord (x64) 1.0.9") + ", " + AppStore.Norm("Notepad++ (64-bit x64)"));
            foreach (var p in new[] { Guard.PF, Guard.PF86 + "\\", @"C:\", "", null, Guard.Win + @"\System32", Guard.Local, Guard.PData + @"\Package Cache\x" }) Is(AppStore.GoodLocation(p) == null, "untrusted install folder: " + p);
            Is(AppStore.RemoveKey(@"HKCU\SOFTWARE", root) != null && AppStore.RemoveKey(@"HKLM\SYSTEM\x", root) != null, "refuses to delete broad registry keys");
            var sub = "ClearDriveSelfTest"; using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey("SOFTWARE\\" + sub + "\\Inner")) k.SetValue("a", 1);
            var e2 = AppStore.RemoveKey(@"HKCU\SOFTWARE\" + sub, Path.Combine(root, "reg")); using var gone = Microsoft.Win32.Registry.CurrentUser.OpenSubKey("SOFTWARE\\" + sub);
            Is(e2 == null && gone == null && Directory.GetFiles(Path.Combine(root, "reg"), "*.reg").Length == 1, "registry key removed after a backup was written " + e2);
        }
    }
}
#endif
