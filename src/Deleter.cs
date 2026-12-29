using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace ClearDrive
{
    /// Decides what may be touched. Every deletion in the app passes through here.
    static class Guard
    {
        static string Env(Environment.SpecialFolder f) => Fs.Clean(Environment.GetFolderPath(f));
        public static readonly string Win = Env(Environment.SpecialFolder.Windows);
        public static readonly string Sys = Win.Substring(0, 3);
        public static readonly string PF = Fs.Clean(Environment.GetEnvironmentVariable("ProgramW6432") ?? Sys + "Program Files");
        public static readonly string PF86 = Fs.Clean(Environment.GetEnvironmentVariable("ProgramFiles(x86)") ?? Sys + "Program Files (x86)");
        public static readonly string PData = Env(Environment.SpecialFolder.CommonApplicationData);
        public static readonly string Home = Env(Environment.SpecialFolder.UserProfile);
        public static readonly string Local = Env(Environment.SpecialFolder.LocalApplicationData);
        public static readonly string Roaming = Env(Environment.SpecialFolder.ApplicationData);
        public static readonly string LocalLow = Path.Combine(Path.GetDirectoryName(Local), "LocalLow");

        /// Nothing inside these can be deleted by hand.
        static readonly string[] Sealed = new[]
        {
            Win, Sys + "Recovery", Sys + "System Volume Information", Sys + "Boot", Sys + "EFI", Sys + "$Recycle.Bin", Sys + "Documents and Settings",
            Path.Combine(PF, "WindowsApps"), Path.Combine(PF, "ModifiableWindowsApps"), Path.Combine(PF, "Common Files"), Path.Combine(PF86, "Common Files"),
            Path.Combine(PData, "Microsoft"), Path.Combine(PData, "Package Cache"), Path.Combine(PData, "Packages"),
            Path.Combine(Local, "Packages"), Path.Combine(Local, "Microsoft"), Path.Combine(Roaming, "Microsoft"), Path.Combine(LocalLow, "Microsoft"),
        }.Concat(new[] { "Windows Defender", "Windows Defender Advanced Threat Protection", "Windows NT", "Windows Mail", "Windows Security", "WindowsPowerShell", "Internet Explorer", "Windows Media Player", "Windows Photo Viewer", "Windows Sidebar", "Microsoft\\Edge", "Microsoft\\EdgeWebView", "Microsoft\\EdgeCore", "Microsoft\\EdgeUpdate", "dotnet" }
            .SelectMany(x => new[] { Path.Combine(PF, x), Path.Combine(PF86, x) })).ToArray();

        /// These stay, though things inside them may go.
        static readonly string[] Roots = new[] { PF, PF86, PData, Sys + "Users", Home, Local, Roaming, LocalLow, Path.GetDirectoryName(Local), Path.Combine(Local, "Programs"), Path.Combine(Local, "Temp"),
            Path.Combine(Home, "Downloads"), Path.Combine(Home, "OneDrive"), Path.Combine(Home, "Saved Games"), Path.Combine(Home, "Links"), Path.Combine(Home, "Favorites"), Path.Combine(Home, "Contacts"), Path.Combine(Home, "Searches"),
            Path.Combine(Home, "Desktop"), Path.Combine(Home, "Documents"), Path.Combine(Home, "Pictures"), Path.Combine(Home, "Music"), Path.Combine(Home, "Videos"),
            Path.Combine(Sys + "Users", "Public"), Path.Combine(Sys + "Users", "Default"), Path.Combine(Sys + "Users", "All Users") }
            .Concat(new[] { Environment.SpecialFolder.Desktop, Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.MyMusic, Environment.SpecialFolder.MyVideos }
                .Select(Env)).Where(p => p != null).ToArray();

        static readonly HashSet<string> RootFiles = new(StringComparer.OrdinalIgnoreCase) { "pagefile.sys", "swapfile.sys", "hiberfil.sys", "bootmgr", "BOOTNXT", "DumpStack.log.tmp", "NTUSER.DAT" };

        /// Folders in the root of any other drive that belong to Windows, to another copy of it, or to the Store.
        static readonly HashSet<string> SealedOnAny = new(StringComparer.OrdinalIgnoreCase) { "$Recycle.Bin", "System Volume Information", "Recovery", "Boot", "EFI", "$WinREAgent", "$Windows.~BT", "$Windows.~WS", "Windows", "WindowsApps", "WpSystem", "WUDownloadCache", "MSOCache" };
        /// These stay on other drives too, though things inside them may go.
        static readonly HashSet<string> RootsOnAny = new(StringComparer.OrdinalIgnoreCase) { "Program Files", "Program Files (x86)", "ProgramData", "Users", "Documents and Settings" };

        static string CheckOther(string p)
        {
            var parts = p.Substring(3).Split('\\');
            if (SealedOnAny.Contains(parts[0])) return Fs.Same(parts[0], "$Recycle.Bin") ? "Empty this drive's Recycle Bin from the Drives page instead." : "Windows manages this folder. Deleting it by hand can break things.";
            if (!RootsOnAny.Contains(parts[0])) return null;
            if (parts.Length == 1) return "Windows or your apps expect this folder to exist. Open it and pick items inside instead.";
            return new[] { "WindowsApps", "ModifiableWindowsApps", "Common Files" }.Any(s => Fs.Same(s, parts[1])) ? "Windows manages the apps in this folder. Uninstall them from Apps." : null;
        }

        /// Reason the path must not be deleted by hand, or null when it may be.
        /// Removing an uninstalled app's files may include the exact folder ClearDrive moved for it (movedToo). Nothing else may.
        public static string Blocked(string path, bool movedToo = false)
        {
            var p = Fs.Clean(path);
            if (p == null || p.Length <= 3) return "This is a whole drive, not something to delete.";
            var why = Check(p); if (why != null) return why;
            // The other drive holds the only copy of a moved folder.
            foreach (var d in Mover.All)
            {
                if (Fs.Within(d.Dest, p) && !(movedToo && Fs.Same(d.Dest, p))) return "ClearDrive stores " + d.Src + " here, and this is the only copy. Use Move back on the Move page first.";
                if (Fs.Within(p, d.Dest) && !Fs.Same(p, d.Dest) && Check(d.Src + p.Substring(d.Dest.Length)) is string w) return w;
            }
            // Deleting the link would leave the files stranded on the other drive.
            var m = Mover.Inside(p); if (m != null) return "ClearDrive moved " + (Fs.Same(m.Src, p) ? "this folder" : Path.GetFileName(m.Src) + ", which belongs in here,") + " to " + m.Dest.Substring(0, 2) + ". Use Move back on the Move page first.";
            // The same rules apply to wherever the path really leads.
            var parent = Path.GetDirectoryName(p); var real = Fs.RealPath(parent);
            if (real == null) return "Windows won't let ClearDrive open this location.";
            var rp = Fs.Clean(real.TrimEnd('\\') + "\\" + Path.GetFileName(p));
            return Fs.Same(rp, p) ? null : Check(rp ?? "");
        }

        static string Check(string p)
        {
            if (p.Length <= 3) return "This is a whole drive, not something to delete.";
            foreach (var s in Sealed)
            {
                if (Fs.Within(p, s)) return Fs.Within(p, Win) ? "Windows needs this to run. Use Cleanup to clear the parts that are safe." : "Windows or an app manages this folder. Deleting it by hand can break things.";
                if (Fs.Within(s, p)) return "This folder contains files Windows needs.";
            }
            foreach (var r in Roots) if (Fs.Within(r, p)) return "Windows expects this folder to exist. Open it and pick items inside instead.";
            if (!Fs.Within(p, Sys) && CheckOther(p) is string other) return other;
            if (RootFiles.Contains(Path.GetFileName(p)) || Path.GetFileName(p).StartsWith("NTUSER.", StringComparison.OrdinalIgnoreCase)) return "Windows is using this file.";
            var exe = Path.GetDirectoryName(typeof(Guard).Assembly.Location);
            if (Fs.Within(exe, p)) return "ClearDrive is running from here.";
            return null;
        }

        /// A cleanup root must be a real folder on the system drive, reached without passing through any link.
        public static string CleanRootBlocked(string path)
        {
            var p = Fs.Clean(path);
            if (p == null || p.Length <= 3 || p.Count(c => c == '\\') < 1) return "not a folder";
            if (!Fs.DirExists(p)) return "missing";
            foreach (var r in Roots) if (Fs.Within(r, p) && !Fs.Same(r, Path.Combine(Local, "Temp"))) return "protected folder";
            if (new[] { Win, Path.Combine(Win, "System32"), Path.Combine(Win, "WinSxS"), Path.Combine(Win, "Installer") }.Any(s => Fs.Within(s, p))) return "protected folder";
            if (new[] { "System32", "SysWOW64", "WinSxS", "Installer", "servicing", "assembly", "Fonts", "Boot", "INF" }.Any(s => Fs.Within(p, Path.Combine(Win, s)))) return "protected folder";
            var real = Fs.RealPath(p);
            if (real == null) return "can't be opened";
            if (!Fs.Same(Fs.Clean(real), p)) return "stored at " + real;
            return null;
        }
    }

    sealed class CleanTarget
    {
        public string Path, Label;
        /// Wildcard on file names in this folder only. Null clears everything inside.
        public string Mask;
        public int MinAgeHours; public bool RemoveSelf;
        /// Held open by the owning app while it runs.
        public string LockFile;
        public long Size; public int Count;
        public bool InUse()
        {
            if (LockFile == null || !Fs.FileExists(LockFile)) return false;
            try { using (new FileStream(LockFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) return false; }
            catch (IOException) { return true; }
            catch { return true; }
        }
    }

    sealed class DeleteStats
    {
        public long Bytes; public int Files, Skipped; public List<string> SkippedSamples = new();
        public void Skip(string p) { Skipped++; if (SkippedSamples.Count < 50) SkippedSamples.Add(p); }
    }

    static class Deleter
    {
        static bool Match(string name, string mask)
        {
            if (mask == null) return true;
            foreach (var m in mask.Split(';'))
                if (System.Text.RegularExpressions.Regex.IsMatch(name, "^" + System.Text.RegularExpressions.Regex.Escape(m).Replace("\\*", ".*").Replace("\\?", ".") + "$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return true;
            return false;
        }

        /// Adds up exactly what Clear would remove, using the same filters.
        public static void Measure(CleanTarget t, CancellationToken ct = default)
        {
            t.Size = 0; t.Count = 0;
            if (Guard.CleanRootBlocked(t.Path) != null) return;
            Walk(Fs.Clean(t.Path), t, Cutoff(t), null, null, ct, 0);
        }

        public static void Clear(CleanTarget t, DeleteStats st, Action<string> tick, CancellationToken ct = default)
        {
            var bad = Guard.CleanRootBlocked(t.Path);
            if (bad != null) { if (bad != "missing") st.Skip(t.Path + " (" + bad + ")"); return; }
            if (t.InUse()) { st.Skip(t.Path + " (app is running)"); return; }
            var p = Fs.Clean(t.Path);
            Walk(p, t, Cutoff(t), st, tick, ct, 0);
            if (t.RemoveSelf && !ct.IsCancellationRequested) Remove(p, true);
        }

        static long Cutoff(CleanTarget t) => t.MinAgeHours > 0 ? DateTime.UtcNow.AddHours(-t.MinAgeHours).ToFileTimeUtc() : long.MaxValue;

        static void Walk(string dir, CleanTarget t, long cutoff, DeleteStats st, Action<string> tick, CancellationToken ct, int depth)
        {
            if (ct.IsCancellationRequested || depth > 400) return;
            var list = new List<Entry>();
            if (!Fs.List(dir, list) && list.Count == 0) { st?.Skip(dir); return; }
            foreach (var e in list)
            {
                if (ct.IsCancellationRequested) return;
                var p = dir + "\\" + e.Name;
                if (e.IsDir)
                {
                    if (t.Mask != null) continue;
                    if (e.IsLink) { if (st != null && e.Newest < cutoff) { if (!Remove(p, true)) st.Skip(p); } continue; }
                    Walk(p, t, cutoff, st, tick, ct, depth + 1);
                    // Succeeds only when empty, so folders still holding newer or locked files stay.
                    if (st != null && e.Created < cutoff) Remove(p, true);
                }
                else if (e.Newest < cutoff && Match(e.Name, t.Mask))
                {
                    if (st == null) { t.Size += e.Alloc; t.Count++; }
                    else if (Remove(p, false)) { st.Bytes += e.Alloc; st.Files++; if ((st.Files & 63) == 0) tick?.Invoke(p); }
                    else st.Skip(p);
                }
            }
        }

        /// Deletes one entry by handle. Links are removed as links; what they point to is never opened.
        static bool Remove(string path, bool dir)
        {
            using var h = Native.CreateFileW(Fs.Long(path), Native.DELETE | Native.FILE_READ_ATTRIBUTES | 0x100, Native.SHARE_ALL, IntPtr.Zero, Native.OPEN_EXISTING, Native.BACKUP_SEMANTICS | Native.OPEN_REPARSE, IntPtr.Zero);
            var use = h;
            if (h.IsInvalid)
            {
                var h2 = Native.CreateFileW(Fs.Long(path), Native.DELETE | Native.FILE_READ_ATTRIBUTES, Native.SHARE_ALL, IntPtr.Zero, Native.OPEN_EXISTING, Native.BACKUP_SEMANTICS | Native.OPEN_REPARSE, IntPtr.Zero);
                if (h2.IsInvalid) return false;
                use = h2;
            }
            try
            {
                uint flags = 0x1 | 0x2 | 0x10; // delete, POSIX semantics, ignore read-only
                if (Native.SetFileInformationByHandle(use, 21, ref flags, 4)) return true;
                int err = Marshal.GetLastWin32Error();
                if (err != 87 && err != 1 && err != 50) return false;
                var b = new Native.BASIC { Attributes = dir ? 0x10u : 0x80u };
                Native.SetFileInformationByHandle(use, 0, ref b, (uint)Marshal.SizeOf(b));
                uint one = 1; return Native.SetFileInformationByHandle(use, 4, ref one, 4);
            }
            finally { if (use != h) use.Dispose(); }
        }

        /// Removes a whole folder. Only Mover calls this, for copies it made and has checked.
        internal static void Tree(string p) { Walk(p, new CleanTarget { Path = p }, long.MaxValue, new DeleteStats(), null, default, 0); Remove(p, true); }

        /// Items the person picked themselves. Goes to the Recycle Bin unless permanent was chosen.
        public static bool User(string path, bool permanent, IntPtr hwnd, out string error, bool movedToo = false)
        {
            error = Guard.Blocked(path, movedToo);
            if (error != null) return false;
            var p = Fs.Clean(path);
            if (!Fs.Exists(p)) { error = "It's already gone."; return false; }
            if (permanent)
            {
                var a = Native.GetFileAttributesW(Fs.Long(p)); bool ok;
                if ((a & Native.ATTR_DIR) == 0 || (a & Native.ATTR_REPARSE) != 0) ok = Remove(p, (a & Native.ATTR_DIR) != 0);
                else { Walk(p, new CleanTarget { Path = p }, long.MaxValue, new DeleteStats(), null, default, 0); ok = Remove(p, true); }
                if (!ok) error = Fs.DirExists(p) ? "Some files inside are in use, so part of it is still there." : "The file is in use. Close the app that has it open and try again.";
                return ok;
            }
            if (p.Length > 255) { error = "The path is too long for the Recycle Bin. Delete it permanently instead."; return false; }
            var op = new Native.SHFILEOPSTRUCT { hwnd = hwnd, wFunc = 3, pFrom = p + "\0\0", fFlags = 0x40 | 0x10 | 0x400 | 0x4 | 0x4000 }; // undo, no prompt, no error box, silent, warn if it can't be recycled
            int rc = Native.SHFileOperationW(ref op);
            if (rc == 0 && !op.fAnyOperationsAborted && !Fs.Exists(p)) return true;
            error = Fs.Exists(p) ? "Windows couldn't move it. It may be in use." : null;
            return error == null;
        }
    }
}
