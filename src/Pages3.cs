using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace ClearDrive.Ui
{
    // ================================================================ Drives
    sealed class DrivesPage : Page
    {
        readonly StackPanel cards, limits; Watch.Setup setup = new(); bool filling, loading; int limit = 20; public List<Disk> All = new();
        public DrivesPage(Shell s) : base(s, "Drives.xaml")
        {
            cards = F<StackPanel>("Cards"); limits = F<StackPanel>("Limits"); F<CheckBox>("Alert").Click += (o, e) => _ = SetAlert(F<CheckBox>("Alert").IsChecked == true, limit); F<Button>("Example").Click += (o, e) => Example();
            foreach (var gb in new[] { 10, 20, 30, 50 }) { var r = new RadioButton { Style = S("Chip"), Content = gb + " GB", Tag = gb, GroupName = "limits" }; r.Checked += (o, e) => { if (!filling) { limit = gb; if (setup.On) _ = SetAlert(true, gb); } }; limits.Children.Add(r); }
            s.Changed += () => { if (!Sh.Scanning) _ = Load(); }; Alerts(); Fill();
        }
        public bool AlertsOn => setup.On; public Disk Worst => All.Where(d => d.State >= Health.Watch).OrderByDescending(d => d.State).FirstOrDefault();
        public async Task Load()
        {
            if (loading) return; loading = true;
            try { All = await Task.Run(Disks.All); setup = await App.Sta(Watch.Read); if (setup.On) limit = setup.LimitGB; } catch (Exception e) { Prefs.Log("Reading drives: " + e.Message); } finally { loading = false; }
            Alerts(); Fill(); Sh.Overview.Refresh();
        }
        void Alerts()
        {
            filling = true; F<CheckBox>("Alert").IsChecked = setup.On; foreach (RadioButton r in limits.Children) r.IsChecked = (int)r.Tag == limit; filling = false; F<StackPanel>("AlertMore").Visibility = setup.On ? Visibility.Visible : Visibility.Collapsed;
            F<TextBlock>("AlertText").Text = "Windows checks every few hours, even when ClearDrive is closed, and shows a notification when space runs low. Once a week it also tells you if something grew by 5 GB or more. It never deletes anything.";
        }
        public async Task SetAlert(bool on, int gb)
        {
            var err = await App.Sta(() => on ? Watch.TurnOn(gb) : Watch.TurnOff()); setup = await App.Sta(Watch.Read); Alerts(); Sh.Overview.Refresh();
            if (err == null) Prefs.Log(on ? "Alerts on, below " + gb + " GB" : "Alerts off"); Sh.Say(err ?? (on ? "You'll get a notification when drive C has less than " + gb + " GB left." : "Alerts are off."));
        }
        void Example()
        {
            var i = Watch.Tell("Drive C has 9.4 GB left", "This is an example. Click to see what can be cleared.", () => { Sh.Win.Activate(); Sh.Go("Cleanup"); });
            var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(20) }; t.Tick += (o, e) => { t.Stop(); i.Dispose(); }; t.Start();
        }
        static string Num(double v) => v.ToString("N0", CultureInfo.InvariantCulture);
        static string Years(long hours) { var d = hours / 24.0; return d < 60 ? Num(d) + " days" : d < 730 ? Num(d / 30.4) + " months" : (d / 365).ToString("0.0", CultureInfo.InvariantCulture) + " years"; }
        void Fill()
        {
            cards.Children.Clear(); F<TextBlock>("Info").Text = All.Count == 0 ? "Reading your drives" : "The drives in this PC, and what each one reports about its own health.";
            foreach (var d in All)
            {
                var box = new StackPanel(); var top = new DockPanel(); var col = d.State switch { Health.Bad => "Danger", Health.Watch => "Warn", Health.Good => "AccentText", _ => "Muted" };
                var tag = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 4, 10, 4), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(16, 0, 0, 0), Child = new TextBlock { Text = d.Verdict, FontWeight = FontWeights.SemiBold, FontSize = 12.5, Foreground = Paint.B(d.State == Health.Bad ? "OnDanger" : col) }, Background = Paint.B(d.State switch { Health.Bad => "Danger", Health.Watch => "WarnSoft", Health.Good => "AccentSoft", _ => "Hover" }) }; DockPanel.SetDock(tag, Dock.Right); top.Children.Add(tag);
                var head = new StackPanel(); var h = Tb(d.Name, "H2"); h.TextTrimming = TextTrimming.CharacterEllipsis; head.Children.Add(h); var sub = Tb(d.Kind + ", " + Fmt.Size(d.Size) + ". " + d.Why, "Sub"); sub.Margin = new Thickness(0, 3, 0, 0); head.Children.Add(sub); top.Children.Add(head); box.Children.Add(top);

                var facts = new List<(string, string, bool)>(); if (d.Temp is int t) facts.Add(("Temperature", t + " °C", d.Verdict == "Hot")); if (d.LifeLeft is int life) facts.Add(("Life left", life + "%", life <= 10)); if (d.BadSectors is long bad) facts.Add(("Bad spots replaced", Num(bad), bad > 0)); if (d.Waiting is long w) facts.Add(("Unreadable spots", Num(w), w > 0));
                if (d.MediaErrors is long me) facts.Add(("Read errors", Num(me), me > 0)); if (d.Hours is long hr) facts.Add(("Powered on for", Years(hr), false)); if (d.Written is long wr) facts.Add(("Written so far", Fmt.Size(wr), false));
                if (facts.Count > 0)
                {
                    var g = new UniformGrid { Rows = 1, Columns = Math.Max(5, facts.Count), Margin = new Thickness(0, 14, 0, 2) };
                    foreach (var (n, v, warn) in facts) { var c = new StackPanel(); var x = Tb(v, "Num"); x.FontSize = 18; if (warn) x.Foreground = Paint.B(d.State == Health.Bad ? "Danger" : "Warn"); c.Children.Add(x); c.Children.Add(new TextBlock { Text = n, FontSize = 12.5, Foreground = Paint.B("Muted"), Margin = new Thickness(0, 1, 0, 0) }); g.Children.Add(c); }
                    box.Children.Add(g);
                }
                foreach (var v in d.Volumes) box.Children.Add(Row(v));
                cards.Children.Add(new Border { Style = S("Panel"), Padding = new Thickness(22, 18, 22, 18), Margin = new Thickness(0, 14, 0, 0), Child = box });
            }
            if (All.Count > 0 && !ClearDrive.Shell.IsAdmin) { var n = Tb("Temperature, wear and bad spots show up when ClearDrive runs as admin.", "Sub"); n.Margin = new Thickness(2, 14, 0, 0); cards.Children.Add(n); }
        }
        FrameworkElement Row(Volume v)
        {
            var g = new Grid { Margin = new Thickness(0, 14, 0, 0) }; foreach (var w in new[] { new GridLength(1, GridUnitType.Star), GridLength.Auto }) g.ColumnDefinitions.Add(new ColumnDefinition { Width = w }); double used = v.Total > 0 ? 1 - (double)v.Free / v.Total : 0;
            var s = new StackPanel { Margin = new Thickness(0, 0, 24, 0) }; s.Children.Add(new TextBlock { Text = v.Root.Substring(0, 2) + "  " + v.Title, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis }); s.Children.Add(new TextBlock { Text = Fmt.Size(v.Free) + " free of " + Fmt.Size(v.Total), FontSize = 12.5, Foreground = Paint.B("Muted"), Margin = new Thickness(0, 2, 0, 6) });
            s.Children.Add(new ProgressBar { Maximum = 1, Value = used, Foreground = Paint.B(used > 0.9 ? "Danger" : "Accent") }); g.Children.Add(s); var b = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center }; Grid.SetColumn(b, 1); g.Children.Add(b);
            void Btn(string t, Action a) { var x = new Button { Style = S("Quiet"), Content = t, Height = 32, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(8, 0, 0, 0) }; x.Click += (o, e) => a(); b.Children.Add(x); }
            if (v.Bin > 1 << 20) Btn("Empty bin, " + Fmt.Size(v.Bin), () => _ = Empty(v)); Btn("Files", () => { _ = Sh.See(v.Root); Sh.Go("Files"); }); Btn("Disk map", () => { _ = Sh.See(v.Root); Sh.Go("Map"); }); return g;
        }
        public async Task Empty(Volume v)
        {
            var d = v.Root.Substring(0, 2); if (Sh.working || Sh.Asking || !await Sh.Ask("Empty the Recycle Bin on " + d + "?", "The files in it are deleted for good. This can't be undone.", "Delete " + Fmt.Size(v.Bin), true)) return;
            Sh.Busy("Emptying the Recycle Bin on " + d, "", null, null); string err; try { err = await App.Sta(() => Disks.EmptyBin(v.Root)); } finally { Sh.Done(); }
            Prefs.Log(err ?? "Emptied the Recycle Bin on " + d + " (" + Fmt.Size(v.Bin) + ")"); Sh.Say(err ?? Fmt.Size(v.Bin) + " freed on " + d); Sh.Forget(v.Root); if (Fs.Same(v.Root, Guard.Sys)) await Sh.StartScan(); else await Load();
        }
    }

    // ================================================================ Windows space
    sealed class SpacePage : Page
    {
        bool filling, loading; public RestoreInfo Points = new(); public List<PageFile.Choice> Choices = new(); public long PageBytes, PagePeak;
        public SpacePage(Shell s) : base(s, "Space.xaml") { s.Changed += () => { if (!Sh.Scanning) _ = Load(); }; F<Button>("KeepNewest").Click += (o, e) => _ = KeepNewest(); F<DockPanel>("PointActs").Visibility = Visibility.Collapsed; F<TextBlock>("PointText").Text = F<TextBlock>("PageText").Text = "Reading"; }
        /// Worth a tip only when a limit that leaves enough room would really give space back.
        public PageFile.Choice PageTip { get { var c = Choices.FirstOrDefault(x => x.Suggested); return c != null && !c.Now && Choices[0].Now && PageBytes - c.Cap >= 2L << 30 && !PageFile.NeedsRestart() ? c : null; } }
        public async Task Load()
        {
            if (loading) return; loading = true;
            try
            {
                var (live, mem, ch) = await Task.Run(() => { var m = PageFile.Memory(); return (PageFile.InUse(), m, PageFile.Choices(m.ram, m.peak, Mover.Targets().Select(t => (t.Root, t.Free, Disks.Spins(t.Root))).ToList())); }); Choices = ch; Pages(live, mem.ram, mem.peak);
                Points = await Task.Run(() => Restore.Read()); PointsUi(); Sh.Overview.Refresh();
            }
            catch (Exception e) { Prefs.Log("Windows space: " + e.Message); } finally { loading = false; }
        }
        void Pages(List<PageFile.Live> live, long ram, long peak)
        {
            var c = live.Where(l => Fs.Within(l.Path, Guard.Sys)).ToList(); PageBytes = c.Sum(l => l.Size); PagePeak = live.Sum(l => l.Peak); long max = live.Sum(l => l.Size); var away = live.Where(l => !Fs.Within(l.Path, Guard.Sys)).ToList();
            F<TextBlock>("PageSize").Text = Fmt.Size(PageBytes); F<TextBlock>("PageText").Text = live.Count == 0 ? "Windows has no page file right now, so apps may close when memory fills up." : "Windows moves memory here when your " + Fmt.Size(ram) + " of memory fills up, and it lets apps reserve more than the PC has. " + (peak > ram ? "Since the last restart your apps reserved up to " + Fmt.Size(peak) + " at once, so this PC needs it." + (Choices.Any(x => x.Suggested) ? "" : " No limit is offered, because apps could run out of memory and close.") : "Since the last restart your apps reserved up to " + Fmt.Size(peak) + " at once, which fits in memory.") + (away.Count > 0 ? " Another " + Fmt.Size(away.Sum(l => l.Size)) + " is on " + away[0].Path.Substring(0, 2) + "." : "");
            bool wait = PageFile.NeedsRestart(); F<Border>("Restart").Visibility = wait ? Visibility.Visible : Visibility.Collapsed; var p = F<StackPanel>("PageChoices"); p.Children.Clear();
            foreach (var x in Choices)
            {
                var g = new Grid { Margin = new Thickness(14, 9, 14, 9) }; g.ColumnDefinitions.Add(new ColumnDefinition()); g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); long free = x.Cap > 0 ? PageBytes - x.Cap : 0;
                var s = new StackPanel { Margin = new Thickness(0, 0, 20, 0) }; s.Children.Add(new TextBlock { Text = x.Title, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap }); s.Children.Add(new TextBlock { Text = x.Text + (free > 100 << 20 && !x.Now ? " Gives back at least " + Fmt.Size(free) + " after a restart." : ""), Foreground = Paint.B("Muted"), FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) }); g.Children.Add(s); FrameworkElement r;
                if (x.Now) r = new TextBlock { Text = wait ? "After restart" : "In use", FontWeight = FontWeights.SemiBold, Foreground = Paint.B("AccentText"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
                else { var b = new Button { Style = S("Quiet"), Content = "Use this", Height = 32, Padding = new Thickness(12, 0, 12, 0), IsEnabled = ClearDrive.Shell.IsAdmin || PageFile.Where.hive == Microsoft.Win32.RegistryHive.CurrentUser }; b.Click += (o, e) => _ = SetPage(x); r = b; }
                Grid.SetColumn(r, 1); g.Children.Add(r); p.Children.Add(g);
            }
        }
        public async Task SetPage(PageFile.Choice x)
        {
            if (Sh.working || Sh.Asking || x.Now) return; bool auto = x.Cap == 0;
            var text = auto ? "Windows changes this at the next restart." : "Windows changes this at the next restart. If memory and the page file both fill up, apps can close without saving, so pick a bigger limit if you use very heavy apps." + (x.Drive != null ? (x.Slow ? "\n\n" + x.Drive + " is a hard disk, so expect long pauses whenever memory fills up." + (Choices.Any(c => c.Suggested) ? " A limit on drive C is usually the better choice." : "") : "") + "\n\nKeep " + x.Drive + " connected." : "") + "\n\nAfter a blue screen, Windows may save a shorter crash report. You can change this back here at any time.";
            if (!await Sh.Ask(x.Title + "?", text, "Use this", x.Slow)) return; var err = await Task.Run(() => PageFile.Set(x.Value)); if (err == null) Prefs.Log("Virtual memory: " + x.Title + " (" + string.Join("; ", x.Value) + ")"); await Load(); Sh.Say(err ?? (PageFile.NeedsRestart() ? "Saved. Restart the PC to apply it." : "Saved. Nothing changes, because Windows is already running this way."));
        }

        void PointsUi()
        {
            var r = Points; var acts = F<DockPanel>("PointActs"); var list = F<StackPanel>("Points"); list.Children.Clear(); F<TextBlock>("PointSize").Text = r.Problem == null && (r.On || r.Used > 0) ? Fmt.Size(r.Used) : ""; bool any = r.Problem == null && (r.On || r.Points.Count > 0); acts.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
            F<TextBlock>("PointText").Text = r.Problem ?? (!any ? "System Restore is off for drive C, so it takes no space." : "They let you undo a bad driver or update. " + (r.Points.Count == 0 ? "There are none right now." : "You have " + Fmt.Count(r.Points.Count, "restore point", "restore points") + ".") + (r.Limit > 0 ? " Windows deletes the oldest ones when they pass " + Fmt.Size(r.Limit) + "." : ""));
            foreach (var p in r.Points.Take(8)) { var g = new Grid { Margin = new Thickness(0, 5, 0, 5) }; g.ColumnDefinitions.Add(new ColumnDefinition()); g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); g.Children.Add(new TextBlock { Text = p.Name, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 16, 0) }); var w = new TextBlock { Text = GrowthPage.When(p.When), Foreground = Paint.B("Muted") }; Grid.SetColumn(w, 1); g.Children.Add(w); list.Children.Add(g); }
            F<Button>("KeepNewest").IsEnabled = r.Points.Count > 1; filling = true; var l = F<StackPanel>("PointLimits"); l.Children.Clear();
            foreach (var gb in new[] { 3, 5, 10, 20 }) { var c = new RadioButton { Style = S("Chip"), Content = gb + " GB", GroupName = "points", IsChecked = r.Limit > 0 && Math.Abs(r.Limit - ((long)gb << 30)) < 64 << 20 }; c.Checked += (o, e) => { if (!filling) _ = SetLimit(gb); }; l.Children.Add(c); }
            filling = false;
        }
        public async Task SetLimit(int gb)
        {
            long b = (long)gb << 30; if (Sh.working || Sh.Asking) { PointsUi(); return; }
            if (b < Points.Used && !await Sh.Ask("Limit restore points to " + gb + " GB?", "They use " + Fmt.Size(Points.Used) + " now, so Windows deletes the oldest ones to fit. If they don't fit at all, you may be left with none. This can't be undone.", "Set limit", true)) { PointsUi(); return; }
            Sh.Busy("Changing the limit", "", null, null); string err; try { err = await Task.Run(() => Restore.SetLimit(b)); } finally { Sh.Done(); } if (err == null) Prefs.Log("Restore points limited to " + gb + " GB"); await Load(); Sh.Side(); Sh.Say(err ?? "Restore points can use up to " + gb + " GB now.");
        }
        public async Task KeepNewest()
        {
            var r = Points; if (Sh.working || Sh.Asking || r.Points.Count < 2) return; int n = r.Points.Count - 1;
            if (!await Sh.Ask("Delete " + Fmt.Count(n, "restore point", "restore points") + "?", "The newest one stays, from " + GrowthPage.When(r.Points[0].When) + ". You won't be able to go back to an earlier day. This can't be undone.", "Delete " + n, true, r.Points.Skip(1).Take(50).Select(p => new Pick { Name = p.Name, SizeText = GrowthPage.When(p.When) }).ToList())) return;
            Sh.Busy("Deleting restore points", "", null, null); int done = 0; string err; try { err = await Task.Run(() => Restore.KeepNewest(s => Sh.BusyUpdate(-1, s), out done)); } catch (Exception e) { err = e.Message; } finally { Sh.Done(); }
            long was = r.Used; Prefs.Log("Deleted " + Fmt.Count(done, "restore point", "restore points") + (err == null ? "" : ". " + err)); await Load(); Sh.Side(); Sh.Say(err ?? "Deleted " + Fmt.Count(done, "restore point", "restore points") + (was > Points.Used ? ", " + Fmt.Size(was - Points.Used) + " freed." : "."));
        }
    }
}
