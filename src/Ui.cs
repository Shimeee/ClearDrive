using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ClearDrive.Ui
{
    static class App
    {
        public static Shell Shell;
        public static int Start(string[] args)
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            bool dark = false; try { dark = Prefs.Dark ?? (Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is int i && i == 0); } catch { }
#if DEV
            if (args.Length > 2 && args[0] == "--shot") dark = args[2] == "dark";
#endif
            Paint.Apply(dark);
            app.Resources.MergedDictionaries.Add(Load<ResourceDictionary>("Theme.xaml"));
            app.DispatcherUnhandledException += (s, e) => { Prefs.Log("Error: " + e.Exception); e.Handled = true; Shell?.Say("Something went wrong: " + e.Exception.Message); };
            try { Shell = new Shell(); } catch (Exception e) { Prefs.Log("Startup: " + e); MessageBoxOrLog(e); return 1; }
            app.MainWindow = Shell.Win;
#if DEV
            if (args.Length > 2 && args[0] == "--shot") { Shots.Begin(args[1]); return app.Run(); }
#endif
#if DEV
            if (args.Length > 2 && args[0].StartsWith("--uitest")) { UiTest.Begin(args[1], args[2], args[0]); return app.Run(); }
#endif
            Shell.Win.Show(); return app.Run();
        }
        static void MessageBoxOrLog(Exception e)
        {
#if !DEV
            MessageBox.Show("ClearDrive couldn't start: " + e.Message, "ClearDrive");
#endif
        }
        public static T Load<T>(string name) where T : class { using var s = typeof(App).Assembly.GetManifestResourceStream(name); 
            try { return (T)XamlReader.Load(s); } catch (XamlParseException e) { throw new Exception(name + " line " + e.LineNumber + ": " + e.Message + " / " + e.InnerException?.Message, e); } }
        public static Task<T> Sta<T>(Func<T> f)
        {
            var t = new TaskCompletionSource<T>(); var th = new Thread(() => { try { t.SetResult(f()); } catch (Exception e) { t.SetException(e); } }) { IsBackground = true }; th.SetApartmentState(ApartmentState.STA); th.Start(); return t.Task;
        }
        public static void Reveal(string path) { try { Process.Start(new ProcessStartInfo(Path.Combine(Guard.Win, "explorer.exe"), Fs.DirExists(path) && path.Length <= 3 ? path : "/select,\"" + path + "\"") { UseShellExecute = false }); } catch { } }
    }

    /// Settings, history and registry backups sit next to the program so nothing is scattered around the PC.
    static class Prefs
    {
        static string dir; public static string Dir => dir ??= Pick();
        /// The background check runs with fewer rights and might pick another folder by itself.
        public static void Use(string d) { if (Directory.Exists(d)) dir = d; }
        static string Pick()
        {
            var d = Path.Combine(Path.GetDirectoryName(typeof(Prefs).Assembly.Location), "ClearDrive data");
            try { Directory.CreateDirectory(d); var t = Path.Combine(d, ".test"); File.WriteAllText(t, ""); File.Delete(t); return d; }
            catch { d = Path.Combine(Guard.Local, "ClearDrive"); try { Directory.CreateDirectory(d); } catch { } return d; }
        }
        public static bool? Dark { get { try { return File.ReadAllText(Path.Combine(Dir, "theme.txt")).Trim() == "dark"; } catch { return null; } } set { try { File.WriteAllText(Path.Combine(Dir, "theme.txt"), value == true ? "dark" : "light"); } catch { } } }
        public static void Log(string s) { try { File.AppendAllText(Path.Combine(Dir, "history.txt"), DateTime.Now.ToString("yyyy-MM-dd HH:mm  ") + s + Environment.NewLine); } catch { } }
        public static string Backups => Path.Combine(Dir, "Registry backups");
    }

    public class Vm : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        protected internal void Raise(string n = "") => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }
    public sealed class Pick : Vm
    {
        bool on = true; public bool On { get => on; set { on = value; Raise(nameof(On)); } }
        public string Name { get; set; } public string Folder { get; set; } public string SizeText { get; set; } internal Leftover Item;
    }

    sealed class Shell
    {
        public readonly Window Win; readonly FrameworkElement root;
        public ScanResult Scan; public List<CleanRule> RuleList = new(); public List<AppItem> Apps = new(); public bool Scanning, AppsReady, RulesReady;
        public event Action Changed; public Scanner Live; CancellationTokenSource cts;
        public readonly OverviewPage Overview; public readonly CleanupPage Cleanup; public readonly AppsPage AppsP; public readonly FilesPage Files; public readonly MapPage Map; public readonly GrowthPage Growth; public readonly MovePage MoveP; public readonly StartupPage StartP; public readonly DrivesPage DrivesP; public readonly SpacePage SpaceP;
        public List<Snapshot> Bases = new(); public Snapshot Base; public List<Change> Changes = new();
        public T F<T>(string n) where T : class => Win.FindName(n) as T;

        public Shell()
        {
            Win = App.Load<Window>("Shell.xaml"); root = F<Grid>("Frame");
            using (var ico = typeof(App).Assembly.GetManifestResourceStream("app.ico")) if (ico != null) Win.Icon = BitmapFrame.Create(ico, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            Overview = new(this); Cleanup = new(this); AppsP = new(this); Files = new(this); Growth = new(this); MoveP = new(this); StartP = new(this); Map = new(this); DrivesP = new(this); SpaceP = new(this);
            var host = F<Grid>("Host"); var pages = new (string, FrameworkElement)[] { ("NavOverview", Overview.Root), ("NavCleanup", Cleanup.Root), ("NavApps", AppsP.Root), ("NavFiles", Files.Root), ("NavGrowth", Growth.Root), ("NavMove", MoveP.Root), ("NavStartup", StartP.Root), ("NavMap", Map.Root), ("NavDrives", DrivesP.Root), ("NavSpace", SpaceP.Root) };
            foreach (var (n, p) in pages) { host.Children.Add(p); p.Visibility = n == "NavOverview" ? Visibility.Visible : Visibility.Collapsed; F<RadioButton>(n).Checked += (s, e) => { foreach (var (_, q) in pages) q.Visibility = q == p ? Visibility.Visible : Visibility.Collapsed; Cleanup.Refresh(); }; }
            F<Button>("Min").Click += (s, e) => Win.WindowState = WindowState.Minimized; F<Button>("Close").Click += (s, e) => Win.Close();
            F<Button>("Max").Click += (s, e) => Win.WindowState = Win.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            // A maximized borderless window hangs over the screen edge by the resize border.
            Win.StateChanged += (s, e) => { root.Margin = Win.WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0); F<Button>("Max").Content = Win.WindowState == WindowState.Maximized ? "\uE923" : "\uE922"; };
            F<Button>("ThemeBtn").Click += (s, e) => { Paint.Apply(!Paint.Dark); Prefs.Dark = Paint.Dark; Frame(); Changed?.Invoke(); Map.Redraw(); };
            F<Button>("Rescan").Click += (s, e) => { if (!Fs.Same(Look, Guard.Sys) && (Files.Root.IsVisible || Map.Root.IsVisible)) _ = See(Look, true); else { others.Clear(); if (!Fs.Same(Look, Guard.Sys)) _ = See(Guard.Sys); _ = StartScan(); } };
            F<Button>("DYes").Click += (s, e) => { if (working) { busyAll?.Invoke(); F<Button>("DYes").IsEnabled = false; } else Answer(true); }; F<Button>("DNo").Click += (s, e) => { if (busyCancel != null) { busyCancel(); F<Button>("DNo").IsEnabled = false; } else Answer(false); };
            if (!ClearDrive.Shell.IsAdmin) F<Border>("AdminNote").Visibility = Visibility.Visible;
            F<Button>("Elevate").Click += (s, e) => { try { Process.Start(new ProcessStartInfo(typeof(App).Assembly.Location, "--here") { UseShellExecute = true, Verb = "runas" }); Win.Close(); } catch { } };
            Win.SourceInitialized += (s, e) => Frame(); Win.Loaded += (s, e) => { if (!Hold) _ = Open(); }; Win.Activated += (s, e) => { if (!Scanning) Cleanup.Refresh(); };
            Win.Closing += (s, e) => { if (working) { e.Cancel = true; Say("Wait for this to finish, or press Stop first."); } };
        }
        /// Settles a move that was cut short before anything else looks at the drive.
        async Task Open() { var s = await Task.Run(Mover.Recover); if (s != null) { Prefs.Log(s); } _ = App.Sta(() => { Watch.Repair(); return 0; }); await StartScan(); if (s != null) Say(s); }
        public bool working, Hold;
        void Frame() { var h = new WindowInteropHelper(Win).Handle; if (h == IntPtr.Zero) return; int v = Paint.Dark ? 1 : 0; Native.DwmSetWindowAttribute(h, 20, ref v, 4); int r = 2; Native.DwmSetWindowAttribute(h, 33, ref r, 4); }
        public IntPtr Hwnd => new WindowInteropHelper(Win).Handle;
        public void Go(string page) => F<RadioButton>("Nav" + page).IsChecked = true;

        public async Task StartScan()
        {
            if (Scanning) return; Scanning = true; cts?.Cancel(); cts = new CancellationTokenSource(); var ct = cts.Token; F<Button>("Rescan").IsEnabled = false; RulesReady = false;
            var sc = Live = new Scanner(); Side(); Changed?.Invoke();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) }; timer.Tick += (s, e) => { Overview.Progress(sc); }; timer.Start();
            Native.SetPrivilege("SeBackupPrivilege", true);
            var rules = Task.Run(() => { var l = Rules.Build(); Parallel.ForEach(l.Where(r => r.Id != "winsxs"), new ParallelOptions { MaxDegreeOfParallelism = 3 }, r => { try { r.Measure(ct); } catch { r.Size = 0; } }); return l; });
            var apps = LoadApps(false); ScanResult res = null; string err = null;
            try { res = await Task.Run(() => sc.Run(Guard.Sys, ct)); } catch (Exception e) { err = e.Message; }
            var rl = await rules; await apps; if (res != null) await Task.Run(() => { Knowledge.Classify(res, rl, Apps); Compare(res); });
            timer.Stop(); if (res != null) Scan = res; RuleList = rl; RulesReady = true; Scanning = false; Live = null; F<Button>("Rescan").IsEnabled = true; Side(); Changed?.Invoke();
            if (err != null) Say("The scan stopped: " + err);
            var sx = rl.FirstOrDefault(r => r.Id == "winsxs");
            if (sx != null && ClearDrive.Shell.IsAdmin) _ = Task.Run(() => { try { sx.Measure(ct); } catch { } }).ContinueWith(_ => Win.Dispatcher.Invoke(() => { if (sx.Size > 0 && RuleList == rl) Changed?.Invoke(); }));
            await Task.Run(() => AppStore.Sizes(Apps, Scan, null, ct)); if (!ct.IsCancellationRequested) Changed?.Invoke();
        }
        // ------------------------------------------------------------ looking at another drive
        /// Files and Disk map can show any drive. Everything else is about drive C and only ever uses Scan.
        public string Look = Guard.Sys; readonly Dictionary<string, ScanResult> others = new(StringComparer.OrdinalIgnoreCase); CancellationTokenSource lookCts; public Scanner LookLive;
        public ScanResult View => Fs.Same(Look, Guard.Sys) ? Scan : others.TryGetValue(Look, out var r) ? r : null;
        public string LookName => Look.Substring(0, 1); public event Action Looked;
        public ScanResult ScanOf(Node n) { while (n.Parent != null) n = n.Parent; return Scan?.Root == n ? Scan : others.Values.FirstOrDefault(r => r.Root == n); }
        public async Task See(string root, bool again = false)
        {
            if (!again && Fs.Same(root, Look) && (View != null || LookLive != null || Fs.Same(root, Guard.Sys))) return;
            lookCts?.Cancel(); LookLive = null; Look = root; if (again) others.Remove(root);
            if (Fs.Same(root, Guard.Sys) || others.ContainsKey(root)) { Looked?.Invoke(); return; }
            var cts = lookCts = new CancellationTokenSource(); var sc = LookLive = new Scanner(); if (Disks.Spins(root)) sc.Readers = 4; Looked?.Invoke();
            ScanResult res = null; string err = null; var apps = Apps;
            try { res = await Task.Run(() => { if (!new DriveInfo(root).IsReady) throw new IOException("Drive " + root.Substring(0, 2) + " isn't connected."); var r = sc.Run(root, cts.Token); Knowledge.Classify(r, new List<CleanRule>(), apps); return r; }); } catch (Exception e) { err = e.Message; }
            if (cts.IsCancellationRequested || lookCts != cts) return; LookLive = null;
            if (res == null) { Look = Guard.Sys; Looked?.Invoke(); Say(err); return; }
            others[root] = res; Looked?.Invoke();
        }
#if DEV
        public void DevDrive(string root, ScanResult r) => others[root] = r;
#endif
        /// What was read from this drive is out of date.
        public void Forget(string root) { if (Fs.Same(Look, root) && others.ContainsKey(root)) _ = See(root, true); else others.Remove(root); }
        /// One button per drive. Shown only when there is a choice.
        public void Chips(Panel p)
        {
            p.Children.Clear(); var l = Disks.Volumes(); if (l.Count < 2 && Fs.Same(Look, Guard.Sys)) return;
            foreach (var v in l) { var r = new RadioButton { Style = (Style)Application.Current.Resources["Chip"], Content = v.Root.Substring(0, 2), Tag = v.Root, IsChecked = Fs.Same(v.Root, Look), GroupName = p.Name + p.GetHashCode(), ToolTip = v.Title + ", " + Fmt.Size(v.Free) + " free" }; r.Click += (s, e) => _ = See(v.Root); p.Children.Add(r); }
        }
        public string LookText => LookLive == null ? "Waiting for the scan to finish" : "Reading drive " + LookName + ". " + Fmt.N(LookLive.Files) + " files so far.";

        void Compare(ScanResult res)
        {
            try
            {
                bool adm = ClearDrive.Shell.IsAdmin; ClearDrive.Growth.Save(res, adm); var l = ClearDrive.Growth.Baselines(res.When, adm); var b = l.FirstOrDefault(x => x.File == Base?.File) ?? l.FirstOrDefault();
                var c = b == null ? new List<Change>() : ClearDrive.Growth.Compare(res, b.Sizes); Bases = l; Base = b; Changes = c;
            }
            catch (Exception e) { Prefs.Log("Comparing scans: " + e.Message); Bases = new(); Base = null; Changes = new(); }
        }
        public async Task Against(Snapshot b) { var sc = Scan; if (sc == null || Scanning) return; try { var c = await Task.Run(() => ClearDrive.Growth.Compare(sc, b.Sizes)); if (Scan != sc) return; Base = b; Changes = c; Changed?.Invoke(); } catch (Exception e) { Say("That scan can't be read: " + e.Message); } }
        public async Task LoadApps(bool sizes)
        {
            var list = await Task.Run(() => { var d = AppStore.Desktop(); d.AddRange(AppStore.Store()); AppStore.LastUsed(d); foreach (var a in d) if (a.Location != null) a.Real = Fs.Clean(Fs.RealPath(a.Location)); if (sizes) AppStore.Sizes(d, Scan, null, default); return d; });
            var icons = Apps.Where(a => a.Icon != null).GroupBy(a => a.KeyName + a.Name).ToDictionary(g => g.Key, g => g.First().Icon);
            foreach (var a in list) if (icons.TryGetValue(a.KeyName + a.Name, out var ic)) a.Icon = ic;
            Apps = list; AppsReady = true; Changed?.Invoke();
            _ = Task.Run(() => { foreach (var a in list.Where(a => a.Icon == null)) a.Icon = AppStore.LoadIcon(a); }).ContinueWith(_ => Win.Dispatcher.BeginInvoke((Action)AppsP.IconsReady));
        }
        public void Side()
        {
            try { var d = new DriveInfo(Guard.Sys); if (Scan != null) { Scan.Free = d.TotalFreeSpace; Scan.Total = d.TotalSize; } F<TextBlock>("SideFree").Text = Fmt.Size(d.TotalFreeSpace) + " free on drive C"; F<TextBlock>("SideOf").Text = Fmt.Size(d.TotalSize - d.TotalFreeSpace) + " used of " + Fmt.Size(d.TotalSize); F<ProgressBar>("SideBar").Value = 1 - (double)d.TotalFreeSpace / d.TotalSize; F<ProgressBar>("SideBar").SetResourceReference(Control.ForegroundProperty, (double)d.TotalFreeSpace / d.TotalSize < 0.1 ? "Danger" : "Accent"); } catch { }
        }
        public void Touch() { Side(); Changed?.Invoke(); }

        // ------------------------------------------------------------ messages
        DispatcherTimer toastT;
        public void Say(string s)
        {
            F<TextBlock>("ToastText").Text = s; F<Border>("Toast").Visibility = Visibility.Visible; toastT?.Stop(); toastT = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Min(12, 4 + s.Length / 22.0)) };
            toastT.Tick += (o, e) => { toastT.Stop(); F<Border>("Toast").Visibility = Visibility.Collapsed; }; toastT.Start();
        }
        public bool Asking => ask != null; public string DialogText => F<TextBlock>("DTitle").Text + " | " + F<TextBlock>("DText").Text; public string ToastText => F<TextBlock>("ToastText").Text;
        public void DevAnswer(bool yes, bool option = false) { F<CheckBox>("DOption").IsChecked = option; Answer(yes); }
        TaskCompletionSource<bool> ask; Action busyCancel, busyAll; public bool Option;
        void Answer(bool ok) { Option = F<CheckBox>("DOption").IsChecked == true; F<Grid>("Veil").Visibility = Visibility.Collapsed; F<StackPanel>("NavList").IsEnabled = true; var a = ask; ask = null; a?.TrySetResult(ok); }
        void Dialog(string title, string text, IEnumerable items, string template)
        {
            F<TextBlock>("DTitle").Text = title; F<TextBlock>("DText").Text = text; var l = F<ItemsControl>("DList"); l.ItemTemplate = template == null ? null : (DataTemplate)Application.Current.Resources[template]; l.ItemsSource = items;
            F<ScrollViewer>("DScroll").Visibility = items == null ? Visibility.Collapsed : Visibility.Visible; F<Grid>("Veil").Visibility = Visibility.Visible; F<StackPanel>("NavList").IsEnabled = false;
        }
        public Task<bool> Ask(string title, string text, string yes, bool danger = false, IEnumerable items = null, string template = "ListRow", string option = null, string no = "Cancel")
        {
            busyCancel = null; Dialog(title, text, items, template); var o = F<CheckBox>("DOption"); o.Content = option == null ? null : new TextBlock { Text = option, TextWrapping = TextWrapping.Wrap }; o.IsChecked = false; o.Visibility = option == null ? Visibility.Collapsed : Visibility.Visible;
            F<ProgressBar>("DBar").Visibility = Visibility.Collapsed; var y = F<Button>("DYes"); y.Content = yes; y.IsEnabled = true; y.Visibility = Visibility.Visible; y.Style = (Style)Application.Current.Resources[danger ? "DangerBtn" : "Primary"];
            var n = F<Button>("DNo"); n.Content = no; n.IsEnabled = true; n.Visibility = no == null ? Visibility.Collapsed : Visibility.Visible; ask = new TaskCompletionSource<bool>(); var task = ask.Task; (no == null ? y : n).Focus(); return task;
        }
        /// all and onAll add a second button, for stopping a whole series instead of one step.
        public void Busy(string title, string text, string cancel, Action onCancel, string all = null, Action onAll = null)
        {
            working = true; Dialog(title, text, null, null); F<CheckBox>("DOption").Visibility = Visibility.Collapsed; F<Button>("DYes").Visibility = Visibility.Collapsed; F<ProgressBar>("DBar").Visibility = Visibility.Collapsed;
            var n = F<Button>("DNo"); n.IsEnabled = true; n.Content = cancel; n.Visibility = cancel == null ? Visibility.Collapsed : Visibility.Visible; busyCancel = onCancel ?? (() => { }); busyAll = onAll;
            if (all != null) { var y = F<Button>("DYes"); y.Content = all; y.IsEnabled = true; y.Style = (Style)Application.Current.Resources["Quiet"]; y.Visibility = Visibility.Visible; }
        }
        public void BusyUpdate(double frac, string text) => Win.Dispatcher.BeginInvoke((Action)(() => { if (!working) return; if (frac >= 0) { F<ProgressBar>("DBar").Visibility = Visibility.Visible; F<ProgressBar>("DBar").Value = frac; } if (text != null) F<TextBlock>("DText").Text = text; }));
        public void Done() { working = false; busyCancel = null; F<Grid>("Veil").Visibility = Visibility.Collapsed; F<StackPanel>("NavList").IsEnabled = true; }

        /// Deletes things the person picked. Shared by Files and Disk map.
        public async Task<List<Node>> Delete(List<Node> nodes)
        {
            var gone = new List<Node>(); if (nodes.Count == 0) return gone; long size = nodes.Sum(n => n.Size);
            var own = ScanOf(nodes[0]); bool here = own == null || own == Scan;
            var ok = await Ask(nodes.Count == 1 ? "Delete " + nodes[0].Name + "?" : "Delete " + Fmt.N(nodes.Count) + " items?", (nodes.Count == 1 ? "It goes" : "They go") + " to the Recycle Bin. The space comes back when you empty the bin, which you can do " + (here ? "in Cleanup." : "on the Drives page."), "Delete " + Fmt.Size(size), true,
                nodes.Take(200).Select(n => new Pick { Name = n.Path, SizeText = Fmt.Size(n.Size) }).ToList(), "ListRow", "Delete permanently instead. This frees the space now and can't be undone.");
            if (!ok) return gone; bool perm = Option, stop = false; var errs = new List<string>(); int i = 0; var h = Hwnd; Busy("Deleting", "", "Stop", () => stop = true);
            await App.Sta(() => { foreach (var n in nodes) { if (stop) break; BusyUpdate((double)i++ / nodes.Count, n.Path); if (Deleter.User(n.Path, perm, h, out var e)) gone.Add(n); else errs.Add(n.Name + ": " + e); } return 0; });
            Done(); long freed = gone.Sum(n => n.Size); foreach (var n in gone) { Prefs.Log((perm ? "Deleted " : "Recycled ") + n.Path + " (" + Fmt.Size(n.Size) + ")"); own?.Remove(n); }
            if (own != null) await Task.Run(() => Knowledge.Classify(own, here ? RuleList : new List<CleanRule>(), Apps));
            if (!perm && here && gone.Count > 0) { var b = RuleList.FirstOrDefault(r => r.Id == "bin"); if (b != null) await Task.Run(() => b.Measure(default)); }
            Touch(); Say((gone.Count == 0 ? "Nothing was deleted." : perm ? "Deleted " + Fmt.Size(freed) + "." : "Moved " + Fmt.Size(freed) + " to the Recycle Bin.") + (errs.Count > 0 ? " " + errs[0] + (errs.Count > 1 ? " (" + (errs.Count - 1) + " more failed)" : "") : ""));
            return gone;
        }
    }

#if DEV
    static class Shots
    {
        static bool args3 => Environment.GetCommandLineArgs().Contains("other");
        public static void Begin(string dir)
        {
            Directory.CreateDirectory(dir); var w = App.Shell.Win; w.WindowStartupLocation = WindowStartupLocation.Manual; w.Left = -6000; w.Top = 0; w.ShowInTaskbar = false; w.ShowActivated = false; w.Show();
            var tick = Stopwatch.StartNew(); var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) }; bool early = false;
            t.Tick += async (s, e) =>
            {
                if (!early && tick.Elapsed.TotalSeconds > 3) { early = true; Snap(Path.Combine(dir, "0-reading.png")); }
                if (App.Shell.Scanning || !App.Shell.AppsReady || App.Shell.Apps.Count(a => a.Icon != null) < 100 && tick.Elapsed.TotalSeconds < 35) return; t.Stop(); await Task.Delay(1500); var sh = App.Shell;
                async Task P(string page, string name) { if (page != null) sh.Go(page); await Task.Delay(500); Snap(Path.Combine(dir, name + ".png")); }
                await P("Overview", "1-overview"); await P("Cleanup", "2-cleanup"); sh.Cleanup.DevOpen(); await P(null, "2b-details"); await P("Apps", "3-apps"); await P("Files", "4-files"); await P("Growth", "7-changed"); await P("Move", "8-move"); await P("Startup", "9-startup"); await P("Map", "5-map"); sh.Map.DevOpen(Guard.Local); await P(null, "5b-map-local"); await P("Drives", "10-drives"); await P("Space", "11-space"); sh.AppsP.Tick(sh.Apps.Where(a => a.Kind != AppKind.Windows).OrderByDescending(a => a.Size).Take(3)); await P("Apps", "3b-picked"); if (args3) { await sh.See(@"G:\"); await P("Files", "12-files-g"); await P("Map", "12-map-g"); await sh.See(Guard.Sys); }
                _ = sh.Cleanup.Confirm(); await P("Cleanup", "6-confirm"); sh.DevAnswer(false); w.Width = w.MinWidth; w.Height = w.MinHeight; foreach (var q in new[] { "Overview", "Growth", "Move", "Startup", "Apps", "Files", "Cleanup", "Map", "Drives", "Space" }) await P(q, "small-" + q.ToLower()); sh.Go("Startup"); w.Width = 1260; await P(null, "grown-startup"); w.Width = w.MinWidth; await P(null, "shrunk-startup"); w.Close();
            }; t.Start();
        }
        public static void Snap(string f)
        {
            var g = App.Shell.F<Grid>("Frame"); double k = 1.25; var b = new RenderTargetBitmap((int)(g.ActualWidth * k), (int)(g.ActualHeight * k), 96 * k, 96 * k, PixelFormats.Pbgra32);
            var v = new DrawingVisual(); using (var d = v.RenderOpen()) { d.DrawRectangle(Paint.B("Side"), null, new Rect(0, 0, g.ActualWidth, g.ActualHeight)); d.DrawRectangle(new VisualBrush(g) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, g.ActualWidth, g.ActualHeight) }, null, new Rect(0, 0, g.ActualWidth, g.ActualHeight)); }
            b.Render(v); var e = new PngBitmapEncoder(); e.Frames.Add(BitmapFrame.Create(b)); using var o = File.Create(f); e.Save(o);
        }
    }
#endif
}
