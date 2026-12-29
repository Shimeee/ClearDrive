#if DEV
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Win32;

namespace ClearDrive
{
    /// Reads this PC's drives, page file and restore points and writes them to a report. Changes nothing.
    static class Probe
    {
        /// Read-only: every folder that counts as a program only because of what's in it, so the guess can be checked by eye.
        public static int Programs(string root, string report)
        {
            var sb = new StringBuilder(); var apps = AppStore.Desktop(); var s = new Scanner().Run(root, default); Knowledge.Classify(s, Guard.Sys == root ? Rules.Build() : new List<CleanRule>(), apps); sb.AppendLine($"{root} {s.Files:N0} files in {s.Took.TotalSeconds:0}s");
            void Go(Node n) { if (n.Kids == null) return; foreach (var k in n.Kids) if (k.IsDir) { if (k.Owner == Owner.Apps && n.Owner == Owner.Yours && Knowledge.IsProgram(k)) sb.AppendLine($"{Fmt.Size(k.Size),9}  {k.Path}  [" + string.Join(", ", k.Kids.OrderByDescending(x => x.Size).Take(5).Select(x => x.Name)) + "]"); else if (k.Owner == Owner.Yours) Go(k); } }
            Go(s.Root); File.WriteAllText(report, sb.ToString()); return 0;
        }
        public static int Run(string report)
        {
            var sb = new StringBuilder(); void L(string s) => sb.AppendLine(s); L("admin " + Shell.IsAdmin);
            try { foreach (var d in Disks.All()) { L($"disk {d.Number} {d.Name} | {d.Kind} bus {d.Bus} spins {d.Spins} | {Fmt.Size(d.Size)} | {d.State} {d.Verdict}: {d.Why}"); L($"     temp {d.Temp} life {d.LifeLeft} hours {d.Hours} written {(d.Written is long w ? Fmt.Size(w) : "")} bad {d.BadSectors} waiting {d.Waiting} media {d.MediaErrors}"); foreach (var v in d.Volumes) L($"     {v.Root} {v.Title} {v.Format} free {Fmt.Size(v.Free)} bin {Fmt.Size(v.Bin)}"); } } catch (Exception e) { L("disks " + e); }
            try { var m = PageFile.Memory(); L($"ram {Fmt.Size(m.ram)} peak commit {Fmt.Size(m.peak)} setting {string.Join("; ", PageFile.Setting())} restart {PageFile.NeedsRestart()}"); foreach (var l in PageFile.InUse()) L($"     {l.Path} {Fmt.Size(l.Size)} used {Fmt.Size(l.Used)} peak {Fmt.Size(l.Peak)}"); foreach (var c in PageFile.Choices(m.ram, m.peak, Mover.Targets().Select(t => (t.Root, t.Free, Disks.Spins(t.Root))).ToList())) L($"     {(c.Now ? "*" : " ")} {c.Title} | {c.Text} | {string.Join("; ", c.Value)}"); } catch (Exception e) { L("page file " + e); }
            try { var r = Restore.Read(); L($"restore on {r.On} used {Fmt.Size(r.Used)} limit {r.Limit} problem {r.Problem}"); foreach (var p in r.Points) L($"     {p.Id} {p.When:yyyy-MM-dd HH:mm} {p.Name}"); } catch (Exception e) { L("restore " + e); }
            File.WriteAllText(report, sb.ToString()); return 0;
        }
    }

    /// The parts added in 1.2, against made-up drives, a made-up registry key and made-up restore points.
    static class NewTest
    {
        static int fails; static readonly List<string> log = new(); static void Is(bool ok, string s) { log.Add((ok ? "PASS  " : "FAIL  ") + s); if (!ok) fails++; }
        public static int Run(string dir, string report)
        {
            var id = "new-" + Guid.NewGuid().ToString("N").Substring(0, 8); dir = Path.Combine(dir, id); Directory.CreateDirectory(dir); Ui.Prefs.Use(dir); Mover.BookDir = dir; Growth.Dir = null;
            foreach (var (n, t) in new (string, Action)[] { ("guard", Guards), ("health", HealthT), ("page file", () => Page(id)), ("restore", RestoreT), ("alerts", () => Alerts(dir)) }) try { t(); } catch (Exception e) { Is(false, n + " threw " + e); }
            log.Add(fails == 0 ? "ALL PASSED" : fails + " FAILED"); File.WriteAllLines(report, log); try { Directory.Delete(dir, true); } catch { } return fails;
        }

        static void Guards()
        {
            foreach (var p in new[] { @"D:\", @"D:\$RECYCLE.BIN", @"D:\$RECYCLE.BIN\S-1\x", @"D:\System Volume Information", @"D:\Windows", @"D:\Windows\System32\x.dll", @"D:\Program Files", @"D:\Program Files\WindowsApps\x", @"D:\Program Files (x86)\Common Files\y", @"D:\ProgramData", @"D:\Users", @"D:\Recovery\a", @"D:\WindowsApps\a", @"D:\pagefile.sys", @"G:\EFI\Boot" }) Is(Guard.Blocked(p) != null, "blocked: " + p + "  (" + Guard.Blocked(p) + ")");
            var mine = Path.GetDirectoryName(Path.GetDirectoryName(typeof(NewTest).Assembly.Location)); Is(Guard.Blocked(Path.Combine(mine, "some file.mp4")) == null, "allowed: an ordinary file on D " + Guard.Blocked(Path.Combine(mine, "some file.mp4"))); Is(Guard.Blocked(Path.GetDirectoryName(typeof(NewTest).Assembly.Location)) != null, "blocked: the folder ClearDrive runs from");
            // who owns what on another drive
            var root = new Node { Name = @"D:\", IsDir = true, Kids = new() }; Node Add(Node up, string n, bool dir = true) { var k = new Node { Name = n, Parent = up, IsDir = dir, Size = 1 << 20 }; (up.Kids ??= new()).Add(k); return k; }
            var steam = Add(Add(Add(root, "Games"), "steamapps"), "a.pak", false); var tool = Add(Add(Add(root, "Tools"), "MyTool"), "b.bin", false); var film = Add(Add(root, "Films"), "c.mp4", false); var bin = Add(Add(root, "$RECYCLE.BIN"), "d.mp4", false); var pf = Add(Add(root, "Program Files"), "e.bin", false);
            var ps = Add(root, "Serum Presets"); Add(ps, "unins000.exe", false); Add(ps, "x.dll", false); var preset = Add(ps, "My Bass.fxp", false); var own = Add(root, "Own Game"); Add(own, "unins000.exe", false); var setup2 = Add(own, "Launcher.exe", false); var game = Add(root, "Some Game"); Add(game, "game.exe", false); Add(game, "engine.dll", false); var level = Add(Add(game, "data"), "levels.xyz", false); var paks = Add(Add(root, "Loose"), "world.pak", false); var dl = Add(root, "Downloads"); Add(dl, "setup.exe", false); Add(dl, "x.dll", false); var inst = Add(dl, "film.mkv", false);
            Knowledge.Classify(new ScanResult { Root = root }, new(), new() { new AppItem { Name = "MyTool", Location = @"D:\Tools\MyTool", Kind = AppKind.Desktop } });
            Is(steam.Owner == Owner.Apps && tool.Owner == Owner.Apps && pf.Owner == Owner.Apps, "games and programs on D belong to apps");            Is(preset.Owner == Owner.Yours, "a presets folder stays yours, even with an uninstaller in it"); Is(setup2.Owner == Owner.Apps, "a folder with its own uninstaller is a program"); var dk = new Disk(); Disks.Unread(dk, true, false); Is(dk.State == Health.Unknown && dk.Verdict != "Healthy", "without admin rights a drive is never called healthy: " + dk.Verdict); Disks.Unread(dk, true, true); Is(dk.State == Health.Good, "with them, Windows' word counts when the drive says nothing: " + dk.Verdict);
            Is(level.Owner == Owner.Apps && paks.Owner == Owner.Apps, "a game Windows doesn't list isn't mistaken for your files"); Is(inst.Owner == Owner.Yours, "a Downloads folder stays yours, installers and all"); Is(film.Owner == Owner.Yours, "a film on D is yours"); Is(bin.Owner == Owner.Clearable, "the bin on D isn't listed as yours");
        }

        static byte[] Nv(byte warn, int temp, byte spare, byte limit, byte used, long errors) { var b = new byte[512]; b[0] = warn; BitConverter.GetBytes((ushort)(temp + 273)).CopyTo(b, 1); b[3] = spare; b[4] = limit; b[5] = used; BitConverter.GetBytes(2000000L).CopyTo(b, 48); BitConverter.GetBytes(900L).CopyTo(b, 128); BitConverter.GetBytes(errors).CopyTo(b, 160); return b; }
        static byte[] At(params (int id, int flags, int value, long raw)[] l) { var b = new byte[512]; int i = 2; foreach (var (id, f, v, raw) in l) { b[i] = (byte)id; b[i + 1] = (byte)f; b[i + 3] = (byte)v; for (int j = 0; j < 6; j++) b[i + 5 + j] = (byte)(raw >> 8 * j); i += 12; } return b; }
        static byte[] Lim(params (int id, int limit)[] l) { var b = new byte[512]; int i = 2; foreach (var (id, v) in l) { b[i] = (byte)id; b[i + 1] = (byte)v; i += 12; } return b; }
        static void HealthT()
        {
            Disk N(byte[] b) { var d = new Disk { Bus = 17, Spins = false }; Disks.ReadNvme(b, d); return d; } Disk A(bool spins, byte[] v, byte[] l = null) { var d = new Disk { Bus = 11, Spins = spins }; Disks.ReadAta(v, l, d); return d; }
            var g = N(Nv(0, 41, 100, 10, 7, 0)); Is(g.State == Health.Good && g.Temp == 41 && g.LifeLeft == 93 && g.Hours == 900 && g.Written == 1024000000000, "NVMe: healthy, 41 °C, 93% left, 1.02 TB written"); Is(N(new byte[512]).State == Health.Unknown && N(new byte[512]).LifeLeft == null, "NVMe: an empty answer isn't read as perfect health");
            Is(N(Nv(0, 41, 5, 10, 50, 0)).State == Health.Bad, "NVMe: out of spare space"); Is(N(Nv(8, 41, 100, 10, 50, 0)).State == Health.Bad, "NVMe: read-only"); Is(N(Nv(0, 41, 100, 10, 95, 0)).State == Health.Watch, "NVMe: nearly worn out"); Is(N(Nv(0, 80, 100, 10, 5, 0)).Verdict == "Hot", "NVMe: hot"); Is(N(Nv(0, 41, 100, 10, 200, 0)).LifeLeft == 0, "NVMe: past its rated life is 0% left, not negative");
            var h = A(true, At((5, 3, 100, 0), (9, 2, 50, 0x0012_0000_4E20), (194, 2, 60, 0x0014_0000_0023), (197, 2, 100, 0), (198, 2, 100, 0)), Lim((5, 36))); Is(h.State == Health.Good && h.Temp == 35 && h.Hours == 20000 && h.BadSectors == 0, "hard disk: healthy, 35 °C, 20,000 hours");
            Is(A(true, At((5, 3, 99, 12), (197, 2, 100, 0))).State == Health.Watch, "hard disk: replaced spots are worth watching"); Is(A(true, At((5, 3, 99, 0), (197, 2, 100, 3))).State == Health.Bad, "hard disk: unreadable spots mean back up now"); Is(A(true, At((5, 3, 20, 900)), Lim((5, 36))).Verdict == "Failing", "hard disk: below its maker's limit is failing");
            var s = A(false, At((5, 2, 100, 3), (194, 2, 60, 33), (231, 2, 88, 88))); Is(s.LifeLeft == 88 && s.State == Health.Good && s.BadSectors == null, "SSD: 88% left"); Is(A(false, At((194, 2, 60, 33))).LifeLeft == null, "SSD: no life entry stays not reported");
        }

        static void Page(string id)
        {
            const long G = 1L << 30; var key = @"Software\ClearDriveTest-" + id; string[] Raw() { using var k = Registry.CurrentUser.OpenSubKey(key); return (string[])k.GetValue("PagingFiles"); } var real = PageFile.Setting();
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(key)) k.SetValue("PagingFiles", new[] { @"?:\pagefile.sys" }, RegistryValueKind.MultiString); PageFile.Where = (RegistryHive.CurrentUser, key);
                var dr = new List<(string, long, bool)> { (@"D:\", 300 * G, true), (@"G:\", 14 * G, false), (@"H:\", 300 * G, false) }; var c = PageFile.Choices(32 * G, 20 * G, dr); foreach (var x in c) log.Add("      " + (x.Now ? "* " : "  ") + x.Title + (x.Suggested ? " (smallest)" : "") + " | " + x.Text);
                Is(c[0].Now && c.Count(x => x.Now) == 1, "page file: automatic is recognised"); Is(c.Any(x => x.Cap == 4 * G) && !c.Any(x => x.Value.Length == 0), "page file: a 4 GB limit is offered, none at all is not"); Is(c.All(x => x.Value.Any(v => v[0] is 'C' or '?')), "page file: drive C always keeps one"); Is(!c.Any(x => x.Drive == "G:"), "page file: a nearly full drive isn't offered"); Is(c.FindIndex(x => x.Drive == "H:") < c.FindIndex(x => x.Drive == "D:") && c.First(x => x.Drive == "D:").Slow, "page file: SSDs come before hard disks, and hard disks are marked slow");
                Is(PageFile.Choices(32 * G, 30 * G, dr).Where(x => x.Cap > 0 && x.Drive == null).Min(x => x.Cap) == 16 * G, "page file: heavy memory use removes the small limits"); Is(PageFile.Choices(8 * G, 4 * G, dr).Where(x => x.Cap > 0 && x.Drive == null).Min(x => x.Cap) == 8 * G, "page file: 8 GB of memory gets no limit under 8 GB");
                var four = c.First(x => x.Cap == 4 * G); Is(PageFile.Set(four.Value) == null && Raw()[0] == @"C:\pagefile.sys 1024 4096" && PageFile.NeedsRestart(), "page file: the limit is written and waits for a restart"); c = PageFile.Choices(32 * G, 20 * G, dr); Is(c.Single(x => x.Now).Cap == 4 * G, "page file: the new choice shows as picked");
                Is(PageFile.Set(c.First(x => x.Drive == "H:").Value) == null && Raw().Length == 2, "page file: moved mostly to another drive"); Is(PageFile.Set(c[0].Value) == null && Raw()[0] == @"?:\pagefile.sys" && !PageFile.NeedsRestart(), "page file: back to automatic, no restart needed"); Is(PageFile.Set(new string[0]) != null && Raw().Length == 1, "page file: none at all is refused");
                using (var k = Registry.CurrentUser.OpenSubKey(key, true)) k.SetValue("PagingFiles", new[] { @"C:\pagefile.sys 2048 6144" }, RegistryValueKind.MultiString); File.Delete(Path.Combine(Ui.Prefs.Dir, "page file.json")); c = PageFile.Choices(32 * G, 20 * G, dr); Is(c.Single(x => x.Now).Title == "Your own setting", "page file: a setting made by hand is recognised: " + c.Single(x => x.Now).Text); PageFile.Set(four.Value); c = PageFile.Choices(32 * G, 20 * G, dr); Is(c.Any(x => x.Title.StartsWith("What it was before")), "page file: and can be put back"); PageFile.Set(c.Last().Value); Is(Raw()[0] == @"C:\pagefile.sys 2048 6144", "page file: put back exactly");
            }
            finally { PageFile.Where = (RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management"); Registry.CurrentUser.DeleteSubKeyTree(key, false); }
            Is(PageFile.Setting().SequenceEqual(real), "page file: this PC's real setting is unchanged"); Is(PageFile.InUse().Any(l => l.Size > 0) && PageFile.Memory().ram > G, "page file: the real one can be read");
        }

        internal static RestoreInfo Fake() { var r = new RestoreInfo { On = true, Used = 9L << 30, Limit = 12L << 30 }; for (uint i = 4; i > 0; i--) r.Points.Add(new RestorePoint { Id = 40 + i, Name = "Point " + i, When = DateTime.Now.AddDays((int)i - 5) }); return r; }
        static void RestoreT()
        {
            var (a, b, c) = (Restore.Read, Restore.RemoveOne, Restore.Resize); var f = Fake(); var gone = new List<uint>(); string cmd = null;
            try
            {
                Restore.Read = () => f; Restore.RemoveOne = i => { gone.Add(i); f.Points.RemoveAll(p => p.Id == i); return 0; }; Is(Restore.KeepNewest(_ => { }, out int n) == null && n == 3 && f.Points.Single().Id == 44 && !gone.Contains(44u), "restore points: all but the newest go, oldest first: " + string.Join(",", gone)); gone.Clear(); Restore.KeepNewest(_ => { }, out n); Is(n == 0 && gone.Count == 0, "restore points: the last one is never deleted");
                f = Fake(); Restore.RemoveOne = i => 5; Is(Restore.KeepNewest(_ => { }, out n) != null && n == 0, "restore points: a refusal is reported"); Restore.Resize = s => { cmd = s; f.Limit = 5L << 30; return 0; }; Is(Restore.SetLimit(5L << 30) == null && cmd == "resize shadowstorage /for=C: /on=C: /maxsize=5120MB", "restore points: limit command: " + cmd); Restore.Resize = s => 0; Is(Restore.SetLimit(10L << 30) != null, "restore points: a limit Windows ignored is reported"); Restore.Resize = s => 2; Is(Restore.SetLimit(10L << 30) != null, "restore points: a failed limit is reported");
            }
            finally { (Restore.Read, Restore.RemoveOne, Restore.Resize) = (a, b, c); }
        }

        static void Alerts(string dir)
        {
            const long G = 1L << 30; var n = new Watch.Notes(); var t = DateTime.Now; Is(!Watch.TellLow(n, 40 * G, 20 * G, t), "alerts: silent with enough space"); Is(Watch.TellLow(n, 19 * G, 20 * G, t), "alerts: speaks when it drops below"); Is(!Watch.TellLow(n, 18 * G, 20 * G, t.AddHours(4)), "alerts: doesn't repeat itself"); Is(Watch.TellLow(n, 9 * G, 20 * G, t.AddHours(8)), "alerts: speaks again when half is gone"); Is(!Watch.TellLow(n, 9 * G, 20 * G, t.AddDays(3)) && Watch.TellLow(n, 9 * G, 20 * G, t.AddDays(8)), "alerts: reminds once a week");
            Is(!Watch.TellLow(n, 20 * G + 1, 20 * G, t.AddDays(8)) && !Watch.TellLow(n, 19 * G, 20 * G, t.AddDays(8)), "alerts: hovering around the limit stays silent"); Watch.TellLow(n, 30 * G, 20 * G, t.AddDays(9)); Is(Watch.TellLow(n, 19 * G, 20 * G, t.AddDays(9)), "alerts: speaks for a new drop after recovering");
            try
            {
                Is(!Watch.Read().On, "alerts: off by default"); Is(Watch.TurnOn(20) == null && Watch.Read() is { On: true, LimitGB: 20 }, "alerts: turned on"); Is(Watch.TurnOn(50) == null && Watch.Read().LimitGB == 50, "alerts: limit changed");
                Shell.PS("$t=Get-ScheduledTask -TaskName '" + Watch.TaskName + "';\"$($t.Principal.RunLevel) $($t.Principal.LogonType) $($t.Settings.StartWhenAvailable) $($t.Actions[0].Arguments)\"", out var o); Is(o.StartsWith("Limited Interactive True --check 50"), "alerts: the task has normal rights only: " + o.Trim());
            }
            finally { Is(Watch.TurnOff() == null && !Watch.Read().On && Watch.TurnOff() == null, "alerts: turned off, and the task is gone"); }
            // Windows itself starts it from the schedule
            try
            {
                Watch.TurnOn(1); dynamic s = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")); s.Connect(); dynamic t2 = s.GetFolder("\\").GetTask(Watch.TaskName); var notes = Path.Combine(dir, "alerts.json"); t2.Run(null); var c = Stopwatch.StartNew(); while (c.Elapsed.TotalSeconds < 60 && !(File.Exists(notes) && (int)t2.State == 3)) System.Threading.Thread.Sleep(300);
                Is(File.Exists(notes) && (int)t2.LastTaskResult == 0, "alerts: Task Scheduler runs the check, result " + (int)t2.LastTaskResult + ", " + c.Elapsed.TotalSeconds.ToString("0") + " s"); File.Delete(notes); if (Directory.Exists(Path.Combine(dir, "Scans"))) Directory.Delete(Path.Combine(dir, "Scans"), true);
            }
            finally { Watch.TurnOff(); }
            bool shown = false; using (var i = Watch.Tell("ClearDrive test", "This is only a test notification.", () => { })) { i.BalloonTipShown += (o2, e) => shown = true; var c = Stopwatch.StartNew(); while (!shown && c.Elapsed.TotalSeconds < 6) { System.Windows.Forms.Application.DoEvents(); System.Threading.Thread.Sleep(50); } } Is(shown, "alerts: Windows shows the notification");
            // the real check, as Windows starts it, with a limit this PC is far above
            int Go() { using var p = Process.Start(new ProcessStartInfo(typeof(NewTest).Assembly.Location, "--check 1 \"" + dir + "\"") { UseShellExecute = false }); if (!p.WaitForExit(110000)) { p.Kill(); return -9; } return p.ExitCode; }
            var w = Stopwatch.StartNew(); int rc = Go(); var first = w.Elapsed; var scans = Directory.Exists(Path.Combine(dir, "Scans")) ? Directory.GetFiles(Path.Combine(dir, "Scans"), "*.scan").Length : 0; w.Restart(); int rc2 = Go(); Is(rc == 0 && File.Exists(Path.Combine(dir, "alerts.json")), "alerts: the check runs, " + first.TotalSeconds.ToString("0") + " s with the weekly scan"); int due = Program.IsOpen ? 0 : 1; Is(scans == due && rc2 == 0 && (due == 0 || Directory.GetFiles(Path.Combine(dir, "Scans"), "*.scan").Length == 1) && w.Elapsed.TotalSeconds < 8, (due == 0 ? "alerts: no scan while ClearDrive is open, " : "alerts: the next one skips the scan, ") + w.Elapsed.TotalSeconds.ToString("0.0") + " s");
        }
    }
}
#endif
