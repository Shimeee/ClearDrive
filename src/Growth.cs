using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace ClearDrive
{
    /// Folder sizes from one scan, kept so a later scan can show what grew.
    sealed class Snapshot
    {
        public string File; public DateTime When; public bool Admin; public long Free, Total; Dictionary<string, long> sizes;
        public Dictionary<string, long> Sizes => sizes ??= Growth.Load(File);
    }
    sealed class Change { public string Path; public Node Node; public long Was, Now; public bool Rest; public long Delta => Now - Was; }

    static class Growth
    {
        const long KEEP = 1 << 20, BIGFILE = 20 << 20; public static long Notice = 50 << 20;
        static string dir; public static string Dir { get => dir ??= Path.Combine(Ui.Prefs.Dir, "Scans"); set => dir = value; }

        public static List<Snapshot> All()
        {
            var l = new List<Snapshot>(); if (!Directory.Exists(Dir)) return l;
            foreach (var f in Directory.GetFiles(Dir, "*.scan"))
                try { using var r = Open(f); var h = r.ReadLine().Split('\t'); if (h[0] == "1") l.Add(new Snapshot { File = f, When = new DateTime(long.Parse(h[1])), Admin = h[2] == "1", Free = long.Parse(h[3]), Total = long.Parse(h[4]) }); } catch { }
            return l.OrderByDescending(s => s.When).ToList();
        }
        static StreamReader Open(string f) => new(new GZipStream(System.IO.File.OpenRead(f), CompressionMode.Decompress));
        internal static Dictionary<string, long> Load(string f)
        {
            var d = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase); using var r = Open(f); r.ReadLine(); string s;
            while ((s = r.ReadLine()) != null) { int t = s.IndexOf('\t'); if (t > 0) d[s.Substring(t + 1)] = long.Parse(s.Substring(0, t)); }
            return d;
        }

        /// Antivirus can hold an old scan open for a moment. It goes with a later scan instead, and this one still counts.
        static void Drop(string f) { try { System.IO.File.Delete(f); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        public static void Save(ScanResult s, bool admin)
        {
            Directory.CreateDirectory(Dir); var all = All(); var f = Path.Combine(Dir, s.When.ToString("yyyy-MM-dd HHmmss") + ".scan"); var tmp = f + ".tmp";
            using (var w = new StreamWriter(new GZipStream(System.IO.File.Create(tmp), CompressionLevel.Fastest)))
            {
                w.WriteLine("1\t" + s.When.Ticks + "\t" + (admin ? 1 : 0) + "\t" + s.Free + "\t" + s.Total);
                void Go(Node n, string p) { if (n.Size < (n.IsDir ? KEEP : BIGFILE)) return; w.WriteLine(n.Size + "\t" + p); if (n.Kids != null) foreach (var k in n.Kids) Go(k, p.EndsWith("\\") ? p + k.Name : p + "\\" + k.Name); }
                Go(s.Root, s.Root.Name);
            }
            if (System.IO.File.Exists(f)) System.IO.File.Delete(f); for (int i = 0; ; i++) try { System.IO.File.Move(tmp, f); break; } catch (IOException) when (i < 20) { System.Threading.Thread.Sleep(100); }
            // Scans repeat after every cleanup. Keeping only the last of a session leaves a useful starting point for next time.
            foreach (var o in all.Where(o => o.Admin == admin && (s.When - o.When).TotalMinutes is >= 0 and < 60)) Drop(o.File);
            foreach (var g in all.Where(o => (s.When - o.When).TotalDays > 7).GroupBy(o => o.Admin + ((s.When - o.When).TotalDays > 60 ? o.When.ToString("yyyy-MM") : o.When.ToString("yyyy-MM-dd")))) foreach (var o in g.OrderByDescending(o => o.When).Skip(1)) Drop(o.File);
        }

        /// Useful starting points: the last session, about a day, a week and a month ago.
        public static List<Snapshot> Baselines(DateTime now, bool admin)
        {
            // A scan without admin rights sees less, so mixing the two would invent changes.
            var l = All().Where(s => s.Admin == admin && (now - s.When).TotalMinutes >= 1).ToList(); var r = new List<Snapshot>();
            foreach (var d in new[] { 0, 0.8, 6.5, 28 }) { var s = l.FirstOrDefault(x => (now - x.When).TotalDays >= d); if (s != null && !r.Contains(s)) r.Add(s); }
            return r;
        }

        /// Folders that only group other folders. Naming one of these as the cause explains nothing.
        static readonly HashSet<string> Groups = new(new[] { Guard.Sys, Guard.Sys + "Users", Guard.Home, Guard.Home + "\\AppData", Guard.Local, Guard.Roaming, Guard.LocalLow, Guard.PF, Guard.PF86, Guard.PData, Guard.Local + "\\Programs", Guard.Local + "\\Packages", Guard.PF + "\\Common Files", Guard.PF86 + "\\Common Files",
            Guard.Home + "\\Documents", Guard.Home + "\\Desktop", Guard.Home + "\\Downloads", Guard.Home + "\\Videos", Guard.Home + "\\Pictures", Guard.Home + "\\Music" }, StringComparer.OrdinalIgnoreCase);

        /// The changes that matter, each named by the deepest folder that accounts for it.
        public static List<Change> Compare(ScanResult now, Dictionary<string, long> was)
        {
            var kidsWas = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in was.Keys) { int i = p.LastIndexOf('\\'); if (i < 0 || p.Length <= 3) continue; var up = i == 2 ? p.Substring(0, 3) : p.Substring(0, i); if (!kidsWas.TryGetValue(up, out var l)) kidsWas[up] = l = new(); l.Add(p); }
            var res = new List<Change>(); long Old(string p) => was.TryGetValue(p, out var v) ? v : 0;
            List<Change> Kids(string p, Node n)
            {
                var l = new List<Change>(); var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (n?.Kids != null) foreach (var k in n.Kids) { var kp = p.EndsWith("\\") ? p + k.Name : p + "\\" + k.Name; seen.Add(kp); if (!k.IsDir && k.Size < BIGFILE && Old(kp) == 0) continue; l.Add(new Change { Path = kp, Node = k, Was = Old(kp), Now = k.Size }); }
                if (kidsWas.TryGetValue(p, out var o)) foreach (var kp in o) if (!seen.Contains(kp)) l.Add(new Change { Path = kp, Was = Old(kp) });
                return l;
            }
            void Group(string p, Node n)
            {
                long told = 0;
                foreach (var c in Kids(p, n)) { told += c.Delta; if (Groups.Contains(c.Path)) { Group(c.Path, c.Node); continue; } if (Math.Abs(c.Delta) >= Notice) res.Add(Deepest(c)); }
                long rest = (n?.Size ?? 0) - Old(p) - told; if (Math.Abs(rest) >= Notice) res.Add(new Change { Path = p, Node = n, Was = 0, Now = rest, Rest = true });
            }
            Change Deepest(Change c)
            {
                while (c.Was > 0 && c.Now > 0) { var k = Kids(c.Path, c.Node).OrderByDescending(x => Math.Abs(x.Delta)).FirstOrDefault(); if (k == null || Math.Sign(k.Delta) != Math.Sign(c.Delta) || Math.Abs(k.Delta) < 0.8 * Math.Abs(c.Delta)) break; c = k; }
                return c;
            }
            Group(now.Root.Name, now.Root); return res.OrderByDescending(c => Math.Abs(c.Delta)).ToList();
        }
    }
}
