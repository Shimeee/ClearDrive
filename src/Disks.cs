using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace ClearDrive
{
    enum Health { Unknown, Good, Watch, Bad }

    sealed class Volume { public string Root, Label, Format; public long Free, Total, Bin; public int Disk = -1; public string Title => (string.IsNullOrEmpty(Label) ? Fs.Same(Root, Guard.Sys) ? "Windows" : "Local disk" : Label); }

    sealed class Disk
    {
        public int Number, Bus; public string Name; public long Size; public bool? Spins; public bool Removable; public List<Volume> Volumes = new();
        public Health State; public string Verdict, Why;
        /// Null means the drive doesn't report it.
        public int? Temp, LifeLeft; public long? Hours, Written, BadSectors, Waiting, MediaErrors;
        public string Kind => Bus switch { 17 => "NVMe SSD", 7 => Spins == true ? "USB hard disk" : "USB drive", 12 or 13 => "Memory card", _ => Spins == true ? "Hard disk" : Spins == false ? "SSD" : "Drive" };
    }

    /// Reads what each physical drive says about itself. Nothing here writes to a drive.
    static class Disks
    {
        static SafeFileHandle Open(string p, uint access) => Native.CreateFileW(p, access, 3, IntPtr.Zero, Native.OPEN_EXISTING, 0, IntPtr.Zero);
        static byte[] Ask(SafeFileHandle h, uint code, byte[] q, int room, out int n) { var o = new byte[room]; return Native.DeviceIoControl(h, code, q, q?.Length ?? 0, o, room, out n, IntPtr.Zero) ? o : null; }
        static byte[] Property(SafeFileHandle h, int id, int room, out int n) { var q = new byte[12]; BitConverter.GetBytes(id).CopyTo(q, 0); return Ask(h, 0x2D1400, q, room, out n); }

        public static List<Volume> Volumes()
        {
            var l = new List<Volume>();
            foreach (var d in DriveInfo.GetDrives())
                try { if (d.DriveType is DriveType.Fixed or DriveType.Removable && d.IsReady) l.Add(new Volume { Root = d.Name, Label = d.VolumeLabel, Format = d.DriveFormat, Free = d.TotalFreeSpace, Total = d.TotalSize }); } catch { }
            return l.OrderByDescending(v => Fs.Same(v.Root, Guard.Sys)).ThenBy(v => v.Root).ToList();
        }

        /// True for a hard disk, false for anything without moving parts or that doesn't say.
        /// Windows calls a drive fine long after the drive itself has started counting bad spots, so its word alone never earns "Healthy".
        public static void Unread(Disk d, bool windowsSaysFine, bool admin)
        {
            d.State = windowsSaysFine && admin ? Health.Good : Health.Unknown; d.Verdict = !admin ? "Not checked yet" : windowsSaysFine ? "No known problems" : "Not reported";
            d.Why = !admin ? "Reading a drive's own health report needs admin rights. Use Restart as admin." : windowsSaysFine ? "Windows reports no problems. This drive doesn't share more detail." : "This drive doesn't share its health.";
        }
        public static bool Spins(string root) { int n = On(root); if (n < 0) return false; using var h = Open(@"\\.\PhysicalDrive" + n, 0); return !h.IsInvalid && Seeks(h) == true; }
        /// Number of the physical drive this volume is on, or -1.
        static int On(string root) { using var h = Open(@"\\.\" + root.Substring(0, 2), 0); if (h.IsInvalid) return -1; var e = Ask(h, 0x560000, null, 1024, out var n); return e != null && n >= 12 ? BitConverter.ToInt32(e, 8) : -1; }
        static bool? Seeks(SafeFileHandle h)
        {
            var o = Property(h, 7, 16, out var n); if (o != null && n >= 9) return o[8] != 0;
            // Older hard disks don't answer. A SATA drive that has no TRIM either is one of those.
            o = Property(h, 0, 2048, out n); if (o == null || n < 32 || !(BitConverter.ToInt32(o, 28) is 3 or 11)) return null; o = Property(h, 8, 16, out n); return o != null && n >= 9 && o[8] != 0 ? null : true;
        }

        public static List<Disk> All()
        {
            var l = new List<Disk>(); var vols = Volumes();
            foreach (var v in vols)
            {
                v.Disk = On(v.Root);
                var q = new Native.SHQUERYRBINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.SHQUERYRBINFO)) }; if (Native.SHQueryRecycleBinW(v.Root, ref q) == 0) v.Bin = q.i64Size;
            }
            for (int i = 0; i < 32; i++)
            {
                using var h = Open(@"\\.\PhysicalDrive" + i, 0); if (h.IsInvalid) continue; var d = new Disk { Number = i };
                var o = Property(h, 0, 2048, out var n); if (o != null && n >= 32) { d.Removable = o[10] != 0; d.Bus = BitConverter.ToInt32(o, 28); d.Name = (Str(o, 12, n) + " " + Str(o, 16, n)).Trim(); if (d.Bus is 14 or 15 or 16) continue; } // virtual disks have no health of their own
                if (string.IsNullOrEmpty(d.Name)) d.Name = "Drive " + i; if (d.Name.StartsWith("ATA ")) d.Name = d.Name.Substring(4);
                var g = Ask(h, 0x700A0, null, 256, out n); if (g != null && n >= 32) d.Size = BitConverter.ToInt64(g, 24); if (d.Size == 0) continue; // an empty card reader
                d.Spins = Seeks(h) ?? (d.Bus == 17 ? false : (bool?)null); d.Volumes = vols.Where(v => v.Disk == i).ToList();
                try { using var rw = Open(@"\\.\PhysicalDrive" + i, 0xC0000000); if (!rw.IsInvalid) { if (d.Bus == 17) Nvme(rw, d); else Ata(rw, d); if (d.State == Health.Unknown) Predict(rw, d); } } catch { }
                l.Add(d);
            }
            var says = Windows();
            foreach (var d in l)
            {
                says.TryGetValue(d.Number, out var w); if (w >= 2 && d.State < Health.Bad) { d.State = Health.Bad; d.Verdict = "Failing"; d.Why = "Windows reports this drive as unhealthy. Copy what matters to another drive now."; }
                else if (w == 1 && d.State < Health.Watch) { d.State = Health.Watch; d.Verdict = "Keep an eye on it"; d.Why = "Windows has a warning for this drive. Keep a second copy of what matters."; }
                else if (d.State == Health.Unknown) { Unread(d, says.ContainsKey(d.Number), Shell.IsAdmin); }
            }
            return l.OrderByDescending(d => d.Volumes.Any(v => Fs.Same(v.Root, Guard.Sys))).ThenBy(d => d.Number).ToList();
        }
        static string Str(byte[] o, int at, int n) { int p = BitConverter.ToInt32(o, at); if (p <= 0 || p >= n) return ""; int e = p; while (e < n && o[e] != 0) e++; return Encoding.ASCII.GetString(o, p, e - p).Trim(); }

        /// Windows' own verdict per drive: 0 healthy, 1 warning, 2 unhealthy. Works without admin rights.
        public static Dictionary<int, int> Windows()
        {
            var r = new Dictionary<int, int>();
            try { using var s = new System.Management.ManagementObjectSearcher(@"root\Microsoft\Windows\Storage", "SELECT DeviceId, HealthStatus FROM MSFT_PhysicalDisk"); foreach (System.Management.ManagementObject o in s.Get()) using (o) if (int.TryParse(o["DeviceId"] as string, out var id) && o["HealthStatus"] is ushort h && h <= 2) r[id] = h; } catch { }
            return r;
        }
        static void Predict(SafeFileHandle h, Disk d) { var o = Ask(h, 0x2D1100, null, 516, out var n); if (o != null && n >= 4 && BitConverter.ToInt32(o, 0) != 0) Failing(d); }
        static void Failing(Disk d) { d.State = Health.Bad; d.Verdict = "Failing"; d.Why = "The drive itself predicts it will fail. Copy what matters to another drive now, then replace it."; }

        static void Nvme(SafeFileHandle h, Disk d)
        {
            // Standard health log, page 2.
            var q = new byte[8 + 40 + 512]; void Put(int at, int v) => BitConverter.GetBytes(v).CopyTo(q, at); Put(0, 50); Put(8, 3); Put(12, 2); Put(16, 2); Put(24, 40); Put(28, 512);
            var o = Ask(h, 0x2D1400, q, q.Length, out var n); if (o == null || n < 48 + 200) return; int at0 = 8 + BitConverter.ToInt32(o, 24); if (at0 < 48 || at0 + 200 > n) at0 = 48; ReadNvme(o.Skip(at0).ToArray(), d);
        }
        /// Judges the 512-byte NVMe health log.
        internal static void ReadNvme(byte[] b, Disk d)
        {
            int k = BitConverter.ToUInt16(b, 1); if (k == 0 && b[3] == 0 && b[5] == 0) return; // an empty answer
            if (k > 273 && k < 423) d.Temp = k - 273; int used = b[5]; d.LifeLeft = Math.Max(0, 100 - used); d.Written = (long)Math.Min(long.MaxValue / 2.0, BitConverter.ToUInt64(b, 48) * 512000.0); d.Hours = (long)BitConverter.ToUInt64(b, 128); d.MediaErrors = (long)BitConverter.ToUInt64(b, 160);
            int warn = b[0]; bool spare = (warn & 1) != 0 || b[4] > 0 && b[3] < b[4];
            if ((warn & 0x1C) != 0 || spare) { d.State = Health.Bad; d.Verdict = "Failing"; d.Why = (warn & 8) != 0 ? "The drive has locked itself and only allows reading. Copy everything off it now." : spare ? "The drive has almost run out of spare space to replace worn parts. Copy what matters to another drive now." : "The drive reports that it isn't reliable anymore. Copy what matters to another drive now."; return; }
            Judge(d, used >= 90 ? "It has used " + used + "% of its rated life. It may keep working, but plan a replacement and keep a second copy of what matters." : d.MediaErrors > 0 ? "It has had " + Fmt.Count(d.MediaErrors.Value, "read or write error", "read or write errors") + ". Keep a second copy of what matters." : null, 75);
        }
        static void Judge(Disk d, string worry, int hot)
        {
            if (worry == null && d.Temp >= hot) worry = "It's running hot. Check that air can reach it and that the fans are clean.";
            d.State = worry == null ? Health.Good : Health.Watch; d.Verdict = worry == null ? "Healthy" : d.Temp >= hot && worry.StartsWith("It's running") ? "Hot" : "Keep an eye on it"; d.Why = worry ?? "The drive reports no problems.";
        }

        static void Ata(SafeFileHandle h, Disk d)
        {
            byte[] Smart(byte feature)
            {
                var q = new byte[33]; BitConverter.GetBytes(512).CopyTo(q, 0); q[4] = feature; q[5] = 1; q[6] = 1; q[7] = 0x4F; q[8] = 0xC2; q[9] = 0xA0; q[10] = 0xB0; q[12] = (byte)d.Number;
                var o = Ask(h, 0x7C088, q, 16 + 512, out var n); return o != null && n >= 16 + 362 ? o.Skip(16).ToArray() : null;
            }
            var v = Smart(0xD0); if (v != null) ReadAta(v, Smart(0xD1), d);
        }
        /// Judges a 512-byte SMART table, with the maker's own limits when the drive gives them.
        internal static void ReadAta(byte[] v, byte[] limits, Disk d)
        {
            var a = new Dictionary<int, (int value, long raw, bool vital)>(); var lim = new Dictionary<int, int>();
            for (int i = 2; i + 12 <= 362; i += 12) if (v[i] != 0) { long raw = 0; for (int j = 5; j >= 0; j--) raw = raw << 8 | v[i + 5 + j]; a[v[i]] = (v[i + 3], raw, (v[i + 1] & 1) != 0); }
            if (limits != null) for (int i = 2; i + 12 <= 362; i += 12) if (limits[i] != 0) lim[limits[i]] = limits[i + 1];
            if (a.Count == 0) return; long? Raw(int id) => a.TryGetValue(id, out var x) ? x.raw : null;
            int t = (int)((Raw(194) ?? Raw(190) ?? 0) & 0xFF); if (t > 0 && t < 120) d.Temp = t; if (Raw(9) is long hr) d.Hours = hr & 0xFFFFFFFF;
            if (d.Spins == false)
            {
                // Makers use different entries for remaining life. The first one present counts.
                foreach (var id in new[] { 231, 202, 233, 177, 169, 173 }) if (a.TryGetValue(id, out var x) && x.value is > 0 and <= 100) { d.LifeLeft = x.value; break; }
            }
            else { d.BadSectors = Raw(5) & 0xFFFFFFFF; d.Waiting = Math.Max((Raw(197) ?? 0) & 0xFFFFFFFF, (Raw(198) ?? 0) & 0xFFFFFFFF); }
            if (a.Any(x => x.Value.vital && x.Value.value > 0 && lim.TryGetValue(x.Key, out var l) && l > 0 && l < 254 && x.Value.value <= l)) { Failing(d); return; }
            if (d.Waiting > 0) { d.State = Health.Bad; d.Verdict = "Back up now"; d.Why = Fmt.Count(d.Waiting.Value, "spot", "spots") + " on this disk can't be read reliably. Files there may already be damaged. Copy what matters to another drive."; return; }
            Judge(d, d.BadSectors > 0 ? "It has replaced " + Fmt.Count(d.BadSectors.Value, "bad spot", "bad spots") + " with spares. It can keep working for years or get worse quickly, so keep a second copy of what matters." : d.LifeLeft <= 10 ? "It has about " + d.LifeLeft + "% of its rated life left. Plan a replacement and keep a second copy of what matters." : null, d.Spins == false ? 70 : 58);
        }
        public static string EmptyBin(string root) => Native.SHEmptyRecycleBinW(IntPtr.Zero, root, 7) == 0 ? null : "Windows couldn't empty the Recycle Bin on " + root.Substring(0, 2) + ".";
    }
}
