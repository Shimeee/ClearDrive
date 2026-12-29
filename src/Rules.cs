using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace ClearDrive
{
    enum Risk { Safe, Check }

    sealed class CleanRule
    {
        public string Id, Group, Title, What, After, Blocked; public Risk Risk;
        public List<CleanTarget> Targets = new(); public bool NeedsAdmin, Restore;
        public long Size; public int Count; public bool SizeKnown = true;
        public Action<CleanRule, CancellationToken> CustomMeasure;
        /// Returns a problem to show, or null when it worked.
        public Func<Action<string>, CancellationToken, string> CustomRun;

        public void Measure(CancellationToken ct)
        {
            if (CustomMeasure != null) { CustomMeasure(this, ct); return; }
            foreach (var t in Targets) Deleter.Measure(t, ct);
            Targets.RemoveAll(t => t.Size == 0);
            Targets.Sort((a, b) => b.Size.CompareTo(a.Size));
            Size = Targets.Sum(t => t.Size); Count = Targets.Sum(t => t.Count);
        }
    }

    static class Shell
    {
        public static int Run(string exe, string args, out string output, CancellationToken ct = default, Action<string> line = null, int timeoutSec = 1800, bool tied = false)
        {
            var sb = new StringBuilder();
            var psi = new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8 };
            using var p = new Process { StartInfo = psi };
            p.OutputDataReceived += (s, e) => { if (e.Data != null) { lock (sb) sb.AppendLine(e.Data); line?.Invoke(e.Data); } };
            p.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
            p.Start(); if (tied) Native.Tie(p.Handle); p.BeginOutputReadLine(); p.BeginErrorReadLine();
            var sw = Stopwatch.StartNew();
            while (!p.WaitForExit(200))
                if (ct.IsCancellationRequested || sw.Elapsed.TotalSeconds > timeoutSec) { try { p.Kill(); p.WaitForExit(5000); } catch { } output = sb.ToString(); return -1; }
            p.WaitForExit(); lock (sb) output = sb.ToString(); return p.ExitCode;
        }
        public static string Sys32(string f) => Path.Combine(Environment.SystemDirectory, f);
        public static int PS(string script, out string output, CancellationToken ct = default, int timeoutSec = 300) =>
            Run(Sys32(@"WindowsPowerShell\v1.0\powershell.exe"), "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " +
                Convert.ToBase64String(Encoding.Unicode.GetBytes("$ProgressPreference='SilentlyContinue';[Console]::OutputEncoding=[Text.Encoding]::UTF8;" + script)), out output, ct, null, timeoutSec);

        public static bool IsAdmin { get; } = new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent()).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        public static bool RebootPending
        {
            get
            {
                using var k = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                using var a = k.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending");
                using var b = k.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired");
                return a != null || b != null;
            }
        }
    }

    static class Rules
    {
        const string GW = "Windows leftovers", GT = "Temporary files", GG = "Games and graphics", GB = "Browsers", GA = "App caches", GD = "Developer tools";
        public static readonly string[] Groups = { GT, GW, GG, GB, GA, GD };

        static CleanTarget T(string label, params string[] parts) => new() { Label = label, Path = Path.Combine(parts) };

        public static List<CleanRule> Build()
        {
            string L = Guard.Local, R = Guard.Roaming, LL = Guard.LocalLow, W = Guard.Win, S = Guard.Sys, PD = Guard.PData, H = Guard.Home;
            var rules = new List<CleanRule>();
            CleanRule Add(string id, string group, Risk risk, string title, string what, string after, params CleanTarget[] t)
            { var r = new CleanRule { Id = id, Group = group, Risk = risk, Title = title, What = what, After = after, Targets = t.ToList() }; rules.Add(r); return r; }

            // ---------- Temporary files
            var ut = T("Your temp folder", L, "Temp"); ut.MinAgeHours = 24;
            var wt = T("Windows temp folder", W, "Temp"); wt.MinAgeHours = 24;
            Add("temp", GT, Risk.Safe, "Temporary files", "Working files that apps and installers left behind. Only files older than a day are included.", "Nothing changes. Files still in use are skipped.", ut, wt).NeedsAdmin = true;

            Add("dumps", GT, Risk.Safe, "Crash dumps and error reports", "Snapshots saved when an app or Windows crashed, kept for developers to read.", "You lose the details of past crashes. Keep them only if someone is helping you investigate one.",
                T("App crash dumps", L, "CrashDumps"), T("Your error reports", L, @"Microsoft\Windows\WER"), T("Archived reports", PD, @"Microsoft\Windows\WER\ReportArchive"),
                T("Queued reports", PD, @"Microsoft\Windows\WER\ReportQueue"), T("Blue screen dumps", W, "Minidump"), T("Kernel reports", W, "LiveKernelReports"),
                new CleanTarget { Label = "Full memory dump", Path = W, Mask = "MEMORY.DMP" }).NeedsAdmin = true;

            Add("thumbs", GT, Risk.Safe, "Thumbnail cache", "Small previews Windows keeps for pictures, videos and folders.", "Windows makes them again the next time you open a folder. Previews may load slowly once.",
                new CleanTarget { Label = "Thumbnails", Path = Path.Combine(L, @"Microsoft\Windows\Explorer"), Mask = "thumbcache_*.db" });

            var bin = Add("bin", GT, Risk.Check, "Recycle Bin", "Files you already deleted on this drive. They keep using space until the bin is emptied.", "Those files are gone for good. Have a look inside first if you're not sure.");
            bin.CustomMeasure = (r, ct) =>
            {
                var q = new Native.SHQUERYRBINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.SHQUERYRBINFO)) };
                if (Native.SHQueryRecycleBinW(S, ref q) == 0) { r.Size = q.i64Size; r.Count = (int)Math.Min(int.MaxValue, q.i64NumItems); }
            };
            bin.CustomRun = (say, ct) => { int rc = Native.SHEmptyRecycleBinW(IntPtr.Zero, S, 7); return rc == 0 ? null : "Windows couldn't empty the Recycle Bin."; };

            // ---------- Windows leftovers
            var pending = Shell.RebootPending ? "Restart Windows first. It still has an update to finish." : null;
            CleanRule Win(string id, Risk risk, string title, string what, string after, params CleanTarget[] t)
            { var r = Add(id, GW, risk, title, what, after, t); r.NeedsAdmin = true; r.Blocked = pending; return r; }

            var old = T("Previous Windows", S, "Windows.old"); old.RemoveSelf = true;
            Win("windowsold", Risk.Check, "Previous version of Windows", "The whole Windows you had before the last big upgrade, including its programs and settings.", "You can no longer go back to that version. Check that none of your own files are still in Windows.old\\Users.", old).Restore = true;

            var up = new[] { "$WINDOWS.~BT", "$Windows.~WS", "$GetCurrent", "$SysReset", "Windows10Upgrade", "$WinREAgent" }
                .Select(n => { var t = T(n, S, n); t.RemoveSelf = true; t.MinAgeHours = 24 * 10; return t; }).ToArray();
            Win("upgrade", Risk.Check, "Upgrade and update leftovers", "Setup files Windows used while upgrading or updating its recovery tools. Only files older than 10 days are included.", "You can't undo the update they came from. Windows downloads them again if it ever needs them.", up).Restore = true;

            var dl = T("Downloaded updates", W, @"SoftwareDistribution\Download"); dl.MinAgeHours = 24;
            Win("wu", Risk.Safe, "Downloaded update files", "Installers for Windows updates, most of them already installed.", "Windows downloads again anything it still needs.", dl);

            var dopt = Win("dopt", Risk.Safe, "Delivery Optimization cache", "Copies of updates kept so other PCs can fetch them from yours.", "Nothing changes for this PC.");
            dopt.CustomMeasure = (r, ct) => { r.Size = 0; if (Shell.IsAdmin) r.Size = Scanner.Measure(Path.Combine(W, @"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache"), ct); };
            dopt.CustomRun = (say, ct) => Shell.PS("Delete-DeliveryOptimizationCache -Force -ErrorAction Stop", out _, ct) == 0 ? null : "Windows didn't clear the Delivery Optimization cache.";

            Win("winlogs", Risk.Safe, "Old Windows logs", "Finished logs from installing updates and setting up Windows.", "You lose the history of past updates. Nothing else uses it.",
                new CleanTarget { Label = "Update logs", Path = Path.Combine(W, @"Logs\CBS"), Mask = "CbsPersist_*", MinAgeHours = 24 * 7 },
                new CleanTarget { Label = "Update traces", Path = Path.Combine(W, @"Logs\WindowsUpdate"), Mask = "*.etl", MinAgeHours = 24 * 7 },
                new CleanTarget { Label = "Repair logs", Path = Path.Combine(W, @"Logs\DISM"), Mask = "*.log;*.bak", MinAgeHours = 24 * 7 });

            var sxs = Win("winsxs", Risk.Check, "Replaced Windows components", "Older copies of system files that updates have replaced. ClearDrive uses Microsoft's own tool (DISM) for this.", "You can't uninstall updates that are already installed. This can take 10 minutes or more.");
            sxs.CustomMeasure = (r, ct) =>
            {
                r.Size = 0; if (!Shell.IsAdmin || pending != null) return;
                if (Shell.Run(Shell.Sys32("Dism.exe"), "/English /Online /Cleanup-Image /AnalyzeComponentStore", out var o, ct, null, 600) != 0) return;
                if (!Regex.IsMatch(o, @"Cleanup Recommended\s*:\s*Yes")) return;
                foreach (var key in new[] { "Backups and Disabled Features", "Cache and Temporary Data" })
                {
                    var m = Regex.Match(o, Regex.Escape(key) + @"\s*:\s*([\d.,]+)\s*(KB|MB|GB|bytes)", RegexOptions.IgnoreCase);
                    if (m.Success && double.TryParse(m.Groups[1].Value.Replace(",", ""), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var v))
                        r.Size += (long)(v * (m.Groups[2].Value.ToUpper() switch { "GB" => 1L << 30, "MB" => 1L << 20, "KB" => 1024, _ => 1 }));
                }
            };
            sxs.CustomRun = (say, ct) =>
            {
                int rc = Shell.Run(Shell.Sys32("Dism.exe"), "/English /Online /Cleanup-Image /StartComponentCleanup", out var o, default, l => { var m = Regex.Match(l, @"([\d.]+)%"); if (m.Success) say("Windows components " + m.Groups[1].Value + "%"); }, 5400);
                return rc == 0 || rc == 3010 ? null : "DISM stopped with error " + rc + ".";
            };

            var hib = Win("hiber", Risk.Check, "Hibernation file", "Space reserved for saving your open apps when the PC hibernates. Fast startup uses it too.", "Hibernate and fast startup turn off. To bring them back, run: powercfg /hibernate on");
            hib.CustomMeasure = (r, ct) => { var l = new List<Entry>(); Fs.List(S, l); r.Size = l.Where(e => Fs.Same(e.Name, "hiberfil.sys")).Select(e => e.Alloc).FirstOrDefault(); };
            hib.CustomRun = (say, ct) => Shell.Run(Shell.Sys32("powercfg.exe"), "/hibernate off", out _, ct) == 0 ? null : "Windows didn't turn hibernation off.";
            hib.Blocked = null;

            var drv = new[] { "AMD", "NVIDIA", "Intel" }.Select(n => { var t = T(n + " installer files", S, n); t.MinAgeHours = 24 * 7; return t; })
                .Append(new CleanTarget { Label = "NVIDIA downloads", Path = Path.Combine(PD, @"NVIDIA Corporation\Downloader"), MinAgeHours = 24 * 7 }).ToArray();
            Add("drivers", GW, Risk.Check, "Driver installer leftovers", "Files that graphics and chipset installers unpacked. The installed drivers live elsewhere.", "To repair or reinstall that driver, you'll need to download it again.", drv).NeedsAdmin = true;

            // ---------- Games and graphics
            Add("shaders", GG, Risk.Safe, "Shader caches", "Graphics code prepared for your games and apps, so they don't have to prepare it each time.", "Games rebuild it. Expect a longer first load, and some stutter the first time you play each one.",
                T("DirectX shaders", L, "D3DSCache"), T("NVIDIA DirectX", L, @"NVIDIA\DXCache"), T("NVIDIA OpenGL", L, @"NVIDIA\GLCache"), T("NVIDIA OptiX", L, @"NVIDIA\OptixCache"),
                T("NVIDIA per driver", LL, @"NVIDIA\PerDriverVersion\DXCache"), T("AMD DirectX", L, @"AMD\DxCache"), T("AMD DirectX 12", L, @"AMD\DxcCache"), T("AMD Vulkan", L, @"AMD\VkCache"), T("AMD OpenGL", L, @"AMD\GLCache"),
                T("AMD DirectX (low)", LL, @"AMD\DxCache"), T("AMD Vulkan (low)", LL, @"AMD\VkCache"), T("Intel", LL, @"Intel\ShaderCache"));

            var ubi = new List<CleanTarget>(); var up1 = Path.Combine(PD, @"Ubisoft\Ubisoft Game Launcher\patch");
            var vers = SubDirs(up1).Where(d => Regex.IsMatch(d, @"^\d+$")).OrderByDescending(long.Parse).ToList();
            foreach (var v in vers.Skip(1)) ubi.Add(new CleanTarget { Label = "Launcher version " + v, Path = Path.Combine(up1, v), RemoveSelf = true, MinAgeHours = 24 * 14 });
            Add("ubi", GG, Risk.Check, "Old Ubisoft Connect versions", "Update packages the Ubisoft launcher kept after installing them. The newest one is left alone.", "Nothing changes in your games. The launcher downloads an update again if it needs it.", ubi.ToArray()).NeedsAdmin = true;

            Add("launch", GG, Risk.Safe, "Game launcher web caches", "Store pages and images saved by Steam, Epic and Overwolf.", "The store pages load slower once.",
                T("Steam", L, @"Steam\htmlcache\Default\Cache"), T("Steam code", L, @"Steam\htmlcache\Default\Code Cache"), T("Steam graphics", L, @"Steam\htmlcache\Default\GPUCache"),
                T("Overwolf", L, @"Overwolf\CefBrowserCache\Cache"), T("Overwolf code", L, @"Overwolf\CefBrowserCache\Code Cache"));

            // ---------- Browsers
            foreach (var (name, dir) in new[] { ("Google Chrome", Path.Combine(L, @"Google\Chrome\User Data")), ("Microsoft Edge", Path.Combine(L, @"Microsoft\Edge\User Data")), ("Brave", Path.Combine(L, @"BraveSoftware\Brave-Browser\User Data")),
                ("Vivaldi", Path.Combine(L, @"Vivaldi\User Data")), ("Comet", Path.Combine(L, @"Perplexity\Comet\User Data")), ("Opera", Path.Combine(R, @"Opera Software\Opera Stable")), ("Opera GX", Path.Combine(R, @"Opera Software\Opera GX Stable")) })
            {
                if (!Fs.DirExists(dir)) continue;
                var ts = new List<CleanTarget>(); var lk = Path.Combine(dir, "lockfile");
                foreach (var p in SubDirs(dir).Where(d => d == "Default" || d.StartsWith("Profile ") || d == "Guest Profile").Append(""))
                    ts.AddRange(Chromium(Path.Combine(dir, p), p == "" ? "Shared" : p, lk));
                ts.AddRange(new[] { "component_crx_cache", "extensions_crx_cache" }.Select(n => new CleanTarget { Label = n == "component_crx_cache" ? "Component downloads" : "Extension downloads", Path = Path.Combine(dir, n), LockFile = lk }));
                Add("br-" + name, GB, Risk.Safe, name + " cache", "Copies of pages, images and scripts saved to load sites faster.", "Sites load slower once. Your passwords, history, bookmarks and sign-ins stay.", ts.ToArray());
            }
            var ff = Path.Combine(L, @"Mozilla\Firefox\Profiles");
            if (Fs.DirExists(ff)) Add("br-ff", GB, Risk.Safe, "Firefox cache", "Copies of pages, images and scripts saved to load sites faster.", "Sites load slower once. Your passwords, history, bookmarks and sign-ins stay.",
                SubDirs(ff).Select(p => new CleanTarget { Label = p, Path = Path.Combine(ff, p, "cache2"), LockFile = Path.Combine(R, @"Mozilla\Firefox\Profiles", p, "parent.lock") }).ToArray());

            // ---------- App caches: any app built on Chromium keeps the same folders, so they are found by shape, not by name
            var apps = new List<CleanTarget>();
            var known = new[] { "Google", "BraveSoftware", "Vivaldi", "Opera Software", "Perplexity", "Mozilla", "Microsoft", "Packages", "Temp", "Steam" };
            foreach (var root in new[] { L, R })
                foreach (var a in SubDirs(root).Where(a => !known.Contains(a, StringComparer.OrdinalIgnoreCase)))
                {
                    var d = Path.Combine(root, a); AppCache(apps, d, a);
                    foreach (var b in SubDirs(d)) { AppCache(apps, Path.Combine(d, b), b == "EBWebView" ? a : a + " · " + b); if (b != "EBWebView") AppCache(apps, Path.Combine(d, b, "EBWebView"), a + " · " + b); }
                }
            Add("appcache", GA, Risk.Safe, "App web caches", "Many apps are web pages in a window and save copies of what they load, like a browser does.", "Those apps load slower once. Your accounts and settings stay.", apps.ToArray());

            Add("spotify", GA, Risk.Check, "Spotify streaming cache", "Songs Spotify saved while you listened, so it can play them again without streaming.", "Songs stream again. You may need to redownload music saved for offline.", T("Streamed songs", L, @"Spotify\Data"));
            Add("stremio", GA, Risk.Check, "Stremio video cache", "Parts of videos you already watched in Stremio.", "Videos stream from the start again. Your library stays.", T("Watched videos", R, @"stremio\stremio-server\stremio-cache"));

            // ---------- Developer tools
            void Dev(string id, string title, string what, string after, params CleanTarget[] t) => Add(id, GD, Risk.Check, title, what, after, t);
            Dev("ue", "Unreal Engine derived data", "Shaders and compressed assets Unreal prepared for your projects.", "Projects stay intact, but the editor rebuilds this the next time you open each one. That can take a long time.",
                T("Shared cache", L, @"UnrealEngine\Common\DerivedDataCache"), T("Zen storage", L, @"UnrealEngine\Common\Zen\Data"));
            Dev("pkg", "Package manager caches", "Packages that npm, pip, NuGet, Gradle, Cargo and others keep after installing them.", "The next install or build downloads them again, so you'll need internet.",
                T("npm", L, @"npm-cache\_cacache"), T("npx", L, @"npm-cache\_npx"), T("Yarn", L, @"Yarn\Cache"), T("pnpm", L, @"pnpm-cache"), T("pip", L, @"pip\cache"), T("uv", L, @"uv\cache"), T("NuGet", H, @".nuget\packages"), T("NuGet downloads", L, @"NuGet\v3-cache"),
                T("Gradle", H, @".gradle\caches"), T("Gradle versions", H, @".gradle\wrapper\dists"), T("Cargo downloads", H, @".cargo\registry\cache"), T("Cargo sources", H, @".cargo\registry\src"), T("Go build", L, "go-build"));
            return rules;
        }

        static IEnumerable<string> SubDirs(string d)
        {
            var l = new List<Entry>(); if (!Fs.DirExists(d)) return Enumerable.Empty<string>(); Fs.List(d, l);
            return l.Where(e => e.IsDir && !e.IsLink).Select(e => e.Name).ToList();
        }

        static IEnumerable<CleanTarget> Chromium(string profile, string label, string lockFile) =>
            new[] { @"Cache\Cache_Data", "Code Cache", "GPUCache", "DawnCache", "DawnGraphiteCache", "DawnWebGPUCache", "GrShaderCache", "GraphiteDawnCache", "ShaderCache", "Media Cache" }
                .Select(n => new CleanTarget { Label = label + " · " + n.Split('\\')[0], Path = Path.Combine(profile, n), LockFile = lockFile });

        static void AppCache(List<CleanTarget> into, string dir, string label)
        {
            var subs = SubDirs(dir).ToList();
            bool Has(string n) => subs.Contains(n, StringComparer.OrdinalIgnoreCase);
            var name = Path.GetFileName(dir);
            if (Has("Code Cache") && (Has("Local Storage") || Has("Network") || Has("Session Storage"))) into.AddRange(Chromium(dir, label, Path.Combine(dir, "lockfile")));
            if (name == "EBWebView" && Has("Default")) { var lk = Path.Combine(dir, "lockfile"); into.AddRange(Chromium(Path.Combine(dir, "Default"), label, lk)); into.AddRange(Chromium(dir, label + " (shared)", lk)); }
        }
    }
}
