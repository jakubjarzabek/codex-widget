using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using CodexUsage;

namespace CodexWidget;

/// <summary>Flyout with the usage charts (Daily / Monthly / 3 Months) and a per-model table.</summary>
public partial class UsageWindow : Window
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private const double DefaultWidth = 720, DefaultHeight = 520, Gap = 8, ScrollReserve = 8;
    private static readonly Brush CellBrush = Frozen("#E8EAED");
    private static readonly Brush HeaderBrush = Frozen("#9AA0A6");
    private static readonly Brush LegendBrush = Frozen("#C4C7CC");
    private static readonly string[] HeaderNames = ["Input", "Cached", "Cache write", "Output", "Reasoning", "Total", "Cost"];
    private static readonly double[] ColWidths = [60, 68, 80, 68, 80, 72, 72];

    private readonly ModelPalette _palette = new();
    private UsageSnapshot? _snapshot;
    private string? _footer, _error;
    private bool _ready, _dirty = true, _closing;
    private int _lastTab = -1;
    private UsageMeasure _measure = UsageMeasure.Cost;

    /// <summary>Environment.TickCount64 of the last hide caused by deactivation (0 = never).</summary>
    public long HiddenByDeactivationAt { get; private set; }

    public UsageWindow()
    {
        InitializeComponent();
        _ready = true;
        Deactivated += (_, _) =>
        {
            if (_closing || !IsVisible) return;
            HiddenByDeactivationAt = Environment.TickCount64;
            Hide();
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            Hide();
        };
        IsVisibleChanged += (_, e) =>
        {
            if (!(bool)e.NewValue) Chart.CloseHover();
            else if (_dirty) Render();
        };
        Render();
    }

    private static Brush Frozen(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        _closing = true;
        Chart.CloseHover();
        base.OnClosing(e);
    }

    // ---- API ----

    public void Update(UsageSnapshot? snapshot, string? footer, string? error)
    {
        _snapshot = snapshot;
        _footer = footer;
        _error = error;
        _dirty = true;
        if (IsVisible) Render();
    }

    public void SelectTab(UsageRange range)
    {
        Tabs.SelectedIndex = (int)range;
        if (IsVisible) Render(); else _dirty = true;
    }

    public void SelectMeasure(UsageMeasure measure)
    {
        (measure == UsageMeasure.Cost ? CostRadio : TokensRadio).IsChecked = true;
        _measure = measure;
        if (IsVisible) Render(); else _dirty = true;
    }

    public void ShowNear(Window anchor)
    {
        double workW = DefaultWidth, workH = DefaultHeight;
        Rect wa = new(0, 0, DefaultWidth, DefaultHeight);
        try
        {
            var hwnd = new WindowInteropHelper(anchor).Handle;
            var mon = Native.MonitorFromWindow(hwnd, Native.MONITOR_DEFAULTTONEAREST);
            var info = new Native.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFO>() };
            if (mon == IntPtr.Zero || !Native.GetMonitorInfoW(mon, ref info)) throw new InvalidOperationException("no monitor info");
            var r = info.rcWork;
            var src = PresentationSource.FromVisual(anchor);
            var m = src?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
            var tl = m.Transform(new Point(r.Left, r.Top));
            var br = m.Transform(new Point(r.Right, r.Bottom));
            wa = new Rect(tl, br);
            workW = wa.Width;
            workH = wa.Height;
        }
        catch (Exception)
        {
            wa = SystemParameters.WorkArea;
            workW = wa.Width;
            workH = wa.Height;
        }
        Width = Math.Min(DefaultWidth, workW);
        Height = Math.Min(DefaultHeight, workH);

        double aw = anchor.ActualWidth > 0 ? anchor.ActualWidth : anchor.Width;
        double ah = anchor.ActualHeight > 0 ? anchor.ActualHeight : anchor.Height;
        double left = anchor.Left + aw - Width;
        double top;
        if (anchor.Top - Gap - Height >= wa.Top) top = anchor.Top - Gap - Height;
        else if (anchor.Top + ah + Gap + Height <= wa.Bottom) top = anchor.Top + ah + Gap;
        else top = wa.Bottom - Height;
        Left = Math.Max(wa.Left, Math.Min(left, wa.Right - Width));
        Top = Math.Max(wa.Top, Math.Min(top, wa.Bottom - Height));

        Render();
        Show();
        Activate();
    }

    // ---- events ----

    private void OnTabChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || e.OriginalSource != Tabs) return;
        if (IsVisible) Render(); else _dirty = true;
    }

    private void OnMeasureChecked(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        _measure = ReferenceEquals(sender, TokensRadio) ? UsageMeasure.Tokens : UsageMeasure.Cost;
        if (IsVisible) Render(); else _dirty = true;
    }

    // ---- rendering ----

    private UsageRange Range => (UsageRange)Math.Max(0, Tabs.SelectedIndex);

    private void Render()
    {
        _dirty = false;
        try { RenderCore(); }
        catch (Exception) { /* a bad snapshot must not break the window */ }
    }

    private void RenderCore()
    {
        var range = Range;
        var hist = _snapshot?.History;
        var period = hist == null ? null : range switch
        {
            UsageRange.Day => hist.Day,
            UsageRange.Month => hist.Month,
            _ => hist.ThreeMonths,
        };

        if (hist != null)
            _palette.Update(hist.Day.Total.Models.Concat(hist.Month.Total.Models).Concat(hist.ThreeMonths.Total.Models));

        var total = period?.Total;
        PeriodText.Text = PeriodLabel(range, total);
        TotalText.Text = total == null ? "" : Formatting.MainLine(total.TotalTokens, total.CostUsd);

        Chart.Set(period, range, _measure, _palette);
        if (period == null) Message.Text = "Loading…";
        else if (total!.TotalTokens <= 0) Message.Text = "No usage in this period";
        else if (_measure == UsageMeasure.Cost && !(total.CostUsd > 0)) Message.Text = "No cost in this period";
        else Message.Text = "";
        Message.Visibility = Message.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        BuildLegend(total);
        BuildTable(total, resetScroll: _lastTab != (int)range);
        _lastTab = (int)range;

        if (_error != null)
        {
            Footer.Text = "Error: " + _error;
            Footer.Foreground = Brushes.IndianRed;
        }
        else
        {
            Footer.Text = _footer ?? "";
            Footer.Foreground = HeaderBrush;
        }
        Footer.ToolTip = Footer.Text.Length > 0 ? Footer.Text : null;
    }

    private static string PeriodLabel(UsageRange range, UsageSection? t)
    {
        if (t == null)
            return range switch { UsageRange.Day => "Today", UsageRange.Month => "This month", _ => "Last 3 months" };
        switch (range)
        {
            case UsageRange.Day:
                return "Today · " + t.From.ToString("ddd, d MMM yyyy", Inv);
            case UsageRange.Month:
                return t.From.ToString("MMMM yyyy", Inv);
            default:
                return t.From.Year == t.To.Year
                    ? t.From.ToString("MMM", Inv) + " – " + t.To.ToString("MMM yyyy", Inv)
                    : t.From.ToString("MMM yyyy", Inv) + " – " + t.To.ToString("MMM yyyy", Inv);
        }
    }

    private void BuildLegend(UsageSection? total)
    {
        Legend.Children.Clear();
        var slots = new SortedSet<int>();
        if (total != null) foreach (var m in total.Models) slots.Add(_palette.Slot(m.Model));
        if (slots.Count < 2) { Legend.Visibility = Visibility.Collapsed; return; }
        Legend.Visibility = Visibility.Visible;
        foreach (int slot in slots)
        {
            string name = slot == ModelPalette.OtherSlot
                ? "Other"
                : total!.Models.First(m => _palette.Slot(m.Model) == slot).Model;
            var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 14, 2) };
            sp.Children.Add(new Border
            {
                Width = 10, Height = 10, CornerRadius = new CornerRadius(2), Background = ModelPalette.BrushForSlot(slot),
                Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center,
            });
            sp.Children.Add(new TextBlock { Text = name, Foreground = LegendBrush, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
            Legend.Children.Add(sp);
        }
    }

    private static Grid RowGrid(bool cacheWrite)
    {
        var g = new Grid { Margin = new Thickness(0, 0, ScrollReserve, 0) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 60 });
        for (int i = 0; i < ColWidths.Length; i++)
        {
            if (i == 2 && !cacheWrite) continue;
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ColWidths[i]) });
        }
        return g;
    }

    private static TextBlock Num(string text, Brush brush, double size, FontWeight weight, int col, string? tip = null)
    {
        var tb = new TextBlock
        {
            Text = text, Foreground = brush, FontSize = size, FontWeight = weight,
            HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 0, 0),
            Padding = new Thickness(4, 0, 0, 0),
        };
        Typography.SetNumeralAlignment(tb, FontNumeralAlignment.Tabular);
        if (tip != null) tb.ToolTip = tip;
        Grid.SetColumn(tb, col);
        return tb;
    }

    private void BuildTable(UsageSection? total, bool resetScroll)
    {
        var models = total?.Models ?? [];
        bool cw = models.Any(m => m.CacheCreationTokens > 0);
        var sorted = models
            .OrderByDescending(m => m.CostUsd).ThenByDescending(m => m.TotalTokens).ThenBy(m => m.Model, StringComparer.Ordinal)
            .ToList();

        // header
        var head = RowGrid(cw);
        var modelHead = new TextBlock { Text = "Model", Foreground = HeaderBrush, FontSize = 11 };
        Grid.SetColumn(modelHead, 0);
        head.Children.Add(modelHead);
        int col = 1;
        for (int i = 0; i < HeaderNames.Length; i++)
        {
            if (i == 2 && !cw) continue;
            head.Children.Add(Num(HeaderNames[i], HeaderBrush, 11, FontWeights.Normal, col++, i == 4 ? "Included in Output" : null));
        }
        HeaderHost.Child = head;

        // rows
        double offset = resetScroll ? 0 : Scroll.VerticalOffset;
        Rows.Children.Clear();
        foreach (var m in sorted)
        {
            var g = RowGrid(cw);
            g.Children.Add(ModelCell(m.Model + (m.IsFallback ? " ≈" : ""), m.Model, _palette.For(m.Model)));
            AddNumbers(g, cw, m.InputTokens, m.CachedInputTokens, m.CacheCreationTokens, m.OutputTokens, m.ReasoningOutputTokens,
                m.TotalTokens, m.MissingPricing ? "no price" : Formatting.Cost(m.CostUsd), CellBrush, FontWeights.Normal);
            var host = new Border { Padding = new Thickness(0, 3, 0, 3), Child = g };
            Rows.Children.Add(host);
        }

        // total
        if (total == null || sorted.Count == 0)
        {
            TotalHost.Child = null;
            TotalHost.BorderThickness = new Thickness(0);
        }
        else
        {
            var g = RowGrid(cw);
            var label = new TextBlock { Text = "Total", Foreground = Brushes.White, FontSize = 12, FontWeight = FontWeights.Bold };
            Grid.SetColumn(label, 0);
            g.Children.Add(label);
            long Sum(Func<ModelUsage, long> f) { long s = 0; foreach (var m in sorted) s += f(m); return s; }
            AddNumbers(g, cw, Sum(m => m.InputTokens), Sum(m => m.CachedInputTokens), Sum(m => m.CacheCreationTokens),
                Sum(m => m.OutputTokens), Sum(m => m.ReasoningOutputTokens), total.TotalTokens, Formatting.Cost(total.CostUsd),
                Brushes.White, FontWeights.Bold);
            TotalHost.BorderThickness = new Thickness(0, 1, 0, 0);
            TotalHost.Child = g;
        }

        Scroll.UpdateLayout();
        Scroll.ScrollToVerticalOffset(offset);
    }

    private static void AddNumbers(Grid g, bool cw, long input, long cached, long cacheWrite, long output, long reasoning,
        long total, string cost, Brush brush, FontWeight weight)
    {
        int col = 1;
        void Add(string s) => g.Children.Add(Num(s, brush, 12, weight, col++));
        Add(Formatting.Tokens(input));
        Add(Formatting.Tokens(cached));
        if (cw) Add(Formatting.Tokens(cacheWrite));
        Add(Formatting.Tokens(output));
        Add(Formatting.Tokens(reasoning));
        Add(Formatting.Tokens(total));
        Add(cost);
    }

    private static UIElement ModelCell(string text, string tip, Brush swatch)
    {
        var g = new Grid { Margin = new Thickness(0, 0, 8, 0) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.Children.Add(new Border
        {
            Width = 8, Height = 8, CornerRadius = new CornerRadius(2), Background = swatch,
            Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center,
        });
        var tb = new TextBlock
        {
            Text = text, Foreground = CellBrush, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = tip, VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(tb, 1);
        g.Children.Add(tb);
        Grid.SetColumn(g, 0);
        return g;
    }
}
