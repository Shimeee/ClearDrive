using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ClearDrive.Ui
{
    abstract class Page
    {
        protected readonly Shell Sh; public readonly FrameworkElement Root;
        protected Page(Shell s, string xaml) { Sh = s; Root = App.Load<FrameworkElement>(xaml); }
        protected T F<T>(string n) where T : class => Root.FindName(n) as T;
        protected static Style S(string k) => (Style)Application.Current.Resources[k];
        protected static TextBlock Tb(string text, string style = null) { var t = new TextBlock { Text = text }; if (style != null) t.Style = S(style); return t; }
        protected static void Clicked(ListBox l, Action<string, object> f) => l.AddHandler(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, new RoutedEventHandler((s, e) => { if (e.OriginalSource is Button b) f(b.Tag as string, b.DataContext); }));
        /// Runs a small update a few times a second while the page is on screen.
        protected void Ticking(Action a) { var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) }; t.Tick += (o, e) => a(); Root.IsVisibleChanged += (o, e) => { if (Root.IsVisible) t.Start(); else t.Stop(); }; }
        protected static string Chosen(Panel p) => p.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true)?.Tag as string;
    }

    // ================================================================ Overview
    sealed class OverviewPage : Page
    {
        readonly Strip strip;
        public OverviewPage(Shell s) : base(s, "Overview.xaml")
        {
            strip = F<Strip>("Strip"); F<Button>("GoClean").Click += (o, e) => Sh.Go("Cleanup");
            strip.Picked += w => { _ = Sh.See(Guard.Sys); Sh.Go(w switch { Owner.Apps => "Apps", Owner.Yours => "Files", Owner.Clearable => "Cleanup", _ => "Map" }); }; s.Changed += Fill;
        }
        public void Progress(Scanner sc)
        {
            long used = 1; try { var d = new DriveInfo(Guard.Sys); used = d.TotalSize; } catch { }
            strip.Reading = (double)sc.Bytes / used; strip.InvalidateVisual(); F<TextBlock>("Head").Text = "Reading your drive"; F<TextBlock>("SubHead").Text = Fmt.N(sc.Files) + " files so far, " + Fmt.Size(sc.Bytes); var tp = F<StackPanel>("Tips"); if (tp.Children.Count == 0) { var w = Tb("Shows up when the scan finishes.", "Sub"); w.Margin = new Thickness(14, 0, 14, 10); tp.Children.Add(w); }
        }
        void Fill()
        {
            var r = Sh.Scan; if (Sh.Scanning || r == null) return; strip.Reading = -1; strip.Total = r.Total;
            F<TextBlock>("Head").Text = Fmt.Size(r.Free) + " free"; F<TextBlock>("SubHead").Text = "of " + Fmt.Size(r.Total) + " on drive C. Checked " + Fmt.N(r.Files) + " files in " + Math.Max(1, (int)r.Took.TotalSeconds) + " seconds.";
            strip.Parts = new[] { Owner.Windows, Owner.Apps, Owner.Yours, Owner.Clearable }.Select(o => (o, r.ByOwner[o] + (o == Owner.Windows ? r.Unseen : 0))).ToList(); strip.InvalidateVisual();
            var lg = F<System.Windows.Controls.Primitives.UniformGrid>("Legend"); lg.Children.Clear();
            var notes = new Dictionary<Owner, string> { [Owner.Windows] = "The system and reserved space", [Owner.Apps] = "Remove them in Apps", [Owner.Yours] = "Find the big ones in Files", [Owner.Clearable] = "Caches and leftovers" };
            foreach (var (o, size) in strip.Parts)
            {
                var g = new StackPanel { Margin = new Thickness(0, 0, 16, 0) }; var h = new StackPanel { Orientation = Orientation.Horizontal }; h.Children.Add(new Border { Width = 11, Height = 11, CornerRadius = new CornerRadius(3), Background = Paint.Of(o), Margin = new Thickness(0, 1, 8, 0) });
                h.Children.Add(new TextBlock { Text = Paint.NameOf(o), FontWeight = FontWeights.SemiBold }); g.Children.Add(h); var n = Tb(Fmt.Size(size), "Num"); n.FontSize = 20; n.Margin = new Thickness(19, 4, 0, 0); g.Children.Add(n); var t = Tb(notes[o], "Sub"); t.Margin = new Thickness(19, 1, 0, 0); g.Children.Add(t); lg.Children.Add(g);
            }
            var rules = Sh.RuleList.Where(x => x.Size > 0 && x.Blocked == null).OrderByDescending(x => x.Size).ToList(); long safe = rules.Where(x => x.Risk == Risk.Safe).Sum(x => x.Size), check = rules.Where(x => x.Risk == Risk.Check).Sum(x => x.Size);
            F<TextBlock>("SafeHead").Text = Fmt.Size(safe) + " is safe to clear"; F<TextBlock>("SafeSub").Text = check > 0 ? "Another " + Fmt.Size(check) + " can go after a quick check." : "Windows and your apps rebuild what they need."; F<Button>("GoClean").IsEnabled = safe + check > 0;
            var list = F<StackPanel>("TopRules"); list.Children.Clear(); foreach (var x in rules.Take(6)) list.Children.Add(Row(x.Title, x.What, Fmt.Size(x.Size), () => { Sh.Go("Cleanup"); Sh.Cleanup.Reveal(x.Id); }));
            Tips();
        }
        public void Refresh() { if (Sh.Scan != null && !Sh.Scanning) Tips(); }
        void Tips()
        {
            var p = F<StackPanel>("Tips"); p.Children.Clear(); var a = Sh.Apps; void Add(string t, string d, string v, Action go) => p.Children.Add(Row(t, d, v, go));
            var grew = Sh.Changes.Where(c => c.Delta > 0).ToList(); if (Sh.Base != null && Sh.Base.Free - Sh.Scan.Free > 1L << 30 && grew.Count > 0) Add("Drive C filled up since " + (Sh.Base.When.Date == DateTime.Today ? Sh.Base.When.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture) : GrowthPage.When(Sh.Base.When, false)), "Mostly " + (Path.GetFileName(grew[0].Path) is { Length: > 0 } g0 ? g0 : "small files"), "+" + Fmt.Size(Sh.Base.Free - Sh.Scan.Free), () => Sh.Go("Growth"));
            if (Sh.MoveP.Any && Sh.MoveP.CanCount > 0) Add(Fmt.Count(Sh.MoveP.CanCount, "big folder", "big folders") + " could move to " + Sh.MoveP.DriveName, "A link stays behind, so apps still find them", Fmt.Size(Sh.MoveP.CanSize), () => { Sh.Go("Move"); Sh.MoveP.Show("can"); });
            if (Sh.DrivesP.Worst is Disk sick) Add(sick.Name, sick.Verdict + ". " + sick.Why, "", () => Sh.Go("Drives"));
            else if (Sh.DrivesP.All.Count > 0 && !Sh.DrivesP.AlertsOn) Add("Get a warning before drive C fills up", "Alerts are off", "", () => Sh.Go("Drives"));
            if (Sh.SpaceP.PageTip is PageFile.Choice lim) Add("Virtual memory can be smaller", "A limit of " + Fmt.Size(lim.Cap) + " still leaves plenty of room", Fmt.Size(Sh.SpaceP.PageBytes - lim.Cap), () => Sh.Go("Space"));
            var old = a.Where(x => x.Kind != AppKind.Windows && x.Locked == null && !x.Broken && x.LastUsed.Year > 1990 && (DateTime.Now - x.LastUsed).TotalDays > 90 && OnC(x)).OrderByDescending(x => x.Size).ToList();
            if (old.Count > 0) Add(Fmt.Count(old.Count, "app", "apps") + " not opened in 3 months", string.Join(", ", old.Take(3).Select(x => x.Name)), Fmt.Size(old.Sum(x => x.Size)), () => { Sh.Go("Apps"); Sh.AppsP.Show("unused"); });
            var br = a.Where(x => x.Broken).ToList(); if (br.Count > 0) Add(Fmt.Count(br.Count, "app has", "apps have") + " no files left", "Windows still lists " + (br.Count == 1 ? "it" : "them") + ": " + string.Join(", ", br.Take(3).Select(x => x.Name)), "", () => { Sh.Go("Apps"); Sh.AppsP.Show("broken"); });
            var big = a.Where(x => x.Kind == AppKind.Desktop && !x.SizeIsEstimate && x.Locked == null && OnC(x)).OrderByDescending(x => x.Size).FirstOrDefault(); if (big != null) Add("Largest app on drive C", big.Name, Fmt.Size(big.Size), () => { Sh.Go("Apps"); Sh.AppsP.Show("all"); });
            if (Sh.Scan != null)
            {
                var f = Sh.Scan.AllFiles().Where(x => x.Owner == Owner.Yours).OrderByDescending(x => x.Size).Take(20).ToList(); if (f.Count > 0) Add("Your " + f.Count + " largest files", "Starting with " + f[0].Name, Fmt.Size(f.Sum(x => x.Size)), () => { _ = Sh.See(Guard.Sys); Sh.Go("Files"); });
            }
            int st = Sh.StartP.Items.Count(i => i.On); if (st > 0) Add(Fmt.Count(st, "app opens", "apps open") + " at startup", string.Join(", ", Sh.StartP.Items.Where(i => i.On && !i.Caution).Take(3).Select(i => i.Name)), "", () => Sh.Go("Startup"));
            Add("Duplicate files", "Compare your files and find identical copies", "", () => { _ = Sh.See(Guard.Sys); Sh.Go("Files"); Sh.Files.Show("dupes"); });
        }
        static bool OnC(AppItem x) => x.Location != null && Fs.Within(x.At, Guard.Sys);
        static Button Row(string t, string d, string v, Action go)
        {
            var g = new Grid(); g.ColumnDefinitions.Add(new ColumnDefinition()); g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); var s = new StackPanel(); s.Children.Add(new TextBlock { Text = t, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            s.Children.Add(new TextBlock { Text = d, Foreground = Paint.B("Muted"), FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) }); g.Children.Add(s); var n = Tb(v, "Num"); n.Margin = new Thickness(16, 0, 0, 0); n.VerticalAlignment = VerticalAlignment.Center; Grid.SetColumn(n, 1); g.Children.Add(n);
            var b = new Button { Style = S("RowBtn"), Content = g }; b.Click += (o, e) => go(); return b;
        }
    }

    // ================================================================ Cleanup
    public sealed class TargetVm { public string Label { get; set; } public string Path { get; set; } public string SizeText { get; set; } }
    public sealed class RuleVm : Vm
    {
        internal CleanRule R; internal Action Picked; bool on, open; internal bool Running, AllRunning; internal long Ready;
        public bool On { get => on; set { on = value; Raise(nameof(On)); Picked?.Invoke(); } } public bool Open { get => open; set { open = value; Raise(); } }
        public string Title => R.Title; public string What => R.What; public string After => R.After; public bool IsCheck => R.Risk == Risk.Check; public bool CanPick => R.Blocked == null; public string Chevron => open ? "\uE70E" : "\uE70D";
        public string SizeText => R.Size > 0 ? Fmt.Size(R.Size) : ""; public bool HasStatus => Status != null;
        public string Status => R.Blocked ?? (AllRunning ? "It's open right now. Close it to clear these files." : Running ? "Some of these apps are open. Their files stay until you close them." : null);
        public List<TargetVm> Targets => R.Targets.Take(14).Select(t => new TargetVm { Label = t.Label, Path = t.Mask == null ? t.Path : t.Path + "\\" + t.Mask, SizeText = Fmt.Size(t.Size) }).ToList();
        public bool HasMore => R.Targets.Count > 14; public string MoreText => "and " + (R.Targets.Count - 14) + " smaller folders like these";
        internal void Check() { int n = R.Targets.Count(t => t.InUse()); Running = n > 0; AllRunning = n > 0 && n == R.Targets.Count; Ready = R.CustomRun != null ? R.Size : R.Targets.Where(t => !t.InUse()).Sum(t => t.Size); Raise(nameof(Status)); Raise(nameof(HasStatus)); }
    }
    sealed class CleanupPage : Page
    {
        List<RuleVm> vms = new(); List<CleanRule> shown; readonly Dictionary<string, bool> picks = new(); readonly StackPanel groups;
        public CleanupPage(Shell s) : base(s, "Cleanup.xaml")
        {
            groups = F<StackPanel>("Groups"); s.Changed += Fill; F<Button>("Go").Click += (o, e) => _ = Confirm();
            void Set(Func<RuleVm, bool> f) { foreach (var v in vms) v.On = v.CanPick && f(v); }
            F<Button>("PickSafe").Click += (o, e) => Set(v => !v.IsCheck); F<Button>("PickAll").Click += (o, e) => Set(v => true); F<Button>("PickNone").Click += (o, e) => Set(v => false);
            groups.AddHandler(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, new RoutedEventHandler((o, e) => { if (e.OriginalSource is Button b && b.DataContext is RuleVm v) v.Open = !v.Open; }));
        }
        void Fill()
        {
            if (!Sh.RulesReady) { if (vms.Count == 0) { groups.Children.Clear(); groups.Children.Add(Tb("Measuring what can be cleared", "Sub")); } Sum(); return; }
            shown = Sh.RuleList; var open = new HashSet<string>(vms.Where(v => v.Open).Select(v => v.R.Id));
            vms = shown.Where(r => r.Size > 0).Select(r => { var v = new RuleVm { R = r }; v.On = r.Blocked == null && (picks.TryGetValue(r.Id, out var p) ? p : r.Risk == Risk.Safe); v.Open = open.Contains(r.Id); v.Picked = () => { picks[r.Id] = v.On; Sum(); }; v.Check(); return v; }).ToList();
            groups.Children.Clear(); var tpl = (DataTemplate)Application.Current.Resources["RuleRow"];
            foreach (var g in Rules.Groups)
            {
                var l = vms.Where(v => v.R.Group == g).OrderByDescending(v => v.R.Size).ToList(); if (l.Count == 0) continue; var h = Tb(g, "H2"); h.FontSize = 16; h.Margin = new Thickness(2, 14, 0, 10); groups.Children.Add(h);
                foreach (var v in l) groups.Children.Add(new ContentControl { Content = v, ContentTemplate = tpl, Focusable = false, Tag = v.R.Id });
            }
            if (vms.Count == 0) groups.Children.Add(Tb("Nothing to clear. Your drive is tidy.", "Sub")); Sum();
        }
        public void Refresh() { foreach (var v in vms) v.Check(); Sum(); }
        public void Reveal(string id) { var c = groups.Children.OfType<ContentControl>().FirstOrDefault(x => (string)x.Tag == id); if (c == null) return; ((RuleVm)c.Content).Open = true; Root.Dispatcher.BeginInvoke((Action)(() => c.BringIntoView()), System.Windows.Threading.DispatcherPriority.Loaded); }
        public void DevOpen() { if (vms.Count > 0) Reveal(vms.OrderByDescending(v => v.R.Targets.Count).First().R.Id); }
        void Sum()
        {
            var on = vms.Where(v => v.On).ToList(); long t = on.Sum(v => v.Ready); int chk = on.Count(v => v.IsCheck); F<TextBlock>("Sum").Text = on.Count == 0 ? "Nothing picked" : Fmt.Size(t) + " picked"; F<TextBlock>("SumSub").Text = on.Count == 0 ? "Pick what you want to clear." : chk > 0 ? "Includes " + Fmt.Count(chk, "item", "items") + " marked Check first" : "Only safe items";
            var b = F<Button>("Go"); b.Content = t > 0 ? "Clear " + Fmt.Size(t) : "Clear"; b.IsEnabled = on.Count > 0 && t > 0 && Sh.RulesReady && !Sh.Scanning;
        }
        public async Task Confirm()
        {
            Refresh(); var on = vms.Where(v => v.On && v.Ready > 0).ToList(); if (on.Count == 0 || Sh.Scanning) return; long total = on.Sum(v => v.Ready); var chk = on.Where(v => v.IsCheck).ToList(); var run = on.Where(v => v.Running).Select(v => v.Title.Replace(" cache", "")).ToList();
            var text = "These files are deleted for good. They don't go to the Recycle Bin." + (chk.Count > 0 ? "\n\nCheck first: " + string.Join(" ", chk.Select(v => v.Title + ". " + v.After)) : "") + (run.Count > 0 ? "\n\nOpen right now, so their files are skipped: " + string.Join(", ", run) + "." : "");
            if (!await Sh.Ask("Clear " + Fmt.Size(total) + "?", text, "Clear " + Fmt.Size(total), chk.Count > 0, on.OrderByDescending(v => v.Ready).Select(v => new Pick { Name = v.Title, SizeText = Fmt.Size(v.Ready) }).ToList())) return;
            var cts = new CancellationTokenSource(); long before = Free(); var st = new DeleteStats(); var problems = new List<string>(); Sh.Busy("Clearing", "Starting", "Stop", cts.Cancel);
            await App.Sta(() =>
            {
                long done = 0;
                foreach (var v in on)
                {
                    if (cts.IsCancellationRequested) break; long start = st.Bytes; void Tick(string p) => Sh.BusyUpdate(Math.Min(1, (double)(done + st.Bytes - start) / total), v.Title); Sh.BusyUpdate((double)done / total, v.Title);
                    try
                    {
                        if (v.R.CustomRun != null) { var err = v.R.CustomRun(m => Sh.BusyUpdate(-1, m), cts.Token); if (err != null) problems.Add(err); }
                        else { if (v.R.Restore) Native.SetPrivilege("SeRestorePrivilege", true); try { foreach (var t in v.R.Targets) Deleter.Clear(t, st, Tick, cts.Token); } finally { if (v.R.Restore) Native.SetPrivilege("SeRestorePrivilege", false); } }
                    }
                    catch (Exception e) { problems.Add(v.Title + ": " + e.Message); }
                    done += v.Ready; Prefs.Log("Cleared " + v.Title + (v.R.CustomRun == null ? " (" + Fmt.Size(st.Bytes - start) + ")" : ""));
                }
                return 0;
            });
            long after = Free(), got = on.Any(v => v.R.CustomRun != null) ? Math.Max(st.Bytes, after - before) : st.Bytes; // other programs write to the drive meanwhile, so count what was deleted
            Sh.Done(); Prefs.Log("Free space went from " + Fmt.Size(before) + " to " + Fmt.Size(after)); foreach (var p in st.SkippedSamples) Prefs.Log("  Skipped " + p);
            var msg = "Drive C went from " + Fmt.Size(before) + " free to " + Fmt.Size(after) + " free." + (st.Skipped > 0 ? "\n\n" + Fmt.Count(st.Skipped, "file was", "files were") + " skipped because an app is using " + (st.Skipped == 1 ? "it" : "them") + " or Windows wouldn't allow it." : "") + (problems.Count > 0 ? "\n\n" + string.Join("\n", problems) : "");
            await Sh.Ask(cts.IsCancellationRequested ? "Stopped. " + Fmt.Size(got) + " freed" : Fmt.Size(got) + " freed", msg, "Done", false, null, "ListRow", null, null); picks.Clear(); await Sh.StartScan();
        }
        static long Free() { try { return new DriveInfo(Guard.Sys).TotalFreeSpace; } catch { return 0; } }
    }

    // ================================================================ Apps
    public sealed class AppVm : Vm
    {
        internal AppItem A; internal Action Picked; bool on; public bool On { get => on; set { on = value; Raise(nameof(On)); Picked?.Invoke(); } }
        /// Shared runtimes and drivers can only be removed one at a time, after reading what they're for.
        public bool CanPick => A.Locked == null && !A.Broken && !A.Needed; public string PickTip => CanPick ? null : A.Locked ?? (A.Broken ? "Only its entry is left. Remove it with the button on the right" : A.Note);
        public string Name => A.Name; public ImageSource Icon => A.Icon; public bool NoIcon => A.Icon == null; public string Initial => A.Name.Substring(0, 1).ToUpperInvariant();
        public string Line => A.Locked ?? A.Note ?? string.Join("  ·  ", new[] { A.Publisher, A.Version }.Where(s => !string.IsNullOrEmpty(s)));
        public string Used => A.LastUsed.Year > 1990 ? Fmt.Ago(A.LastUsed) : "No record"; public string UsedTip => A.LastUsed.Year > 1990 ? A.LastUsed.ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture) : "Windows has no record of when this was last opened";
        public string Drive => A.Location != null ? A.At.Substring(0, 2) : ""; public string SizeText => A.Size > 0 ? Fmt.Size(A.Size) : ""; public string SizeTip => A.SizeIsEstimate ? "Reported by the app, not measured" : "Measured on disk";
        public string Action => A.Broken ? "Remove entry" : A.Locked != null ? "Keep" : "Uninstall"; public bool CanRemove => A.Locked == null; public string LockTip => A.Locked ?? (A.Broken ? "Takes it off the list of installed apps" : "Uninstall, then look for leftovers");
    }
    sealed class AppsPage : Page
    {
        readonly ListBox list; readonly TextBox find; string sort = "size"; readonly Panel filters; readonly HashSet<string> picked = new();
        static string Key(AppItem a) => a.Kind + "|" + a.Hive + a.View + "|" + a.KeyName + "|" + a.Name;
        List<AppItem> Picked => Sh.Apps.Where(a => picked.Contains(Key(a)) && new AppVm { A = a }.CanPick).ToList();
        void Sum()
        {
            var l = Picked; long t = l.Sum(a => a.Size); F<TextBlock>("Sum").Text = l.Count == 0 ? "Nothing picked" : Fmt.Count(l.Count, "app", "apps") + " picked, " + Fmt.Size(t); F<TextBlock>("SumSub").Text = l.Count == 0 ? "Tick apps to uninstall several in one go." : string.Join(", ", l.Take(4).Select(a => a.Name)) + (l.Count > 4 ? " and " + (l.Count - 4) + " more" : "");
            var b = F<Button>("Go"); b.IsEnabled = l.Count > 0; b.Content = l.Count > 1 ? "Uninstall " + l.Count + " apps" : "Uninstall"; F<Button>("PickNone").Visibility = l.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        public void Tick(IEnumerable<AppItem> l) { foreach (var a in l) picked.Add(Key(a)); Fill(); }
        public AppsPage(Shell s) : base(s, "Apps.xaml")
        {
            F<Button>("Go").Click += (o, e) => _ = RemoveAll(Picked); F<Button>("PickNone").Click += (o, e) => { picked.Clear(); Fill(); };
            list = F<ListBox>("List"); find = F<TextBox>("Find"); filters = F<StackPanel>("Filters"); s.Changed += Fill; find.TextChanged += (o, e) => Fill(); foreach (RadioButton r in filters.Children) r.Checked += (o, e) => Fill();
            foreach (var (b, k) in new[] { ("ByName", "name"), ("ByUsed", "used"), ("BySize", "size") }) F<Button>(b).Click += (o, e) => { sort = k; Fill(); };
            Clicked(list, (t, d) => { if (t == "remove" && d is AppVm v) _ = Remove(v.A); });
        }
        public void Show(string tag) { find.Text = ""; foreach (RadioButton r in filters.Children) if ((string)r.Tag == tag) r.IsChecked = true; }
        public void Find(string name) { Show("all"); find.Text = name; }
        public void IconsReady() { if (list.ItemsSource is List<AppVm> l) foreach (var v in l) v.Raise(""); }
        static bool Unused(AppItem a) => a.Kind != AppKind.Windows && a.Locked == null && !a.Broken && a.LastUsed.Year > 1990 && (DateTime.Now - a.LastUsed).TotalDays > 90;
        void Fill()
        {
            var f = Chosen(filters); var q = find.Text.Trim(); var all = Sh.Apps;
            var l = all.Where(a => f switch { "onc" => a.Location != null && Fs.Within(a.At, Guard.Sys) && (a.Kind != AppKind.Windows || a.Locked == null), "desktop" => a.Kind == AppKind.Desktop && !a.Broken, "store" => a.Kind == AppKind.Store, "windows" => a.Kind == AppKind.Windows, "unused" => Unused(a), "broken" => a.Broken, _ => q != "" || a.Kind != AppKind.Windows || a.Locked == null })
                .Where(a => q == "" || a.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 || (a.Publisher ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0);
            l = sort switch { "name" => l.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase), "used" => l.OrderBy(a => a.LastUsed.Year < 1990).ThenBy(a => a.LastUsed), _ => l.OrderByDescending(a => a.Size) }; if (f == "windows" && sort == "size") l = l.OrderBy(a => a.Locked != null).ThenByDescending(a => a.Size);
            var vms = l.Select(a => { var v = new AppVm { A = a }; v.On = v.CanPick && picked.Contains(Key(a)); v.Picked = () => { if (v.On) picked.Add(Key(a)); else picked.Remove(Key(a)); Sum(); }; return v; }).ToList(); list.ItemsSource = vms; Sum(); int never = all.Count(a => a.Kind != AppKind.Windows && a.Locked == null && !a.Broken && !a.Needed && a.LastUsed.Year < 1990); F<TextBlock>("Empty").Text = !Sh.AppsReady ? "Loading your apps" : q != "" ? "No app matches \"" + q + "\"." : f == "unused" ? "Every app with a record was opened in the last 3 months." : "Nothing here."; F<TextBlock>("Empty").Visibility = vms.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            foreach (var (b, k, t) in new[] { ("ByName", "name", "Name"), ("ByUsed", "used", "Last opened"), ("BySize", "size", "Size") }) F<Button>(b).Content = t + (sort == k ? (k == "size" ? "  ↓" : "  ↑") : "");
            F<TextBlock>("Info").Text = f switch { "windows" => "Apps that came with Windows. The ones Windows depends on are locked.", "unused" => "Apps you haven't opened in 3 months or more, as far as Windows noted." + (never > 0 ? " " + Fmt.Count(never, "app has", "apps have") + " no record at all, so " + (never == 1 ? "it isn't" : "they aren't") + " listed here." : ""), "broken" => "These apps aren't where Windows expects them. They were deleted or moved without uninstalling. Removing the entry tidies the list; it doesn't free space.", _ => Sh.AppsReady ? Fmt.N(vms.Count) + " apps, " + Fmt.Size(vms.Sum(v => v.A.Size)) + " in total. Uninstalling also looks for files left behind." : "" };
        }
        public async Task Remove(AppItem a)
        {
            if (Sh.working || a.Locked != null) return;
            if (a.Broken)
            {
                if (!await Sh.Ask("Remove " + a.Name + " from the list?", "Its files aren't where Windows expects them. If you moved the app yourself, it keeps working. This only removes what's left of it in Windows' list of installed apps. A backup is saved first, in case you want it back.", "Remove entry")) return;
                var e = await Task.Run(() => AppStore.RemoveKey(AppStore.EntryKey(a), Prefs.Backups)); if (e != null) { Sh.Say(e); return; }
                Prefs.Log("Removed entry " + a.Name); await Leftover(a); return;
            }
            var size = a.Size > 0 ? " It uses " + Fmt.Size(a.Size) + (a.Location != null && !Fs.Within(a.At, Guard.Sys) ? " on " + a.At.Substring(0, 2) : "") + "." : "";
            if (a.Kind != AppKind.Desktop)
            {
                if (!await Sh.Ask("Uninstall " + a.Name + "?", (a.Note != null ? a.Note + " " : "") + "Its settings and saved data on this PC are removed too." + size + " You can install it again from the Microsoft Store.", "Uninstall", true)) return;
                Sh.Busy("Uninstalling " + a.Name, "This usually takes a few seconds.", null, null); string err; try { err = await Task.Run(() => AppStore.RemovePackage(a)); } finally { Sh.Done(); }
                if (err == null) Prefs.Log("Uninstalled " + a.Name); await Sh.LoadApps(true); Sh.Touch(); Sh.Say(err ?? a.Name + " is uninstalled."); return;
            }
            if (!await Sh.Ask("Uninstall " + a.Name + "?", (a.Note != null ? a.Note + " " : "") + "Its own uninstaller opens. Follow the steps there, then ClearDrive looks for anything it left behind." + size, "Uninstall", true)) return;
            var problem = AppStore.StartUninstall(a, out _); if (problem != null) { Sh.Say(problem); return; }
            bool stop = false; Sh.Busy("Waiting for " + a.Name, "Finish the steps in its uninstaller. This closes by itself when the app is gone. If you cancelled the uninstaller, stop waiting.", "Stop waiting", () => stop = true);
            bool still = true; try { while (!stop && (still = await Task.Run(() => AppStore.StillInstalled(a)))) await Task.Delay(1000); if (!still) await Task.Delay(2500); } finally { Sh.Done(); }
            if (still) { Sh.Say(a.Name + " is still installed."); return; }
            Prefs.Log("Uninstalled " + a.Name); await Leftover(a);
        }
        /// Uninstalls several apps, one after another. Leftovers and the new scan come once, at the end.
        public async Task RemoveAll(List<AppItem> l)
        {
            if (Sh.working || Sh.Asking || l.Count == 0) return; if (l.Count == 1) { await Remove(l[0]); return; }
            l = l.OrderBy(a => a.Kind == AppKind.Desktop).ThenByDescending(a => a.Size).ToList(); int own = l.Count(a => a.Kind == AppKind.Desktop), store = l.Count - own;
            if (!await Sh.Ask("Uninstall " + l.Count + " apps?", (store > 0 ? "Store apps go by themselves, together with their settings and saved data. " : "") + (own > 0 ? (own == 1 ? "One app opens its own uninstaller. " : own + " apps open their own uninstallers, one after another. ") + "Follow the steps in each. " : "") + "Then ClearDrive looks for anything left behind.", "Uninstall " + l.Count + " apps", true, l.Select(a => new Pick { Name = a.Name, SizeText = a.Size > 0 ? Fmt.Size(a.Size) : "" }).ToList())) return;
            var gone = new List<AppItem>(); var kept = new List<string>(); bool all = false; int i = 0;
            foreach (var a in l)
            {
                if (all) { kept.Add(a.Name); continue; } i++; bool skip = false; var head = "Uninstalling " + a.Name + " (" + i + " of " + l.Count + ")"; string err = null; bool still = true;
                Sh.Busy(head, a.Kind == AppKind.Desktop ? "Finish the steps in its uninstaller. The next app starts by itself when this one is gone. If you cancelled the uninstaller, skip this app." : "This usually takes a few seconds.", a.Kind == AppKind.Desktop ? "Skip this app" : null, () => skip = true, "Stop all", () => all = true);
                try
                {
                    if (a.Kind != AppKind.Desktop) { err = await Task.Run(() => AppStore.RemovePackage(a)); still = err != null; }
                    else if ((err = AppStore.StartUninstall(a, out _)) == null) { while (!skip && !all && (still = await Task.Run(() => AppStore.StillInstalled(a)))) await Task.Delay(500); if (!still) await Task.Delay(2500); }
                }
                catch (Exception e) { err = e.Message; }
                finally { Sh.Done(); }
                if (still) { kept.Add(a.Name); if (err != null) Prefs.Log(a.Name + ": " + err); } else { gone.Add(a); picked.Remove(Key(a)); Prefs.Log("Uninstalled " + a.Name); }
            }
            var note = kept.Count == 0 ? "" : " Still installed: " + string.Join(", ", kept.Take(4)) + (kept.Count > 4 ? " and " + (kept.Count - 4) + " more" : "") + ".";
            if (gone.Count == 0) { await Sh.LoadApps(true); Sh.Say("Nothing was uninstalled." + note); return; }
            await Leftover(gone.ToArray(), note);
        }
        Task Leftover(AppItem a) => Leftover(new[] { a }, "");
        async Task Leftover(AppItem[] apps, string note)
        {
            var who = apps.Length == 1 ? apps[0].Name : apps.Length + " apps"; Sh.Busy("Looking for leftovers", "Checking folders and settings that used " + (apps.Length == 1 ? apps[0].Name + "'s name." : "their names."), null, null); List<Leftover> l;
            // Store apps clean up after themselves.
            try { await Sh.LoadApps(false); var now = Sh.Apps; l = await Task.Run(() => apps.Where(a => a.Kind == AppKind.Desktop).SelectMany(a => AppStore.Leftovers(a, now)).GroupBy(x => x.Path, StringComparer.OrdinalIgnoreCase).Select(g => g.OrderBy(x => x.Sure).First()).ToList()); } finally { Sh.Done(); }
            l.RemoveAll(x => !x.IsKey && l.Any(y => y != x && !y.IsKey && Fs.Within(x.Path, y.Path)));
            if (l.Count == 0) { Sh.Say((apps.Length == 1 ? who + " is gone" : who + " are gone") + " and left nothing behind." + note); _ = Sh.StartScan(); return; }
            var picks = l.OrderByDescending(x => x.Size).Select(x => new Pick { Item = x, On = x.Sure, Name = x.Path, Folder = x.Why, SizeText = x.IsKey ? "Registry" : Fmt.Size(x.Size) }).ToList();
            if (await Sh.Ask(who + " left " + Fmt.Size(l.Sum(x => x.Size)) + " behind", "Untick anything you want to keep, such as saved games or presets. Folders go to the Recycle Bin and registry settings are backed up first.", "Remove picked", true, picks, "PickRow", "Delete folders permanently instead. This frees the space now and can't be undone.", "Keep all"))
            {
                bool perm = Sh.Option; var h = Sh.Hwnd; var errs = new List<string>(); long got = 0; int n = 0; Sh.Busy("Removing leftovers", "", null, null);
                await App.Sta(() => { foreach (var p in picks.Where(p => p.On)) { string e; Sh.BusyUpdate(-1, p.Item.Path); if (p.Item.IsKey) e = AppStore.RemoveKey(p.Item.Path, Prefs.Backups); else Deleter.User(p.Item.Path, perm, h, out e, true); if (e == null) { if (!p.Item.IsKey) Mover.Forget(p.Item.Path); got += p.Item.Size; n++; Prefs.Log("Removed leftover " + p.Item.Path); } else errs.Add(p.Item.Path + ": " + e); } return 0; });
                Sh.Done(); Sh.Say("Removed " + Fmt.Count(n, "leftover", "leftovers") + ", " + Fmt.Size(got) + "." + (errs.Count > 0 ? " " + errs[0] : "") + note);
            }
            else if (note != "") Sh.Say(note.Trim());
            _ = Sh.StartScan();
        }
    }

    // ================================================================ Files
    public sealed class FileVm : Vm
    {
        internal Node N; internal Action Picked; bool on; string path; public bool On { get => on; set { on = value; Raise(nameof(On)); Picked?.Invoke(); } }
        public string Name => N.Name; public string Path => path ??= N.Path; public string Folder => Group ?? System.IO.Path.GetDirectoryName(Path); public string Type => Knowledge.TypeOf(N.Name); public string When => Fmt.Ago(N.Modified); public string SizeText => Fmt.Size(N.Size); internal string Group; internal int Set = -1;
        public bool CanPick => Why == null; string why; bool asked; public string Why { get { if (!asked) { asked = true; why = N.Owner == Owner.Windows ? "Belongs to Windows" : N.Owner == Owner.Apps ? "An app needs this. Remove it from inside that app, or uninstall the app" : N.Owner == Owner.Clearable ? (Fs.Within(Path, Guard.Sys) ? "Clear this from Cleanup" : "It's in the Recycle Bin. Empty the bin from Drives") : Guard.Blocked(Path); } return why; } }
    }
    sealed class FilesPage : Page
    {
        readonly ListBox list; readonly TextBox find; readonly Panel filters; List<FileVm> vms = new(); List<List<Node>> dupes; CancellationTokenSource dup; string dupScan;
        public FilesPage(Shell s) : base(s, "Files.xaml")
        {
            list = F<ListBox>("List"); find = F<TextBox>("Find"); filters = F<StackPanel>("Filters"); s.Changed += Fresh; s.Looked += () => { vms = new(); Fresh(); }; Ticking(() => { if (vms.Count == 0 && Sh.LookLive != null) F<TextBlock>("Empty").Text = Sh.LookText; }); find.TextChanged += (o, e) => Fill(); foreach (RadioButton r in filters.Children) r.Checked += (o, e) => Fill();
            F<CheckBox>("AllOwners").Click += (o, e) => Fill(); Clicked(list, (t, d) => { if (t == "reveal" && d is FileVm v) App.Reveal(v.Path); }); F<Button>("DupStop").Click += (o, e) => dup?.Cancel();
            F<Button>("PickDupes").Click += (o, e) => { foreach (var g in vms.GroupBy(v => v.Set)) { var keep = g.OrderBy(v => v.N.Written).First(); foreach (var v in g) v.On = v != keep && v.CanPick && !System.Text.RegularExpressions.Regex.IsMatch(v.Name, @"\.(dll|exe|sys|spitfire|flexpack|nki|ncw|nkx|uasset|umap|pak|jar)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase); /* these are loaded by programs from where they sit */ } };
            F<Button>("Go").Click += async (o, e) =>
            {
                var on = vms.Where(v => v.On && v.CanPick).ToList(); if (Chosen(filters) == "dupes" && vms.GroupBy(v => v.Set).Any(g => g.All(v => v.On))) { Sh.Say("Leave at least one copy of each file unticked."); return; }
                var gone = await Sh.Delete(on.Select(v => v.N).ToList()); if (dupes != null) { foreach (var g in dupes) g.RemoveAll(gone.Contains); dupes.RemoveAll(g => g.Count < 2); } Fill();
            };
        }
#if DEV
        public List<List<Node>> DevDupes => dupes; public void DevPick() => F<Button>("PickDupes").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); public string[] DevPicked => vms.Where(v => v.On).Select(v => v.Path).ToArray();
#endif
        public void Show(string tag) { foreach (RadioButton r in filters.Children) if ((string)r.Tag == tag) r.IsChecked = true; }
        void Fresh() { if (Sh.View?.When.ToString("o") != dupScan) dupes = null; if (dup != null && dupOf != Sh.View) dup.Cancel(); Sh.Chips(F<StackPanel>("Drives")); Fill(); }
        ScanResult dupOf;
        void Fill()
        {
            var f = Chosen(filters); bool dp = f == "dupes"; F<CheckBox>("AllOwners").Visibility = dp ? Visibility.Collapsed : Visibility.Visible; F<Button>("PickDupes").Visibility = dp && dupes?.Count > 0 ? Visibility.Visible : Visibility.Collapsed; var q = find.Text.Trim();
            F<TextBlock>("Info").Text = dp ? "Files with exactly the same content. Some apps need their own copy, so look at the folder before you tick one." : "The largest files on drive " + Sh.LookName + ". Tick the ones you don't need."; var sc = Sh.View; IEnumerable<FileVm> l = Enumerable.Empty<FileVm>(); string empty = sc == null ? Sh.LookText : "No files match.";
            if (sc != null && dp) { if (dupes == null) { empty = "Comparing files"; if (dup == null && Root.IsVisible) _ = FindDupes(sc); } else { empty = "No duplicates over 1 MB in your files."; l = dupes.SelectMany((g, i) => g.OrderBy(n => n.Written).Select((n, j) => new FileVm { N = n, Set = i, Group = "Copy " + (j + 1) + " of " + g.Count + "  ·  " + Path.GetDirectoryName(n.Path) })); } }
            else if (sc != null)
            {
                bool all = F<CheckBox>("AllOwners").IsChecked == true; var y = DateTime.Now.AddYears(-1);
                l = sc.AllFiles().Where(n => (all || n.Owner == Owner.Yours) && f switch { "old" => n.Modified < y && n.Modified.Year > 1990, "video" => Knowledge.TypeOf(n.Name) == "Video", "setup" => Knowledge.TypeOf(n.Name) is "Compressed archive" or "Disk image" or "Program or installer", _ => true }).Where(n => q == "" || n.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0).OrderByDescending(n => n.Size).Take(500).Select(n => new FileVm { N = n });
            }
            if (dp && q != "") l = l.Where(v => v.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0); var on = new HashSet<Node>(vms.Where(v => v.On).Select(v => v.N)); vms = l.ToList(); foreach (var v in vms) { if (on.Contains(v.N)) v.On = true; v.Picked = Sum; }
            list.ItemsSource = vms; F<StackPanel>("EmptyBox").Visibility = vms.Count == 0 ? Visibility.Visible : Visibility.Collapsed; F<TextBlock>("Empty").Text = empty; var b = dp && dup != null ? Visibility.Visible : Visibility.Collapsed; F<ProgressBar>("DupBar").Visibility = b; F<Button>("DupStop").Visibility = b; Sum();
        }
        void Sum() { var on = vms.Where(v => v.On).ToList(); long t = on.Sum(v => v.N.Size); F<TextBlock>("Sum").Text = on.Count == 0 ? "Nothing picked" : Fmt.Count(on.Count, "file", "files") + " picked, " + Fmt.Size(t); var b = F<Button>("Go"); b.IsEnabled = on.Count > 0 && !Sh.Scanning; b.Content = on.Count > 0 ? "Delete " + Fmt.Size(t) : "Delete"; }

        async Task FindDupes(ScanResult sc)
        {
            dup = new CancellationTokenSource(); dupOf = sc; var ct = dup.Token; Fill(); var bar = F<ProgressBar>("DupBar"); long total = 1, read = 0; var tm = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) }; tm.Tick += (s, e) => bar.Value = (double)Interlocked.Read(ref read) / total; tm.Start();
            var res = await Task.Run(() =>
            {
                var groups = sc.AllFiles().Where(n => n.Owner == Owner.Yours && n.Length >= 1 << 20).GroupBy(n => n.Length).Where(g => g.Count() > 1).ToList(); total = Math.Max(1, groups.Sum(g => g.Sum(n => n.Length))); var found = new List<List<Node>>();
                // The first 64 KB rules out most pairs, so only likely matches are read in full.
                foreach (var g in groups)
                {
                    if (ct.IsCancellationRequested) break;
                    foreach (var h in g.Select(n => (n, k: Hash(n.Path, 65536, ct, null))).Where(x => x.k != null).GroupBy(x => x.k).Where(x => x.Count() > 1))
                        foreach (var m in h.Select(x => (x.n, k: Hash(x.n.Path, long.MaxValue, ct, c => Interlocked.Add(ref read, c)))).Where(x => x.k != null).GroupBy(x => x.k).Where(x => x.Count() > 1)) found.Add(m.Select(x => x.n).ToList());
                }
                return found.OrderByDescending(g => g[0].Size * (g.Count - 1)).ToList();
            });
            tm.Stop(); dup = null; if (Sh.View != sc) { Fill(); return; } dupes = res; dupScan = sc.When.ToString("o"); Fill();
        }
        static string Hash(string p, long max, CancellationToken ct, Action<int> tick)
        {
            try
            {
                using var f = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, FileOptions.SequentialScan); using var sha = SHA256.Create(); var b = new byte[(int)Math.Min(1 << 20, max)]; long left = max; int n;
                while (left > 0 && (n = f.Read(b, 0, (int)Math.Min(b.Length, left))) > 0) { if (ct.IsCancellationRequested) return null; sha.TransformBlock(b, 0, n, null, 0); left -= n; tick?.Invoke(n); }
                sha.TransformFinalBlock(b, 0, 0); return Convert.ToBase64String(sha.Hash);
            }
            catch { return null; }
        }
    }

    // ================================================================ Disk map
    public sealed class MapVm { internal Node N; public string Name { get; set; } public string SizeText { get; set; } public Brush Brush { get; set; } public double Share { get; set; } }
    sealed class MapPage : Page
    {
        readonly TreeMap tree; readonly ListBox kids; Node cur; string curPath; bool filling;
        public MapPage(Shell s) : base(s, "Map.xaml")
        {
            tree = F<TreeMap>("Tree"); kids = F<ListBox>("Kids"); s.Changed += Fresh; s.Looked += Fresh; Ticking(() => { if (Sh.View == null) F<TextBlock>("Wait").Text = Sh.LookText; });
            tree.Picked += n => { Describe(n); filling = true; kids.SelectedItem = (kids.ItemsSource as List<MapVm>)?.FirstOrDefault(v => v.N == n); filling = false; }; tree.Opened += Open;
            kids.SelectionChanged += (o, e) => { if (!filling && kids.SelectedItem is MapVm v && v.N != null) { tree.Selected = v.N; tree.InvalidateVisual(); Describe(v.N); } };
            kids.MouseDoubleClick += (o, e) => { if (kids.SelectedItem is MapVm v && v.N?.IsDir == true) Open(v.N); }; kids.KeyDown += (o, e) => { if (e.Key == Key.Enter && kids.SelectedItem is MapVm v && v.N?.IsDir == true) Open(v.N); if (e.Key == Key.Back && cur?.Parent != null) Open(cur.Parent); };
        }
        void Fresh()
        {
            Keys(); var ch = F<StackPanel>("Drives"); Sh.Chips(ch); foreach (RadioButton r in ch.Children) r.Click += (o, e) => { if (Sh.View != null && Fs.Same((string)r.Tag, Sh.View.Root.Name)) Open(Sh.View.Root); };
            var v = Sh.View; F<TextBlock>("Wait").Text = v == null ? Sh.LookText : ""; if (v != null) { Open(v.Find(curPath) ?? v.Root); return; }
            cur = null; tree.Show(null); filling = true; kids.ItemsSource = null; filling = false; F<StackPanel>("Crumbs").Children.Clear(); F<WrapPanel>("Acts").Children.Clear(); foreach (var t in new[] { "Title", "Path", "Size", "About" }) F<TextBlock>(t).Text = "";
        }
        public void DevOpen(string p) => Open(Sh.View.Find(p));
        /// Only drive C's scan is compared and cleaned, so links from other pages always lead there.
        public void Reveal(string p) { _ = Sh.See(Guard.Sys); var n = Sh.Scan?.Find(p); if (n == null) return; if (n.IsDir) { Open(n); return; } Open(n.Parent); tree.Selected = n; tree.InvalidateVisual(); Describe(n); }
        public void Redraw() => tree.InvalidateVisual();
        void Keys()
        {
            var k = F<StackPanel>("Keys"); k.Children.Clear(); foreach (var o in new[] { Owner.Windows, Owner.Apps, Owner.Yours, Owner.Clearable }) { k.Children.Add(new Border { Width = 11, Height = 11, CornerRadius = new CornerRadius(3), Background = Paint.Of(o), Margin = new Thickness(16, 1, 7, 0) }); k.Children.Add(new TextBlock { Text = Paint.NameOf(o), FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center }); }
        }
        void Open(Node n)
        {
            if (n == null || !n.IsDir || n.IsLink) return; cur = n; curPath = n.Path; tree.Show(n); var c = F<StackPanel>("Crumbs"); c.Children.Clear(); var chain = new List<Node>(); for (var p = n; p != null; p = p.Parent) chain.Insert(0, p);
            bool chips = F<StackPanel>("Drives").Children.Count > 0; foreach (var p in chain) { if (chips && p.Parent == null) continue; if (chips || c.Children.Count > 0) c.Children.Add(new TextBlock { Text = "\uE76C", Style = S("Icon"), FontSize = 9 }); var b = new Button { Style = S("Link"), Content = p.Parent == null ? p.Name.TrimEnd('\\') : p.Name }; b.Click += (o, e) => Open(p); c.Children.Add(b); }
            var l = (n.Kids ?? new List<Node>()).Where(k => k.Size > 0).Take(400).Select(k => new MapVm { N = k, Name = k.Name, SizeText = Fmt.Size(k.Size), Brush = Paint.Of(k.Mostly), Share = n.Size > 0 ? (double)k.Size / n.Size : 0 }).ToList();
            if (n.SmallSize > 0) l.Add(new MapVm { Name = Fmt.Count(n.SmallCount, "small file", "small files"), SizeText = Fmt.Size(n.SmallSize), Brush = Paint.Of(n.Owner), Share = (double)n.SmallSize / Math.Max(1, n.Size) }); filling = true; kids.ItemsSource = l; filling = false; Describe(n);
        }
        void Describe(Node n)
        {
            var path = n.Path; var i = Knowledge.Describe(path, n.IsDir, Sh.RuleList, Sh.Apps);
            // A game or program that Windows doesn't list. It's a guess from the files inside, so never say it's fine to delete.
            if (i.Verdict == Verdict.Unsure && n.Owner == Owner.Apps && n.Parent != null && !Fs.Within(path, Guard.Home) && !Fs.Within(path, Guard.PData) && !Fs.Within(path, Guard.PF) && !Fs.Within(path, Guard.PF86))
                i = n.Parent.Owner != Owner.Apps && n.IsDir ? new Info { Title = i.Title, Text = "Looks like a game or program, or part of one, that isn't on Windows' list of installed apps. If it has its own launcher or uninstaller, use that. Other apps may need it, so check what's inside before you delete anything.", Verdict = Verdict.Unsure } : new Info { Title = i.Title, Text = "Part of a game or program. Deleting pieces of it can break it.", Verdict = Verdict.Keep }; F<TextBlock>("Title").Text = i.Title; F<TextBlock>("Path").Text = path; F<TextBlock>("Path").ToolTip = path; F<TextBlock>("Size").Text = Fmt.Size(n.Size); F<TextBlock>("About").Text = i.Text + (n.IsLink ? " This is a link to a folder stored somewhere else." : "") + (n.Denied ? " Windows didn't let ClearDrive read all of it." : "") + (!n.IsDir && n.Modified.Year > 1990 ? " Last changed " + Fmt.Ago(n.Modified).ToLowerInvariant() + "." : "");
            var a = F<WrapPanel>("Acts"); a.Children.Clear(); void Btn(string t, string st, Action go) { var b = new Button { Content = t, Style = S(st), Height = 32, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 0, 8, 8) }; b.Click += (o, e) => go(); a.Children.Add(b); }
            if (n != cur && n.IsDir && !n.IsLink) Btn("Open", "Quiet", () => Open(n)); if (i.Verdict == Verdict.Clean && Fs.Within(path, Guard.Sys)) Btn("Go to Cleanup", "Primary", () => { Sh.Go("Cleanup"); if (i.Rule != null) Sh.Cleanup.Reveal(i.Rule.Id); }); else if (i.App != null && i.App.Locked == null) Btn("Find in Apps", "Primary", () => { Sh.Go("Apps"); Sh.AppsP.Find(i.App.Name); });
            else if ((i.Verdict == Verdict.Yours || i.Verdict == Verdict.Unsure) && n.Parent != null && Guard.Blocked(path) == null) Btn("Delete", "DangerBtn", async () => { var up = n.Parent; var g = await Sh.Delete(new List<Node> { n }); if (g.Count > 0) Open(up); });
            if (n.IsDir && n.Parent != null && n.Size >= 100L << 20 && i.Verdict != Verdict.Clean && Sh.MoveP.Any && Mover.Blocked(path) == null) Btn("Move to " + Sh.MoveP.DriveName, "Quiet", () => _ = Sh.MoveP.Go(path, i.Title, n.Size, true));
            Btn("Show in Explorer", "Quiet", () => App.Reveal(path));
        }
    }
}
