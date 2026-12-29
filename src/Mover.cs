using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace ClearDrive
{
    /// One folder that lives on another drive, with a link left in its old place.
    public sealed class Moved { public string Src { get; set; } public string Dest { get; set; } public string Sddl { get; set; } public long Size { get; set; } public DateTime When { get; set; } }
    /// The move in progress. Written before each step, so a power cut can always be undone or finished.
    public sealed class MoveJob { public string Src { get; set; } public string Dest { get; set; } public string Stage { get; set; } public string Sddl { get; set; } public long Size { get; set; } public bool Back { get; set; } }
    public sealed class MoveBook { public List<Moved> Moved { get; set; } = new(); public MoveJob Job { get; set; } }

    sealed class MoveError : Exception { public MoveError(string s) : base(s) { } }

    /// Moves a folder to another drive: copy, compare every byte, swap in a link, and only then delete the original.
    static class Mover
    {
        public const string RootName = "ClearDrive moved", OLD = ".cleardrive-old", NEW = ".cleardrive-new";
        public static long Reserve = 2L << 30;
        static string dir; public static string BookDir { get => dir ??= Ui.Prefs.Dir; set { dir = value; book = null; } }
        static MoveBook book; static readonly object gate = new();
        static string BookFile => Path.Combine(BookDir, "moved folders.json");
        /// Test hook: throwing Crash here stands in for a power cut.
        public static Action<string> Fault = _ => { }; public sealed class Crash : Exception { }

        // ------------------------------------------------------------ records
        static MoveBook Book
        {
            get
            {
                lock (gate)
                {
                    if (book != null) return book;
                    if (!File.Exists(BookFile)) return book = new MoveBook();
                    // An unreadable list must stop moves instead of being replaced by an empty one.
                    try { return book = new JavaScriptSerializer().Deserialize<MoveBook>(File.ReadAllText(BookFile)) ?? throw new Exception("empty"); }
                    catch (Exception e) { throw new MoveError("ClearDrive can't read its list of moved folders (" + BookFile + "): " + e.Message); }
                }
            }
        }
        static void Save()
        {
            lock (gate)
            {
                var t = BookFile + ".tmp"; var b = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(book));
                // Antivirus can hold the list for a moment. Giving up on the first refusal would leave a move half recorded.
                for (int i = 0; ; i++)
                    try
                    {
                        using (var f = new FileStream(t, FileMode.Create, FileAccess.Write, FileShare.None)) { f.Write(b, 0, b.Length); f.Flush(true); }
                        if (File.Exists(BookFile)) File.Replace(t, BookFile, null); else File.Move(t, BookFile); break;
                    }
                    catch (Exception e) when (i < 50 && (e is IOException || e is UnauthorizedAccessException)) { Thread.Sleep(100); }
            }
        }
        public static List<Moved> All { get { try { lock (gate) return Book.Moved.ToList(); } catch { return new List<Moved>(); } } }
        public static bool Pending { get { try { return Book.Job != null; } catch { return false; } } }
        /// The record for this exact folder, or null.
        public static Moved At(string p) => All.FirstOrDefault(m => Fs.Same(m.Src, p));
        /// A moved folder at or inside this path. Deleting the path would strand its files on the other drive.
        public static Moved Inside(string p) => All.FirstOrDefault(m => Fs.Within(m.Src, p));
        public static bool IsLink(string p) { var a = Native.GetFileAttributesW(Fs.Long(p)); return a != 0xFFFFFFFF && (a & Native.ATTR_REPARSE) != 0; }
        static bool IsRealDir(string p) => Fs.DirExists(p) && !IsLink(p);

        /// Null when the link and its files are both fine, otherwise what is wrong.
        public static string Trouble(Moved m)
        {
            try { if (!new DriveInfo(m.Dest.Substring(0, 1)).IsReady) return "Drive " + m.Dest.Substring(0, 2) + " isn't connected. Connect it to use this folder."; } catch { return "Its drive isn't connected."; }
            if (!Fs.DirExists(m.Dest)) return "Its files are gone from " + m.Dest + ".";
            if (!Fs.Exists(m.Src)) return "The link on drive C is gone. The files are still in " + m.Dest + ".";
            return IsLink(m.Src) ? null : "An app made a new folder in the old place. The moved files are still in " + m.Dest + ".";
        }

        // ------------------------------------------------------------ what can be moved, and where to
        public sealed class Target { public string Root; public long Free, Total; public string Name => Root.Substring(0, 2); }
        public static List<Target> Targets()
        {
            var l = new List<Target>();
            foreach (var d in DriveInfo.GetDrives())
                try { if (d.DriveType == DriveType.Fixed && d.IsReady && d.DriveFormat == "NTFS" && !Fs.Same(d.Name, Guard.Sys) && !IsUsb(d.Name)) l.Add(new Target { Root = d.Name, Free = d.TotalFreeSpace, Total = d.TotalSize }); } catch { }
            return l.OrderByDescending(t => t.Free).ToList();
        }
        /// USB drives get unplugged, and then the moved app stops working.
        static bool IsUsb(string root)
        {
            using var h = Native.CreateFileW(@"\\.\" + root.Substring(0, 2), 0, Native.SHARE_ALL, IntPtr.Zero, Native.OPEN_EXISTING, 0, IntPtr.Zero); if (h.IsInvalid) return false;
            var q = new byte[12]; var o = new byte[1024]; return Native.DeviceIoControl(h, 0x2D1400, q, q.Length, o, o.Length, out var n, IntPtr.Zero) && n >= 32 && BitConverter.ToInt32(o, 28) == 7;
        }

        static List<string> services; static DateTime servicesAt;
        /// Services and drivers start before anyone signs in and expect their files in place.
        static bool HasService(string p)
        {
            if (services == null || (DateTime.Now - servicesAt).TotalMinutes > 5)
            {
                var l = new List<string>();
                using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services")) foreach (var n in k.GetSubKeyNames())
                    try { using var s = k.OpenSubKey(n); if (s?.GetValue("ImagePath") is string i) l.Add(i.Replace('/', '\\')); using var pr = s?.OpenSubKey("Parameters"); if (pr?.GetValue("ServiceDll") is string d) l.Add(d); } catch { }
                services = l; servicesAt = DateTime.Now;
            }
            return services.Any(s => s.IndexOf(p + "\\", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        /// Quick reason this folder has to stay on drive C, or null.
        public static string Blocked(string path)
        {
            var p = Fs.Clean(path); var g = Guard.Blocked(p); if (g != null) return g;
            if (!Fs.Within(p, Guard.Sys)) return "It isn't on drive C.";
            if (!IsRealDir(p)) return "Only whole folders can be moved.";
            if (!Fs.Same(Fs.Clean(Fs.RealPath(p) ?? ""), p)) return "It's already stored somewhere else.";
            if (Fs.Within(p, Path.Combine(Guard.Local, "Temp"))) return "Temporary files are better cleared than moved.";
            if (Fs.Within(Fs.Clean(BookDir), p)) return "ClearDrive keeps its own data in here.";
            if (Regex.IsMatch(Path.GetFileName(p), @"^(OneDrive.*|Dropbox.*|Google Drive|My Drive|iCloud ?Drive|iCloudPhotos|MEGA|MEGAsync|Box)$", RegexOptions.IgnoreCase)) return "A sync app manages this folder. Change its location in that app's settings.";
            if (HasService(p)) return "A Windows service or driver runs from this folder.";
            return null;
        }

        /// Name of a program running from this folder, or null.
        static string Running(string p)
        {
            foreach (var pr in Process.GetProcesses())
                using (pr) try { var sb = new StringBuilder(1024); int n = 1024; using var h = Native.OpenProcess(0x1000, false, pr.Id); if (!h.IsInvalid && Native.QueryFullProcessImageNameW(h, 0, sb, ref n) && Fs.Within(sb.ToString(), p)) return pr.ProcessName; } catch { }
            return null;
        }

        struct Item { public bool Dir; public long Length; }
        /// Every file and folder inside, or a MoveError when something in there can't be moved faithfully.
        static Dictionary<string, Item> Manifest(string root, CancellationToken ct)
        {
            var m = new Dictionary<string, Item>(StringComparer.OrdinalIgnoreCase); var st = new Stack<string>(); st.Push(""); var l = new List<Entry>();
            while (st.Count > 0)
            {
                ct.ThrowIfCancellationRequested(); var rel = st.Pop(); var d = rel == "" ? root : root + "\\" + rel;
                if (!Fs.List(d, l)) throw new MoveError("Windows won't let ClearDrive read " + d + ".");
                foreach (var e in l)
                {
                    var r = rel == "" ? e.Name : rel + "\\" + e.Name;
                    if (e.IsReparse) throw new MoveError(e.IsLink ? "It contains a link to another place (" + r + "), so moving it could break something." : "Some of its files are stored online (" + r + "). Change its location in the app that syncs it.");
                    if ((e.Attr & 0x4000) != 0) throw new MoveError("It contains files encrypted by Windows (" + r + ").");
                    if ((e.Attr & 0x401000) != 0) throw new MoveError("Some of its files are stored online (" + r + ").");
                    m[r] = new Item { Dir = e.IsDir, Length = e.IsDir ? 0 : e.Length }; if (e.IsDir) st.Push(r);
                }
            }
            return m;
        }

        // ------------------------------------------------------------ building blocks
        static bool Rename(string a, string b, int tries = 16)
        {
            // Search and antivirus hold folders open for a moment, so one refusal means little.
            for (int i = 0; i < tries; i++) { if (Native.MoveFileExW(Fs.Long(a), Fs.Long(b), 0)) return true; Thread.Sleep(250); }
            return false;
        }

        static void Copy(string from, string to, long total, Action<double, string> tick, CancellationToken ct)
        {
            long seen = 0, last = 0; var name = Path.GetFileName(from.EndsWith(OLD) ? from.Substring(0, from.Length - OLD.Length) : from);
            int rc = Shell.Run(Shell.Sys32("robocopy.exe"), "\"" + from + "\" \"" + to + "\" /E /COPY:DAT /DCOPY:DAT /R:1 /W:1 /XJ /BYTES /NP /NDL /NJH /NJS /NC", out var o, ct, line =>
            {
                // Each line starts with the file's size. It's printed as the copy of that file begins.
                var m = Regex.Match(line, @"^\s*(\d+)\s"); if (!m.Success) return; seen += last; last = long.Parse(m.Groups[1].Value); tick(0.6 * Math.Min(1, (double)seen / Math.Max(1, total)), "Copying. " + Fmt.Size(seen) + " of " + Fmt.Size(total));
            }, 86400, true);
            ct.ThrowIfCancellationRequested();
            if (rc < 0 || rc >= 8) { var line = o.Split('\n').FirstOrDefault(x => x.Contains("ERROR ")); throw new MoveError("Some files couldn't be copied" + (line != null ? " (" + Regex.Replace(line.Trim(), @"^\S+ \S+ (?=ERROR)", "") + ")" : "") + ". Close the apps that use this folder and try again."); }
        }

        /// Gives every copied item the exact permissions of its original, and its owner when Windows allows that.
        static void Permissions(string from, string to, Dictionary<string, Item> man, CancellationToken ct)
        {
            if (Shell.IsAdmin) Native.SetPrivilege("SeRestorePrivilege", true);
            try
            {
                var b = new byte[4096];
                foreach (var rel in man.Keys.Select(k => "\\" + k).Concat(new[] { "" }))
                {
                    ct.ThrowIfCancellationRequested(); string a = Fs.Long(from + rel), z = Fs.Long(to + rel);
                    bool Get(uint what) { if (Native.GetFileSecurityW(a, what, b, b.Length, out int need)) return true; if (need <= b.Length) return false; b = new byte[need]; return Native.GetFileSecurityW(a, what, b, b.Length, out _); }
                    if (!Get(4) || !Native.SetFileSecurityW(z, 4, b)) throw new MoveError("The permissions of " + (rel == "" ? from : rel.Substring(1)) + " couldn't be copied.");
                    if (Shell.IsAdmin && Get(1)) Native.SetFileSecurityW(z, 1, b);
                }
            }
            finally { if (Shell.IsAdmin) Native.SetPrivilege("SeRestorePrivilege", false); }
        }

        /// Reads both copies in full. Anything missing, extra or different stops the move.
        static Dictionary<string, (long, long, long)> Compare(string a, string b, Dictionary<string, Item> man, long total, Action<double, string> tick, CancellationToken ct)
        {
            var other = Manifest(b, ct); if (other.Count != man.Count) throw new MoveError("The copy doesn't have the same files as the original. An app may have changed the folder meanwhile.");
            var seen = new Dictionary<string, (long, long, long)>(StringComparer.OrdinalIgnoreCase); long done = 0; var x = new byte[1 << 20]; var y = new byte[1 << 20]; var sw = Stopwatch.StartNew();
            tick(0.6, "Checking the copy"); foreach (var kv in man)
            {
                ct.ThrowIfCancellationRequested(); if (!other.TryGetValue(kv.Key, out var q) || q.Dir != kv.Value.Dir || q.Length != kv.Value.Length) throw new MoveError("The copy of " + kv.Key + " doesn't match the original."); if (kv.Value.Dir) continue;
                try
                {
                    using var f = Open(a + "\\" + kv.Key); seen[kv.Key] = State(f); using var g = Open(b + "\\" + kv.Key);
                    if (!Equal(f, g, x, y, n =>
                    {
                        done += n; ct.ThrowIfCancellationRequested(); if (sw.ElapsedMilliseconds > 150) { sw.Restart(); tick(0.6 + 0.37 * Math.Min(1, (double)done / Math.Max(1, total)), "Checking the copy. " + Fmt.Size(done) + " of " + Fmt.Size(total)); }
                    })) throw new MoveError("The copy of " + kv.Key + " doesn't match the original.");
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { throw new MoveError("ClearDrive couldn't check " + kv.Key + ". An app may be using it."); }
            }
            return seen;
        }
        static bool Equal(FileStream f, FileStream g, byte[] x, byte[] y, Action<int> tick) { while (true) { int n = Full(f, x), k = Full(g, y); if (n != k || n > 0 && Native.memcmp(x, y, (IntPtr)n) != 0) return false; if (n == 0) return true; tick(n); } }
        static FileStream Open(string p)
        {
            var h = Native.CreateFileW(Fs.Long(p), 0x80000000, Native.SHARE_ALL, IntPtr.Zero, Native.OPEN_EXISTING, Native.BACKUP_SEMANTICS | 0x08000000, IntPtr.Zero);
            if (h.IsInvalid) { h.Dispose(); throw new IOException(p); }
            return new FileStream(h, FileAccess.Read, 1);
        }
        static int Full(FileStream f, byte[] b) { int n = 0, k; while (n < b.Length && (k = f.Read(b, n, b.Length - n)) > 0) n += k; return n; }

        /// Size, date and change time from the file itself. Folder listings can lag behind. NTFS updates the change time on every write.
        static (long, long, long) State(FileStream f)
        {
            var p = Marshal.AllocHGlobal(40); try { if (!Native.GetFileInformationByHandleEx(f.SafeFileHandle, 0, p, 40)) throw new IOException(); return (f.Length, Marshal.ReadInt64(p, 16), Marshal.ReadInt64(p, 24)); } finally { Marshal.FreeHGlobal(p); }
        }
        /// True when nothing was added, removed or written since the files were compared. Antivirus and search can touch a file without changing it, so anything touched is read again.
        static bool Untouched(string root, string copy, Dictionary<string, Item> man, Dictionary<string, (long, long, long)> seen)
        {
            var now = Manifest(root, default); if (now.Count != man.Count) return false;
            foreach (var k in now) { if (!man.TryGetValue(k.Key, out var m) || m.Dir != k.Value.Dir) return false; if (k.Value.Dir) continue; using var f = Open(root + "\\" + k.Key); if (seen.TryGetValue(k.Key, out var s) && State(f) == s) continue; using var g = Open(copy + "\\" + k.Key); if (!Equal(f, g, new byte[1 << 20], new byte[1 << 20], _ => { })) return false; }
            return true;
        }

        static void Flush(string root) { using var h = Native.CreateFileW(@"\\.\" + root.Substring(0, 2), 0x40000000, Native.SHARE_ALL, IntPtr.Zero, Native.OPEN_EXISTING, 0, IntPtr.Zero); if (!h.IsInvalid) Native.FlushFileBuffers(h); }

        /// A junction: the old path keeps working and every app sees a normal folder.
        static void Link(string at, string to)
        {
            Directory.CreateDirectory(at);
            string sub = @"\??\" + to; var s = Encoding.Unicode.GetBytes(sub); var p = Encoding.Unicode.GetBytes(to); int data = 8 + s.Length + 2 + p.Length + 2; var b = new byte[8 + data];
            BitConverter.GetBytes(0xA0000003u).CopyTo(b, 0); BitConverter.GetBytes((ushort)data).CopyTo(b, 4); BitConverter.GetBytes((ushort)s.Length).CopyTo(b, 10); BitConverter.GetBytes((ushort)(s.Length + 2)).CopyTo(b, 12); BitConverter.GetBytes((ushort)p.Length).CopyTo(b, 14); s.CopyTo(b, 16); p.CopyTo(b, 16 + s.Length + 2);
            bool ok; using (var h = Native.CreateFileW(Fs.Long(at), 0x40000000, Native.SHARE_ALL, IntPtr.Zero, Native.OPEN_EXISTING, Native.BACKUP_SEMANTICS | Native.OPEN_REPARSE, IntPtr.Zero)) ok = !h.IsInvalid && Native.DeviceIoControl(h, 0x900A4, b, b.Length, null, 0, out _, IntPtr.Zero);
            if (!ok) { Native.RemoveDirectoryW(Fs.Long(at)); throw new MoveError("Windows didn't allow a link in the old place."); }
        }
        /// Removes the link itself. Refuses anything that isn't one.
        static bool Unlink(string p) => !Fs.Exists(p) || IsLink(p) && Native.RemoveDirectoryW(Fs.Long(p));

        static string Sddl(string p) => Directory.GetAccessControl(p, AccessControlSections.Access).GetSecurityDescriptorSddlForm(AccessControlSections.Access);
        /// Other drives usually let anyone change files. The moved folder keeps exactly the permissions it had.
        static void Protect(string dest, string sddl) { var s = new DirectorySecurity(); s.SetSecurityDescriptorSddlForm(sddl, AccessControlSections.Access); s.SetAccessRuleProtection(true, true); Directory.SetAccessControl(dest, s); }

        static string Root(string drive)
        {
            var r = Path.Combine(drive, RootName); bool made = !Directory.Exists(r); Directory.CreateDirectory(r); if (IsLink(r)) throw new MoveError(r + " is a link. Rename it first.");
            if (Shell.IsAdmin)
            {
                var s = new DirectorySecurity(); s.SetAccessRuleProtection(true, false);
                void Give(WellKnownSidType t, FileSystemRights f) => s.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(t, null), f, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
                Give(WellKnownSidType.LocalSystemSid, FileSystemRights.FullControl); Give(WellKnownSidType.BuiltinAdministratorsSid, FileSystemRights.FullControl); Give(WellKnownSidType.BuiltinUsersSid, FileSystemRights.ReadAndExecute); if (made) Directory.SetAccessControl(r, s);
            }
            var note = Path.Combine(r, "Read me.txt"); if (!File.Exists(note)) File.WriteAllText(note, "ClearDrive moved these folders here from drive C to free space.\r\nApps still use them through links in their old places, so don't rename or delete anything here.\r\nTo undo a move, open ClearDrive, go to Move, and press Move back.\r\n");
            return r;
        }

        static string Free(string p) { var q = p; for (int i = 2; Fs.Exists(q); i++) q = p + " (" + i + ")"; return q; }
        static long Space(string p) => new DriveInfo(p.Substring(0, 1)).AvailableFreeSpace;
        static void Stage(string s) { Book.Job.Stage = s; Save(); }
        /// Drops the empty folders that led to a moved folder.
        static void Tidy(string dest) { for (var d = Path.GetDirectoryName(dest); d != null && Path.GetFileName(d) != RootName && d.IndexOf("\\" + RootName + "\\", StringComparison.OrdinalIgnoreCase) >= 0; d = Path.GetDirectoryName(d)) if (!Native.RemoveDirectoryW(Fs.Long(d))) break; }

        // ------------------------------------------------------------ the moves
        static int busy;
        static string Guarded(Action work)
        {
            if (Interlocked.Exchange(ref busy, 1) == 1) return "Another move is running.";
            try
            {
                if (Book.Job != null) { var left = RecoverCore(); if (Book.Job != null) return left ?? "An earlier move isn't finished."; }
                try { work(); return null; }
                catch (Crash) { throw; }
                catch (Exception e)
                {
                    // Undo and power-cut recovery are the same code, so both leave the folder where it was.
                    string more = null; try { if (book?.Job != null) more = RecoverCore(); } catch (Exception x) { more = x.Message; }
                    // Past the switch, recovery completes the move instead of undoing it, so the person hears that it worked.
                    if (Book.Job == null ? more?.StartsWith("Finished") == true : Book.Job.Stage == "clean") return null;
                    var why = e is OperationCanceledException ? "Stopped." : e.Message; return Book.Job == null ? why + " Nothing was changed." : why + " " + more;
                }
            }
            catch (MoveError e) { return e.Message; }
            finally { busy = 0; }
        }

        /// Returns a problem to show, or null when the folder now lives on the other drive.
        public static string Move(string path, string drive, Action<double, string> tick, CancellationToken ct) => Guarded(() =>
        {
            var src = Fs.Clean(path); var why = Blocked(src); if (why != null) throw new MoveError(why);
            var run = Running(src); if (run != null) throw new MoveError(run + " is running from this folder. Close it and try again.");
            tick(0, "Looking inside"); var man = Manifest(src, ct); long total = man.Values.Sum(i => i.Length);
            if (Space(drive) < total + Reserve) throw new MoveError("Drive " + drive.Substring(0, 2) + " has " + Fmt.Size(Space(drive)) + " free and this needs " + Fmt.Size(total + Reserve) + ".");
            var old = src + OLD; if (Fs.Exists(old)) throw new MoveError(old + " is in the way. It may be from an earlier move, so check it first.");
            var dest = Free(Path.Combine(drive, RootName) + "\\" + src.Substring(3)); if (dest.Length > 200) throw new MoveError("Its path is too long to move.");
            Root(drive); Book.Job = new MoveJob { Src = src, Dest = dest, Sddl = Sddl(src), Size = total, Stage = "copy" }; Save();
            // A folder can only be renamed when nothing inside is open, which makes this a full in-use check.
            if (!Rename(src, old)) throw new MoveError("An app or an open File Explorer window is using this folder. Close it and try again.");
            Fault("tried"); if (!Rename(old, src, 40)) throw new MoveError("Windows didn't give the folder its name back.");
            Directory.CreateDirectory(dest); Fault("copy"); Copy(src, dest, total, tick, ct); Permissions(src, dest, man, ct); Protect(dest, Book.Job.Sddl); Fault("copied");
            var seen = Compare(src, dest, man, total, tick, ct); Flush(dest); ct.ThrowIfCancellationRequested();
            tick(0.98, "Switching over"); Stage("swap"); if (!Rename(src, old)) throw new MoveError("An app opened this folder during the move. Close it and try again.");
            Fault("renamed"); if (!Untouched(old, dest, man, seen)) throw new MoveError("An app changed files in this folder during the move. Close it and try again.");
            Link(src, dest); Fault("linked"); var at = Native.GetFileAttributesW(Fs.Long(old)); if ((at & 6) != 0) Native.SetFileAttributesW(Fs.Long(src), at & 0x27);
            if (!Fs.Same(Fs.Clean(Fs.RealPath(src) ?? ""), dest) || Manifest(src, default).Count != man.Count) { Unlink(src); throw new MoveError("The link didn't work."); }
            Finish();
        });

        /// Copies a moved folder back to drive C and removes the link.
        public static string Back(Moved r, Action<double, string> tick, CancellationToken ct) => Guarded(() =>
        {
            var bad = Trouble(r); if (bad != null) throw new MoveError(bad); if (!Fs.Same(Fs.Clean(Fs.RealPath(r.Src) ?? ""), r.Dest)) throw new MoveError("The link in the old place points somewhere else now.");
            var run = Running(r.Dest); if (run != null) throw new MoveError(run + " is running from this folder. Close it and try again.");
            tick(0, "Looking inside"); var man = Manifest(r.Dest, ct); long total = man.Values.Sum(i => i.Length); if (Space(r.Src) < total + Reserve) throw new MoveError("Drive C has " + Fmt.Size(Space(r.Src)) + " free and this needs " + Fmt.Size(total + Reserve) + ".");
            string fresh = r.Src + NEW, old = r.Dest + OLD; if (Fs.Exists(fresh) || Fs.Exists(old)) throw new MoveError("Files from an earlier move are in the way: " + (Fs.Exists(fresh) ? fresh : old));
            Book.Job = new MoveJob { Src = r.Src, Dest = r.Dest, Sddl = r.Sddl, Size = total, Stage = "copy", Back = true }; Save();
            if (!Rename(r.Dest, old)) throw new MoveError("An app or an open File Explorer window is using this folder. Close it and try again."); Fault("tried"); if (!Rename(old, r.Dest, 40)) throw new MoveError("Windows didn't give the folder its name back.");
            Directory.CreateDirectory(fresh); Fault("copy"); Copy(r.Dest, fresh, total, tick, ct); Permissions(r.Dest, fresh, man, ct); var s = new DirectorySecurity(); s.SetSecurityDescriptorSddlForm(r.Sddl, AccessControlSections.Access); Directory.SetAccessControl(fresh, s); Fault("copied");
            var seen = Compare(r.Dest, fresh, man, total, tick, ct); Flush(fresh); ct.ThrowIfCancellationRequested();
            tick(0.98, "Switching over"); Stage("swap"); if (!Rename(r.Dest, old)) throw new MoveError("An app opened this folder during the move. Close it and try again."); Fault("renamed");
            if (!Untouched(old, fresh, man, seen)) throw new MoveError("An app changed files in this folder during the move. Close it and try again.");
            if (!Unlink(r.Src)) throw new MoveError("Windows didn't remove the link."); Fault("unlinked"); if (!Rename(fresh, r.Src, 40)) throw new MoveError("Windows didn't put the folder back in place."); Fault("placed");
            Finish();
        });

        /// Both copies are proven equal and the right one is in place, so the spare can go.
        static void Finish()
        {
            var j = Book.Job;
            if (j.Stage != "clean")
            {
                Book.Moved.RemoveAll(m => Fs.Same(m.Src, j.Src)); if (!j.Back) Book.Moved.Add(new Moved { Src = j.Src, Dest = j.Dest, Sddl = j.Sddl, Size = j.Size, When = DateTime.Now });
                Stage("clean");
            }
            Fault("clean"); var spare = (j.Back ? j.Dest : j.Src) + OLD; Wipe(spare); if (j.Back) Tidy(j.Dest);
            if (!Fs.Exists(spare)) { Book.Job = null; Save(); }
        }

        static void Wipe(string p)
        {
            if (!Fs.Exists(p)) return; bool ours = p.EndsWith(OLD) || p.EndsWith(NEW) || p.IndexOf("\\" + RootName + "\\", StringComparison.OrdinalIgnoreCase) >= 0; if (!ours || IsLink(p)) throw new MoveError("ClearDrive won't delete " + p + ".");
            if (Shell.IsAdmin) Native.SetPrivilege("SeRestorePrivilege", true); try { Deleter.Tree(p); } finally { if (Shell.IsAdmin) Native.SetPrivilege("SeRestorePrivilege", false); }
        }

        /// Undoes or completes a move that was cut short. Returns what happened, or null when there was nothing to do.
        public static string Recover() { if (Interlocked.Exchange(ref busy, 1) == 1) return null; try { return Book.Job == null ? null : RecoverCore(); } catch (Exception e) { return e.Message; } finally { busy = 0; } }

        static string RecoverCore()
        {
            var j = Book.Job; var name = Path.GetFileName(j.Src); string Clear(string s) { Book.Job = null; Save(); return s; }
            try { if (!new DriveInfo(j.Dest.Substring(0, 1)).IsReady) return "Connect drive " + j.Dest.Substring(0, 2) + " so ClearDrive can finish moving " + name + "."; } catch { return "The drive for " + name + " isn't connected."; }
            bool link = IsLink(j.Src), real = IsRealDir(j.Src);
            if (!j.Back)
            {
                var old = j.Src + OLD; bool hasOld = Fs.Exists(old);
                if (j.Stage == "clean" || link && j.Stage == "swap" && Fs.DirExists(j.Dest)) { if (!link && !real && Fs.DirExists(j.Dest)) Link(j.Src, j.Dest); Finish(); return Book.Job == null ? "Finished moving " + name + " to " + j.Dest.Substring(0, 2) + "." : "Some old files of " + name + " are still in use: " + old + ". ClearDrive removes them next time it starts."; }
                // From here on the original is complete, either in place or under its temporary name.
                if (link) Unlink(j.Src);
                if (hasOld)
                {
                    if (real && !Native.RemoveDirectoryW(Fs.Long(j.Src))) return "An app made a new " + name + " folder during the move. Your original files are safe in " + old + ". Move them back by hand, then restart ClearDrive.";
                    if (!Rename(old, j.Src, 40)) return "Your files are safe in " + old + ", but an app is blocking " + j.Src + ". Restart the PC and open ClearDrive again.";
                }
                else if (!real) return "ClearDrive can't find " + j.Src + ". Look for your files in " + j.Dest + ".";
                Wipe(j.Dest); Tidy(j.Dest); return Clear("The move of " + name + " didn't finish, so it was undone.");
            }
            string fresh = j.Src + NEW, spare = j.Dest + OLD;
            if (j.Stage == "clean" || j.Stage == "swap" && real && !Fs.Exists(fresh)) { Finish(); return Book.Job == null ? "Finished moving " + name + " back to drive C." : "Some old files of " + name + " are still in use: " + spare + "."; }
            if (j.Stage == "swap" && !link && !real && Fs.Exists(fresh)) { if (!Rename(fresh, j.Src, 40)) return "Your files are safe in " + fresh + ". Restart the PC and open ClearDrive again."; Finish(); return "Finished moving " + name + " back to drive C."; }
            if (!Fs.Exists(j.Dest) && Fs.Exists(spare) && !Rename(spare, j.Dest, 40)) return "Your files are safe in " + spare + ". Restart the PC and open ClearDrive again.";
            if (!Fs.DirExists(j.Dest)) return "ClearDrive can't find " + j.Dest + ".";
            if (!link && !real) Link(j.Src, j.Dest); Wipe(fresh); return Clear("Moving " + name + " back didn't finish, so it stays on " + j.Dest.Substring(0, 2) + ".");
        }

        /// Forgets a folder whose files on the other drive are gone, and removes the link that led there.
        public static void Forget(string dest) { lock (gate) foreach (var m in Book.Moved.Where(m => Fs.Same(m.Dest, dest)).ToList()) { if (Fs.DirExists(m.Dest)) continue; if (IsLink(m.Src)) Unlink(m.Src); Book.Moved.Remove(m); Save(); Tidy(m.Dest); } }
    }
}
