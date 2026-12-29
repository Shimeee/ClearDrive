using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace ClearDrive.Ui
{
    // ================================================================ What changed
    public sealed class ChangeVm { internal Change C; public string Title { get; set; } public string Path { get; set; } public string FromTo { get; set; } public string DeltaText { get; set; } public Brush Brush { get; set; } public double Share { get; set; } public bool CanShow { get; set; } }
    sealed class GrowthPage : Page
    {
        readonly ListBox list; readonly StackPanel bases; bool filling;
        public GrowthPage(Shell s) : base(s, "Growth.xaml")
        {
            list = F<ListBox>("List"); bases = F<StackPanel>("Bases"); s.Changed += Fill;
            Clicked(list, (t, d) => { if (t == "map" && d is ChangeVm v) { Sh.Go("Map"); Sh.Map.Reveal(v.C.Path); } });
        }
        public static string When(DateTime d, bool time = true)
        {
            var c = CultureInfo.InvariantCulture; var t = time ? " at " + d.ToString("HH:mm", c) : ""; var days = (DateTime.Today - d.Date).Days;
            return days == 0 ? "today" + t : days == 1 ? "yesterday" + t : d.ToString(d.Year == DateTime.Today.Year ? "d MMM" : "d MMM yyyy", c) + t;
        }
        static string Cap(string s) => char.ToUpperInvariant(s[0]) + s.Substring(1);
        void Fill()
        {
            filling = true; bases.Children.Clear(); foreach (var b in Sh.Bases) { var r = new RadioButton { Style = S("Chip"), Content = Cap(When(b.When)), IsChecked = b == Sh.Base, GroupName = "bases" }; r.Checked += (o, e) => { if (!filling) _ = Sh.Against(b); }; bases.Children.Add(r); } filling = false;
            var ch = Sh.Changes; var info = F<TextBlock>("Info"); var empty = F<TextBlock>("Empty");
            if (Sh.Scan == null) { info.Text = "What grew and what shrank on drive C since an earlier scan."; empty.Text = "Waiting for the scan to finish"; empty.Visibility = Visibility.Visible; return; }
            if (Sh.Base == null) { info.Text = "What grew and what shrank on drive C since an earlier scan."; empty.Text = "Today's scan is saved as your starting point. Scan again in an hour or more, and this page shows what filled the drive in between."; empty.Visibility = Visibility.Visible; list.ItemsSource = null; return; }
            long d = Sh.Scan.Free - Sh.Base.Free; info.Text = "Drive C has " + (Math.Abs(d) < 50 << 20 ? "about as much free space as " : Fmt.Size(Math.Abs(d)) + (d < 0 ? " less" : " more") + " free space than ") + When(Sh.Base.When) + ". Changes under 50 MB aren't listed.";
            double max = Math.Max(1, ch.Count == 0 ? 1 : ch.Max(c => Math.Abs(c.Delta)));
            list.ItemsSource = ch.Take(200).Select(c =>
            {
                var m = Mover.At(c.Path); bool dir = c.Node?.IsDir ?? !Path.HasExtension(c.Path); var leaf = Path.GetFileName(c.Path); if (leaf == "") leaf = "Drive C";
                return new ChangeVm { C = c, Title = c.Rest ? "Other files in " + leaf : m != null || c.Node == null ? leaf : Knowledge.Describe(c.Path, dir, Sh.RuleList, Sh.Apps).Title, Path = c.Path, FromTo = m != null && c.Delta < 0 ? "Moved to " + m.Dest.Substring(0, 2) : c.Rest ? "" : c.Was == 0 ? "New" : c.Now == 0 ? "Gone" : Fmt.Size(c.Was) + " to " + Fmt.Size(c.Now),
                    DeltaText = (c.Delta > 0 ? "+" : "−") + Fmt.Size(Math.Abs(c.Delta)), Brush = c.Delta > 0 ? Paint.Of(c.Node?.Mostly ?? Owner.Apps) : Paint.B("Faint"), Share = Math.Abs(c.Delta) / max, CanShow = c.Node != null && !c.Node.IsLink };
            }).ToList();
            empty.Text = "Nothing on drive C changed by more than 50 MB."; empty.Visibility = ch.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    // ================================================================ Move
    public sealed class MoveVm { internal string P; internal long Bytes; internal Moved M; internal string Title; public string Name => Title; public string Line { get; set; } public string Path => P; public string SizeText => Fmt.Size(Bytes); public bool IsCheck { get; set; } public bool HasTag => M == null; public string Warn { get; set; } public bool HasWarn => Warn != null; public string Action { get; set; } public bool CanAct => Action != null; }
    sealed class MovePage : Page
    {
        readonly ListBox list; readonly StackPanel filters, drives; string drive; List<MoveVm> can = new(); int turn; bool ready; List<Mover.Target> targets = new();
        public int CanCount => can.Count; public long CanSize => can.Sum(v => v.Bytes); public string DriveName => drive?.Substring(0, 2); public bool Any => targets.Count > 0;
        public MovePage(Shell s) : base(s, "Move.xaml")
        {
            list = F<ListBox>("List"); filters = F<StackPanel>("Filters"); drives = F<StackPanel>("Drives"); s.Changed += () => _ = Fill(); foreach (RadioButton r in filters.Children) r.Checked += (o, e) => Show();
            Clicked(list, (t, d) => { if (!(d is MoveVm v)) return; if (t == "reveal") App.Reveal(v.M != null && !Fs.Exists(v.P) ? v.M.Dest : v.P); else if (v.M == null) _ = Go(v.P, v.Title, v.Bytes, v.IsCheck); else _ = Back(v.M, v.Title); });
        }
#if DEV
        public void DevDrive(string d) => drive = d; public List<MoveVm> DevRows => (List<MoveVm>)list.ItemsSource;
#endif
        async Task Fill()
        {
            int me = ++turn; var sc = Sh.Scan; var apps = Sh.Apps; var rules = Sh.RuleList; if (sc == null || Sh.Scanning) { Show(); return; }
            var (t, c) = await Task.Run(() => (Mover.Targets(), Candidates(sc, rules, apps))); if (me != turn) return; targets = t; can = c; ready = true; if (!t.Any(x => x.Root == drive)) drive = t.FirstOrDefault()?.Root;
            drives.Children.Clear(); foreach (var x in t) { var r = new RadioButton { Style = S("Chip"), Content = x.Name + "  " + Fmt.Size(x.Free) + " free", IsChecked = x.Root == drive, GroupName = "drives" }; r.Checked += (o, e) => { drive = x.Root; Show(); }; drives.Children.Add(r); }
            F<TextBlock>("To").Visibility = t.Count > 0 ? Visibility.Visible : Visibility.Collapsed; Show(); Sh.Overview.Refresh();
        }
        internal static List<MoveVm> Candidates(ScanResult sc, List<CleanRule> rules, List<AppItem> apps)
        {
            var l = new List<MoveVm>(); string H = Guard.Home;
            // A link inside, or a folder Windows won't show, makes a faithful copy impossible.
            bool Whole(Node n) => !n.IsLink && !n.Denied && (n.Kids == null || n.Kids.All(k => !k.IsDir || Whole(k)));
            foreach (var up in new[] { Guard.Sys, H, H + "\\Documents", H + "\\Desktop", H + "\\Downloads", H + "\\Videos", H + "\\Pictures", H + "\\Music", H + "\\Saved Games", Guard.Local, Guard.Local + "\\Programs", Guard.Roaming, Guard.LocalLow, Guard.PData, Guard.PF, Guard.PF86 })
                foreach (var n in sc.Find(up)?.Kids ?? new List<Node>())
                {
                    if (!n.IsDir || n.Size < 300L << 20 || n.Mostly == Owner.Clearable || n.Owner == Owner.Windows || !Whole(n)) continue; var p = n.Path; if (Mover.Blocked(p) != null) continue;
                    var i = Knowledge.Describe(p, true, rules, apps); l.Add(new MoveVm { P = p, Bytes = n.Size, Title = i.Title, Line = p, IsCheck = !Fs.Within(p, H) || Fs.Within(p, H + "\\AppData") || n.Name.StartsWith("."), Action = "Move" });
                }
            return l.OrderByDescending(v => v.Bytes).ToList();
        }
        public void Show(string tag) { foreach (RadioButton r in filters.Children) if ((string)r.Tag == tag) r.IsChecked = true; }
        void Show()
        {
            bool moved = Chosen(filters) == "moved"; F<StackPanel>("Where").Visibility = moved ? Visibility.Hidden : Visibility.Visible; var all = Mover.All; List<MoveVm> l = can;
            if (moved) l = all.OrderByDescending(m => m.When).Select(m => { var bad = Mover.Trouble(m); bool gone = bad != null && bad.StartsWith("Its files are gone"); return new MoveVm { M = m, P = m.Src, Bytes = m.Size, Title = Path.GetFileName(m.Src), Line = m.Src + "  is stored in  " + m.Dest, Warn = bad, Action = bad == null ? "Move back" : gone ? "Remove link" : null }; }).ToList();
            list.ItemsSource = l; long sum = l.Sum(v => v.Bytes);
            F<TextBlock>("Info").Text = moved ? (all.Count == 0 ? "Folders you move show up here, and you can bring them back at any time." : Fmt.Count(all.Count, "folder", "folders") + ", " + Fmt.Size(sum) + ", stored on another drive. Keep that drive connected.") : "Puts a big folder on another drive and leaves a link in its place, so your apps still find it." + (l.Count > 0 ? " " + Fmt.Count(l.Count, "folder", "folders") + ", " + Fmt.Size(sum) + " in total." : "");
            var e = F<TextBlock>("Empty"); e.Visibility = l.Count == 0 || !moved && !Any && ready ? Visibility.Visible : Visibility.Collapsed; if (!moved && ready && !Any) list.ItemsSource = null;
            e.Text = moved ? "Nothing moved yet." : !ready ? "Waiting for the scan to finish" : !Any ? "This PC has no other built-in NTFS drive to move folders to. USB drives aren't offered, because apps would stop working when you unplug them." : "No folder over 300 MB can be moved.";
        }
        public async Task Go(string path, string title, long size, bool check)
        {
            if (Sh.working || Sh.Asking || drive == null) return; var to = drive.Substring(0, 2);
            if (!await Sh.Ask("Move " + title + " to " + to + "?", "It goes to " + Path.Combine(drive, Mover.RootName) + ", and a link stays in the old place so apps still find it. The original is deleted only after the copy is checked byte by byte.\n\nKeep drive " + to + " connected. " + (check ? "An app uses this folder, so close it first. If it doesn't work properly afterwards, use Move back." : "You can move it back at any time."), "Move " + Fmt.Size(size), false, new[] { new Pick { Name = path, SizeText = Fmt.Size(size) } })) return;
            await Run("Moving " + title, (t, ct) => Mover.Move(path, drive, t, ct), "Moved " + path + " to " + to, title + " is on " + to + " now. " + Fmt.Size(size) + " freed on drive C.");
        }
        public async Task Back(Moved m, string title)
        {
            if (Sh.working || Sh.Asking) return;
            if (!Fs.DirExists(m.Dest)) { if (await Sh.Ask("Remove the link to " + title + "?", "Its files are gone from " + m.Dest + ", so the link leads nowhere.", "Remove link")) { Mover.Forget(m.Dest); Show(); } return; }
            if (!await Sh.Ask("Move " + title + " back to drive C?", "Close the apps that use it first. The copy on " + m.Dest.Substring(0, 2) + " is deleted only after the files are checked byte by byte.", "Move back", false, new[] { new Pick { Name = m.Dest, SizeText = Fmt.Size(m.Size) } })) return;
            await Run("Moving " + title + " back", (t, ct) => Mover.Back(m, t, ct), "Moved " + m.Src + " back", title + " is back on drive C.");
        }
        async Task Run(string head, Func<Action<double, string>, CancellationToken, string> work, string log, string done)
        {
            var cts = new CancellationTokenSource(); Sh.Busy(head, "Starting", "Stop", cts.Cancel); string err;
            try { err = await Task.Run(() => work((f, s) => Sh.BusyUpdate(f, s), cts.Token)); } catch (Exception e) { err = e.Message; } finally { Sh.Done(); }
            Prefs.Log(err == null ? log : head + " failed: " + err); can.RemoveAll(v => Mover.At(v.P) != null); Show(); Sh.Say(err ?? done + (Mover.Pending ? " A few old files are still in use. ClearDrive removes them next time it starts." : ""));
            while (Sh.Scanning) await Task.Delay(200); await Sh.StartScan();
        }
    }

    // ================================================================ Startup
    public sealed class StartVm : Vm
    {
        internal StartItem I; public string Name => I.Name; public string Note => I.Locked ?? I.Note; public string Where => I.Where; public string Command => I.Command; public ImageSource Icon => I.Icon; public bool NoIcon => I.Icon == null; public string Initial => I.Name.Substring(0, 1).ToUpperInvariant();
        public string By => string.IsNullOrEmpty(I.Publisher) ? "" : I.Publisher; public bool On { get => I.On; set { } } public bool CanSet => I.Locked == null; public string State => I.On ? "On" : "Off";
    }
    sealed class StartupPage : Page
    {
        readonly ListBox list; readonly TextBox find; readonly StackPanel filters; public List<StartItem> Items = new(); List<AppItem> seen; bool ready;
        public StartupPage(Shell s) : base(s, "Startup.xaml")
        {
            list = F<ListBox>("List"); find = F<TextBox>("Find"); filters = F<StackPanel>("Filters"); find.TextChanged += (o, e) => Fill(); foreach (RadioButton r in filters.Children) r.Checked += (o, e) => Fill(); s.Changed += () => { if (Sh.AppsReady && seen != Sh.Apps) _ = Load(); };
            list.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((o, e) => { if (e.OriginalSource is CheckBox c && c.DataContext is StartVm v) _ = Set(v); }));
        }
        public async Task Load()
        {
            var apps = seen = Sh.Apps; var l = await App.Sta(() => { var x = Startup.List(apps); foreach (var i in x) i.Icon = i.Kind == StartKind.Store ? AppStore.LoadIcon(i.App) : i.Missing ? null : AppStore.LoadIcon(new AppItem { IconPath = i.Exe }); return x; });
            if (seen != apps) return; Items = l; ready = true; Fill(); Sh.Overview.Refresh();
        }
        void Fill()
        {
            var f = Chosen(filters); var q = find.Text.Trim(); var l = Items.Where(i => f switch { "on" => i.On, "off" => !i.On, _ => true }).Where(i => q == "" || (i.Name + " " + i.Publisher).IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0).Select(i => new StartVm { I = i }).ToList(); list.ItemsSource = l; Info();
            var e = F<TextBlock>("Empty"); e.Text = !ready ? "Looking for what opens at startup" : "Nothing here."; e.Visibility = l.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        void Info() => F<TextBlock>("Info").Text = ready ? Items.Count(i => i.On) + " of " + Items.Count + " open when you sign in. Turning one off doesn't uninstall it, and you can turn it back on here or in Task Manager." : "";
        public async Task Set(StartVm v)
        {
            bool on = !v.I.On; if (Sh.Asking || Sh.working) { v.Raise(""); return; }
            if (!on && v.I.Caution && !await Sh.Ask("Turn off " + v.Name + " at startup?", v.I.Note, "Turn off", true)) { v.Raise(""); return; }
            var err = await App.Sta(() => Startup.Set(v.I, on)); v.Raise(""); Info(); if (err != null) Sh.Say(err); else { Prefs.Log((on ? "Startup on: " : "Startup off: ") + v.Name); Sh.Say(v.Name + (on ? " opens when you sign in." : " won't open at startup anymore.")); } Sh.Overview.Refresh();
        }
    }
}
