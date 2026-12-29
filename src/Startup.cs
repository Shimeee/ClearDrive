using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Media;
using Microsoft.Win32;

namespace ClearDrive
{
    enum StartKind { Run, Folder, Store, Task }

    /// Something that opens by itself when the person signs in.
    sealed class StartItem
    {
        public StartKind Kind; public string Name, Publisher, Command, Exe, Note, Where, Locked; public bool On, Caution, Missing; public ImageSource Icon; public AppItem App;
        public RegistryHive Hive; public string Approved, Value; // Run and Folder
        public string Family, TaskId; // Store
        public string TaskPath; // Task
    }

    /// Turns startup entries on and off the way Task Manager does. Entries are never deleted, so everything can be switched back.
    static class Startup
    {
        const string RUN = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", APPROVED = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
        const string STORE = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData";

        public static List<StartItem> List(List<AppItem> apps)
        {
            var l = new List<StartItem>();
            foreach (var (h, v, ap, who) in new[] { (RegistryHive.CurrentUser, RegistryView.Registry64, "Run", "Your account"), (RegistryHive.LocalMachine, RegistryView.Registry64, "Run", "Everyone on this PC"), (RegistryHive.LocalMachine, RegistryView.Registry32, "Run32", "Everyone on this PC") })
                try
                {
                    using var b = RegistryKey.OpenBaseKey(h, v); using var k = b.OpenSubKey(RUN); if (k == null) continue;
                    foreach (var n in k.GetValueNames()) if (n != "" && k.GetValue(n) is string cmd && cmd.Trim() != "") l.Add(Fill(new StartItem { Kind = StartKind.Run, Hive = h, Approved = ap, Value = n, Name = n, Command = cmd, Where = who, Exe = AppStore.ExeOf(cmd, out _) }, apps));
                }
                catch { }
            foreach (var (f, h, who) in new[] { (Environment.SpecialFolder.Startup, RegistryHive.CurrentUser, "Your account"), (Environment.SpecialFolder.CommonStartup, RegistryHive.LocalMachine, "Everyone on this PC") })
                try
                {
                    var dir = Environment.GetFolderPath(f); if (!Directory.Exists(dir)) continue;
                    foreach (var p in Directory.GetFiles(dir)) { var n = Path.GetFileName(p); if (Fs.Same(n, "desktop.ini")) continue; var t = Target(p); l.Add(Fill(new StartItem { Kind = StartKind.Folder, Hive = h, Approved = "StartupFolder", Value = n, Name = Path.GetFileNameWithoutExtension(n), Command = t ?? p, Where = who, Exe = t ?? p }, apps)); }
                }
                catch { }
            foreach (var i in l) i.On = IsOn(i);
            try { Store(l, apps); } catch { }
            try { Tasks(l, apps); } catch { }
            return l.OrderByDescending(i => i.On).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        static string Target(string lnk)
        {
            if (!lnk.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return null;
            try { dynamic sh = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")); string t = sh.CreateShortcut(lnk).TargetPath; return string.IsNullOrEmpty(t) ? null : t; } catch { return null; }
        }

        static bool Tool(string exe) => Regex.IsMatch(Path.GetFileName(exe ?? ""), @"^(conhost|cmd|powershell|pwsh|wscript|cscript|rundll32|regsvr32|mshta|explorer|python|pythonw|node|java|javaw|msedge)\.exe$", RegexOptions.IgnoreCase);

        static StartItem Fill(StartItem i, List<AppItem> apps)
        {
            var exe = Fs.Clean(i.Exe); if (exe != null) i.Exe = exe; i.Missing = exe != null && AppStore.IsGone(exe);
            if (exe != null && !Tool(exe)) i.App = apps.Where(a => a.Location != null && a.Kind == AppKind.Desktop && Fs.Within(exe, a.Location)).OrderByDescending(a => a.Location.Length).FirstOrDefault();
            string product = null, maker = null; if (exe != null && !Tool(exe)) try { var v = FileVersionInfo.GetVersionInfo(exe); product = new[] { v.FileDescription, v.ProductName }.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s)); maker = v.CompanyName; } catch { }
            // Launchers are often called "Update", so the installed app's name says more.
            if (i.App != null) i.Name = i.App.Name; else if (product != null && !Regex.IsMatch(product, @"^(update|launcher|setup|application)$", RegexOptions.IgnoreCase)) i.Name = product;
            i.Publisher = !string.IsNullOrWhiteSpace(maker) ? maker.Trim() : i.App?.Publisher; Explain(i); return i;
        }

        static void Explain(StartItem i)
        {
            var s = i.Name + " " + i.Value + " " + i.Command + " " + i.Publisher; bool Has(string r) => Regex.IsMatch(s, r, RegexOptions.IgnoreCase);
            if (i.Missing) i.Note = "Its program isn't there anymore, so this does nothing.";
            else if (Has(@"SecurityHealth|Avast|AVG|Norton|Kaspersky|Bitdefender|Malwarebytes|ESET|McAfee|Windows Defender")) { i.Note = "Part of your security software. Keep it on."; i.Caution = true; }
            else if (Has(@"Vanguard|vgtray")) i.Note = "Riot's anti-cheat. Valorant may ask you to restart the PC if it's off.";
            else if (Has(@"Realtek|RtkAud|\bNahimic|Synaptics|Elan\b|\bDriver\b|USB Audio|SoundGrid|WavesLocalServer")) { i.Note = "Works with your sound or other hardware. Some of its features may stop if it's off."; i.Caution = true; }
            else if (Has(@"Google ?Drive|OneDrive|Dropbox|MEGA|iCloud|Drive File Stream")) i.Note = "Files don't sync until you open it.";
            else if (Has(@"X-Mouse|DisplayFusion|PowerToys|AutoHotkey|Mouse|Keyboard|Razer|Logi|iCUE|SignalRGB|Afterburner|RivaTuner|RTSS|Core Temp|Fan ?Control|Control Center")) i.Note = "Its settings only work while it runs, so keep it on if you rely on it.";
            else if (Has(@"updat|jusched|Sched\b") && !Has(@"--processStart")) i.Note = "Checks for updates. You can still update from the app itself.";
            else if (Has(@"WARP|VPN|Hamachi|Windscribe|GlobalProtect")) i.Note = "Connects your network tool. Turn it on by hand when you need it.";
            else i.Note = "It still works when you open it yourself.";
        }

        // ------------------------------------------------------------ registry and startup folder
        static bool IsOn(StartItem i)
        {
            using var b = RegistryKey.OpenBaseKey(i.Hive, RegistryView.Registry64); using var k = b.OpenSubKey(APPROVED + i.Approved);
            return !(k?.GetValue(i.Value) is byte[] v && v.Length > 0 && (v[0] & 1) == 1);
        }

        static void Store(List<StartItem> l, List<AppItem> apps)
        {
            using var root = Registry.CurrentUser.OpenSubKey(STORE); if (root == null) return;
            foreach (var a in apps.Where(a => a.Family != null && a.Location != null))
            {
                using var f = root.OpenSubKey(a.Family); if (f == null) continue; string man = null;
                foreach (var t in f.GetSubKeyNames())
                {
                    using var k = f.OpenSubKey(t); if (!(k?.GetValue("State") is int st)) continue;
                    try { man ??= File.ReadAllText(Path.Combine(a.Location, "AppxManifest.xml")); } catch { man = ""; } if (man.IndexOf("TaskId=\"" + t + "\"", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    // 0 off, 1 turned off by the person, 2 on, 3 and 4 decided by a policy.
                    var i = new StartItem { Kind = StartKind.Store, Name = a.Name, Publisher = a.Publisher, Command = "Store app", Where = "Your account", Family = a.Family, TaskId = t, App = a, On = st is 2 or 4, Locked = st is 3 or 4 ? "Your organization decides this one." : null }; Explain(i); l.Add(i);
                }
            }
        }

        static dynamic Scheduler() { dynamic s = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")); s.Connect(); return s; }
        static void Tasks(List<StartItem> l, List<AppItem> apps)
        {
            void Go(dynamic dir)
            {
                foreach (dynamic t in dir.GetTasks(1))
                    try
                    {
                        dynamic d = t.Definition; bool logon = false; foreach (dynamic g in d.Triggers) if ((int)g.Type is 8 or 9 && (bool)g.Enabled) logon = true; if (!logon) continue;
                        string exe = null, args = null; foreach (dynamic a in d.Actions) if ((int)a.Type == 0) { exe = Environment.ExpandEnvironmentVariables(((string)a.Path ?? "").Trim('"')); args = a.Arguments; break; } if (string.IsNullOrEmpty(exe)) continue;
                        var i = new StartItem { Kind = StartKind.Task, Name = (string)t.Name, Command = (exe + " " + args).Trim(), Exe = exe, Where = "Scheduled task", TaskPath = (string)t.Path, On = (bool)t.Enabled }; var own = i.Name; Fill(i, apps); if (Tool(exe)) i.Name = own; l.Add(i);
                    }
                    catch { }
                foreach (dynamic f in dir.GetFolders(0)) if (!((string)f.Path).StartsWith(@"\Microsoft", StringComparison.OrdinalIgnoreCase)) Go(f);
            }
            Go(Scheduler().GetFolder("\\"));
        }

        /// Returns a problem to show, or null.
        public static string Set(StartItem i, bool on)
        {
            if (i.Locked != null) return i.Locked;
            try
            {
                if (i.Kind == StartKind.Task) { dynamic t = Scheduler().GetFolder("\\").GetTask(i.TaskPath); t.Enabled = on; i.On = (bool)t.Enabled; }
                else if (i.Kind == StartKind.Store)
                {
                    using var k = Registry.CurrentUser.OpenSubKey(STORE + "\\" + i.Family + "\\" + i.TaskId, true); if (k == null) return "Windows no longer lists this app.";
                    k.SetValue("State", on ? 2 : 1, RegistryValueKind.DWord); if (on) k.SetValue("UserEnabledStartupOnce", 1, RegistryValueKind.DWord); else k.SetValue("LastDisabledTime", DateTimeOffset.UtcNow.ToUnixTimeSeconds(), RegistryValueKind.QWord); i.On = (int)k.GetValue("State") == 2;
                }
                else
                {
                    using var b = RegistryKey.OpenBaseKey(i.Hive, RegistryView.Registry64); using var k = b.CreateSubKey(APPROVED + i.Approved);
                    var v = new byte[12]; v[0] = (byte)((k.GetValue(i.Value) is byte[] o && o.Length > 0 ? o[0] & ~1 : 2) | (on ? 0 : 1)); if (!on) BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(v, 4);
                    k.SetValue(i.Value, v, RegistryValueKind.Binary); i.On = IsOn(i);
                }
                return i.On == on ? null : "Windows didn't keep the change.";
            }
            catch (UnauthorizedAccessException) { return "This one applies to everyone on the PC, so it needs admin rights."; }
            catch (System.Security.SecurityException) { return "This one applies to everyone on the PC, so it needs admin rights."; }
            catch (Exception e) { return "Windows didn't change it: " + e.Message; }
        }
    }
}
