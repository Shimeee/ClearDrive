using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace ClearDrive
{
    sealed class RestorePoint { public uint Id; public string Name; public DateTime When; }
    sealed class RestoreInfo { public bool On; public string Problem; public long Used, Limit = -1; public List<RestorePoint> Points = new(); }

    /// System Restore on drive C. Points are removed one by one through Windows' own call, so copies that backup programs made are left alone.
    static class Restore
    {
        [DllImport("srclient.dll")] static extern int SRRemoveRestorePoint(uint id);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool GetVolumeNameForVolumeMountPointW(string mount, StringBuilder name, int len);
        /// Tests replace these, so real restore points are never touched.
        public static Func<uint, int> RemoveOne = SRRemoveRestorePoint; public static Func<string, int> Resize = args => Shell.Run(Shell.Sys32("vssadmin.exe"), args, out _, default, null, 120); public static Func<RestoreInfo> Read = ReadReal;

        static RestoreInfo ReadReal()
        {
            var r = new RestoreInfo(); if (!Shell.IsAdmin) { r.Problem = "Windows shows restore points only to admins."; return r; }
            try
            {
                var sb = new StringBuilder(64); GetVolumeNameForVolumeMountPointW(Guard.Sys, sb, 64); var id = System.Text.RegularExpressions.Regex.Match(sb.ToString(), @"\{[0-9a-fA-F-]+\}").Value;
                using (var b = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)) using (var k = b.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\SPP\Clients")) r.On = id != "" && k?.GetValue("{09F7EDC5-294E-4180-AF6A-FB0E6A0E9513}") is string[] v && v.Any(s => s.IndexOf(id, StringComparison.OrdinalIgnoreCase) >= 0);
                using (var s = new ManagementObjectSearcher(@"root\cimv2", "SELECT * FROM Win32_ShadowStorage"))
                    foreach (ManagementObject o in s.Get()) using (o)
                        if (id != "" && (o["DiffVolume"] as string ?? "").IndexOf(id, StringComparison.OrdinalIgnoreCase) >= 0 && (o["Volume"] as string ?? "").IndexOf(id, StringComparison.OrdinalIgnoreCase) >= 0) { r.Used = (long)Math.Min(long.MaxValue, Convert.ToUInt64(o["AllocatedSpace"])); var max = Convert.ToUInt64(o["MaxSpace"]); r.Limit = max > long.MaxValue ? -1 : (long)max; }
                using (var s = new ManagementObjectSearcher(@"root\default", "SELECT * FROM SystemRestore"))
                    foreach (ManagementObject o in s.Get()) using (o) r.Points.Add(new RestorePoint { Id = Convert.ToUInt32(o["SequenceNumber"]), Name = o["Description"] as string ?? "Restore point", When = ManagementDateTimeConverter.ToDateTime(((string)o["CreationTime"]).Replace("-000", "+000")) });
                r.Points = r.Points.OrderByDescending(p => p.When).ThenByDescending(p => p.Id).ToList();
            }
            catch (Exception e) { r.Problem = "Windows didn't list its restore points: " + e.Message; }
            return r;
        }

        /// Removes every point except the newest. Reads the list again first, because Windows makes new ones by itself.
        public static string KeepNewest(Action<string> say, out int removed)
        {
            removed = 0; var r = Read(); if (r.Problem != null) return r.Problem; if (r.Points.Count < 2) return null; var newest = r.Points[0].Id; int bad = 0, code = 0;
            foreach (var p in r.Points.Skip(1).Reverse()) { if (p.Id == newest) continue; say(p.Name); int rc = RemoveOne(p.Id); if (rc == 0) removed++; else { bad++; code = rc; } }
            return bad == 0 ? null : "Windows kept " + Fmt.Count(bad, "restore point", "restore points") + " (error " + code + ").";
        }
        /// Windows drops the oldest points by itself when they don't fit the new limit.
        public static string SetLimit(long bytes)
        {
            if (bytes < 1L << 30) return "That's too small for a restore point."; var d = Guard.Sys.Substring(0, 2);
            int rc = Resize("resize shadowstorage /for=" + d + " /on=" + d + " /maxsize=" + (bytes >> 20) + "MB"); if (rc != 0) return "Windows didn't change the limit (error " + rc + ").";
            var r = Read(); return r.Problem ?? (r.Limit > 0 && Math.Abs(r.Limit - bytes) < 64 << 20 ? null : "Windows didn't keep the new limit.");
        }
    }
}
