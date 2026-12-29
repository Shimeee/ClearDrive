using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using WF = System.Windows.Forms;

namespace ClearDrive
{
    /// Checks drive C in the background and shows a Windows notification when something needs attention. Never deletes anything.
    /// The scheduled task runs with normal rights: the program sits in a folder any app may write to, so a task with admin rights would hand those rights to all of them.
    static class Watch
    {
        public static string TaskName = "ClearDrive low space check"; const long G = 1L << 30, GREW = 5 * G;
        public sealed class Setup { public bool On; public int LimitGB; public string Exe; }
        public sealed class Notes { public bool Low; public long LowAt, LowFree, Full, Sick; }

        static dynamic Folder(out dynamic service) { service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")); service.Connect(); return service.GetFolder("\\"); }
        static string Exe => typeof(Watch).Assembly.Location;

        /// The task itself holds the setting, so the page can never disagree with what really runs.
        public static Setup Read()
        {
            try
            {
                dynamic t = Folder(out _).GetTask(TaskName); foreach (dynamic a in t.Definition.Actions) { var m = Regex.Match((string)a.Arguments ?? "", @"^--check (\d+)"); if (m.Success) return new Setup { On = (bool)t.Enabled, LimitGB = int.Parse(m.Groups[1].Value), Exe = ((string)a.Path).Trim('"') }; }
            }
            catch { }
            return new Setup();
        }
        /// Returns a problem to show, or null.
        public static string TurnOn(int limitGB)
        {
            try
            {
                var f = Folder(out var s); dynamic d = s.NewTask(0); d.RegistrationInfo.Description = "Tells you when drive C is running out of space. Turn it off on the Drives page in ClearDrive."; d.Principal.RunLevel = 0; d.Principal.LogonType = 3;
                d.Settings.StartWhenAvailable = true; d.Settings.DisallowStartIfOnBatteries = false; d.Settings.StopIfGoingOnBatteries = false; d.Settings.ExecutionTimeLimit = "PT3H"; d.Settings.MultipleInstances = 2;
                dynamic t = d.Triggers.Create(2); t.StartBoundary = DateTime.Today.AddHours(10).ToString("s"); t.DaysInterval = 1; t.Repetition.Interval = "PT4H"; t.Repetition.Duration = "P1D";
                dynamic a = d.Actions.Create(0); a.Path = Exe; a.Arguments = "--check " + limitGB + " \"" + Ui.Prefs.Dir + "\""; f.RegisterTaskDefinition(TaskName, d, 6, System.Security.Principal.WindowsIdentity.GetCurrent().Name, null, 3);
                var r = Read(); return r.On && r.LimitGB == limitGB ? null : "Windows didn't keep the scheduled check.";
            }
            catch (Exception e) { return "Windows didn't create the scheduled check: " + e.Message; }
        }
        public static string TurnOff() { try { Folder(out _).DeleteTask(TaskName, 0); } catch (FileNotFoundException) { } catch (Exception e) { return "Windows didn't remove the scheduled check: " + e.Message; } return Read().On ? "The scheduled check is still there." : null; }
        /// The program was moved to another folder since the check was turned on.
        public static void Repair() { try { var r = Read(); if (r.On && r.Exe != null && !File.Exists(r.Exe)) TurnOn(r.LimitGB); } catch { } }

        // ------------------------------------------------------------ the check
        [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
        /// A full-screen game or a presentation is running.
        static bool Busy => SHQueryUserNotificationState(out var s) == 0 && s is 2 or 3 or 4;

        /// Says something once when the drive drops below the limit, again when what's left has halved, and otherwise once a week.
        internal static bool TellLow(Notes n, long free, long limit, DateTime now)
        {
            if (free >= limit) { if (free > limit + limit / 10) n.Low = false; return false; }
            if (n.Low && free > n.LowFree / 2 && (now - new DateTime(n.LowAt)).TotalDays < 7) return false; n.Low = true; n.LowAt = now.Ticks; n.LowFree = free; return true;
        }

        public static int Check(string[] args)
        {
            if (args.Length < 2 || !int.TryParse(args[1], out var gb)) return 2; if (args.Length > 2) Ui.Prefs.Use(args[2]);
            using var one = new Mutex(true, "ClearDrive.Check", out bool first); if (!first || Busy) return 0;
            var f = Path.Combine(Ui.Prefs.Dir, "alerts.json"); Notes n; try { n = new JavaScriptSerializer().Deserialize<Notes>(File.ReadAllText(f)) ?? new Notes(); } catch { n = new Notes(); }
            var now = DateTime.Now; string title = null, text = null; long free = new DriveInfo(Guard.Sys).TotalFreeSpace; bool low = TellLow(n, free, gb * G, now), week = (now - new DateTime(n.Full)).TotalDays >= 6.5;
            Change big = null; Snapshot was = null;
            // An open ClearDrive is saving scans of its own.
            if (week && !Program.IsOpen) { n.Full = now.Ticks; try { big = Grew(out was); } catch (Exception e) { Ui.Prefs.Log("Weekly check: " + e.Message); } }
            string cause = big == null ? null : Path.GetFileName(big.Path) + " grew by " + Fmt.Size(big.Delta) + " since " + was.When.ToString("d MMM", System.Globalization.CultureInfo.InvariantCulture) + ".";
            if (low) { title = "Drive C has " + Fmt.Size(free) + " left"; text = (cause == null ? "" : cause + " ") + "Click to see what can be cleared."; }
            else if (cause != null) { title = "Drive C is filling up"; text = cause + " Click to have a look."; }
            else if ((now - new DateTime(n.Sick)).TotalDays >= 7 && Disks.Windows().Any(d => d.Value > 0)) { n.Sick = now.Ticks; title = "One of your drives has a problem"; text = "Windows has a warning for it. Click, then open Drives to see which one."; }
            try { File.WriteAllText(f, new JavaScriptSerializer().Serialize(n)); } catch { return 1; } // without its notes it would repeat itself every few hours
            if (title == null) return 0; Ui.Prefs.Log("Told you: " + title); using (var i = Tell(title, text, () => { Open(); WF.Application.ExitThread(); })) { using var t = new WF.Timer { Interval = 2 * 3600 * 1000 }; t.Tick += (s, e) => WF.Application.ExitThread(); t.Start(); WF.Application.Run(); } return 0;
        }
        static Change Grew(out Snapshot was)
        {
            var r = new Scanner { Readers = 4 }.Run(Guard.Sys, default); Growth.Save(r, Shell.IsAdmin); was = Growth.All().FirstOrDefault(s => s.Admin == Shell.IsAdmin && (r.When - s.When).TotalDays >= 5);
            return was == null ? null : Growth.Compare(r, was.Sizes).FirstOrDefault(c => c.Delta >= GREW && !c.Rest);
        }
        static void Open() { try { Process.Start(new ProcessStartInfo(Exe) { UseShellExecute = true }); } catch { } }

        /// A normal Windows notification. It lives as long as the icon it came from.
        public static WF.NotifyIcon Tell(string title, string text, Action click)
        {
            var i = new WF.NotifyIcon { Text = title.Length > 60 ? "ClearDrive" : title, Visible = false }; using (var s = typeof(Watch).Assembly.GetManifestResourceStream("app.ico")) i.Icon = s != null ? new System.Drawing.Icon(s, WF.SystemInformation.SmallIconSize) : System.Drawing.SystemIcons.Information;
            i.BalloonTipClicked += (o, e) => click(); i.MouseClick += (o, e) => { if (e.Button == WF.MouseButtons.Left) click(); }; i.Visible = true; i.ShowBalloonTip(15000, title, text, WF.ToolTipIcon.None); return i;
        }
    }
}
