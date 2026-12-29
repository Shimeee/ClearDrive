#if DEV
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;

namespace ClearDrive.Ui
{
    /// Drives the real pages against made-up files and a made-up app. Never touches anything it didn't create.
    static class UiTest
    {
        /// The bin folder of this project, wherever it was cloned to.
        static readonly string Bin = System.IO.Path.GetDirectoryName(System.IO.Path.GetDirectoryName(typeof(UiTest).Assembly.Location));
        static readonly List<string> log = new(); static string file; static readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew(); static void Is(bool ok, string s) { log.Add((ok ? "PASS  " : "FAIL  ") + "[" + clock.Elapsed.TotalSeconds.ToString("0") + "s] " + s); File.WriteAllLines(file, log); }
        public static void Begin(string dir, string report, string mode)
        {
            file = report; var sh = App.Shell; sh.Hold = true; var w = sh.Win; w.WindowStartupLocation = WindowStartupLocation.Manual; w.Left = -6000; w.ShowInTaskbar = false; w.ShowActivated = false;
            w.Loaded += async (s, e) => { try { if (mode is "--uitest3" or "--uitest4") await Run3(sh, dir, mode == "--uitest3"); else if (mode == "--uitest2") await Run2(sh, dir); else await Run(sh, dir); } catch (Exception x) { Is(false, "threw " + x); } File.WriteAllLines(report, log); sh.working = false; w.Close(); }; w.Show();
        }
        static async Task<bool> Until(Func<bool> f, int sec = 12) { for (int i = 0; i < sec * 20; i++) { if (f()) return true; await Task.Delay(50); } return false; }
        static string Mk(string p, int kb) { Directory.CreateDirectory(Path.GetDirectoryName(p)); File.WriteAllBytes(p, new byte[kb * 1024]); return p; }

        /// Move, Startup and What changed, through their real buttons and dialogs.
        static async Task Run2(Shell sh, string dir)
        {
            var id = "ClearDriveTest-" + Guid.NewGuid().ToString("N").Substring(0, 6); var src = Path.Combine(Guard.Home, id); var away = Bin + @"\uitest2-" + id; const string RUN = @"Software\Microsoft\Windows\CurrentVersion\Run", AP = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
            try
            {
                Mk(src + @"\a.bin", 2000); Mk(src + @"\b\c.bin", 700); Directory.CreateDirectory(away); Mover.BookDir = Path.Combine(away, "book"); Directory.CreateDirectory(Mover.BookDir); using (var k = Registry.CurrentUser.CreateSubKey(RUN)) k.SetValue(id, "\"C:\\Windows\\notepad.exe\"");
                await sh.StartScan(); await Until(() => sh.StartP.Items.Count > 0 && sh.MoveP.Any, 40); var it = sh.StartP.Items.FirstOrDefault(i => i.Value == id); Is(it != null && it.On, "startup: the entry is listed"); await sh.StartP.Set(new StartVm { I = it }); Is(!it.On && sh.ToastText.Contains("won't open"), "startup: turned off: " + sh.ToastText); await sh.StartP.Set(new StartVm { I = it }); Is(it.On, "startup: turned back on");
                it.Caution = true; var t = sh.StartP.Set(new StartVm { I = it }); Is(await Until(() => sh.Asking), "startup: security software asks first: " + sh.DialogText.Replace("\n", " ")); sh.DevAnswer(false); await t; Is(it.On, "startup: cancel keeps it on");
                Mover.Fault = s => log.Add("      [" + clock.Elapsed.TotalSeconds.ToString("0.0") + "s] step " + s); sh.MoveP.DevDrive(away); t = sh.MoveP.Go(src, id, 100, false); await Until(() => sh.Asking); Is(true, "move asks first: " + sh.DialogText.Replace("\n", " ")); sh.DevAnswer(false); await t; Is(!Mover.IsLink(src), "move: cancel changes nothing"); t = sh.MoveP.Go(src, id, 100, false); await Until(() => sh.Asking); sh.DevAnswer(true); await t; Is(Mover.IsLink(src) && File.Exists(src + @"\b\c.bin") && !sh.working, "move: done: " + sh.ToastText);
                sh.Go("Move"); sh.MoveP.Show("moved"); Is(sh.MoveP.DevRows.Count == 1 && sh.MoveP.DevRows[0].Action == "Move back", "move: listed as moved"); await Until(() => !sh.Scanning, 40); await Task.Delay(400); Shots.Snap(Path.Combine(dir, "moved.png")); var node = new Node { Name = id, IsDir = true, Parent = new Node { Name = "Pc", IsDir = true, Parent = new Node { Name = "Users", IsDir = true, Parent = new Node { Name = @"C:\", IsDir = true } } } }; var del = sh.Delete(new List<Node> { node }); await Until(() => sh.Asking); sh.DevAnswer(true, true); await del; Is(Mover.IsLink(src) && File.Exists(src + @"\a.bin"), "deleting a moved folder is refused: " + sh.ToastText);
                t = sh.MoveP.Back(Mover.At(src), id); await Until(() => sh.Asking); sh.DevAnswer(true); await t; Is(!Mover.IsLink(src) && File.Exists(src + @"\b\c.bin") && Mover.All.Count == 0, "move back: " + sh.ToastText);

                var app = new AppItem { Name = id, Kind = AppKind.Desktop, Location = src, KeyName = id, Hive = RegistryHive.CurrentUser }; Mover.Move(src, away, (a, b) => { }, default); var left = AppStore.Leftovers(app, new List<AppItem>()); var m = Mover.At(src); Is(left.Any(l => l.Path == m.Dest), "uninstalling a moved app finds its files on the other drive"); Is(!Deleter.User(m.Dest, true, IntPtr.Zero, out var no) && !Deleter.User(Path.GetDirectoryName(m.Dest), true, IntPtr.Zero, out _) && File.Exists(m.Dest + @"\a.bin"), "deleting a moved folder's real files by hand is refused: " + no); Is(Guard.Blocked(m.Dest + @"\a.bin") == null, "a file inside it may go, like any file of yours"); Is(Deleter.User(m.Dest, true, IntPtr.Zero, out var why, true), "and they can be removed " + why); Mover.Forget(m.Dest); Is(!Fs.Exists(src) && Mover.All.Count == 0, "together with the link");
                sh.Go("Growth"); Is(sh.Changes != null, "what changed: " + (sh.Base == null ? "no earlier scan" : sh.Changes.Count + " changes since " + sh.Base.When));
            }
            finally { using (var k = Registry.CurrentUser.OpenSubKey(RUN, true)) k?.DeleteValue(id, false); using (var k = Registry.CurrentUser.OpenSubKey(AP, true)) k?.DeleteValue(id, false); if (Fs.Exists(src)) Deleter.Tree(src); Deleter.Tree(away); }
        }

        /// Other drives, several uninstalls in a row, and the two Windows pages, through their real buttons and dialogs.
        static async Task Run3(Shell sh, string dir, bool drives)
        {
            var id = "Clr Batch " + Guid.NewGuid().ToString("N").Substring(0, 5); var root = Bin + @"\uitest3-" + id.Substring(10); Directory.CreateDirectory(root); Prefs.Use(root); Growth.Dir = null; Mover.BookDir = root; const string UN = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\";
            var (rr, ro, rz) = (Restore.Read, Restore.RemoveOne, Restore.Resize); var fake = NewTest.Fake(); Restore.Read = () => fake; Restore.RemoveOne = i => { fake.Points.RemoveAll(p => p.Id == i); fake.Used = 2L << 30; return 0; }; Restore.Resize = s => { fake.Limit = 5L << 30; fake.Used = Math.Min(fake.Used, 5L << 30); return 0; }; var key = @"Software\ClearDriveTest-" + id.Substring(10);
            string Name(string x) => id + " " + x; void App3(string x, bool works) { var d = Path.Combine(root, Name(x)); Mk(Path.Combine(d, "app.dat"), 60); var bat = Path.Combine(d, "uninstall.cmd"); File.WriteAllText(bat, works ? "@reg delete \"HKCU\\" + UN + Name(x) + "\" /f\r\n" : "@exit\r\n"); using var k = Registry.CurrentUser.CreateSubKey(UN + Name(x)); k.SetValue("DisplayName", Name(x)); k.SetValue("InstallLocation", d); k.SetValue("UninstallString", "\"" + bat + "\""); }
            bool There(string x) { using var k = Registry.CurrentUser.OpenSubKey(UN + Name(x)); return k != null; } string Text(string n) => sh.F<System.Windows.Controls.TextBlock>(n).Text; void Press(string n) => sh.F<System.Windows.Controls.Button>(n).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            try
            {
                if (!drives) goto Rest;
                // ---- another drive in Files and Disk map
                await sh.StartScan(); await Until(() => sh.DrivesP.All.Count > 0, 30); var c = sh.Scan; int saved = Directory.GetFiles(Path.Combine(root, "Scans"), "*.scan").Length; Is(sh.View == c && saved == 1, "starts on drive C, with one saved scan");
                var other = Disks.Volumes().Where(v => !Fs.Same(v.Root, Guard.Sys) && v.Format == "NTFS").OrderBy(v => Disks.Spins(v.Root)).ThenBy(v => v.Total - v.Free).First().Root; sh.Go("Files"); var t = sh.See(other); Is(sh.View == null && sh.LookText.StartsWith("Reading drive " + other[0]), "picking " + other + " starts reading it: " + sh.LookText); await t; Is(sh.View != null && sh.View.Root.Name == other && sh.View.Files > 0, other + " was read, " + (sh.View == null ? "no scan" : Fmt.N(sh.View.Files) + " files, " + Fmt.Size(sh.View.Counted) + " of " + Fmt.Size(sh.View.Used) + " used, in " + sh.View.Took.TotalSeconds.ToString("0") + " s"));
                Is(sh.Scan == c && Directory.GetFiles(Path.Combine(root, "Scans"), "*.scan").Length == saved, "drive C's scan and history stay as they were"); sh.Go("Map"); await Task.Delay(300); sh.Map.Reveal(Guard.Win); Is(sh.View == c, "links from other pages go back to drive C"); await sh.See(other); Is(sh.View != c, "and a drive already read opens at once");
                var bad = new Node { Name = "Windows", IsDir = true, Parent = new Node { Name = other, IsDir = true } }; t = sh.Delete(new List<Node> { bad }); await Until(() => sh.Asking); sh.DevAnswer(true, true); await t; Is(sh.ToastText.Contains("Nothing was deleted"), "a Windows folder on another drive is refused: " + sh.ToastText);
                var f = Mk(Path.Combine(root, "mine", "one.bin"), 600); var part = new Scanner().Run(root, default); Knowledge.Classify(part, new List<CleanRule>(), sh.Apps); sh.DevDrive(@"D:\", part); await sh.See(@"D:\"); var node = sh.View.Find(f); long before = sh.View.Counted, cBefore = c.Counted; var del = sh.Delete(new List<Node> { node }); await Until(() => sh.Asking); Is(sh.DialogText.Contains("Drives page"), "deleting on D points at D's own bin"); sh.DevAnswer(true, true); await del; Is(!File.Exists(f) && sh.View.Counted == before - node.Size && c.Counted == cBefore, "a file on D is deleted and only D's totals change"); await sh.See(Guard.Sys); return;

                // ---- several uninstalls: one that works, one the person cancels, then stop
                Rest:
                foreach (var x in new[] { "One", "Two", "Three", "Four" }) App3(x, x == "One" || x == "Four"); await sh.LoadApps(false); List<AppItem> L(params string[] n) => n.Select(x => sh.Apps.First(a => a.Name == Name(x))).ToList();
                var need = new AppVm { A = new AppItem { Name = "Runtime", Needed = true, Note = "n" } }; Is(!need.CanPick && !new AppVm { A = new AppItem { Name = "x", Locked = "l" } }.CanPick && !new AppVm { A = new AppItem { Name = "x", Broken = true } }.CanPick, "runtimes, locked and broken apps can't be ticked");
                t = sh.AppsP.RemoveAll(L("One", "Two")); await Until(() => sh.Asking); Is(sh.DialogText.Contains("Uninstall 2 apps"), "asks once for all: " + sh.DialogText); sh.DevAnswer(false); await t; Is(There("One") && There("Two"), "cancel uninstalls nothing");
                var one = L("One"); one[0].Size = 9000; t = sh.AppsP.RemoveAll(one.Concat(L("Two")).ToList()); await Until(() => sh.Asking); sh.DevAnswer(true); Is(await Until(() => sh.working && Text("DTitle").Contains("Two (2 of 2)"), 25), "goes on to the next app by itself: " + Text("DTitle")); Is(!There("One"), "the first one is gone"); Shots.Snap(Path.Combine(dir, "batch.png")); Press("DNo");
                Is(await Until(() => sh.Asking && sh.DialogText.Contains("behind"), 40), "leftovers come once, after skipping: " + sh.DialogText); var items = ((System.Windows.Controls.ItemsControl)sh.Win.FindName("DList")).ItemsSource.Cast<Pick>().ToList(); Is(items.Count == 1 && items[0].Name.EndsWith("One"), "only for the app that is gone"); sh.DevAnswer(true, true); await t; Is(There("Two") && !Directory.Exists(Path.Combine(root, Name("One"))) && Directory.Exists(Path.Combine(root, Name("Two"))) && sh.ToastText.Contains("Still installed: " + Name("Two")), "the skipped app stays: " + sh.ToastText); await Until(() => !sh.Scanning, 40);
                var l3 = L("Three", "Four"); l3[0].Size = 9000; t = sh.AppsP.RemoveAll(l3); await Until(() => sh.Asking); sh.DevAnswer(true); await Until(() => sh.working && Text("DTitle").Contains("Three (1 of 2)")); await Task.Delay(700); Press("DYes"); await t; Is(There("Three") && There("Four") && !sh.working, "Stop all leaves the rest alone: " + sh.ToastText);

                // ---- Windows space
                using (var k = Registry.CurrentUser.CreateSubKey(key)) k.SetValue("PagingFiles", new[] { @"?:\pagefile.sys" }, RegistryValueKind.MultiString); PageFile.Where = (RegistryHive.CurrentUser, key); sh.Go("Space"); await Until(() => sh.SpaceP.Points.Points.Count == 4, 20); await sh.SpaceP.Load(); string Now() { using var k = Registry.CurrentUser.OpenSubKey(key); return ((string[])k.GetValue("PagingFiles"))[0]; }
                var pick = sh.SpaceP.Choices.First(x => !x.Now); t = sh.SpaceP.SetPage(pick); await Until(() => sh.Asking); Is(true, "virtual memory asks first: " + sh.DialogText.Replace("\n", " ")); sh.DevAnswer(false); await t; Is(Now().StartsWith("?"), "cancel changes nothing"); t = sh.SpaceP.SetPage(pick); await Until(() => sh.Asking); sh.DevAnswer(true); await t; Is(Now().StartsWith("C:") && sh.ToastText.Contains("Restart"), "saved: " + sh.ToastText); await Task.Delay(300); Shots.Snap(Path.Combine(dir, "space.png")); await sh.SpaceP.Load(); t = sh.SpaceP.SetPage(sh.SpaceP.Choices[0]); await Until(() => sh.Asking); sh.DevAnswer(true); await t; Is(Now().StartsWith("?"), "and back: " + sh.ToastText);
                t = sh.SpaceP.KeepNewest(); await Until(() => sh.Asking); Is(sh.DialogText.Contains("Delete 3 restore points"), "restore points ask first: " + sh.DialogText.Replace("\n", " ")); sh.DevAnswer(false); await t; Is(fake.Points.Count == 4, "cancel keeps them all"); t = sh.SpaceP.SetLimit(5); await Until(() => sh.Asking); Is(sh.DialogText.Contains("deletes the oldest"), "a limit below what's used warns first"); sh.DevAnswer(true); await t; Is(fake.Limit == 5L << 30, "limit set: " + sh.ToastText); t = sh.SpaceP.KeepNewest(); await Until(() => sh.Asking); sh.DevAnswer(true); await t; Is(fake.Points.Single().Id == 44, "only the newest stays: " + sh.ToastText);

                // ---- alerts, under a test name
                sh.Go("Drives"); await sh.DrivesP.SetAlert(true, 30); Is(Watch.Read() is { On: true, LimitGB: 30 } && sh.DrivesP.AlertsOn, "alerts on: " + sh.ToastText); await sh.DrivesP.SetAlert(false, 30); Is(!Watch.Read().On && !sh.DrivesP.AlertsOn, "alerts off: " + sh.ToastText);
            }
            finally { Watch.TurnOff(); (Restore.Read, Restore.RemoveOne, Restore.Resize) = (rr, ro, rz); Registry.CurrentUser.DeleteSubKeyTree(key, false); foreach (var x in new[] { "One", "Two", "Three", "Four" }) Registry.CurrentUser.DeleteSubKeyTree(UN + Name(x), false); await Until(() => !sh.Scanning, 40); Deleter.Tree(root); }
        }

        static async Task Run(Shell sh, string dir)
        {
            var root = Path.Combine(dir, "ui-" + Guid.NewGuid().ToString("N").Substring(0, 8)); var cache = Path.Combine(root, "cache"); Mk(cache + @"\a.bin", 3000); Mk(cache + @"\b\c.bin", 500); var keep = Mk(Path.Combine(root, "other", "keep.bin"), 100);
            // ---- cleanup page, cancel first and then accept
            CleanRule R(string id, Risk k, string p) { var r = new CleanRule { Id = id, Group = Rules.Groups[0], Title = "Test " + id, What = "w", After = "a", Risk = k, Targets = { new CleanTarget { Path = p, Label = id } } }; r.Measure(default); return r; }
            sh.RuleList = new List<CleanRule> { R("safe", Risk.Safe, cache), R("check", Risk.Check, Path.Combine(root, "other")) }; sh.RulesReady = true; sh.Touch();
            var t = sh.Cleanup.Confirm(); Is(await Until(() => sh.Asking), "clearing asks first: " + sh.DialogText.Replace("\n", " ")); Is(!sh.DialogText.Contains("Test check"), "a Check first item isn't picked by default"); sh.DevAnswer(false); await t; Is(File.Exists(cache + @"\a.bin"), "cancel deletes nothing");
            t = sh.Cleanup.Confirm(); await Until(() => sh.Asking); sh.Hold = true; sh.DevAnswer(true); Is(await Until(() => sh.Asking && sh.DialogText.Contains("freed")), "result is shown: " + sh.DialogText.Replace("\n", " ")); Is(!File.Exists(cache + @"\a.bin") && !Directory.Exists(cache + @"\b") && Directory.Exists(cache), "picked files are gone"); Is(File.Exists(keep), "unpicked files stay");
            sh.DevAnswer(true); await t; Is(sh.Scan != null && !sh.Scanning, "rescans afterwards");

            // ---- deleting from Files / Disk map
            var f1 = Mk(Path.Combine(root, "mine", "one.bin"), 600); var scan = new Scanner().Run(root, default); var node = scan.Find(f1); Is(node != null, "scan finds the file"); var del = sh.Delete(new List<Node> { node }); await Until(() => sh.Asking); sh.DevAnswer(false); await del; Is(File.Exists(f1), "cancel keeps the file");
            del = sh.Delete(new List<Node> { node }); await Until(() => sh.Asking); sh.DevAnswer(true, true); var gone = await del; Is(!File.Exists(f1) && gone.Count == 1, "delete works: " + sh.ToastText);
            var win = new Node { Name = "win.ini", Parent = new Node { Name = "Windows", IsDir = true, Parent = new Node { Name = @"C:\", IsDir = true } } }; del = sh.Delete(new List<Node> { win }); await Until(() => sh.Asking); sh.DevAnswer(true, true); gone = await del; Is(gone.Count == 0 && File.Exists(@"C:\Windows\win.ini"), "a Windows file is refused even when asked for: " + sh.ToastText);

            // ---- duplicates: same content, same size but different content, and a program file
            var dd = Path.Combine(root, "dupes"); var rnd = new byte[2 << 20]; new Random(5).NextBytes(rnd); Directory.CreateDirectory(dd + @"\b"); File.WriteAllBytes(dd + @"\a.mp4", rnd); File.SetLastWriteTime(dd + @"\a.mp4", DateTime.Now.AddDays(-9)); File.WriteAllBytes(dd + @"\b\copy.mp4", rnd);
            var near = (byte[])rnd.Clone(); near[near.Length - 1] ^= 1; File.WriteAllBytes(dd + @"\near.mp4", near); var lib = (byte[])rnd.Clone(); lib[9] ^= 1; File.WriteAllBytes(dd + @"\x.dll", lib); File.WriteAllBytes(dd + @"\b\x.dll", lib);
            var ds = new Scanner().Run(dd, default); ds.When = DateTime.Now; foreach (var n in ds.AllFiles()) n.Owner = Owner.Yours; foreach (Owner o in Enum.GetValues(typeof(Owner))) ds.ByOwner[o] = 0; sh.Scan = ds; sh.Go("Files"); sh.Files.Show("dupes"); await Until(() => sh.Files.DevDupes != null, 20);
            Is(sh.Files.DevDupes?.Count == 2 && sh.Files.DevDupes.All(g => g.Count == 2), "duplicates: finds true copies only, not a file that differs by one byte: " + sh.Files.DevDupes?.Count); sh.Files.DevPick(); Is(sh.Files.DevPicked.Length == 1 && sh.Files.DevPicked[0].EndsWith(@"b\copy.mp4"), "duplicates: quick pick keeps the oldest and leaves program files alone");

            // ---- a made-up app with an uninstaller that leaves things behind
            var id = "Clr Test App " + Guid.NewGuid().ToString("N").Substring(0, 5); var inst = Path.Combine(Bin + @"\uitest", id); Mk(Path.Combine(inst, "app.dat"), 50); var data = Path.Combine(Guard.Roaming, id); Mk(Path.Combine(data, "settings.dat"), 40); var other = Path.Combine(Guard.Roaming, id + " Pro"); Mk(Path.Combine(other, "x.dat"), 4);
            var bat = Path.Combine(inst, "uninstall.cmd"); File.WriteAllText(bat, "@reg delete \"HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\" + id + "\" /f\r\n");
            void Reg(string loc, string cmd) { using var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + id); k.SetValue("DisplayName", id); k.SetValue("InstallLocation", loc); k.SetValue("UninstallString", cmd); }
            Reg(inst, "\"" + bat + "\""); using (var k = Registry.CurrentUser.CreateSubKey(@"Software\" + id)) k.SetValue("v", "1");
            await sh.LoadApps(false); var a = sh.Apps.FirstOrDefault(x => x.Name == id); Is(a != null && a.Location != null && !a.Broken, "app is listed"); t = sh.AppsP.Remove(a); await Until(() => sh.Asking); sh.DevAnswer(true);
            Is(await Until(() => sh.Asking && sh.DialogText.Contains("behind"), 40), "leftovers are offered: " + sh.DialogText); var items = ((System.Windows.Controls.ItemsControl)sh.Win.FindName("DList")).ItemsSource.Cast<Pick>().ToList(); foreach (var p in items) log.Add("      " + (p.On ? "[x] " : "[ ] ") + p.Name + "  (" + p.Folder + ")");
            Is(items.Count == 3 && !items.Any(p => p.Name.EndsWith(" Pro")), "finds its folder, data and registry key, not the similarly named app"); sh.DevAnswer(true, true); await t; Is(!Directory.Exists(inst) && !Directory.Exists(data) && Directory.Exists(other), "leftovers removed, neighbour kept"); using (var k = Registry.CurrentUser.OpenSubKey(@"Software\" + id)) Is(k == null, "settings key removed");
            await Until(() => !sh.Scanning, 40); Directory.Delete(other, true);

            // ---- an app whose folder was deleted by hand
            Reg(Path.Combine(root, "nowhere"), "\"" + Path.Combine(root, "nowhere", "unins000.exe") + "\""); await sh.LoadApps(false); a = sh.Apps.FirstOrDefault(x => x.Name == id); Is(a != null && a.Broken, "a hand-deleted app is recognised"); t = sh.AppsP.Remove(a); await Until(() => sh.Asking); sh.DevAnswer(true); await t; Is(!AppStore.StillInstalled(a), "its entry is removed: " + sh.ToastText);
            Is(sh.Apps.Where(x => x.Locked != null).All(x => !new AppVm { A = x }.CanRemove), "locked apps can't be uninstalled"); await Until(() => !sh.Scanning, 40);
        }
    }
}
#endif
