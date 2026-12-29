using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace ClearDrive
{
    enum AppKind { Desktop, Store, Windows }

    sealed class AppItem
    {
        /// Where it is really stored, once links are followed.
        public string Real; public string At => Real ?? Location;
        public string Name, Publisher, Version, Location, Note, Locked; public AppKind Kind;
        /// Other apps or hardware may depend on it.
        public bool Needed;
        public DateTime Installed, LastUsed; public long Size; public bool SizeIsEstimate = true;
        // desktop
        public RegistryHive Hive; public RegistryView View; public string KeyName, UninstallCmd, IconPath; public bool Msi;
        /// Its files were deleted by hand, so only the entry in Windows remains.
        public bool Broken;
        // store
        public string Package, Family, Logo;
        public ImageSource Icon;
    }

    sealed class Leftover { public string Path, Why, Kind; public long Size; public bool IsKey, Sure = true; }

    static class AppStore
    {
        const string UN = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        static readonly (RegistryHive, RegistryView)[] Hives = { (RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32), (RegistryHive.CurrentUser, RegistryView.Registry64) };

        public static List<AppItem> Desktop()
        {
            var list = new List<AppItem>(); var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (h, v) in Hives)
            {
                using var b = RegistryKey.OpenBaseKey(h, v); using var u = b.OpenSubKey(UN); if (u == null) continue;
                foreach (var kn in u.GetSubKeyNames())
                {
                    try
                    {
                        using var k = u.OpenSubKey(kn); if (k == null) continue;
                        string S(string n) => (k.GetValue(n) as string)?.Trim();
                        int I(string n) => k.GetValue(n) is int i ? i : 0;
                        var name = S("DisplayName");
                        if (string.IsNullOrEmpty(name) || I("SystemComponent") == 1 || !string.IsNullOrEmpty(S("ParentKeyName")) || !string.IsNullOrEmpty(S("ReleaseType"))) continue;
                        var cmd = S("UninstallString"); bool guid = Regex.IsMatch(kn, @"^\{[0-9A-Fa-f-]{36}\}$");
                        bool msi = guid && (I("WindowsInstaller") == 1 || (cmd ?? "").IndexOf("msiexec", StringComparison.OrdinalIgnoreCase) >= 0);
                        if (string.IsNullOrEmpty(cmd) && !msi) continue;
                        if (!seen.Add(name + "|" + S("DisplayVersion") + "|" + cmd)) continue;
                        var a = new AppItem { Name = name, Publisher = S("Publisher") ?? "", Version = S("DisplayVersion") ?? "", Hive = h, View = v, KeyName = kn, UninstallCmd = cmd, Msi = msi, IconPath = S("DisplayIcon"), Kind = AppKind.Desktop, Size = (long)(uint)I("EstimatedSize") * 1024 };
                        bool web = (cmd ?? "").IndexOf("--uninstall-app-id", StringComparison.OrdinalIgnoreCase) >= 0 || (cmd ?? "").IndexOf("--app-id", StringComparison.OrdinalIgnoreCase) >= 0;
                        // Web apps list the whole browser as their folder, so it is never used.
                        if (!web) a.Location = GoodLocation(S("InstallLocation")) ?? GoodLocation(DirOf(a.IconPath)) ?? GoodLocation(msi || web || !Regex.IsMatch(Path.GetFileName(ExeOf(cmd, out _) ?? ""), "unins|setup|remove", RegexOptions.IgnoreCase) ? null : DirOf(cmd));
                        if (!web && !msi) a.Broken = IsGone(S("InstallLocation")) && IsGone(ExeOf(cmd, out _));
                        if (DateTime.TryParseExact(S("InstallDate"), "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out var d)) a.Installed = d;
                        if (web) a.Note = "A website installed as an app. Removing it doesn't touch your browser.";
                        if (I("NoRemove") == 1) a.Locked = "Its maker or Windows doesn't allow removing it.";
                        if (a.Note == null) { a.Note = DesktopNote(a); a.Needed = a.Note != null; }
                        if (a.Broken) { a.Note = "Its files were deleted or moved. Only the entry in Windows is left."; a.Size = 0; a.Location = null; }
                        list.Add(a);
                    }
                    catch { }
                }
            }
            return list;
        }

        /// Gone means missing from a drive that is connected. An unplugged drive proves nothing.
        internal static bool IsGone(string s)
        {
            var p = Fs.Clean(s); if (p == null) return false;
            try
            {
                if (!new DriveInfo(p.Substring(0, 1)).IsReady || Fs.Exists(p)) return false;
                // Behind a link the files may simply sit on a drive that moved.
                for (var d = Path.GetDirectoryName(p); d != null && d.Length > 3; d = Path.GetDirectoryName(d)) { var at = Native.GetFileAttributesW(Fs.Long(d)); if (at != 0xFFFFFFFF && (at & Native.ATTR_REPARSE) != 0) return false; }
                return true;
            }
            catch { return false; }
        }

        public static string EntryKey(AppItem a) => (a.Hive == RegistryHive.CurrentUser ? "HKCU" : "HKLM") + "\\SOFTWARE\\" + (a.View == RegistryView.Registry32 ? "WOW6432Node\\" : "") + UN.Substring(9) + "\\" + a.KeyName;

        static string DesktopNote(AppItem a)
        {
            var n = a.Name;
            if (Regex.IsMatch(n, @"Visual C\+\+ .*Redistributable|\.NET .*Runtime|DirectX|WebView2|Windows Desktop Runtime|ASP\.NET|XNA Framework|OpenAL|Vulkan Run", RegexOptions.IgnoreCase)) return "Other apps and games need this to run. Keep it.";
            if (Regex.IsMatch(n, @"\bdriver\b|Chipset|Realtek|NVIDIA (Graphics|HD Audio|PhysX)|AMD Software|Intel\(R\)", RegexOptions.IgnoreCase)) return "Hardware on this PC may depend on it. Remove it only if you no longer use the device.";
            return null;
        }

        internal static string ExeOf(string cmd, out string args)
        {
            args = ""; if (string.IsNullOrWhiteSpace(cmd)) return null;
            cmd = Environment.ExpandEnvironmentVariables(cmd.Trim());
            if (cmd[0] == '"') { int e = cmd.IndexOf('"', 1); if (e < 0) return null; args = cmd.Substring(e + 1).Trim(); return cmd.Substring(1, e - 1); }
            // Unquoted paths may contain spaces: take the shortest prefix that is a real program.
            foreach (Match m in Regex.Matches(cmd, @"\.(exe|bat|cmd)(?=\s|$|,)", RegexOptions.IgnoreCase))
            { var p = cmd.Substring(0, m.Index + m.Length); if (File.Exists(p)) { args = cmd.Substring(m.Index + m.Length).Trim(); return p; } }
            int sp = cmd.IndexOf(' '); if (sp > 0) { args = cmd.Substring(sp + 1).Trim(); return cmd.Substring(0, sp); }
            return cmd;
        }

        static string DirOf(string s)
        {
            if (string.IsNullOrEmpty(s)) return null;
            try { var p = ExeOf(Regex.Replace(s, @",\s*-?\d+$", ""), out _); return p == null || p.Length < 4 ? null : Path.GetDirectoryName(Fs.Clean(p)); } catch { return null; }
        }

        /// An install folder is only trusted when it clearly belongs to one app.
        public static string GoodLocation(string s)
        {
            var p = Fs.Clean(s); if (p == null || p.Length <= 3 || !Fs.DirExists(p)) return null;
            if (Fs.Within(p, Guard.Win) || Fs.Within(p, Path.Combine(Guard.PData, "Package Cache")) || Fs.Within(p, Path.Combine(Guard.Local, "Package Cache")) || Fs.Within(p, Path.Combine(Guard.Local, "Temp"))) return null;
            foreach (var r in new[] { Guard.PF, Guard.PF86, Guard.PData, Guard.Local, Guard.Roaming, Guard.Home, Path.Combine(Guard.Local, "Programs"), Path.Combine(Guard.PF, "Common Files"), Path.Combine(Guard.PF86, "Common Files") })
                if (Fs.Within(r, p)) return null;
            if (p.IndexOf("\\.minecraft", StringComparison.OrdinalIgnoreCase) >= 0) return null; // worlds and saves
            if (Regex.IsMatch(Path.GetFileName(p), @"^(VST3?|VST ?Plugins|VST2|CLAP|Plug-Ins|Components|common|steamapps|Games|Epic Games|Riot Games|Program Files|Apps|.minecraft)$", RegexOptions.IgnoreCase)) return null; // shared by many apps, or holds personal data
            return Regex.IsMatch(Path.GetFileName(p), @"^(uninst.*|_?setup|installer|bin|InstallShield Installation Information)$", RegexOptions.IgnoreCase) && Fs.Within(p, Path.Combine(Guard.PF86, "InstallShield Installation Information")) ? null : p;
        }

        // ---------------------------------------------------------------- Store and built-in apps
        static readonly Dictionary<string, (string name, string note)> Known = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Microsoft.BingNews"] = ("News", "Microsoft's news reader. Safe to remove."), ["Microsoft.BingWeather"] = ("Weather", "Forecasts. Safe to remove."), ["Microsoft.BingSearch"] = ("Bing Search", "Adds web results to Windows Search. Local search works without it."),
            ["Microsoft.GetHelp"] = ("Get Help", "Opens Microsoft support articles. Some Windows troubleshooters use it."), ["Microsoft.WindowsMaps"] = ("Maps", "Microsoft's map app, now retired. Safe to remove."),
            ["Microsoft.MicrosoftSolitaireCollection"] = ("Solitaire & Casual Games", "Card games with ads. Safe to remove."), ["Microsoft.MicrosoftStickyNotes"] = ("Sticky Notes", "Notes on your desktop. Sync them before removing it."),
            ["Microsoft.ZuneVideo"] = ("Movies & TV", "Older video player. Media Player covers it."), ["Microsoft.ZuneMusic"] = ("Media Player", "Plays music and video. Install another player first if you remove it."),
            ["Microsoft.YourPhone"] = ("Phone Link", "Shows your phone's messages and photos on this PC."), ["MicrosoftWindows.CrossDevice"] = ("Cross Device Experience", "Works with Phone Link to share with your phone."),
            ["Microsoft.Windows.DevHome"] = ("Dev Home", "Developer dashboard, now retired. Safe to remove."), ["Microsoft.PowerAutomateDesktop"] = ("Power Automate", "Builds automated workflows. Safe to remove if you never open it."),
            ["MicrosoftCorporationII.QuickAssist"] = ("Quick Assist", "Lets someone you trust help you over the internet."), ["MicrosoftWindows.Client.WebExperience"] = ("Widgets", "The widgets board on the taskbar. Safe to remove."),
            ["Microsoft.StartExperiencesApp"] = ("Start Experiences", "Feeds the widgets board. Safe to remove."), ["Microsoft.Edge.GameAssist"] = ("Edge Game Assist", "A small browser for the Game Bar. Safe to remove."),
            ["Microsoft.XboxGameOverlay"] = ("Xbox Game Overlay", "Older part of the Game Bar."), ["Microsoft.XboxGamingOverlay"] = ("Xbox Game Bar", "Win+G overlay for recording and performance. Games may show a prompt without it."),
            ["Microsoft.Xbox.TCUI"] = ("Xbox Live interface", "Friend and party windows for Xbox games. Keep it if you play them."), ["Microsoft.XboxSpeechToTextOverlay"] = ("Xbox speech to text", "Game chat captions. Safe to remove if you don't use it."),
            ["Microsoft.XboxIdentityProvider"] = ("Xbox sign-in", "Xbox and Microsoft Store games sign in through this. Keep it if you play them."), ["Microsoft.GamingServices"] = ("Gaming Services", "Game Pass and Store games won't start without it."),
            ["Microsoft.GamingApp"] = ("Xbox", "The Xbox and Game Pass app. Keep it if you play Game Pass games."), ["Microsoft.WindowsCamera"] = ("Camera", "Takes photos and video with your webcam."), ["Microsoft.WindowsAlarms"] = ("Clock", "Alarms, timers and focus sessions."),
            ["Microsoft.WindowsSoundRecorder"] = ("Sound Recorder", "Records from your microphone."), ["Microsoft.WindowsCalculator"] = ("Calculator", "The Windows calculator."), ["Microsoft.WindowsNotepad"] = ("Notepad", "The Windows text editor."), ["Microsoft.Paint"] = ("Paint", "Simple image editor."),
            ["Microsoft.Windows.Photos"] = ("Photos", "Opens pictures by default. Install another viewer first if you remove it."), ["Microsoft.ScreenSketch"] = ("Snipping Tool", "Takes screenshots with Win+Shift+S."), ["Microsoft.WindowsTerminal"] = ("Terminal", "Runs PowerShell and Command Prompt."),
            ["Microsoft.WindowsFeedbackHub"] = ("Feedback Hub", "Sends feedback to Microsoft. Safe to remove."), ["Microsoft.Todos"] = ("Microsoft To Do", "Task lists. They stay in your Microsoft account."), ["Microsoft.OutlookForWindows"] = ("Outlook", "Mail and calendar. Your mail stays online."),
            ["Microsoft.MicrosoftOfficeHub"] = ("Microsoft 365 Copilot", "Launcher for Office apps. Office itself is separate."), ["Microsoft.Copilot"] = ("Copilot", "Microsoft's AI assistant. Safe to remove."), ["Clipchamp.Clipchamp"] = ("Clipchamp", "Video editor. Safe to remove if you don't use it."), ["MSTeams"] = ("Microsoft Teams", "Chat and meetings."),
            ["Microsoft.People"] = ("People", "Contacts app, now retired. Safe to remove."), ["Microsoft.549981C3F5F10"] = ("Cortana", "Retired assistant. Safe to remove."),
        };
        static readonly Regex Codec = new(@"(Video|Image|Media|Audio)Extensions?$", RegexOptions.IgnoreCase);

        public static List<AppItem> Store(CancellationToken ct = default)
        {
            var list = new List<AppItem>();
            Shell.PS("$ErrorActionPreference='SilentlyContinue';$s=@{};Get-StartApps|%{$f=($_.AppID -split '!')[0];if(!$s[$f]){$s[$f]=$_.Name}};" +
                "ConvertTo-Json -Compress -Depth 3 @(Get-AppxPackage|?{!$_.IsFramework -and !$_.IsResourcePackage}|%{[pscustomobject]@{N=$_.Name;P=$_.PackageFullName;F=$_.PackageFamilyName;L=$_.InstallLocation;R=[bool]$_.NonRemovable;S=\"$($_.SignatureKind)\";U=$_.Publisher;V=\"$($_.Version)\";D=$s[$_.PackageFamilyName]}})", out var o, ct, 90);
            int i = o.IndexOf('['); if (i < 0) return list;
            object[] arr; try { arr = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Deserialize<object[]>(o.Substring(i).Trim()); } catch { return list; }
            foreach (Dictionary<string, object> d in arr.OfType<Dictionary<string, object>>())
            {
                string G(string k) => d.TryGetValue(k, out var v) ? v as string : null;
                var id = G("N"); if (id == null) continue;
                var a = new AppItem { Package = G("P"), Family = G("F"), Location = G("L"), Version = G("V"), Kind = AppKind.Store, KeyName = id };
                bool sys = d["R"] is true || G("S") == "System", ms = (G("U") ?? "").Contains("O=Microsoft Corporation");
                if (id.EndsWith("ShellExtension", StringComparison.OrdinalIgnoreCase)) continue; // menu entry that belongs to a desktop app
                Manifest(a);
                a.Name = Known.TryGetValue(id, out var kn) ? kn.name : G("D") ?? a.Name ?? Pretty(id); if (a.Name.StartsWith("ms-resource:")) a.Name = Pretty(id);
                a.Note = kn.note;
                if (Codec.IsMatch(id)) { a.Kind = AppKind.Windows; a.Note = "Lets Windows open this video or image format. Remove it only if you never use the format."; }
                if (string.IsNullOrEmpty(a.Publisher)) a.Publisher = ms ? "Microsoft" : Regex.Match(G("U") ?? "", @"(?:CN|O)=""?([^,""]+)").Groups[1].Value;
                if (Guid.TryParse(a.Publisher, out _)) a.Publisher = "";
                if (ms && kn.name != null) a.Kind = AppKind.Windows;
                if (sys || Regex.IsMatch(id, @"^(MicrosoftWindows\.Speech|Microsoft\.Ink\.|windows\.immersive|Microsoft\.Win32WebViewHost)") || Guid.TryParse(id, out _)) { a.Kind = AppKind.Windows; a.Locked = "Part of Windows. Removing it would break system features."; }
                else if (Regex.IsMatch(id, @"WindowsStore$|DesktopAppInstaller$|StorePurchaseApp$|SecHealthUI$|Winget\.Source$|WinAppRuntime|WindowsAppRuntime|WidgetsPlatformRuntime|MicrosoftEdge|ApplicationCompatibility|Services\.Store")) { a.Kind = AppKind.Windows; a.Locked = "Windows uses this to install, update or run other apps."; }
                else if (id.IndexOf("LanguageExperiencePack", StringComparison.OrdinalIgnoreCase) >= 0) { a.Kind = AppKind.Windows; a.Name = "Language pack (" + Regex.Match(id, "[a-z]{2,3}-[A-Za-z]+$").Value + ")"; a.Locked = "A Windows display language. Remove it in Settings > Time & language."; }
                else if (id == "Microsoft.OneDriveSync") { a.Kind = AppKind.Windows; a.Locked = "Belongs to OneDrive. Uninstall Microsoft OneDrive instead."; }
                list.Add(a);
            }
            return list;
        }

        static string Pretty(string id) { var s = id.Substring(id.LastIndexOf('.') + 1); if (Regex.IsMatch(s, @"^[\d.]+$")) s = id; return Regex.Replace(s, "(?<=[a-z])(?=[A-Z])", " "); }

        static void Manifest(AppItem a)
        {
            try
            {
                var f = Path.Combine(a.Location ?? "", "AppxManifest.xml"); if (!File.Exists(f)) return;
                var x = System.Xml.Linq.XDocument.Load(f); string El(string n) => x.Descendants().FirstOrDefault(e => e.Name.LocalName == n && e.Parent.Name.LocalName == "Properties")?.Value;
                a.Name = Res(a, El("DisplayName")); a.Publisher = Res(a, El("PublisherDisplayName"));
                var logo = x.Descendants().Where(e => e.Name.LocalName == "VisualElements").Select(e => (string)e.Attribute("Square44x44Logo")).FirstOrDefault(s => s != null) ?? El("Logo");
                if (logo == null) return;
                var full = Path.Combine(a.Location, logo); var dir = Path.GetDirectoryName(full); if (!Directory.Exists(dir)) return;
                a.Logo = Directory.GetFiles(dir, Path.GetFileNameWithoutExtension(full) + "*.png").Where(p => p.IndexOf("contrast", StringComparison.OrdinalIgnoreCase) < 0)
                    .OrderByDescending(p => p.IndexOf("targetsize-48", StringComparison.OrdinalIgnoreCase) >= 0 ? 3 : p.IndexOf("scale-200", StringComparison.OrdinalIgnoreCase) >= 0 ? 2 : p.IndexOf("targetsize-256", StringComparison.OrdinalIgnoreCase) >= 0 ? 1 : 0).FirstOrDefault();
            }
            catch { }
        }

        static string Res(AppItem a, string s)
        {
            if (string.IsNullOrEmpty(s) || !s.StartsWith("ms-resource:")) return string.IsNullOrWhiteSpace(s) ? null : s;
            var k = s.Substring(12).TrimStart('/');
            foreach (var u in new[] { "ms-resource://" + a.KeyName + "/" + k, "ms-resource://" + a.KeyName + "/Resources/" + k })
            { var sb = new StringBuilder(512); if (Native.SHLoadIndirectString("@{" + a.Package + "?" + u + "}", sb, 512, IntPtr.Zero) == 0 && sb.Length > 0) return sb.ToString(); }
            return null;
        }

        // ---------------------------------------------------------------- details
        public static void Sizes(IEnumerable<AppItem> apps, ScanResult scan, Action<AppItem> done, CancellationToken ct)
        {
            var all = apps.Where(a => a.Location != null).ToList();
            foreach (var a in all)
            {
                if (ct.IsCancellationRequested) return;
                // A folder that also holds other apps would count them too.
                if (a.Kind == AppKind.Desktop && all.Count(b => b != a && b.Kind == AppKind.Desktop && !Fs.Same(b.Name, a.Name) && Fs.Within(b.Location, a.Location)) > 0) continue;
                var n = scan?.Find(a.Location); long s = n != null && !n.IsLink && !n.Denied ? n.Size : Scanner.Measure(a.Location, ct);
                if (s > 0 && !ct.IsCancellationRequested) { a.Size = s; a.SizeIsEstimate = false; done?.Invoke(a); }
            }
        }

        public static void LastUsed(List<AppItem> apps)
        {
            var use = new List<(string path, DateTime when)>();
            try
            {
                using var root = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist");
                foreach (var g in root?.GetSubKeyNames() ?? new string[0])
                {
                    using var c = root.OpenSubKey(g + "\\Count"); if (c == null) continue;
                    foreach (var vn in c.GetValueNames())
                    {
                        if (!(c.GetValue(vn) is byte[] b) || b.Length < 68) continue;
                        long ft = BitConverter.ToInt64(b, 60); if (ft <= 0) continue;
                        var s = new string(vn.Select(ch => ch >= 'a' && ch <= 'z' ? (char)('a' + (ch - 'a' + 13) % 26) : ch >= 'A' && ch <= 'Z' ? (char)('A' + (ch - 'A' + 13) % 26) : ch).ToArray());
                        s = s.Replace("{6D809377-6AF0-444B-8957-A3773F02200E}", Guard.PF).Replace("{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}", Guard.PF86);
                        try { use.Add((s, DateTime.FromFileTime(ft))); } catch { }
                    }
                }
            }
            catch { }
            // Windows also notes when each program last started. Reading that folder needs admin rights.
            var pf = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            try { foreach (var f in new DirectoryInfo(Path.Combine(Guard.Win, "Prefetch")).EnumerateFiles("*.pf")) { var m = Regex.Match(f.Name, @"^(.+)-[0-9A-F]{8}\.pf$", RegexOptions.IgnoreCase); if (m.Success && (!pf.TryGetValue(m.Groups[1].Value, out var o) || o < f.LastWriteTime)) pf[m.Groups[1].Value] = f.LastWriteTime; } } catch { }
            var links = use.Where(u => u.path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)).GroupBy(u => Norm(Path.GetFileNameWithoutExtension(u.path))).ToDictionary(g => g.Key, g => g.Max(u => u.when));
            foreach (var a in apps)
            {
                if (links.TryGetValue(Norm(a.Name), out var lw) && lw > a.LastUsed) a.LastUsed = lw;
                if (pf.Count > 0 && a.Kind == AppKind.Desktop && a.Location != null)
                    try { foreach (var x in Directory.EnumerateFiles(a.Location, "*.exe")) { var fn = Path.GetFileName(x); if (fn.Length > 5 && !Regex.IsMatch(fn, "unins|setup|update|crash|install", RegexOptions.IgnoreCase) && pf.TryGetValue(fn.Length > 29 ? fn.Substring(0, 29) : fn, out var w2) && w2 > a.LastUsed) a.LastUsed = w2; } } catch { }
            }
            foreach (var a in apps)
                foreach (var (p, w) in use)
                    if (w > a.LastUsed && (a.Family != null ? p.StartsWith(a.Family + "!", StringComparison.OrdinalIgnoreCase) : a.Location != null && Fs.Within(p, a.Location) && !Regex.IsMatch(Path.GetFileName(p), "^unins|uninstall|setup", RegexOptions.IgnoreCase))) a.LastUsed = w;
        }

        public static ImageSource LoadIcon(AppItem a)
        {
            try
            {
                if (a.Logo != null)
                {
                    var bi = new BitmapImage(); bi.BeginInit(); bi.CacheOption = BitmapCacheOption.OnLoad; bi.DecodePixelWidth = 64; bi.UriSource = new Uri(a.Logo); bi.EndInit(); bi.Freeze(); return bi;
                }
                var s = a.IconPath; int idx = 0;
                if (!string.IsNullOrEmpty(s)) { var m = Regex.Match(s, @",\s*(-?\d+)\s*$"); if (m.Success) { idx = int.Parse(m.Groups[1].Value); s = s.Substring(0, m.Index); } s = Environment.ExpandEnvironmentVariables(s.Trim().Trim('"')); }
                if (string.IsNullOrEmpty(s) || !File.Exists(s))
                {
                    idx = 0; s = a.Location == null || !Directory.Exists(a.Location) ? null : Directory.EnumerateFiles(a.Location, "*.exe").Where(f => !Regex.IsMatch(Path.GetFileName(f), "unins|setup|crash|update|helper", RegexOptions.IgnoreCase)).OrderByDescending(f => new FileInfo(f).Length).FirstOrDefault();
                    if (s == null) return null;
                }
                if (Native.SHDefExtractIconW(s, idx, 0, out var h, IntPtr.Zero, 64) != 0 || h == IntPtr.Zero) return null;
                try { var src = Imaging.CreateBitmapSourceFromHIcon(h, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions()); src.Freeze(); return src; } finally { Native.DestroyIcon(h); }
            }
            catch { return null; }
        }

        // ---------------------------------------------------------------- uninstall
        public static bool StillInstalled(AppItem a)
        {
            if (a.Kind != AppKind.Desktop) { Shell.PS("if(Get-AppxPackage|?{$_.PackageFullName -eq '" + a.Package.Replace("'", "''") + "'}){'YES'}else{'NO'}", out var o); return o.Contains("YES"); }
            using var b = RegistryKey.OpenBaseKey(a.Hive, a.View); using var k = b.OpenSubKey(UN + "\\" + a.KeyName);
            return k != null && !string.IsNullOrEmpty(k.GetValue("DisplayName") as string);
        }

        /// Starts the app's own uninstaller. Returns a problem to show, or null.
        public static string StartUninstall(AppItem a, out Process proc)
        {
            proc = null;
            try
            {
                if (a.Msi) { proc = Process.Start(new ProcessStartInfo(Shell.Sys32("msiexec.exe"), "/X" + a.KeyName) { UseShellExecute = false }); return null; }
                var exe = ExeOf(a.UninstallCmd, out var args);
                var url = Regex.Match(a.UninstallCmd, @"\b(steam://uninstall/\d+|com\.epicgames\.launcher://\S+)");
                // Launchers should run as the normal user, so Explorer opens them instead of this elevated app.
                if (url.Success) { proc = Process.Start(new ProcessStartInfo(Path.Combine(Guard.Win, "explorer.exe"), "\"" + url.Value.TrimEnd('"') + "\"") { UseShellExecute = false }); return null; }
                if (exe == null) return "This app's uninstall information is damaged.";
                if (exe.Contains("\\") && !File.Exists(exe)) return "Its uninstaller is missing: " + exe;
                proc = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = true, WorkingDirectory = exe.Contains("\\") ? Path.GetDirectoryName(exe) : "" });
                return null;
            }
            catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 1223) { return "You cancelled the Windows permission prompt."; }
            catch (Exception e) { return "The uninstaller didn't start: " + e.Message; }
        }

        public static string RemovePackage(AppItem a)
        {
            if (a.Locked != null) return a.Locked;
            var p = a.Package.Replace("'", "''"); var n = a.KeyName.Replace("'", "''");
            int rc = Shell.PS("try{Remove-AppxPackage -Package '" + p + "' -ErrorAction Stop}catch{$_.Exception.Message;exit 3}" +
                (Shell.IsAdmin ? ";try{Get-AppxProvisionedPackage -Online|?{$_.DisplayName -eq '" + n + "'}|Remove-AppxProvisionedPackage -Online|Out-Null}catch{}" : ""), out var o);
            if (rc == 0) return null;
            var line = o.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "error " + rc;
            return "Windows didn't remove it: " + line;
        }

        // ---------------------------------------------------------------- what an uninstaller leaves behind
        static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> norms = new();
        public static string Norm(string s) => norms.GetOrAdd(s ?? "", NormCore);
        static string NormCore(string s)
        {
            s = Regex.Replace(s ?? "", @"\((x64|x86|64-bit|32-bit|User|Machine|[^)]*version[^)]*)\)|\b(x64|x86|64-bit|32-bit)\b", "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"(\s+(version|v)?\s*\d+(\.\d+)+.*$)", "", RegexOptions.IgnoreCase);
            return Regex.Replace(s, @"[^\p{L}\p{Nd}+#]", "").ToLowerInvariant();
        }

        public static List<Leftover> Leftovers(AppItem a, List<AppItem> stillThere)
        {
            var res = new List<Leftover>(); var name = Norm(a.Name); var pub = Norm(a.Publisher);
            var others = stillThere.Where(o => o != a).ToList();
            bool Shared(string dir) => others.Any(o => o.Location != null && (Fs.Within(o.Location, dir) || Fs.Within(dir, o.Location))) || others.Any(o => Norm(o.Name) == Norm(Path.GetFileName(dir)));
            void Dir(string d, string why)
            {
                d = Fs.Clean(d); if (d == null || !Fs.DirExists(d) || res.Any(r => !r.IsKey && Fs.Within(d, r.Path)) || Shared(d) || Guard.Blocked(d) != null) return;
                if ((Native.GetFileAttributesW(Fs.Long(d)) & Native.ATTR_REPARSE) != 0) return;
                res.Add(new Leftover { Path = d, Why = why, Kind = "Folder", Size = Scanner.Measure(d) });
            }
            foreach (var m in Mover.All)
                if ((a.Location != null && Fs.Within(m.Src, a.Location) || name.Length >= 3 && Norm(Path.GetFileName(m.Src)) == name) && Fs.DirExists(m.Dest) && !Shared(m.Src)) res.Add(new Leftover { Path = m.Dest, Why = "ClearDrive moved this folder of the app here", Kind = "Folder", Size = Scanner.Measure(m.Dest) });
            if (a.Kind == AppKind.Desktop && a.Location != null)
            {
                int had = res.Count; Dir(a.Location, "The folder it was installed in"); var leaf = Norm(Path.GetFileName(a.Location));
                // Registry entries sometimes point at a folder that holds more than the app, so a different name needs a look first.
                if (res.Count > had && !(leaf.Length >= 3 && name.Length >= 3 && (name.Contains(leaf) || leaf.Contains(name)))) { res[had].Sure = false; res[had].Why = "Registered as its install folder, but the name is different. Look inside first"; }
            }
            if (name.Length >= 3)
            {
                foreach (var root in new[] { Guard.Roaming, Guard.Local, Guard.LocalLow, Guard.PData, Guard.PF, Guard.PF86, Path.Combine(Guard.Local, "Programs") })
                {
                    var l = new List<Entry>(); Fs.List(root, l);
                    foreach (var e in l.Where(e => e.IsDir && !e.IsLink).ToList())
                    {
                        var d = Path.Combine(root, e.Name); var n = Norm(e.Name);
                        if (n == name) Dir(d, "Has the same name as the app");
                        else if (n.Length >= 3 && n == pub) { var l2 = new List<Entry>(); Fs.List(d, l2); foreach (var f in l2.Where(f => f.IsDir && !f.IsLink && Norm(f.Name) == name)) Dir(Path.Combine(d, f.Name), "Has the same name as the app, in its maker's folder"); }
                    }
                }
                if (a.Kind == AppKind.Desktop && !others.Any(o => Norm(o.Name) == name))
                    foreach (var (h, v) in Hives)
                    {
                        using var b = RegistryKey.OpenBaseKey(h, v); using var sw = b.OpenSubKey("SOFTWARE"); if (sw == null) continue;
                        void Key(string sub) { var full = (h == RegistryHive.CurrentUser ? "HKCU" : "HKLM") + "\\SOFTWARE\\" + (v == RegistryView.Registry32 ? "WOW6432Node\\" : "") + sub; if (!res.Any(r => Fs.Same(r.Path, full))) res.Add(new Leftover { Path = full, Kind = "Registry", IsKey = true, Why = "Saved settings with the app's name" }); }
                        foreach (var n in sw.GetSubKeyNames())
                        {
                            if (Fs.Same(n, "Microsoft") || Fs.Same(n, "Classes") || Fs.Same(n, "Policies") || Fs.Same(n, "WOW6432Node")) continue;
                            if (Norm(n) == name) Key(n);
                            else if (pub.Length >= 3 && Norm(n) == pub) try { using var pk = sw.OpenSubKey(n); foreach (var m in pk?.GetSubKeyNames() ?? new string[0]) if (Norm(m) == name) Key(n + "\\" + m); } catch { }
                        }
                    }
            }
            return res;
        }

        /// Saves the key to a .reg file first, so double-clicking that file brings it back.
        public static string RemoveKey(string full, string backupDir)
        {
            var parts = full.Split(new[] { '\\' }, 2); if (parts.Length < 2 || !parts[1].StartsWith("SOFTWARE\\", StringComparison.OrdinalIgnoreCase) || parts[1].Trim('\\').Split('\\').Length < 2) return "Not an app key.";
            Directory.CreateDirectory(backupDir);
            var f = Path.Combine(backupDir, DateTime.Now.ToString("yyyyMMdd-HHmmss-") + Regex.Replace(parts[1], @"[^\w]+", "_") + ".reg");
            if (Shell.Run(Shell.Sys32("reg.exe"), "export \"" + full + "\" \"" + f + "\" /y", out _) != 0 || !File.Exists(f)) return "Couldn't back up the key, so it was left alone.";
            return Shell.Run(Shell.Sys32("reg.exe"), "delete \"" + full + "\" /f", out _) == 0 ? null : "Windows didn't delete the key.";
        }
    }
}
