using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace ClearDrive
{
    enum Verdict { Keep, Uninstall, Clean, Yours, Unsure }

    sealed class Info { public string Title, Text; public Verdict Verdict; public CleanRule Rule; public AppItem App; }

    /// Turns a path into plain words: what it is, who it belongs to, and what to do about it.
    static class Knowledge
    {
        static readonly Dictionary<string, (string t, string d, Verdict v)> Exact = new(StringComparer.OrdinalIgnoreCase);
        static Knowledge()
        {
            string W = Guard.Win, S = Guard.Sys, H = Guard.Home, L = Guard.Local, R = Guard.Roaming, PD = Guard.PData;
            void K(string p, string t, string d, Verdict v = Verdict.Keep) => Exact[p] = (t, d, v);
            K(S.TrimEnd('\\'), "Your system drive", "Everything on drive C. Pick a block to see what it is.");
            K(S, "Your system drive", "Everything on drive C. Pick a block to see what it is.");
            K(W, "Windows", "The operating system. Use Cleanup for the parts that can go.");
            K(W + @"\WinSxS", "Windows component store", "Every Windows component, used to install updates and repair the system. Most of it is shared with System32, so only its own extra space is counted here. Cleanup can trim replaced versions.");
            K(W + @"\System32", "Windows system files", "The core of Windows, including drivers."); K(W + @"\SysWOW64", "32-bit Windows files", "Lets 32-bit apps run. Many apps still need it.");
            K(W + @"\Installer", "Installer records", "Windows needs these to repair, update or uninstall your apps. Deleting them breaks uninstalling.");
            K(W + @"\SoftwareDistribution", "Windows Update storage", "Update history and downloads. Cleanup can clear the downloads."); K(W + @"\Fonts", "Fonts", "Every font installed on this PC.");
            K(W + @"\Prefetch", "Startup hints", "Helps apps open faster. It's small and Windows keeps it tidy by itself."); K(W + @"\assembly", ".NET libraries", "Shared code many apps need."); K(W + @"\Microsoft.NET", ".NET Framework", "Many apps, including this one, need it to run.");
            K(W + @"\SystemApps", "Built-in Windows apps", "Start, Search, Settings and other parts of the desktop."); K(W + @"\servicing", "Update engine", "Installs and removes Windows components.");
            K(S + "pagefile.sys", "Virtual memory", "Windows moves memory here when RAM fills up. Its size is managed for you."); K(S + "swapfile.sys", "Virtual memory for Store apps", "Works alongside the page file."); K(S + "hiberfil.sys", "Hibernation file", "Holds your open apps while the PC hibernates. Cleanup can turn it off.", Verdict.Clean);
            K(S + "System Volume Information", "Restore points", "System Restore snapshots and drive records. Adjust how much space they use in System Protection."); K(S + "Recovery", "Recovery tools", "Used to repair or reset Windows when it can't start."); K(S + "$Recycle.Bin", "Recycle Bin", "Files you deleted. Empty it from Cleanup.", Verdict.Clean);
            K(S + "Windows.old", "Previous Windows", "What you had before the last big upgrade. Remove it from Cleanup.", Verdict.Clean); K(S + "PerfLogs", "Performance logs", "Windows writes reports here. Usually empty."); K(S + "$WinREAgent", "Recovery update leftovers", "Files from updating the recovery tools. Remove them from Cleanup once they're older than 10 days.", Verdict.Clean);
            K(Guard.PF, "Installed programs", "Remove these from Apps, not by deleting folders.", Verdict.Uninstall); K(Guard.PF86, "Installed programs (32-bit)", "Remove these from Apps, not by deleting folders.", Verdict.Uninstall);
            K(Guard.PF + @"\WindowsApps", "Store apps", "Where Microsoft Store apps are installed. Remove them from Apps.", Verdict.Uninstall); K(Guard.PF + @"\Common Files", "Shared program files", "Parts that several programs use together, such as audio plug-ins."); K(Guard.PF86 + @"\Common Files", "Shared program files", "Parts that several programs use together, such as audio plug-ins.");
            K(PD, "Shared app data", "Data that apps keep for everyone on this PC. Open it and look inside."); K(PD + @"\Package Cache", "Installer cache", "Visual C++ and Visual Studio need these files to update or uninstall. Leave it."); K(PD + @"\Microsoft", "Windows shared data", "Defender, search and other Windows services keep data here.");
            K(S + "Users", "People's files", "One folder for each account on this PC."); K(H, "Your account", "Your files, plus settings and data your apps keep.", Verdict.Yours);
            K(H + @"\AppData", "App data", "Settings, caches and saved data for your apps. Open it and look inside."); K(L, "App data on this PC", "Caches and data that stay on this PC. This is where most hidden space goes."); K(R, "App settings", "Settings and data that belong to your account."); K(Guard.LocalLow, "App data (low access)", "Mostly saved games and data from Unity games. Look for your saves before deleting anything.", Verdict.Unsure);
            K(L + @"\Packages", "Store app data", "Settings and files of your Store apps. Removing an app in Apps clears its folder."); K(L + @"\Programs", "Programs installed for you", "Apps installed only for your account. Remove them from Apps.", Verdict.Uninstall); K(L + @"\Microsoft", "Windows and Office data", "Settings and caches for Microsoft apps. Cleanup clears the safe parts.");
            K(H + @"\Downloads", "Downloads", "Whatever you've downloaded. Old installers here can usually go.", Verdict.Yours); K(H + @"\Desktop", "Desktop", "Everything on your desktop.", Verdict.Yours); K(H + @"\Documents", "Documents", "Your documents. Many games also keep saves here.", Verdict.Yours); K(H + @"\Videos", "Videos", "Your videos, including game captures.", Verdict.Yours); K(H + @"\Pictures", "Pictures", "Your pictures and screenshots.", Verdict.Yours); K(H + @"\Music", "Music", "Your music.", Verdict.Yours);
            K(H + @"\.rustup", "Rust toolchains", "The Rust compiler. Remove it with: rustup self uninstall", Verdict.Uninstall); K(H + @"\.cargo", "Rust packages and tools", "Tools installed with Cargo, plus a download cache that Cleanup can clear."); K(H + @"\.gradle", "Gradle", "Build cache for Java and Android projects. Cleanup can clear it.", Verdict.Clean); K(H + @"\.nuget", "NuGet packages", "Downloaded .NET packages. Cleanup can clear them.", Verdict.Clean); K(H + @"\.vscode", "VS Code extensions", "Remove extensions from inside VS Code."); K(H + @"\.ssh", "SSH keys", "Your private sign-in keys. Losing them can lock you out of servers.");
            foreach (var pf in new[] { Guard.PF, Guard.PF86 }) foreach (var v in new[] { "VSTPlugins", "Steinberg\\VSTPlugins", @"Common Files\VST3", @"Common Files\VST2" }) K(pf + "\\" + v, "Audio plug-ins", "Instruments and effects for FL Studio, Ableton and other music apps. Uninstall each plug-in from Apps.", Verdict.Uninstall);
            K(Guard.PF86 + @"\Windows Kits", "Windows SDK", "Needed to build Windows apps. Uninstall Windows Software Development Kit from Apps if you don't.", Verdict.Uninstall); K(Guard.PF86 + @"\dotnet", ".NET (32-bit)", "Runs 32-bit .NET apps."); K(Guard.PF + @"\dotnet", ".NET", "Runs .NET apps.");
            K(R + @"\Code", "VS Code settings", "Settings, extensions data and unsaved files from Visual Studio Code."); K(H + @"\.claude", "Claude Code data", "Claude Code settings, memory and past sessions."); K(H + @"\.cache", "Tool caches", "Downloads kept by command-line tools and AI libraries.", Verdict.Unsure); K(H + @"\.local", "Command-line tools", "Tools installed for your account.");
            K(L + @"\Google\Chrome", "Chrome data", "Your Chrome profiles. Cleanup clears only the cache inside."); K(L + @"\D3DSCache", "DirectX shader cache", "Graphics code prepared for your games. Cleanup can clear it and games rebuild it.", Verdict.Clean); K(L + @"\NVIDIA", "NVIDIA shader caches", "Graphics code prepared for your games. Cleanup can clear it and games rebuild it.", Verdict.Clean);
            K(R + @"\.minecraft", "Minecraft", "Your worlds, mods and settings. Back up the saves folder before deleting anything.", Verdict.Yours);
            K(L + @"\Google\Chrome\User Data", "Chrome profiles", "Bookmarks, passwords, extensions and history. Cleanup clears only the cache inside.");
            K(S + "XboxGames", "Xbox and Game Pass games", "Remove these games from Apps.", Verdict.Uninstall);
        }

        static readonly (string ext, string text)[] Types =
        {
            (".mp4 .mkv .avi .mov .wmv .webm .m4v .ts", "Video"), (".zip .rar .7z .tar .gz .xz .cab", "Compressed archive"), (".iso .img .vhd .vhdx .vmdk .wim .esd", "Disk image"), (".exe .msi .msix .appx .msixbundle", "Program or installer"),
            (".wav .mp3 .flac .aiff .aif .ogg .m4a .aac .nki .ncw .nkx", "Audio"), (".jpg .jpeg .png .psd .tif .tiff .raw .heic .gif .webp .bmp .exr", "Image"), (".pak .ucas .utoc .vpk .bundle .assets .ress .forge .big .rpf", "Game data"),
            (".dll .sys .node .so", "Program component"), (".pdb .obj .lib .ilk .pch", "Build output"), (".log .etl .dmp .txt", "Log or text"), (".db .sqlite .ldb .mdb .dat .bin", "App data"), (".pdf .docx .pptx .xlsx .doc", "Document"), (".blend .fbx .uasset .umap .max .obj", "3D or game project"), (".gguf .safetensors .onnx .ckpt .pt", "AI model"),
        };
        public static string TypeOf(string name)
        {
            var e = Path.GetExtension(name); if (string.IsNullOrEmpty(e)) return "File"; e = e.ToLowerInvariant();
            foreach (var (x, t) in Types) if ((" " + x + " ").Contains(" " + e + " ")) return t;
            return e.TrimStart('.').ToUpperInvariant() + " file";
        }

        public static Info Describe(string path, bool isDir, List<CleanRule> rules, List<AppItem> apps)
        {
            var p = Fs.Clean(path) ?? path; if (p.Length == 2) p += "\\";
            if (Mover.At(p) is Moved mv) return new Info { Title = Path.GetFileName(p), Text = "You moved this folder to " + mv.Dest + ". Bring it back from the Move page.", Verdict = Verdict.Keep };
            if (Exact.TryGetValue(p, out var x)) return new Info { Title = x.t, Text = x.d, Verdict = x.v };
            if (!Fs.Within(p, Guard.Sys))
            {
                if (p.Length <= 3) return new Info { Title = "Drive " + p.Substring(0, 1), Text = "Everything stored on this drive.", Verdict = Verdict.Keep };
                if (Mover.All.FirstOrDefault(m => Fs.Same(m.Dest, p)) is Moved here) return new Info { Title = Path.GetFileName(p), Text = "ClearDrive moved this folder here from " + here.Src + ". Bring it back from the Move page.", Verdict = Verdict.Keep };
                var holds = apps.Where(a => a.At != null && !Fs.Same(a.At, p) && Fs.Within(a.At, p)).Select(a => a.Name).Distinct().ToList(); if (holds.Count > 0) return new Info { Title = Path.GetFileName(p), Text = "Holds " + Names(holds) + ". Uninstall from Apps to free this space.", Verdict = Verdict.Uninstall };
                if (Fs.Same(p.Substring(3), "$Recycle.Bin")) return new Info { Title = "Recycle Bin", Text = "Files you deleted from this drive. Empty it from the Drives page.", Verdict = Verdict.Keep };
            }
            foreach (var r in rules)
                foreach (var t in r.Targets)
                    if (t.Mask == null && Fs.Within(p, t.Path)) return new Info { Title = r.Title, Text = r.What + " " + r.After, Verdict = Verdict.Clean, Rule = r };
            if (Fs.Within(p, Guard.Win)) return new Info { Title = isDir ? "Part of Windows" : "Windows " + TypeOf(p).ToLowerInvariant(), Text = "Belongs to the operating system.", Verdict = Verdict.Keep };
            // The closest install folder wins, so a game inside a launcher is named as the game.
            var app = apps.Where(a => a.Location != null && Fs.Within(p, a.Location)).OrderByDescending(a => a.Location.Length).FirstOrDefault();
            if (app != null) return new Info { Title = Fs.Same(p, app.Location) ? app.Name : "Part of " + app.Name, Text = app.Locked ?? "Installed program. Uninstall " + app.Name + " from Apps to remove it cleanly.", Verdict = app.Locked != null ? Verdict.Keep : Verdict.Uninstall, App = app };
            foreach (var kv in Exact) if (kv.Value.v == Verdict.Keep && kv.Key.Length > 3 && Guard.Blocked(p) != null && Fs.Within(p, kv.Key) && !Fs.Within(Guard.Home, kv.Key)) return new Info { Title = "Part of " + LowerFirst(kv.Value.t), Text = kv.Value.d, Verdict = Verdict.Keep };

            foreach (var (root, where) in new[] { (Guard.Local, "data"), (Guard.Roaming, "settings and data"), (Guard.LocalLow, "game or app data"), (Guard.PData, "shared data"), (Guard.PF, "program files"), (Guard.PF86, "program files") })
            {
                if (!Fs.Within(p, root) || Fs.Same(p, root)) continue;
                var rest = p.Substring(root.Length + 1).Split('\\'); var top = rest[0]; var n = AppStore.Norm(top); var n2 = rest.Length > 1 ? AppStore.Norm(rest[1]) : null;
                var sub = root + "\\" + top;
                // Apps that are really installed inside this folder say more than any name does.
                var inside = apps.Where(a => a.Location != null && Fs.Within(a.Location, sub) && Fs.Within(a.Location, p)).Select(a => a.Name).Distinct().ToList();
                if (inside.Count > 0) return new Info { Title = top + " " + where, Text = "Holds " + Names(inside) + ". Uninstall from Apps to free this space.", Verdict = Verdict.Uninstall };
                var exact = n.Length < 3 ? null : apps.FirstOrDefault(a => AppStore.Norm(a.Name) == n || (n2 != null && AppStore.Norm(a.Name) == n2));
                if (exact != null && !exact.Broken) return new Info { Title = exact.Name + " " + where, Text = "Belongs to " + exact.Name + ". Uninstalling it from Apps also offers to remove this folder.", Verdict = Verdict.Uninstall, App = exact };
                var near = apps.Where(a => StartsWithWords(a.Name, n) || StartsWithWords(a.Publisher, n)).ToList(); var live = near.Where(a => !a.Broken).Select(a => a.Name).Distinct().ToList();
                if (live.Count > 0) return new Info { Title = top + " " + where, Text = (live.Count == 1 ? "Probably belongs to " : "Shared by ") + Names(live) + ". Keep it while you use " + (live.Count == 1 ? "it." : "any of them."), Verdict = Verdict.Unsure };
                if (near.Count > 0) return new Info { Title = top + " " + where, Text = "Left from " + near[0].Name + ", whose program files are already gone. Look inside for anything you want, then delete it.", Verdict = Verdict.Unsure };
                if (root == Guard.LocalLow) return new Info { Title = top, Text = "Probably saves or settings from a game. No installed app has this name.", Verdict = Verdict.Unsure };
                return new Info { Title = top + " " + where, Text = "No installed app has this name. It may be left over from something you removed, or belong to a portable app. Look inside before deleting it.", Verdict = Verdict.Unsure };
            }
            if (AppFolder(p, apps) is string af) return new Info { Title = Fs.Same(af, p) ? Path.GetFileName(p) + " content" : "Part of " + Path.GetFileName(af) + " content", Text = "Sounds, presets, plug-in files or saves that an app keeps in your folders. The app needs them, so remove them from inside the app.", Verdict = Verdict.Keep };
            if (Fs.Within(p, Guard.Home)) return new Info { Title = isDir ? Path.GetFileName(p) : TypeOf(p), Text = Path.GetFileName(p).StartsWith(".") ? "Settings or data that a tool keeps in your account folder." : isDir ? "One of your folders." : "One of your files.", Verdict = Path.GetFileName(p).StartsWith(".") ? Verdict.Unsure : Verdict.Yours };
            return new Info { Title = isDir ? Path.GetFileName(p) : TypeOf(p), Text = Guard.Blocked(p) ?? "Not part of Windows or any installed app that ClearDrive knows.", Verdict = Guard.Blocked(p) != null ? Verdict.Keep : Verdict.Unsure };
        }
        static string Names(List<string> l) => l.Count == 1 ? l[0] : l.Count == 2 ? l[0] + " and " + l[1] : l[0] + ", " + l[1] + " and " + (l.Count - 2) + " more";
        /// "Steam" matches "Steam Link", but "Code" doesn't match "CodeFN42".
        static bool StartsWithWords(string full, string n)
        {
            if (n.Length < 2 || string.IsNullOrEmpty(full)) return false; var acc = "";
            foreach (var w in full.Split(' ', ',', '.', '-', '_')) { acc += AppStore.Norm(w); if (acc == n) return true; if (acc.Length > n.Length) return false; }
            return false;
        }
        static string LowerFirst(string s) => s.Length > 1 && char.IsUpper(s[1]) ? s : char.ToLowerInvariant(s[0]) + s.Substring(1);

        static readonly HashSet<string> ContentFolders = new(StringComparer.OrdinalIgnoreCase) { "Splice", "Spitfire", "Image-Line", "Native Instruments", "Ableton", "iZotope", "Arturia", "IK Multimedia", "Addictive Drums 2", "XLN Audio", "Xfer", "SynthMaster", "Tone2", "FabFilter", "STL", "VEGAS", "My Games", "Rockstar Games", "FIFA 23", "Overwatch", "League of Legends", "Saved Games" };
        /// Some apps keep sounds, plug-ins and saves in the person's own folders. Returns that folder, or null.
        /// Projects and recordings inside them are the person's work, so those don't count.
        public static string AppFolder(string p, List<AppItem> apps)
        {
            var docs = Fs.Clean(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
            foreach (var root in new[] { docs, Guard.Home })
            {
                if (root == null || !Fs.Within(p, root) || Fs.Same(p, root)) continue; var parts = p.Substring(root.Length + 1).Split('\\'); var top = parts[0];
                if (Fs.Same(root, Guard.Home) && Fs.Within(root + "\\" + top, docs)) continue;
                if (parts.Any(s => Regex.IsMatch(s, @"^(Projects|User Library|Recorded|Recordings|Unreal Projects)$", RegexOptions.IgnoreCase))) return null;
                if (Guard.Blocked(root + "\\" + top) != null) return null; // Desktop, Downloads and the like
                var n = AppStore.Norm(top); if (ContentFolders.Contains(top) || n.Length >= 4 && apps.Any(a => AppStore.Norm(a.Name) == n || AppStore.Norm(a.Publisher) == n || StartsWithWords(a.Name, n) || StartsWithWords(a.Publisher, n))) return root + "\\" + top;
                return null;
            }
            return null;
        }

        static readonly Regex Library = new(@"^(steamapps|Epic Games|Riot Games|GOG Games|XboxGames|WindowsApps)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        /// Many games and portable programs never tell Windows they're installed. A program next to its own components gives them away.
        public static bool IsProgram(Node n)
        {
            if (n.Kids == null || Regex.IsMatch(n.Name, @"^(Downloads?|Desktop|Documents|Installers?|Setups?)$|\b(Presets?|Samples?|Projects?|Recordings?|Backups?)\b", RegexOptions.IgnoreCase)) return false; int exe = 0, dll = 0;
            foreach (var k in n.Kids) if (!k.IsDir) { if (k.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) exe++; else if (k.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) dll++; }
            return exe is > 0 and < 12 && (dll > 0 || n.Kids.Any(k => !k.IsDir && Regex.IsMatch(k.Name, @"^unins(tall|\d{3})?\.exe$", RegexOptions.IgnoreCase)));
        }
        /// Gives every folder one of four owners. Children inherit unless a rule says otherwise.
        public static void Classify(ScanResult s, List<CleanRule> rules, List<AppItem> apps)
        {
            var map = new Dictionary<string, Owner>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in new[] { Guard.PF, Guard.PF86, Guard.PData, Guard.Home + "\\AppData", Guard.Sys + "XboxGames", Guard.Sys + "SteamLibrary", Guard.Sys + "Games", Guard.Sys + "AMD", Guard.Sys + "NVIDIA", Guard.Sys + "Intel" }) map[p] = Owner.Apps;
            foreach (var p in new[] { Guard.Win, Guard.PData + "\\Microsoft", Guard.Sys + "Recovery", Guard.Sys + "System Volume Information", Guard.Sys + "PerfLogs", Guard.Sys + "Boot", Guard.Sys + "pagefile.sys", Guard.Sys + "swapfile.sys", Guard.Sys + "hiberfil.sys", Guard.Sys + "$WinREAgent", Guard.Sys + "Windows.old", Guard.Sys + "Users\\Default" }) map[p] = Owner.Windows;
            map[Guard.Sys + "Users"] = Owner.Yours; map[Guard.Sys + "$Recycle.Bin"] = Owner.Clearable;
            foreach (var t in rules.SelectMany(r => r.Targets)) if (t.Mask == null) { var c = Fs.Clean(t.Path); if (c != null) map[c] = Owner.Clearable; }
            s.ByOwner.Clear(); foreach (Owner o in Enum.GetValues(typeof(Owner))) s.ByOwner[o] = 0;
            var docsPath = Fs.Clean(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
            foreach (var root in new[] { Guard.Home, docsPath }) foreach (var k in s.Find(root)?.Kids ?? new List<Node>()) if (k.IsDir && !k.Name.StartsWith(".") && !map.ContainsKey(root + "\\" + k.Name) && AppFolder(root + "\\" + k.Name, apps) != null) map[root + "\\" + k.Name] = Owner.Apps;
            // Programs and game libraries outside the usual folders. Without this they'd look like files of yours.
            var drive = s.Root.Name; bool other = !Fs.Within(drive, Guard.Sys);
            foreach (var a in apps) foreach (var at in new[] { a.At, a.Location }) if (at != null && at.Length > 3 && Fs.Within(at, drive) && !map.ContainsKey(at)) map[at] = Owner.Apps;
            foreach (var m in Mover.All) if (Fs.Within(m.Dest, drive)) map[m.Dest] = Fs.Within(m.Src, Guard.Home) && !Fs.Within(m.Src, Guard.Home + "\\AppData") && !Path.GetFileName(m.Src).StartsWith(".") && AppFolder(m.Src, apps) == null ? Owner.Yours : Owner.Apps;
            if (other)
            {
                foreach (var n in new[] { "Program Files", "Program Files (x86)", "ProgramData", "SteamLibrary", "XboxGames" }) map[drive + n] = Owner.Apps;
                foreach (var n in new[] { "Windows", "System Volume Information", "Recovery", "Boot", "EFI", "WindowsApps", "WpSystem", "pagefile.sys", "swapfile.sys", "hiberfil.sys", "bootmgr" }) map[drive + n] = Owner.Windows;
                map[drive + "$Recycle.Bin"] = Owner.Clearable;
            }
            void Go(Node n, string path, Owner inherited, long[] sum)
            {
                var o = map.TryGetValue(path.Length > 3 ? path : path.TrimEnd('\\'), out var m) ? m : inherited;
                if (o == Owner.Yours && n.IsDir && n.Parent != null && (Library.IsMatch(n.Name) || (other || !Fs.Within(path, Guard.Home)) && IsProgram(n))) o = Owner.Apps;
                if (o == Owner.Yours && !n.IsDir && TypeOf(n.Name) == "Game data") o = Owner.Apps;
                if (o == Owner.Yours && n.IsDir && n.Name.StartsWith(".") && n.Parent != null && Fs.Same(n.Parent.Path, Guard.Home)) o = Owner.Apps;
                if (o == Owner.Apps && n.IsDir && Regex.IsMatch(n.Name, @"^(Projects|User Library|Recorded|Recordings)$", RegexOptions.IgnoreCase) && Fs.Within(path, docsPath)) o = Owner.Yours;
                n.Owner = n.Mostly = o;
                if (!n.IsDir) { sum[(int)o] += n.Size; return; }
                var own = new long[5]; own[(int)o] += n.SmallSize;
                if (n.Kids != null) foreach (var k in n.Kids) Go(k, path.EndsWith("\\") ? path + k.Name : path + "\\" + k.Name, o, own);
                long best = 0; for (int i = 1; i < 5; i++) { sum[i] += own[i]; if (own[i] > best && (i != (int)Owner.Clearable || own[i] > 0.9 * own.Sum())) { best = own[i]; n.Mostly = (Owner)i; } } // green only when nearly all of it can go
            }
            var all = new long[5]; Go(s.Root, s.Root.Name, Owner.Yours, all); foreach (Owner o in Enum.GetValues(typeof(Owner))) s.ByOwner[o] = all[(int)o];
        }
    }
}
