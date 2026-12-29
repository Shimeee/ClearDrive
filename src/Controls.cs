using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ClearDrive.Ui
{
    public static class Paint
    {
        public static bool Dark;
        static readonly Dictionary<string, (string light, string dark)> T = new()
        {
            ["Bg"] = ("#F5F7F9", "#14181D"), ["Side"] = ("#E9EDF1", "#0E1216"), ["Card"] = ("#FFFFFF", "#1C2127"), ["Ink"] = ("#12181F", "#EDF1F5"), ["Muted"] = ("#55606D", "#A3AEBA"), ["Faint"] = ("#8B96A3", "#6B7683"),
            ["Line"] = ("#DEE3E9", "#2C333C"), ["Hover"] = ("#0F12181F", "#14EDF1F5"), ["Accent"] = ("#00755B", "#1FB593"), ["OnAccent"] = ("#FFFFFF", "#04211A"), ["AccentText"] = ("#006B53", "#3CCBA9"), ["AccentSoft"] = ("#DCF3EC", "#12372F"),
            ["Danger"] = ("#BF2F2F", "#F0807D"), ["OnDanger"] = ("#FFFFFF", "#2B0808"), ["Warn"] = ("#855300", "#F0BC5C"), ["WarnSoft"] = ("#FCF0D8", "#3A2E14"),
            ["OWindows"] = ("#9AA5B1", "#7C8894"), ["OApps"] = ("#257DE0", "#338CED"), ["OYours"] = ("#F47230", "#E76624"), ["OClearable"] = ("#00B894", "#00A888"),
        };
        public static void Apply(bool dark)
        {
            Dark = dark;
            foreach (var kv in T) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark ? kv.Value.dark : kv.Value.light)); b.Freeze(); Application.Current.Resources[kv.Key] = b; }
        }
        public static SolidColorBrush B(string k) => (SolidColorBrush)Application.Current.Resources[k];
        internal static SolidColorBrush Of(Owner o) => B(o switch { Owner.Windows => "OWindows", Owner.Apps => "OApps", Owner.Clearable => "OClearable", _ => "OYours" });
        internal static string NameOf(Owner o) => o switch { Owner.Windows => "Windows", Owner.Apps => "Apps and games", Owner.Clearable => "Can be cleared", _ => "Your files" };
        public static Color Mix(Color a, Color b, double t) => Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
        public static readonly Brush OnFill = Frozen(Color.FromRgb(0x0B, 0x10, 0x15));
        public static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
        public static FormattedText Text(Visual v, string s, double size, Brush b, bool bold = false, bool display = false, double max = 0)
        {
            var f = new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface((FontFamily)Application.Current.Resources[display ? "Display" : "Body"], FontStyles.Normal, bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal), size, b, VisualTreeHelper.GetDpi(v).PixelsPerDip);
            if (max > 0) { f.MaxTextWidth = max; f.MaxLineCount = 1; f.Trimming = TextTrimming.CharacterEllipsis; }
            return f;
        }
    }

    /// The app's mark: a drive bar with its last block cleared.
    public sealed class Mark : FrameworkElement
    {
        protected override void OnRender(DrawingContext d)
        {
            double w = ActualWidth, h = ActualHeight, g = w * 0.09, bw = (w - 2 * g) / 3, r = w * 0.09;
            d.DrawRoundedRectangle(Paint.B("Ink"), null, new Rect(0, 0, bw, h), r, r);
            d.DrawRoundedRectangle(Paint.B("Ink"), null, new Rect(bw + g, h * 0.28, bw, h * 0.72), r, r);
            d.DrawRoundedRectangle(Paint.B("OClearable"), null, new Rect(2 * (bw + g), h * 0.66, bw, h * 0.34), r, r);
        }
    }

    public sealed class Bar : FrameworkElement
    {
        public static readonly DependencyProperty ValueProperty = DependencyProperty.Register("Value", typeof(double), typeof(Bar), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty FillProperty = DependencyProperty.Register("Fill", typeof(Brush), typeof(Bar), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
        public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
        public Brush Fill { get => (Brush)GetValue(FillProperty); set => SetValue(FillProperty, value); }
        protected override void OnRender(DrawingContext d)
        {
            d.DrawRoundedRectangle(Paint.B("Line"), null, new Rect(RenderSize), 1.5, 1.5);
            if (Value > 0) d.DrawRoundedRectangle(Fill, null, new Rect(0, 0, Math.Max(3, ActualWidth * Math.Min(1, Value)), ActualHeight), 1.5, 1.5);
        }
    }

    /// The whole drive as one bar, to scale. Empty space on the right is free space.
    public sealed class Strip : FrameworkElement
    {
        internal List<(Owner owner, long size)> Parts = new(); internal long Total; internal double Reading = -1; int hot = -1; readonly List<Rect> rects = new();
        internal event Action<Owner> Picked; readonly ToolTip tip = new() { Placement = System.Windows.Controls.Primitives.PlacementMode.Mouse };
        public Strip() { ToolTip = tip; ToolTipService.SetInitialShowDelay(this, 150); tip.Visibility = Visibility.Collapsed; }
        protected override void OnRender(DrawingContext d)
        {
            var all = new Rect(RenderSize); if (all.Width < 10) return; rects.Clear();
            d.PushClip(new RectangleGeometry(all, 10, 10)); d.DrawRectangle(Paint.B("Card"), null, all);
            if (Reading >= 0) d.DrawRectangle(Paint.B("Line"), null, new Rect(0, 0, all.Width * Math.Min(1, Reading), all.Height));
            else if (Total > 0)
            {
                double x = 0; int i = 0;
                foreach (var (o, s) in Parts)
                {
                    double w = all.Width * s / Total; var r = new Rect(x, 0, Math.Max(0, w - 2), all.Height); rects.Add(new Rect(x, 0, w, all.Height));
                    var c = Paint.Of(o).Color; if (hot == i) c = Paint.Mix(c, Paint.B("Ink").Color, 0.14); d.DrawRectangle(Paint.Frozen(c), null, r);
                    var t = Paint.Text(this, Fmt.Size(s), 16, Paint.OnFill, true, true); if (t.Width + 24 < r.Width) d.DrawText(t, new Point(x + 14, (all.Height - t.Height) / 2));
                    x += w; i++;
                }
                var f = Paint.Text(this, "Free", 14, Paint.B("Muted")); if (f.Width + 20 < all.Width - x) d.DrawText(f, new Point(x + 10, (all.Height - f.Height) / 2));
            }
            d.Pop(); d.DrawRoundedRectangle(null, new Pen(Paint.B("Line"), 1), new Rect(0.5, 0.5, all.Width - 1, all.Height - 1), 10, 10);
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            var p = e.GetPosition(this); int n = rects.FindIndex(r => r.Contains(p)); if (n == hot) return; hot = n; Cursor = n >= 0 ? Cursors.Hand : null;
            tip.Visibility = n >= 0 ? Visibility.Visible : Visibility.Collapsed; if (n >= 0 && n < Parts.Count) tip.Content = new TextBlock { Text = Paint.NameOf(Parts[n].owner) + ": " + Fmt.Size(Parts[n].size) + ", " + (100.0 * Parts[n].size / Total).ToString("0", CultureInfo.InvariantCulture) + "% of the drive" }; InvalidateVisual();
        }
        protected override void OnMouseLeave(MouseEventArgs e) { hot = -1; InvalidateVisual(); }
        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { if (hot >= 0 && hot < Parts.Count) Picked?.Invoke(Parts[hot].owner); }
    }

    /// Nested blocks sized by what they hold and coloured by who they belong to.
    public sealed class TreeMap : FrameworkElement
    {
        sealed class Tile { public Rect R; public Node N; public string Name; public long Size; public Owner O; }
        internal Node Folder; internal Node Selected; readonly List<Tile> tiles = new(); Tile hot; readonly ToolTip tip = new() { Placement = System.Windows.Controls.Primitives.PlacementMode.Mouse };
        internal event Action<Node> Picked, Opened;
        public TreeMap() { ToolTip = tip; ToolTipService.SetInitialShowDelay(this, 250); ToolTipService.SetBetweenShowDelay(this, 0); ClipToBounds = true; }
        internal void Show(Node n) { Folder = n; Selected = null; hot = null; InvalidateVisual(); }

        static List<(Node n, string name, long size, Owner o)> Items(Node f, double area)
        {
            var res = new List<(Node, string, long, Owner)>(); if (f.Size <= 0) return res; long rest = f.SmallSize; int more = f.SmallCount; double per = area / f.Size;
            if (f.Kids != null) foreach (var k in f.Kids) { if (k.Size <= 0) continue; if (k.Size * per >= 90) res.Add((k, k.Name, k.Size, k.Mostly)); else { rest += k.Size; more += k.IsDir ? k.Files : 1; } }
            if (rest * per >= 30) res.Add((null, Fmt.N(more) + " small files", rest, f.Owner));
            res.Sort((a, b) => b.Item3.CompareTo(a.Item3)); return res;
        }

        /// Squarified layout: keeps every block as close to a square as it can.
        static List<Rect> Layout(List<long> sizes, Rect r)
        {
            var res = new List<Rect>(); double total = sizes.Sum(s => (double)s); if (total <= 0 || r.Width <= 0 || r.Height <= 0) return sizes.Select(_ => Rect.Empty).ToList();
            double k = r.Width * r.Height / total; int i = 0;
            while (i < sizes.Count)
            {
                double side = Math.Min(r.Width, r.Height), sum = 0, best = double.MaxValue; int j = i;
                while (j < sizes.Count)
                {
                    double s2 = sum + sizes[j] * k, w = s2 / side, max = Math.Max(w / (sizes[i] * k / w), sizes[i] * k / w / w), min = Math.Max(w / (sizes[j] * k / w), sizes[j] * k / w / w), worst = Math.Max(max, min);
                    if (worst > best) break; best = worst; sum = s2; j++;
                }
                double th = side > 0 ? sum / side : 0, pos = 0;
                for (; i < j; i++) { double len = th > 0 ? sizes[i] * k / th : 0; res.Add(r.Width >= r.Height ? new Rect(r.X, r.Y + pos, th, len) : new Rect(r.X + pos, r.Y, len, th)); pos += len; }
                r = r.Width >= r.Height ? new Rect(r.X + th, r.Y, Math.Max(0, r.Width - th), r.Height) : new Rect(r.X, r.Y + th, r.Width, Math.Max(0, r.Height - th));
            }
            return res;
        }
        static Rect In(Rect r, double g) => r.Width > 2 * g && r.Height > 2 * g ? new Rect(r.X + g, r.Y + g, r.Width - 2 * g, r.Height - 2 * g) : Rect.Empty;

        protected override void OnRender(DrawingContext d)
        {
            tiles.Clear(); d.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize)); if (Folder == null || ActualWidth < 40) return;
            if (Items(Folder, ActualWidth * ActualHeight).Count == 0) { d.DrawText(Paint.Text(this, "This folder is empty", 14, Paint.B("Muted")), new Point(20, 20)); return; }
            Level(d, Folder, new Rect(RenderSize), 0);
        }

        static readonly double[] Depth = { 0.24, 0.36, 0.50, 0.62, 0.72 };
        /// Draws one folder's contents. Blocks with room to spare show their own contents too.
        void Level(DrawingContext d, Node folder, Rect area, int depth)
        {
            var card = Paint.B("Card").Color; var items = Items(folder, area.Width * area.Height); var rs = Layout(items.Select(t => t.size).ToList(), area); double gap = depth == 0 ? 1.5 : 1;
            for (int i = 0; i < items.Count; i++)
            {
                var (n, name, size, o) = items[i]; var r = In(rs[i], gap); if (r.IsEmpty) continue; tiles.Add(new Tile { R = r, N = n, Name = name, Size = size, O = o });
                bool nest = n != null && n.IsDir && !n.IsLink && depth < 4 && (depth == 0 ? r.Width >= 90 && r.Height >= 74 : r.Width >= 170 && r.Height >= 130), h = hot != null && hot.N == n && n != null;
                double rad = Math.Min(depth == 0 ? 8 : 5, Math.Min(r.Width, r.Height) / 4), tone = nest || depth == 0 ? Depth[depth] : Math.Max(0.56, Depth[depth]);
                d.DrawRoundedRectangle(Paint.Frozen(Paint.Mix(card, Paint.Of(o).Color, tone + (h ? 0.14 : 0))), n != null && n == Selected ? new Pen(Paint.B("Ink"), 2) : null, r, rad, rad);
                double head = 0, fs = depth == 0 ? 13 : 12;
                if (r.Width > 56 && r.Height > 22)
                {
                    var s = Paint.Text(this, Fmt.Size(size), fs - 0.5, Paint.B("Ink")); var t = Paint.Text(this, name, fs, Paint.B("Ink"), depth == 0 || nest, false, r.Width - 16); d.DrawText(t, new Point(r.X + 8, r.Y + 4)); head = 23;
                    if (nest && t.Width + s.Width + 32 < r.Width) d.DrawText(s, new Point(r.Right - s.Width - 8, r.Y + 4)); else if (r.Height > 42 && s.Width + 14 < r.Width) { d.DrawText(s, new Point(r.X + 8, r.Y + 20)); head = 40; }
                }
                if (!nest) continue; var inner = new Rect(r.X + 5, r.Y + head + 1, r.Width - 10, Math.Max(0, r.Height - head - 6)); if (inner.Height >= 24) Level(d, n, inner, depth + 1);
            }
        }
        Tile At(Point p) { for (int i = tiles.Count - 1; i >= 0; i--) if (tiles[i].R.Contains(p)) return tiles[i]; return null; }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            var t = At(e.GetPosition(this)); if (t == hot || t != null && hot != null && t.R == hot.R) return; hot = t; Cursor = t?.N != null ? Cursors.Hand : null;
            tip.Visibility = t == null ? Visibility.Collapsed : Visibility.Visible; if (t != null) tip.Content = new TextBlock { Text = t.Name + "\n" + Fmt.Size(t.Size) + ", " + Paint.NameOf(t.O).ToLowerInvariant() + (t.N != null && t.N.IsDir ? "\nDouble-click to open" : "") }; InvalidateVisual();
        }
        protected override void OnMouseLeave(MouseEventArgs e) { hot = null; InvalidateVisual(); }
        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            var t = At(e.GetPosition(this)); if (t?.N == null) return;
            if (e.ClickCount == 2 && t.N.IsDir) Opened?.Invoke(t.N); else { Selected = t.N; Picked?.Invoke(t.N); InvalidateVisual(); }
        }
    }
}
