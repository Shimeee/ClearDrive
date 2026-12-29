using System;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;

[assembly: TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]
[assembly: System.Reflection.AssemblyTitle("ClearDrive")]
[assembly: System.Reflection.AssemblyProduct("ClearDrive")]
[assembly: System.Reflection.AssemblyVersion("1.2.0.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.2.0.0")]
namespace System.Runtime.CompilerServices { class IsExternalInit { } }

namespace ClearDrive
{
    static class Program
    {
        const string ONE = "ClearDrive.SingleInstance";
        /// Another ClearDrive window is open. One with admin rights can't be opened from here, which also answers the question.
        public static bool IsOpen { get { try { if (!Mutex.TryOpenExisting(ONE, out var m)) return false; m.Dispose(); return true; } catch (UnauthorizedAccessException) { return true; } } }

        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--check") return Watch.Check(args);
#if DEV
            Watch.TaskName += " (test)";
            if (args.Length > 1 && args[0] == "--probe") return Probe.Run(args[1]);
            if (args.Length > 2 && args[0] == "--programs") return Probe.Programs(args[1], args[2]);
            if (args.Length > 1 && args[0] == "--newtest") return NewTest.Run(args[1], args[2]);
            if (args.Length > 1 && args[0] == "--selftest") return SelfTest.Run(args[1], args[2]);
            if (args.Length > 2 && args[0] == "--movetest") return MoveTest.Run(args[1], args[2], args[3]);
            if (args.Length > 1 && args[0] == "--starttest") return StartTest.Run(args[1]);
            if (args.Length > 0 && args[0] == "--tietest") return Shell.Run(Shell.Sys32("ping.exe"), "-n 40 127.0.0.1", out _, default, null, 60, true);
            if (args.Length > 1 && args[0] == "--scan") { Report(args[1]); return 0; }
#endif
#if !DEV
            // --here: stay with the rights it was started with. The copy that was just given admin rights gets it too, so this can't repeat.
            if (!args.Contains("--here"))
            {
                if (IsOpen) { System.Windows.MessageBox.Show("ClearDrive is already open.", "ClearDrive"); return 0; }
                if (!Shell.IsAdmin) try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(typeof(Program).Assembly.Location, "--here") { UseShellExecute = true, Verb = "runas" }); return 0; } catch (System.ComponentModel.Win32Exception) { }
            }
            // After "Restart as admin" the old window needs a moment to close.
            Mutex one = null; for (int i = 0; i < 30 && one == null; i++) if (IsOpen) Thread.Sleep(100); else one = new Mutex(true, ONE);
            if (one == null) { System.Windows.MessageBox.Show("ClearDrive is already open.", "ClearDrive"); return 0; }
            using (one)
#endif
            return Ui.App.Start(args);
        }
#if DEV
        static void Report(string file)
        {
            var sb = new StringBuilder(); var clk = System.Diagnostics.Stopwatch.StartNew(); void St(string x) { sb.AppendLine($"@{clk.Elapsed.TotalSeconds:0.0}s {x}"); File.WriteAllText(file, sb.ToString()); } var rules = Rules.Build(); St("rules built");
            var tr = System.Threading.Tasks.Task.Run(() => { var w = System.Diagnostics.Stopwatch.StartNew(); foreach (var r in rules) r.Measure(default); return w.Elapsed; });
            var s = new Scanner().Run(Guard.Sys, default); sb.AppendLine($"scan {s.Took.TotalSeconds:0.0}s files {s.Files:N0} dirs {s.Dirs:N0} denied {s.Denied} counted {Fmt.Size(s.Counted)} used {Fmt.Size(s.Used)} unseen {Fmt.Size(s.Unseen)} mem {Fmt.Size(GC.GetTotalMemory(false))}");
            St("scanned"); sb.AppendLine("rules " + tr.Result); St("rules measured"); var early = AppStore.Desktop(); Knowledge.Classify(s, rules, early); foreach (var o in s.ByOwner) sb.AppendLine($"  {o.Key} {Fmt.Size(o.Value)}");
            foreach (var r in rules.OrderByDescending(r => r.Size)) { sb.AppendLine($"[{r.Risk}] {Fmt.Size(r.Size),9} {r.Count,7} {r.Title}" + (r.Blocked != null ? "  BLOCKED " + r.Blocked : "")); foreach (var t in r.Targets.Take(9)) sb.AppendLine($"        {Fmt.Size(t.Size),9}  {t.Label}  {t.Path}{(t.InUse() ? "  (running)" : "")}"); }
            St("classified"); var d = AppStore.Desktop(); St("desktop"); var st = AppStore.Store(); var all = d.Concat(st).ToList(); St("store"); AppStore.LastUsed(all); St("lastused"); AppStore.Sizes(all, s, null, default); St("sizes");
            sb.AppendLine($"apps desktop {d.Count} store {st.Count}"); foreach (var a in all.OrderByDescending(a => a.Size)) sb.AppendLine($"  {a.Kind,-8} {Fmt.Size(a.Size),9}{(a.SizeIsEstimate ? "~" : " ")} {Fmt.Ago(a.LastUsed),-14} {a.Name} | {a.Publisher} | {a.Location} | {(a.Broken ? "BROKEN " + AppStore.EntryKey(a) + " " : "")}{(a.Locked != null ? "LOCKED " : "")}{a.Note}");
            sb.AppendLine("--- describe"); foreach (var top in new[] { Guard.Home + "\\Documents", Guard.Sys, Guard.PData, Guard.Local, Guard.Roaming, Guard.PF, Guard.PF86, Guard.Home }) foreach (var k in s.Find(top)?.Kids?.Take(12) ?? Enumerable.Empty<Node>()) { var i = Knowledge.Describe(k.Path, k.IsDir, rules, all); sb.AppendLine($"{Fmt.Size(k.Size),9} {k.Path} => [{i.Verdict}] {i.Title}: {i.Text}"); }
            File.WriteAllText(file, sb.ToString());
        }
#endif
    }
}
