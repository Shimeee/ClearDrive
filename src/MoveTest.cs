#if DEV
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace ClearDrive
{
    /// Moves made-up folders between two real drives, including every way a move can be cut short.
    static class MoveTest
    {
        static readonly List<string> log = new(); static void Is(bool ok, string s) => log.Add((ok ? "PASS  " : "FAIL  ") + s);
        static string home, away; static readonly Action<double, string> quiet = (f, s) => { };

        static string Make(string name)
        {
            var d = Path.Combine(home, name); Directory.CreateDirectory(d + @"\sub\empty"); var r = new Random(7); var big = new byte[3 << 20]; r.NextBytes(big);
            File.WriteAllBytes(d + @"\big.bin", big); File.WriteAllText(d + @"\sub\ملف عربي.txt", "أهلا"); File.WriteAllText(d + @"\zero.txt", ""); File.WriteAllText(d + @"\ro.txt", "read only"); File.WriteAllText(d + @"\hid.txt", "hidden");
            File.SetLastWriteTimeUtc(d + @"\ro.txt", new DateTime(2019, 3, 4, 5, 6, 7, DateTimeKind.Utc)); File.SetAttributes(d + @"\ro.txt", FileAttributes.ReadOnly); File.SetAttributes(d + @"\hid.txt", FileAttributes.Hidden);
            var deep = d; for (int i = 0; i < 9; i++) deep += "\\" + new string((char)('a' + i), 30); Directory.CreateDirectory(Fs.Long(deep)); File.WriteAllText(Fs.Long(deep + @"\deep.txt"), "deep");
            using (var h = Native.CreateFileW(d + @"\zero.txt:note", 0x40000000, 7, IntPtr.Zero, 2, 0, IntPtr.Zero)) using (var f = new FileStream(h, FileAccess.Write)) f.Write(new byte[] { 65, 66 }, 0, 2);
            var s = Directory.GetAccessControl(d + @"\sub"); s.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null), FileSystemRights.ReadAndExecute, AccessControlType.Allow)); Directory.SetAccessControl(d + @"\sub", s);
            var own = File.GetAccessControl(d + @"\hid.txt"); own.SetAccessRuleProtection(true, true); own.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null), FileSystemRights.Read, AccessControlType.Allow)); File.SetAccessControl(d + @"\hid.txt", own);
            return d;
        }
        /// Content, times and attributes of everything inside, as one comparable string.
        static string Print(string root)
        {
            var l = new List<string>(); var st = new Stack<string>(); st.Push(""); using var sha = SHA256.Create();
            while (st.Count > 0) { var rel = st.Pop(); var es = new List<Entry>(); if (!Fs.List(root + rel, es)) return "unreadable " + rel; foreach (var e in es) { var p = rel + "\\" + e.Name; if (e.IsDir) { l.Add(p + "/"); st.Push(p); } else { using var h = Native.CreateFileW(Fs.Long(root + p), 0x80000000, 7, IntPtr.Zero, 3, 0, IntPtr.Zero); using var f = new FileStream(h, FileAccess.Read); l.Add(p + " " + e.Written + " " + (e.Attr & 0x3) + " " + Convert.ToBase64String(sha.ComputeHash(f))); } } }
            l.Sort(StringComparer.Ordinal); return string.Join("\n", l);
        }
        static string Rules(string p) => string.Join(";", Directory.GetAccessControl(p).GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().Select(r => r.IdentityReference + ":" + (int)r.FileSystemRights + ":" + r.AccessControlType + ":" + r.InheritanceFlags).Distinct().OrderBy(x => x));
        static string Own(string p) => File.GetAccessControl(p, AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier)).Value;
        static bool Real(string p) => Fs.DirExists(p) && !Mover.IsLink(p);
        static bool Clean(string src) => !Fs.Exists(src + Mover.OLD) && !Fs.Exists(src + Mover.NEW) && !Mover.Pending;
        static void Restart() { Mover.BookDir = Mover.BookDir; Mover.Fault = _ => { }; }
        static string Dest(string src) => Path.Combine(away, Mover.RootName) + "\\" + src.Substring(3);

        public static int Run(string c, string d, string report)
        {
            var id = "ClearDriveTest-" + Guid.NewGuid().ToString("N").Substring(0, 8); home = Path.Combine(c, id); away = Path.Combine(d, id); Directory.CreateDirectory(home); Directory.CreateDirectory(away); var book = Path.Combine(away, "book"); Directory.CreateDirectory(book); Mover.BookDir = book; Mover.Reserve = 50 << 20;
            try { All(); Growths(Path.Combine(away, "scans")); } catch (Exception e) { Is(false, "threw " + e); }
            finally { Mover.Fault = _ => { }; foreach (var x in new[] { home, away }) { Deleter.Tree(x); if (Fs.Exists(x)) log.Add("NOTE  left behind " + x); } }
            log.Add(log.Any(l => l.StartsWith("FAIL")) ? "SOME FAILED" : "ALL PASSED"); File.WriteAllLines(report, log); return 0;
        }

        static void All()
        {
            string err, was, src;
            // ---- there and back
            src = Make("Plain"); was = Print(src); log.Add("      admin rights: " + Shell.IsAdmin);
            if (Shell.IsAdmin) { Native.SetPrivilege("SeRestorePrivilege", true); var fs = new FileSecurity(); fs.SetOwner(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null)); File.SetAccessControl(src + @"\big.bin", fs); Native.SetPrivilege("SeRestorePrivilege", false); Is(Own(src + @"\big.bin") == "S-1-5-18", "admin: one test file belongs to Windows"); } var own1 = Own(src + @"\big.bin"); var own2 = Own(src); var acl = Rules(src); var sub = Rules(src + @"\sub"); var file = Rules(src + @"\big.bin"); var inner = Rules(src + @"\sub\ملف عربي.txt"); var texts = new List<string>(); err = Mover.Move(src, away, (f, s) => texts.Add(s), default); var dest = Dest(src);
            Is(err == null, "moves a folder to the other drive: " + (err ?? "ok")); Is(Mover.IsLink(src) && Fs.Same(Fs.RealPath(src), dest), "a link stays in the old place"); Is(Print(src) == was && Print(dest) == was, "every file, time and attribute is the same, long and Arabic names included"); Is(Clean(src), "the original is gone and nothing is left over");
            using (var h = Native.CreateFileW(src + @"\zero.txt:note", 0x80000000, 7, IntPtr.Zero, 3, 0, IntPtr.Zero)) Is(!h.IsInvalid, "alternate data survives"); Is(Rules(dest) == acl && Rules(dest + @"\sub") == sub && File.GetAccessControl(dest + @"\hid.txt").AreAccessRulesProtected && Rules(dest + @"\big.bin") == file && Rules(dest + @"\sub\ملف عربي.txt") == inner, "permissions are kept, on files and folders"); Is(Directory.GetAccessControl(dest).AreAccessRulesProtected, "looser permissions of the other drive don't leak in"); Is(texts.Any(t => t.StartsWith("Copying")) && texts.Any(t => t.StartsWith("Checking")), "progress is reported");
            if (Shell.IsAdmin)
            {
                Is(Own(dest + @"\big.bin") == own1 && Own(dest) == own2, "admin: owners are kept"); var ra = Directory.GetAccessControl(Path.Combine(away, Mover.RootName)); var rr = ra.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToList();
                Is(ra.AreAccessRulesProtected && rr.Count == 3 && rr.All(r => r.IdentityReference.Value is "S-1-5-18" or "S-1-5-32-544" || r.IdentityReference.Value == "S-1-5-32-545" && (r.FileSystemRights & (FileSystemRights.Write | FileSystemRights.Delete)) == 0), "admin: only admins can change the folder that holds moved files");
                using var vh = Native.CreateFileW(@"\\.\" + away.Substring(0, 2), 0x40000000, Native.SHARE_ALL, IntPtr.Zero, Native.OPEN_EXISTING, 0, IntPtr.Zero); Is(!vh.IsInvalid && Native.FlushFileBuffers(vh), "admin: the copy is forced onto the disk before the original goes");
            }
            Is(File.Exists(Path.Combine(away, Mover.RootName, "Read me.txt")), "a note explains the folder"); Is(Guard.Blocked(src) != null && Guard.Blocked(home) != null, "deleting the link or its parent is refused: " + Guard.Blocked(src)); Is(!Deleter.User(src, true, IntPtr.Zero, out _) && Print(dest) == was, "and the delete button really refuses"); Is(Mover.Blocked(src) != null, "it can't be moved twice");
            File.WriteAllText(src + @"\later.txt", "written through the link"); was = Print(src); var rec = Mover.At(src); Is(rec != null && Mover.Trouble(rec) == null, "it is on the moved list");
            using (new FileStream(src + @"\later.txt", FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) { err = Mover.Back(rec, quiet, default); Is(err != null && Mover.IsLink(src) && Print(src) == was && Clean(src), "moving back waits for open files: " + err); }
            err = Mover.Back(rec, quiet, default); Is(err == null && Real(src) && Print(src) == was, "moves back with the newer file too: " + (err ?? "ok")); Is(Rules(src) == acl && Rules(src + @"\big.bin") == file && Rules(src + @"\sub\ملف عربي.txt") == inner && !Directory.GetAccessControl(src).AreAccessRulesProtected, "permissions are as before"); Is(Own(src + @"\big.bin") == own1 && Own(src) == own2, "owners are as before"); Is(!Fs.Exists(dest) && !Fs.Exists(dest + Mover.OLD) && Mover.At(src) == null && Clean(src), "the other drive is clean again"); Is(!Directory.Exists(Path.Combine(away, Mover.RootName, "Users")), "empty parent folders are tidied");

            // ---- refusals leave everything alone
            void Refused(string what, Func<string> go, Func<bool> also = null) { var s = src; var p = Print(s); var e = go(); Is(e != null && Real(s) && Print(s) == p && !Fs.Exists(Dest(s)) && Clean(s) && Mover.At(s) == null && (also?.Invoke() ?? true), what + ": " + e); }
            using (new FileStream(src + @"\hid.txt", FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) Refused("an open file stops it", () => Mover.Move(src, away, quiet, default));
            File.Copy(Shell.Sys32("ping.exe"), src + @"\clrping.exe"); using (var p = Process.Start(new ProcessStartInfo(src + @"\clrping.exe", "-n 60 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true })) { Thread.Sleep(400); Refused("a running program stops it", () => Mover.Move(src, away, quiet, default)); p.Kill(); p.WaitForExit(); } Thread.Sleep(200); File.Delete(src + @"\clrping.exe");
            foreach (var at in new[] { "Copying", "Checking" }) { var c = new CancellationTokenSource(); Refused("Stop while " + at.ToLower(), () => Mover.Move(src, away, (f, s) => { if (s.StartsWith(at)) c.Cancel(); }, c.Token)); }
            { var e = Mover.Move(src, away, (f, s) => { }, new CancellationToken(true)); Is(e != null && Real(src) && Clean(src), "Stop before it starts: " + e); }
            was = Print(src); Mover.Fault = s => { if (s == "copied") File.AppendAllText(src + @"\sub\ملف عربي.txt", "x"); }; err = Mover.Move(src, away, quiet, default); Is(err != null && Real(src) && Clean(src) && !Fs.Exists(Dest(src)) && File.ReadAllText(src + @"\sub\ملف عربي.txt").EndsWith("x"), "a file changed during the copy stops it, and the change is kept: " + err); Restart();
            { var t = File.GetLastWriteTimeUtc(src + @"\big.bin"); err = Mover.Move(src, away, (f, s) => { if (s != "Switching over") return; using (var w = new FileStream(src + @"\big.bin", FileMode.Open)) w.WriteByte(1); File.SetLastWriteTimeUtc(src + @"\big.bin", t); }, default); Is(err != null && Real(src) && Clean(src) && File.ReadAllBytes(src + @"\big.bin")[0] == 1, "even a same-size edit with its date reset, after the check: " + err); }
            { long r = Mover.Reserve; Mover.Reserve = 1L << 50; Refused("not enough space", () => Mover.Move(src, away, quiet, default)); Mover.Reserve = r; }
            var outside = Path.Combine(home, "outside"); Directory.CreateDirectory(outside); File.WriteAllText(outside + @"\x.txt", "x"); Shell.Run(Shell.Sys32("cmd.exe"), "/c mklink /J \"" + src + "\\jump\" \"" + outside + "\"", out _);
            err = Mover.Move(src, away, quiet, default); Is(err != null && Real(src) && File.Exists(outside + @"\x.txt") && Clean(src), "a link inside stops it: " + err); Native.RemoveDirectoryW(src + "\\jump");
            foreach (var p in new[] { Guard.Win, Guard.Win + @"\System32", Guard.PF, Guard.Home, Guard.Home + @"\Documents", Guard.Local, Guard.Local + @"\Temp\x", Guard.PF + @"\Avast Software", Guard.PF + @"\Riot Vanguard", @"D:\Projects", Guard.Sys }) Is(Mover.Blocked(p) != null, "refuses " + p + ": " + Mover.Blocked(p));
            Directory.CreateDirectory(Dest(src)); File.WriteAllText(Dest(src) + @"\other.txt", "not ours"); err = Mover.Move(src, away, quiet, default); Is(err == null && Mover.At(src).Dest.EndsWith("(2)") && File.Exists(Dest(src) + @"\other.txt"), "a folder already there is left alone: " + (err ?? Mover.At(src)?.Dest)); err = Mover.Back(Mover.At(src), quiet, default); Is(err == null && Real(src), "and it still comes back"); Deleter.Tree(Dest(src));

            // ---- power cut at every step
            foreach (var at in new[] { "tried", "copy", "copied", "renamed", "linked", "clean" })
            {
                src = Make("Cut " + at); was = Print(src); Mover.Fault = s => { if (s == at) throw new Mover.Crash(); }; bool cut = false; try { Mover.Move(src, away, quiet, default); } catch (Mover.Crash) { cut = true; } Restart(); var msg = Mover.Recover(); bool done = at is "linked" or "clean";
                Is(cut && Print(src) == was && Clean(src) && (done ? Mover.IsLink(src) && Mover.At(src) != null : Real(src) && Mover.At(src) == null && !Fs.Exists(Dest(src))), "power cut at '" + at + "': " + msg); if (!done) Is(Mover.Move(src, away, quiet, default) == null, "  and it can be moved afterwards");
            }
            foreach (var at in new[] { "tried", "copy", "copied", "renamed", "unlinked", "placed", "clean" })
            {
                src = Make("Cut back " + at); was = Print(src); err = Mover.Move(src, away, quiet, default); Mover.Fault = s => { if (s == at) throw new Mover.Crash(); }; bool cut = false; try { Mover.Back(Mover.At(src), quiet, default); } catch (Mover.Crash) { cut = true; } Restart(); var msg = Mover.Recover(); bool done = at is "unlinked" or "placed" or "clean";
                Is(err == null && cut && Print(src) == was && Clean(src) && !Fs.Exists(Dest(src) + Mover.OLD) && (done ? Real(src) && Mover.At(src) == null && !Fs.Exists(Dest(src)) : Mover.IsLink(src) && Mover.At(src) != null), "power cut moving back at '" + at + "': " + err + msg);
            }
            // ---- an ordinary error after the switch: the folder has moved, so the answer must say so
            foreach (var at in new[] { "linked", "clean" }) { src = Make("Err " + at); was = Print(src); bool hit = false; Mover.Fault = s => { if (s == at && !hit) { hit = true; throw new MoveError("made-up problem"); } }; err = Mover.Move(src, away, quiet, default); Is(hit && err == null && Mover.IsLink(src) && Print(src) == was && Mover.At(src) != null && Clean(src), "a problem at '" + at + "' still ends as moved: " + (err ?? "ok")); }
            foreach (var at in new[] { "renamed", "copied" }) { src = Make("Err " + at); was = Print(src); Mover.Fault = s => { if (s == at) throw new MoveError("Made-up problem."); }; err = Mover.Move(src, away, quiet, default); Is(err == "Made-up problem. Nothing was changed." && Real(src) && Print(src) == was && Clean(src), "a problem at '" + at + "' is undone: " + err); }
            foreach (var at in new[] { "unlinked", "placed", "clean" }) { src = Make("Err back " + at); was = Print(src); Mover.Fault = _ => { }; Mover.Move(src, away, quiet, default); bool hit = false; Mover.Fault = s => { if (s == at && !hit) { hit = true; throw new MoveError("made-up problem"); } }; err = Mover.Back(Mover.At(src), quiet, default); Is(hit && err == null && Real(src) && Print(src) == was && Mover.At(src) == null && Clean(src), "a problem moving back at '" + at + "' still ends as back: " + (err ?? "ok")); }
            src = Make("Err stuck"); was = Print(src); Mover.Fault = s => { if (s == "clean") throw new MoveError("stuck"); }; err = Mover.Move(src, away, quiet, default); Is(err == null && Mover.Pending && Mover.IsLink(src) && Print(src) == was, "old files that won't go yet don't turn a finished move into a failure"); Restart(); Mover.Recover(); Is(Clean(src) && Print(src) == was, "and they go next time");
            { var pi = Process.Start(new ProcessStartInfo(typeof(MoveTest).Assembly.Location, "--tietest") { UseShellExecute = false }); var end = DateTime.Now.AddSeconds(8); Process kid = null; while (kid == null && DateTime.Now < end) { Thread.Sleep(100); kid = Process.GetProcessesByName("PING").FirstOrDefault(p => { try { return p.StartTime >= pi.StartTime; } catch { return false; } }); } pi.Kill(); Is(kid != null && kid.WaitForExit(4000), "a copy in progress ends when ClearDrive is killed"); }
            { src = Make("Held list"); was = Print(src); FileStream held = null; Mover.Fault = s => { if (s != "copied" || held != null) return; held = new FileStream(Path.Combine(Mover.BookDir, "moved folders.json"), FileMode.Open, FileAccess.Read, FileShare.Read); new Thread(() => { Thread.Sleep(1200); held.Dispose(); }).Start(); }; err = Mover.Move(src, away, quiet, default); Restart(); Is(held != null && err == null && Mover.At(src) != null && Print(src) == was && Clean(src), "another program holding the list for a moment doesn't break a move: " + (err ?? "ok")); }
            src = Make("Recreated"); was = Print(src); Mover.Fault = s => { if (s == "renamed") throw new Mover.Crash(); }; try { Mover.Move(src, away, quiet, default); } catch (Mover.Crash) { } Restart(); Directory.CreateDirectory(src); File.WriteAllText(src + @"\new.txt", "new"); var m2 = Mover.Recover();
            Is(File.Exists(src + @"\new.txt") && Print(src + Mover.OLD) == was && m2.Contains(Mover.OLD), "an app that remade the folder after a power cut loses nothing: " + m2); Is(Mover.Move(Make("Next"), away, quiet, default) != null, "and no new move starts until that is sorted"); File.Delete(src + @"\new.txt"); Mover.Recover(); Is(Real(src) && Print(src) == was && Clean(src), "it settles once the new file is out of the way");

            // ---- the other drive's copy disappears, and a damaged list
            src = Make("Lost"); Mover.Move(src, away, quiet, default); var g = Mover.At(src); Mover.Forget(g.Dest); Is(Mover.At(src) != null, "a healthy folder is never forgotten"); Deleter.Tree(g.Dest); Is(Mover.Trouble(g)?.StartsWith("Its files are gone") == true, "missing files are noticed: " + Mover.Trouble(g)); Mover.Forget(g.Dest); Is(!Fs.Exists(src) && Mover.At(src) == null, "the dead link can be removed");
            var bf = Path.Combine(Mover.BookDir, "moved folders.json"); var good = File.ReadAllText(bf); File.WriteAllText(bf, "{broken"); Restart(); src = Path.Combine(home, "Next"); err = Mover.Move(src, away, quiet, default); Is(err != null && Real(src) && File.ReadAllText(bf) == "{broken", "a damaged list stops moves and isn't overwritten: " + err); File.WriteAllText(bf, good); Restart();
        }

        static void Growths(string dir)
        {
            Growth.Dir = dir; const long G = 1L << 30;
            ScanResult Mk(DateTime when, params (string, long)[] files)
            {
                var root = new Node { Name = @"C:\", IsDir = true };
                foreach (var (p, s) in files) { var n = root; var ps = p.Substring(3).Split('\\'); for (int i = 0; i < ps.Length; i++) { n.Kids ??= new(); var k = n.Child(ps[i]); if (k == null) n.Kids.Add(k = new Node { Name = ps[i], Parent = n, IsDir = i < ps.Length - 1 || !ps[i].Contains(".") }); n = k; } for (var q = n; q != null; q = q.Parent) q.Size += s; }
                return new ScanResult { Root = root, When = when, Free = 50 * G, Total = 200 * G };
            }
            var L = Guard.Local; var now = DateTime.Now;
            var a = Mk(now.AddHours(-9), (@"C:\pagefile.sys", 4 * G), (L + @"\Foo\cache\data.bin", G), (L + @"\Foo\other.bin", G), (Guard.PData + @"\Ubisoft\x.bin", 5 * G), (Guard.PF + @"\Same\s.bin", 3 * G)); Growth.Save(a, true);
            var b = Mk(now, (@"C:\pagefile.sys", 9 * G), (L + @"\Foo\cache\data.bin", 4 * G), (L + @"\Foo\other.bin", G), (L + @"\Big App\a\1.bin", 11 * G), (L + @"\Big App\b\2.bin", 10 * G), (Guard.PF + @"\Same\s.bin", 3 * G)); var bs = Growth.Baselines(b.When, true); Is(bs.Count == 1 && Growth.Baselines(b.When, false).Count == 0, "scans with and without admin rights are never mixed");
            var c = Growth.Compare(b, bs[0].Sizes); var said = string.Join(", ", c.Select(x => x.Path + " " + x.Delta / G)); Is(c.Count == 4 && c[0].Path == L + @"\Big App" && c[0].Delta == 21 * G && c.Any(x => x.Path == @"C:\pagefile.sys" && x.Delta == 5 * G) && c.Any(x => x.Path == Guard.PData + @"\Ubisoft" && x.Delta == -5 * G) && c.Any(x => x.Path == L + @"\Foo\cache\data.bin" && x.Delta == 3 * G), "names the folder behind each change once: " + said);
            Growth.Save(b, true); using (new FileStream(Growth.All()[0].File, FileMode.Open, FileAccess.Read, FileShare.Read)) { Growth.Save(Mk(now.AddMinutes(5), (@"C:\pagefile.sys", G)), true); Is(Growth.All().Count == 3, "an old scan held open by another program doesn't stop the new one"); }
            Growth.Save(Mk(now.AddMinutes(9), (@"C:\pagefile.sys", G)), true); Is(Growth.All().Count == 2, "repeat scans in one session replace each other, and the older start stays"); for (int i = 1; i < 100; i++) Growth.Save(Mk(now.AddDays(i), (@"C:\pagefile.sys", G)), true); Is(Growth.All().Count is > 60 and < 68, "old scans are thinned out: " + Growth.All().Count); Is(Growth.Baselines(now.AddDays(99).AddHours(2), true).Count == 4, "offers last time, a day, a week and a month");
        }
    }

    /// Turns made-up startup entries off and on. Real entries are only read.
    static class StartTest
    {
        public static int Run(string report)
        {
            var log = new List<string>(); void Is(bool ok, string s) => log.Add((ok ? "PASS  " : "FAIL  ") + s); var id = "ClrTest-" + Guid.NewGuid().ToString("N").Substring(0, 6); const string AP = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\", RUN = @"Software\Microsoft\Windows\CurrentVersion\Run", ST = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData\";
            var lnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), id + ".cmd"); dynamic folder = null;
            try
            {
                var apps = AppStore.Desktop(); apps.AddRange(AppStore.Store()); foreach (var i in Startup.List(apps)) log.Add($"      {(i.On ? "on " : "off")} {i.Kind,-6} {i.Name} | {i.Publisher} | {i.Note}{(i.Locked != null ? " LOCKED" : "")}{(i.Caution ? " (asks first)" : "")}");
                using (var k = Registry.CurrentUser.CreateSubKey(RUN)) k.SetValue(id, "\"" + typeof(StartTest).Assembly.Location + "\" --nothing"); File.WriteAllText(lnk, "@rem test\r\n"); var l = Startup.List(new()); byte[] B(string s, string n) { using var k = Registry.CurrentUser.OpenSubKey(AP + s); return k?.GetValue(n) as byte[]; }
                foreach (var (it, s) in new[] { (l.FirstOrDefault(i => i.Value == id), "Run"), (l.FirstOrDefault(i => i.Value == id + ".cmd"), "StartupFolder") })
                {
                    Is(it != null && it.On, s + ": new entry is listed as on"); var e = Startup.Set(it, false); var v = B(s, it.Value); Is(e == null && v?.Length == 12 && v[0] == 3 && Math.Abs((DateTime.UtcNow - DateTime.FromFileTimeUtc(BitConverter.ToInt64(v, 4))).TotalMinutes) < 2, s + ": off is written the way Task Manager writes it: " + BitConverter.ToString(v ?? new byte[0])); Is(!Startup.List(new()).First(i => i.Value == it.Value).On, s + ": and reads back as off");
                    e = Startup.Set(it, true); v = B(s, it.Value); Is(e == null && v[0] == 2 && v.Skip(1).All(x => x == 0) && Startup.List(new()).First(i => i.Value == it.Value).On, s + ": back on");
                }
                using (var k = Registry.CurrentUser.OpenSubKey(RUN)) Is(k.GetValue(id) != null && File.Exists(lnk), "the entries themselves are never deleted");
                var fam = "ClrTest_" + id; using (var k = Registry.CurrentUser.CreateSubKey(ST + fam + @"\T")) k.SetValue("State", 2, RegistryValueKind.DWord); var si = new StartItem { Kind = StartKind.Store, Family = fam, TaskId = "T", On = true }; Is(Startup.Set(si, false) == null && !si.On, "Store: off"); using (var k = Registry.CurrentUser.OpenSubKey(ST + fam + @"\T")) Is((int)k.GetValue("State") == 1 && k.GetValueKind("LastDisabledTime") == RegistryValueKind.QWord, "Store: written as turned off by the person"); Is(Startup.Set(si, true) == null && si.On, "Store: back on"); Registry.CurrentUser.DeleteSubKeyTree(ST + fam);
                dynamic sch = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")); sch.Connect(); folder = sch.GetFolder("\\"); dynamic d = sch.NewTask(0); dynamic ac = d.Actions.Create(0); ac.Path = "cmd.exe"; ac.Arguments = "/c rem"; folder.RegisterTaskDefinition(id, d, 6, null, null, 3, null);
                var ti = new StartItem { Kind = StartKind.Task, TaskPath = "\\" + id, On = true }; Is(Startup.Set(ti, false) == null && !(bool)folder.GetTask(id).Enabled, "Task: off"); Is(Startup.Set(ti, true) == null && (bool)folder.GetTask(id).Enabled, "Task: back on");
            }
            catch (Exception e) { Is(false, "threw " + e); }
            finally
            {
                try { folder?.DeleteTask(id, 0); } catch { } try { File.Delete(lnk); } catch { } using (var k = Registry.CurrentUser.OpenSubKey(RUN, true)) k?.DeleteValue(id, false); foreach (var (s, n) in new[] { ("Run", id), ("StartupFolder", id + ".cmd") }) using (var k = Registry.CurrentUser.OpenSubKey(AP + s, true)) k?.DeleteValue(n, false); try { Registry.CurrentUser.DeleteSubKeyTree(ST + "ClrTest_" + id, false); } catch { }
            }
            log.Add(log.Any(x => x.StartsWith("FAIL")) ? "SOME FAILED" : "ALL PASSED"); File.WriteAllLines(report, log); return 0;
        }
    }
}
#endif
