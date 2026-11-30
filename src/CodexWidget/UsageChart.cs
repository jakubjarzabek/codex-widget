using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CodexUsage;

namespace CodexWidget;

public enum UsageRange { Day, Month, ThreeMonths }

/// <summary>Stacked bar chart of one <see cref="UsagePeriod"/>, drawn in OnRender, with a hover popup.</summary>
public sealed class UsageChart : FrameworkElement
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly Typeface Face = new("Segoe UI");
    private static readonly Brush LabelBrush = Frozen("#9c9c9c");
    private static readonly Brush GridBrush = Frozen("#34363a");
    private static readonly Brush BaseBrush = Frozen("#4a4d52");
    private static readonly Brush HoverBrush = Frozen("#14FFFFFF");
    private static readonly Brush TextBrush = Frozen("#E8EAED");
    private static readonly Brush DimBrush = Frozen("#9AA0A6");

    private UsagePeriod? _period;
    private UsageRange _range;
    private UsageMeasure _measure;
    private ModelPalette _palette = new();
    private int _hover = -1;
    private int _popupIndex = -1;
    private Popup? _popup;
    // plot rectangle of the last render (DIPs)
    private Rect _plot = Rect.Empty;
    private int _count;

    public UsageChart()
    {
        IsVisibleChanged += (_, e) => { if (!(bool)e.NewValue) CloseHover(); };
        Unloaded += (_, _) => CloseHover();
        SnapsToDevicePixels = true;
    }

    private static Brush Frozen(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    public void Set(UsagePeriod? period, UsageRange range, UsageMeasure measure, ModelPalette palette)
    {
        // A background refresh of the same period must not take the readout away from under the pointer.
        bool keepHover = _hover >= 0 && range == _range && period?.Buckets.Count == _count;
        _period = period;
        _range = range;
        _measure = measure;
        _palette = palette;
        InvalidateVisual();
        if (keepHover)
        {
            _popupIndex = -1; // rebuild the content after the next render
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => { if (_hover >= 0) ShowHover(_hover); });
        }
        else CloseHover();
    }

    private double Value(ModelUsage m) => _measure == UsageMeasure.Cost ? m.CostUsd : m.TotalTokens;

    private FormattedText Text(string s, Brush brush) =>
        new(s, Inv, FlowDirection.LeftToRight, Face, 10, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    /// <summary>Per-slot values of a bucket, bottom to top (slot order), Other merged into the last slot.</summary>
    private double[] Segments(UsageBucket b)
    {
        var v = new double[ModelPalette.OtherSlot + 1];
        foreach (var m in b.Models)
        {
            double x = Value(m);
            if (x > 0 && !double.IsNaN(x) && !double.IsInfinity(x)) v[_palette.Slot(m.Model)] += x;
        }
        return v;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        _plot = Rect.Empty;
        _count = 0;
        if (!(w > 0) || !(h > 0)) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h)); // makes the whole area hit-testable
        try { Draw(dc, w, h); } catch (Exception) { /* never break the window because of one chart */ }
    }

    private void Draw(DrawingContext dc, double w, double h)
    {
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        double px = 1 / dpi;
        var buckets = _period?.Buckets;
        int count = buckets?.Count ?? 0;

        var segs = new List<double[]>(count);
        double maxVal = 0;
        for (int i = 0; i < count; i++)
        {
            var s = Segments(buckets![i]);
            segs.Add(s);
            maxVal = Math.Max(maxVal, s.Sum());
        }
        var (max, step) = ChartScale.Nice(maxVal, _measure);
        int ticks = Math.Max(1, (int)Math.Round(max / step));

        var labels = new FormattedText[ticks + 1];
        double labelW = 0;
        for (int i = 0; i <= ticks; i++)
        {
            labels[i] = Text(ChartScale.AxisLabel(i * step, step, _measure), LabelBrush);
            labelW = Math.Max(labelW, labels[i].WidthIncludingTrailingWhitespace);
        }
        double left = Math.Ceiling(labelW) + 8, right = 6, top = 8, bottom = 20;
        double pw = w - left - right, ph = h - top - bottom;
        if (!(pw > 4) || !(ph > 4)) return;
        double y1 = top + ph;
        double SnapY(double y) => Math.Floor(y * dpi) / dpi;

        // grid + y labels
        for (int i = 0; i <= ticks; i++)
        {
            double y = y1 - ph * i / ticks;
            if (i > 0) dc.DrawRectangle(GridBrush, null, new Rect(left, SnapY(y), pw, px));
            double ly = Math.Min(Math.Max(0, y - labels[i].Height / 2), h - labels[i].Height);
            dc.DrawText(labels[i], new Point(left - 6 - labels[i].Width, ly));
        }
        dc.DrawRectangle(BaseBrush, null, new Rect(left, SnapY(y1), pw, px));
        _plot = new Rect(left, top, pw, ph);
        _count = count;
        if (count == 0) return;

        double slot = pw / count;
        double bw = Math.Max(1, Math.Min(24, slot - 2));

        if (_hover >= 0 && _hover < count)
            dc.DrawRectangle(HoverBrush, null, new Rect(left + _hover * slot, top, slot, ph));

        for (int i = 0; i < count; i++)
        {
            var s = segs[i];
            double sum = s.Sum();
            if (!(sum > 0)) continue;
            double total = Math.Max(1, sum / max * ph);
            if (total > ph) total = ph;
            double x = left + i * slot + (slot - bw) / 2;
            int topSeg = Array.FindLastIndex(s, v => v > 0);
            double yb = y1;
            for (int k = 0; k < s.Length; k++)
            {
                if (!(s[k] > 0)) continue;
                double hk = total * s[k] / sum;
                double yt = yb - hk;
                bool isTop = k == topSeg;
                double gap = !isTop && hk >= 4 ? 2 : 0;
                double segTop = yt + gap, segH = hk - gap;
                if (segH > 0)
                {
                    var brush = ModelPalette.BrushForSlot(k);
                    double r = isTop ? Math.Min(4, Math.Min(bw / 2, segH)) : 0;
                    if (r > 0.01) dc.DrawGeometry(brush, null, RoundedTop(x, segTop, bw, segH, r));
                    else dc.DrawRectangle(brush, null, new Rect(x, segTop, bw, segH));
                }
                yb = yt;
            }
        }

        // x labels
        double prevRight = double.NegativeInfinity;
        for (int i = 0; i < count; i++)
        {
            string? t = XLabel(buckets![i].Start);
            if (t == null) continue;
            var ft = Text(t, LabelBrush);
            double cx = left + i * slot + slot / 2;
            double lx = cx - ft.Width / 2;
            lx = Math.Max(0, Math.Min(lx, w - ft.Width));
            if (lx < prevRight + 6) continue;
            dc.DrawText(ft, new Point(lx, y1 + 4));
            prevRight = lx + ft.Width;
        }
    }

    private string? XLabel(DateTime start) => _range switch
    {
        UsageRange.Day => start.Hour % 3 == 0 ? start.Hour.ToString("00", Inv) : null,
        UsageRange.Month => start.Day is 1 or 5 or 10 or 15 or 20 or 25 or 30 ? start.Day.ToString(Inv) : null,
        _ => start.Day is 1 or 15 ? start.ToString("d MMM", Inv) : null,
    };

    private static Geometry RoundedTop(double x, double y, double w, double h, double r)
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(new Point(x, y + h), true, true);
            c.LineTo(new Point(x, y + r), true, false);
            c.ArcTo(new Point(x + r, y), new Size(r, r), 0, false, SweepDirection.Clockwise, true, false);
            c.LineTo(new Point(x + w - r, y), true, false);
            c.ArcTo(new Point(x + w, y + r), new Size(r, r), 0, false, SweepDirection.Clockwise, true, false);
            c.LineTo(new Point(x + w, y + h), true, false);
        }
        g.Freeze();
        return g;
    }

    // ---- hover ----

    private int IndexAt(Point p)
    {
        if (_plot.IsEmpty || _count <= 0) return -1;
        if (p.X < _plot.Left || p.X >= _plot.Right || p.Y < _plot.Top || p.Y > _plot.Bottom) return -1;
        return Math.Min(_count - 1, (int)((p.X - _plot.Left) / (_plot.Width / _count)));
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int idx = IndexAt(e.GetPosition(this));
        if (idx == _hover) return;
        if (idx < 0) CloseHover(); else ShowHover(idx);
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        CloseHover();
    }

    public void CloseHover()
    {
        bool had = _hover >= 0;
        _hover = -1;
        _popupIndex = -1;
        if (_popup != null) _popup.IsOpen = false;
        if (had) InvalidateVisual();
    }

    public void ShowHover(int index)
    {
        var buckets = _period?.Buckets;
        if (buckets == null || index < 0 || index >= buckets.Count || _plot.IsEmpty) { CloseHover(); return; }
        if (_hover != index) { _hover = index; InvalidateVisual(); }
        try
        {
            if (_popupIndex == index && _popup is { IsOpen: true }) return;
            _popup ??= new Popup
            {
                AllowsTransparency = true,
                StaysOpen = true,
                PlacementTarget = this,
                Placement = PlacementMode.Relative,
                IsHitTestVisible = false,
            };
            var content = BuildPopup(buckets[index]);
            content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var size = content.DesiredSize;
            double slot = _plot.Width / _count;
            double colL = _plot.Left + index * slot, colR = colL + slot;
            double x = colR + 8;
            if (x + size.Width > ActualWidth) x = colL - 8 - size.Width;
            x = Math.Max(0, x);
            double y = Math.Max(0, Math.Min(_plot.Top, ActualHeight - size.Height));
            _popup.Child = content;
            _popup.HorizontalOffset = x;
            _popup.VerticalOffset = y;
            _popup.IsOpen = true;
            _popupIndex = index;
        }
        catch (Exception) { CloseHover(); }
    }

    private UIElement BuildPopup(UsageBucket b)
    {
        string heading = _range == UsageRange.Day
            ? b.Start.ToString("HH:mm", Inv) + "–" + b.Start.AddHours(1).ToString("HH:mm", Inv)
            : b.Start.ToString("ddd, d MMM yyyy", Inv);
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock { Text = heading, Foreground = DimBrush, FontSize = 11, FontFamily = Face.FontFamily, Margin = new Thickness(0, 0, 0, 6) });
        if (b.TotalTokens <= 0 && b.Models.Count == 0)
        {
            stack.Children.Add(new TextBlock { Text = "No usage", Foreground = TextBrush, FontSize = 12, FontFamily = Face.FontFamily });
        }
        else
        {
            var g = new Grid();
            for (int i = 0; i < 4; i++)
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            int row = 0;
            void Add(UIElement? swatch, string name, string tokens, string cost, bool bold)
            {
                g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var weight = bold ? FontWeights.Bold : FontWeights.Normal;
                void Put(UIElement e, int col)
                {
                    Grid.SetRow(e, row);
                    Grid.SetColumn(e, col);
                    g.Children.Add(e);
                }
                TextBlock Cell(string t, HorizontalAlignment ha, Thickness m) => new()
                {
                    Text = t, Foreground = TextBrush, FontSize = 12, FontWeight = weight, FontFamily = Face.FontFamily,
                    HorizontalAlignment = ha, Margin = m,
                };
                if (swatch != null) Put(swatch, 0);
                Put(Cell(name, HorizontalAlignment.Left, new Thickness(0, 1, 16, 1)), 1);
                Put(Cell(tokens, HorizontalAlignment.Right, new Thickness(0, 1, 14, 1)), 2);
                Put(Cell(cost, HorizontalAlignment.Right, new Thickness(0, 1, 0, 1)), 3);
                row++;
            }
            var ordered = b.Models.OrderByDescending(Value).ThenBy(m => m.Model, StringComparer.Ordinal).ToList();
            foreach (var m in ordered.Take(10))
            {
                var sw = new Border
                {
                    Width = 8, Height = 8, CornerRadius = new CornerRadius(2), Background = _palette.For(m.Model),
                    Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center,
                };
                Add(sw, m.Model + (m.IsFallback ? " ≈" : ""), Formatting.Tokens(m.TotalTokens),
                    m.MissingPricing ? "no price" : Formatting.Cost(m.CostUsd), false);
            }
            if (ordered.Count > 10)
                Add(null, $"+{ordered.Count - 10} more", "", "", false);
            Add(null, "Total", Formatting.Tokens(b.TotalTokens), Formatting.Cost(b.CostUsd), true);
            stack.Children.Add(g);
        }
        return new Border
        {
            Background = Frozen("#2b2d31"),
            BorderBrush = Frozen("#1AFFFFFF"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10),
            Child = stack,
            IsHitTestVisible = false,
        };
    }
}
