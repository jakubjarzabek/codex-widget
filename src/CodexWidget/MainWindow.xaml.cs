using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CodexUsage;

namespace CodexWidget;

public partial class MainWindow : Window
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private readonly ViewModel _vm = new();
    private readonly Settings _settings = Settings.Load();
    private readonly UsageService _service = new();
    private readonly DateTimeOffset? _fixedNow;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(60) };
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly List<FileSystemWatcher> _watchers = [];
    private List<string> _watchedDirs = [];
    private readonly TrayIcon _tray;
    private readonly ToolTip _tip = new()
    {
        Background = new SolidColorBrush(Color.FromRgb(0x20, 0x21, 0x24)),
        Foreground = Brushes.White,
        Padding = new Thickness(10),
    };

    private MenuItem _topItem = null!, _autoItem = null!, _onlineItem = null!, _offlineItem = null!;
    private bool _loading, _pending;
    private UsageSnapshot? _snapshot;
    private string? _error;

    public MainWindow(DateTimeOffset? fixedNow)
    {
        _fixedNow = fixedNow;
        InitializeComponent();
        DataContext = _vm;
        Topmost = _settings.AlwaysOnTop;

        Card.ToolTip = _tip;
        ToolTipService.SetInitialShowDelay(Card, 200);
        ToolTipService.SetShowDuration(Card, int.MaxValue);
        Card.ContextMenu = BuildMenu();

        _tray = new TrayIcon(
            () => RequestRefresh(),
            v => SetTop(v),
            v => SetAuto(v),
            v => SetOnline(v),
            () => Application.Current.Shutdown());
        SyncMenus();

        WindowStartupLocation = WindowStartupLocation.Manual;
        if (_settings.Left is double l && _settings.Top is double t) { Left = l; Top = t; }
        else
        {
            var wa = SystemParameters.WorkArea;
            Left = wa.Right - Width - 20;
            Top = wa.Bottom - Height - 20;
        }
        Loaded += (_, _) =>
        {
            ClampToScreen();
            _settings.Left = Left;
            _settings.Top = Top;
            _settings.Save();
            RequestRefresh();
        };

        MouseLeftButtonDown += OnDrag;
        _timer.Tick += (_, _) => RequestRefresh();
        _timer.Start();
        _debounce.Tick += (_, _) => { _debounce.Stop(); RequestRefresh(); };
        UpdateTip();
    }

    private ContextMenu BuildMenu()
    {
        var m = new ContextMenu();
        var refresh = new MenuItem { Header = "Refresh now" };
        refresh.Click += (_, _) => RequestRefresh();
        _topItem = new MenuItem { Header = "Always on top", IsCheckable = true };
        _topItem.Click += (_, _) => SetTop(_topItem.IsChecked);
        _autoItem = new MenuItem { Header = "Start with Windows", IsCheckable = true };
        _autoItem.Click += (_, _) => SetAuto(_autoItem.IsChecked);
        _onlineItem = new MenuItem { Header = "Pricing: Online", IsCheckable = true };
        _onlineItem.Click += (_, _) => SetOnline(true);
        _offlineItem = new MenuItem { Header = "Pricing: Offline", IsCheckable = true };
        _offlineItem.Click += (_, _) => SetOnline(false);
        var exit = new MenuItem { Header = "Exit" };
        exit.Click += (_, _) => Application.Current.Shutdown();
        m.Items.Add(refresh);
        m.Items.Add(_topItem);
        m.Items.Add(_autoItem);
        m.Items.Add(_onlineItem);
        m.Items.Add(_offlineItem);
        m.Items.Add(exit);
        return m;
    }

    private void SyncMenus()
    {
        bool online = _settings.Pricing == PricingMode.Online;
        _topItem.IsChecked = _settings.AlwaysOnTop;
        _autoItem.IsChecked = _settings.StartWithWindows;
        _onlineItem.IsChecked = online;
        _offlineItem.IsChecked = !online;
        _tray.Sync(_settings.AlwaysOnTop, _settings.StartWithWindows, online);
    }

    private void SetTop(bool v) { _settings.AlwaysOnTop = v; Topmost = v; _settings.Save(); SyncMenus(); }
    private void SetAuto(bool v) { _settings.StartWithWindows = v; AutoStart.Set(v); _settings.Save(); SyncMenus(); }
    private void SetOnline(bool online)
    {
        _settings.Pricing = online ? PricingMode.Online : PricingMode.Offline;
        _settings.Save();
        SyncMenus();
        RequestRefresh();
    }

    private void OnDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed) return;
        try { DragMove(); } catch { return; }
        ClampToScreen();
        _settings.Left = Left;
        _settings.Top = Top;
        _settings.Save();
    }

    private void ClampToScreen()
    {
        double w = ActualWidth > 0 ? ActualWidth : Width, h = ActualHeight > 0 ? ActualHeight : Height;
        double minX = SystemParameters.VirtualScreenLeft, minY = SystemParameters.VirtualScreenTop;
        double maxX = minX + SystemParameters.VirtualScreenWidth - w, maxY = minY + SystemParameters.VirtualScreenHeight - h;
        Left = Math.Max(minX, Math.Min(Left, Math.Max(minX, maxX)));
        Top = Math.Max(minY, Math.Min(Top, Math.Max(minY, maxY)));
    }

    // ---- refresh ----

    private sealed record LoadResult(UsageSnapshot? Snapshot, string? Error, IReadOnlyList<string> Dirs);

    public void RequestRefresh()
    {
        if (_loading) { _pending = true; return; }
        _loading = true;
        _vm.Status = "updating…";
        var now = _fixedNow ?? DateTimeOffset.Now;
        var pricing = _settings.Pricing;
        Task.Run(() =>
        {
            try { return new LoadResult(_service.Load(now, null, pricing, SpeedOption.Auto), null, _service.SessionDirectories()); }
            catch (Exception ex) { return new LoadResult(null, ex.Message, []); }
        }).ContinueWith(t => Dispatcher.BeginInvoke(() =>
        {
            _loading = false;
            if (t.IsFaulted) _error = t.Exception!.GetBaseException().Message;
            else
            {
                var r = t.Result;
                if (r.Snapshot != null)
                {
                    _snapshot = r.Snapshot;
                    _error = null;
                    ApplySnapshot(r.Snapshot);
                    UpdateWatchers(r.Dirs);
                }
                else _error = r.Error;
            }
            _vm.Error = _error;
            _vm.Status = _error != null ? "⚠ error" : "";
            UpdateTip();
            if (_pending) { _pending = false; RequestRefresh(); }
        }));
    }

    public void ReportError(string message)
    {
        _error = message;
        _vm.Error = message;
        _vm.Status = "⚠ error";
        UpdateTip();
    }

    private void ApplySnapshot(UsageSnapshot s)
    {
        var line = Formatting.MainLine(s.Today.TotalTokens, s.Today.CostUsd);
        _vm.MainLine = line;
        _tray.SetText(line);
    }

    private void UpdateWatchers(IReadOnlyList<string> dirs)
    {
        if (dirs.SequenceEqual(_watchedDirs, StringComparer.OrdinalIgnoreCase)) return;
        foreach (var w in _watchers) w.Dispose();
        _watchers.Clear();
        _watchedDirs = dirs.ToList();
        foreach (var d in _watchedDirs)
        {
            try
            {
                var w = new FileSystemWatcher(d, "*.jsonl*")
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                };
                void Kick() => Dispatcher.BeginInvoke(() => { _debounce.Stop(); _debounce.Start(); });
                w.Created += (_, _) => Kick();
                w.Changed += (_, _) => Kick();
                w.Renamed += (_, _) => Kick();
                w.EnableRaisingEvents = true;
                _watchers.Add(w);
            }
            catch { }
        }
    }

    // ---- tooltip ----

    private void UpdateTip()
    {
        var root = new StackPanel();
        if (_snapshot is { } s)
        {
            root.Children.Add(Table($"Today ({s.Today.From.ToString("yyyy-MM-dd", Inv)})", s.Today));
            root.Children.Add(Table($"Month to date ({s.MonthToDate.To.ToString("MMM yyyy", Inv)})", s.MonthToDate));
            var footer = $"Updated {s.ComputedAt.ToLocalTime().ToString("HH:mm:ss", Inv)} · pricing "
                         + (_settings.Pricing == PricingMode.Online ? "online" : "offline");
            if (s.UnpricedModels.Count > 0) footer += "\nUnpriced: " + string.Join(", ", s.UnpricedModels);
            root.Children.Add(new TextBlock { Text = footer, FontSize = 10, Foreground = Brushes.Gray, Margin = new Thickness(0, 8, 0, 0) });
        }
        else root.Children.Add(new TextBlock { Text = "No data yet" });
        if (_error != null)
            root.Children.Add(new TextBlock
            {
                Text = "Error: " + _error,
                Foreground = Brushes.IndianRed,
                FontSize = 11,
                MaxWidth = 380,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 0),
            });
        _tip.Content = root;
    }

    private static UIElement Table(string title, UsageSection sec)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };
        panel.Children.Add(new TextBlock
        {
            Text = title,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.LightSkyBlue,
            Margin = new Thickness(0, 0, 0, 3),
        });
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MinWidth = 140 });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MinWidth = 70 });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MinWidth = 70 });
        int row = 0;
        void Add(string a, string b, string c, bool bold)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            string[] cells = [a, b, c];
            for (int i = 0; i < 3; i++)
            {
                var tb = new TextBlock
                {
                    Text = cells[i],
                    FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
                    HorizontalAlignment = i == 0 ? HorizontalAlignment.Left : HorizontalAlignment.Right,
                    Margin = new Thickness(i == 0 ? 0 : 12, 0, 0, 0),
                };
                Grid.SetRow(tb, row);
                Grid.SetColumn(tb, i);
                g.Children.Add(tb);
            }
            row++;
        }
        foreach (var m in sec.Models)
            Add(m.Model + (m.IsFallback ? " ≈" : ""), Formatting.Tokens(m.TotalTokens),
                m.MissingPricing ? "no price" : Formatting.Cost(m.CostUsd), false);
        Add("Total", Formatting.Tokens(sec.TotalTokens), Formatting.Cost(sec.CostUsd), true);
        panel.Children.Add(g);
        return panel;
    }

    public void Cleanup()
    {
        _timer.Stop();
        _debounce.Stop();
        foreach (var w in _watchers) w.Dispose();
        _watchers.Clear();
        _tray.Dispose();
    }
}
