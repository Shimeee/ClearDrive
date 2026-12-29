using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ClearDrive
{
    enum Owner : byte { None, Windows, Apps, Yours, Clearable }

    sealed class Node
    {
        public string Name; public Node Parent; public List<Node> Kids;
        public long Size, Length, Written; public int Files;
        public long SmallSize; public int SmallCount;
        public bool IsDir, IsLink, Denied; public Owner Owner;
        /// Whoever holds most of what is inside. This is what the map colours by.
        public Owner Mostly;
        public string Path
        {
            get
            {
                if (Parent == null) return Name;
                var parts = new Stack<string>(); var n = this;
                while (n.Parent != null) { parts.Push(n.Name); n = n.Parent; }
                return n.Name + string.Join("\\", parts);
            }
        }
        public DateTime Modified => Written > 0 ? DateTime.FromFileTime(Written) : DateTime.MinValue;
        public Node Child(string name) => Kids?.FirstOrDefault(k => Fs.Same(k.Name, name));
    }

    sealed class ScanResult
    {
        public Node Root; public long Total, Free, Counted, Files, Dirs; public int Denied; public TimeSpan Took; public DateTime When;
        public Dictionary<Owner, long> ByOwner = new();
        public long Used => Total - Free;
        /// NTFS bookkeeping, shadow copies and folders Windows won't let us read.
        public long Unseen => Math.Max(0, Used - Counted);
        public Node Find(string path)
        {
            if (path == null || !Fs.Within(path, Root.Name)) return null;
            var n = Root;
            foreach (var p in path.Substring(Root.Name.Length).Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries))
                if ((n = n.Child(p)) == null) return null;
            return n;
        }
        public IEnumerable<Node> AllFiles()
        {
            var st = new Stack<Node>(); st.Push(Root);
            while (st.Count > 0) { var n = st.Pop(); if (n.Kids != null) foreach (var k in n.Kids) if (k.IsDir) st.Push(k); else yield return k; }
        }
        /// Takes a deleted item out of the totals so every page stays right without a new scan.
        public void Remove(Node n)
        {
            if (n.Parent == null) return;
            for (var p = n.Parent; p != null; p = p.Parent) { p.Size -= n.Size; p.Files -= n.IsDir ? n.Files : 1; }
            n.Parent.Kids?.Remove(n);
            Counted -= n.Size;
        }
    }

    sealed class Scanner
    {
        /// Files below this are folded into their folder, which keeps memory small on drives with millions of files.
        const long KEEP = 256 * 1024;
        public long Files, Bytes, Dirs; public int Denied; public volatile string Current = "";

        /// Only NTFS gives every file its own number. Elsewhere files share one, and counting each number once would hide most of them.
        bool numbered = true;
        readonly HashSet<long>[] ids = Enumerable.Range(0, 64).Select(_ => new HashSet<long>()).ToArray();
        ConcurrentStack<(Node node, string path)> work = new();
        readonly ConcurrentBag<(Node, string)> late = new();
        int busy;
        /// A hard disk has one arm. Many readers make it seek back and forth instead of read.
        public int Readers = Math.Max(2, Math.Min(12, Environment.ProcessorCount));

        public ScanResult Run(string root, CancellationToken ct)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var rootNode = new Node { Name = root.EndsWith("\\") ? root : root + "\\", IsDir = true };
            // WinSxS shares most of its files with System32 through hard links. Going last means it only shows its own weight.
            var winsxs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "WinSxS");
            try { numbered = new DriveInfo(rootNode.Name.Substring(0, 1)).DriveFormat == "NTFS"; } catch { }
            work.Push((rootNode, rootNode.Name));
            Pass(ct, winsxs);
            if (!late.IsEmpty) { work = new(late); Pass(ct, null); }
            ct.ThrowIfCancellationRequested();
            Sum(rootNode);
            var r = new ScanResult { Root = rootNode, Files = Files, Dirs = Dirs, Denied = Denied, Counted = rootNode.Size, Took = sw.Elapsed, When = DateTime.Now };
            try { var d = new DriveInfo(rootNode.Name); r.Total = d.TotalSize; r.Free = d.TotalFreeSpace; } catch { r.Total = r.Counted; }
            return r;
        }

        void Pass(CancellationToken ct, string defer)
        {
            var ts = Enumerable.Range(0, Readers).Select(_ => new Thread(() => Loop(ct, defer), 1 << 20) { IsBackground = true, Priority = ThreadPriority.BelowNormal }).ToArray();
            foreach (var t in ts) t.Start();
            foreach (var t in ts) t.Join();
        }

        void Loop(CancellationToken ct, string defer)
        {
            var list = new List<Entry>(1024); int idle = 0;
            while (!ct.IsCancellationRequested)
            {
                Interlocked.Increment(ref busy);
                if (!work.TryPop(out var w))
                {
                    // Nothing queued and nobody working means nobody can queue more.
                    if (Interlocked.Decrement(ref busy) == 0 && work.IsEmpty) return;
                    if (++idle > 20) Thread.Sleep(1); else Thread.Yield();
                    continue;
                }
                idle = 0;
                try { One(w.node, w.path, list, defer); }
                catch { w.node.Denied = true; }
                finally { Interlocked.Decrement(ref busy); }
            }
        }

        void One(Node node, string path, List<Entry> list, string defer)
        {
            if (!Fs.List(path, list)) { node.Denied = true; Interlocked.Increment(ref Denied); if (list.Count == 0) return; }
            Interlocked.Increment(ref Dirs); Current = path;
            var kids = new List<Node>(); long bytes = 0; int files = 0;
            foreach (var e in list)
            {
                if (e.IsDir)
                {
                    var k = new Node { Name = e.Name, Parent = node, IsDir = true, Written = e.Written, IsLink = e.IsLink };
                    kids.Add(k);
                    if (e.IsLink || (e.Attr & Native.ATTR_RECALL_OPEN) != 0) continue;
                    var p = path.EndsWith("\\") ? path + e.Name : path + "\\" + e.Name;
                    if (defer != null && Fs.Same(p, defer)) late.Add((k, p)); else work.Push((k, p));
                    continue;
                }
                files++;
                long size = e.Alloc;
                if (size > 0 && numbered)
                {
                    var set = ids[(int)((ulong)e.Id & 63)];
                    lock (set) if (!set.Add(e.Id)) size = 0;
                }
                bytes += size;
                if (size >= KEEP) kids.Add(new Node { Name = e.Name, Parent = node, Size = size, Length = e.Length, Written = Math.Max(e.Written, 0) });
                else { node.SmallSize += size; node.SmallCount++; }
            }
            if (kids.Count > 0) { kids.TrimExcess(); node.Kids = kids; }
            Interlocked.Add(ref Files, files); Interlocked.Add(ref Bytes, bytes);
        }

        static void Sum(Node n)
        {
            n.Size = n.SmallSize; n.Files = n.SmallCount;
            if (n.Kids == null) return;
            foreach (var k in n.Kids) { if (k.IsDir) { Sum(k); n.Files += k.Files; } else n.Files++; n.Size += k.Size; }
            n.Kids.Sort((a, b) => b.Size.CompareTo(a.Size));
        }

        /// Size of one folder on its own, for apps outside the scanned drive.
        public static long Measure(string dir, CancellationToken ct = default)
        {
            long total = 0; var st = new Stack<string>(); st.Push(dir); var l = new List<Entry>();
            while (st.Count > 0 && !ct.IsCancellationRequested)
            {
                var d = st.Pop(); Fs.List(d, l);
                foreach (var e in l) if (e.IsDir) { if (!e.IsLink) st.Push(d.TrimEnd('\\') + "\\" + e.Name); } else total += e.Alloc;
            }
            return total;
        }
    }
}
