using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CodexUsage;
using CodexUsage.Report;

namespace CodexWidget;

public partial class MainWindow : Window
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private readonly ViewModel _vm = new();
    private readonly Settings _settings = Settings.Load();
    private readonly UsageService _service;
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

    private MenuItem _topItem = null!, _autoItem = null!, _pAutoItem = null!, _onlineItem = null!, _offlineItem = null!;
    private readonly List<FileSystemWatcher> _cfgWatchers = [];
    private List<string> _cfgWatched = [];
    private bool _loading, _pending;
    private UsageSnapshot? _snapshot;
    private string? _error;
    private Point? _press;
    private bool _suppressOpen, _releasing;
    private UsageWindow? _usage;

    public MainWindow(DateTimeOffset? fixedNow, string? configPath = null)
    {
        _fixedNow = fixedNow;
        _service = new UsageService(null, configPath != null
            ? ConfigSource.Explicit(configPath)
            : ConfigSource.Discover(includeWorkingDirectory: false));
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
            v => SetPricing(v),
            () => Application.Current.Shutdown());
        SyncMenus();

        WindowStartupLocation = WindowStartupLocation.Manual;
        if (_settings is { Left: { } l, Top: { } t })
        {
            Left = l; 
            Top = t;
        }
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

        MouseLeftButtonDown += OnPress;
        MouseMove += OnMove;
        MouseLeftButtonUp += OnRelease;
        LostMouseCapture += (_, _) => { if (!_releasing) _press = null; };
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
        _pAutoItem = new MenuItem { Header = "Pricing: Auto (ccusage.json)", IsCheckable = true };
        _pAutoItem.Click += (_, _) => SetPricing(PricingChoice.Auto);
        _onlineItem = new MenuItem { Header = "Pricing: Online", IsCheckable = true };
        _onlineItem.Click += (_, _) => SetPricing(PricingChoice.Online);
        _offlineItem = new MenuItem { Header = "Pricing: Offline", IsCheckable = true };
        _offlineItem.Click += (_, _) => SetPricing(PricingChoice.Offline);
        var exit = new MenuItem { Header = "Exit" };
        exit.Click += (_, _) => Application.Current.Shutdown();
        m.Items.Add(refresh);
        m.Items.Add(_topItem);
        m.Items.Add(_autoItem);
        m.Items.Add(_pAutoItem);
        m.Items.Add(_onlineItem);
        m.Items.Add(_offlineItem);
        m.Items.Add(exit);
        return m;
    }

    private void SyncMenus()
    {
        _topItem.IsChecked = _settings.AlwaysOnTop;
        _autoItem.IsChecked = _settings.StartWithWindows;
        _pAutoItem.IsChecked = _settings.Pricing == PricingChoice.Auto;
        _onlineItem.IsChecked = _settings.Pricing == PricingChoice.Online;
        _offlineItem.IsChecked = _settings.Pricing == PricingChoice.Offline;
        _tray.Sync(_settings.AlwaysOnTop, _settings.StartWithWindows, _settings.Pricing);
    }

    private void SetTop(bool v)
    {
        _settings.AlwaysOnTop = v; Topmost = v; _settings.Save(); SyncMenus();
    }

    private void SetAuto(bool v)
    {
        _settings.StartWithWindows = v; AutoStart.Set(v); _settings.Save(); SyncMenus();
    }
    private void SetPricing(PricingChoice choice)
    {
        _settings.Pricing = choice;
        _settings.Save();
        SyncMenus();
        RequestRefresh();
    }

    private void OnPress(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed) return;
        _press = e.GetPosition(this);
        // Pressing the widget deactivates (and so hides) an open flyout before this handler runs.
        _suppressOpen = _usage is { IsVisible: true }
                        || _usage != null && Environment.TickCount64 - _usage.HiddenByDeactivationAt < 300;
        CaptureMouse();
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        if (_press is not { } p || e.LeftButton != MouseButtonState.Pressed) return;
        var now = e.GetPosition(this);
        if (Math.Abs(now.X - p.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(now.Y - p.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _press = null;
        ReleaseMouseCapture();
        // DragMove anchors at the current pointer position: catch up on the distance moved before the drag threshold.
        Left += now.X - p.X;
        Top += now.Y - p.Y;
        try { DragMove(); } catch { }
        ClampToScreen();
        _settings.Left = Left;
        _settings.Top = Top;
        _settings.Save();
    }

    private void OnRelease(object sender, MouseButtonEventArgs e)
    {
        if (_press == null) return;
        _press = null;
        _releasing = true;
        try { ReleaseMouseCapture(); } finally { _releasing = false; }
        ToggleUsage();
    }

    private void ToggleUsage()
    {
        if (_usage is { IsVisible: true }) { _usage.Hide(); return; }
        if (_suppressOpen) return;
        if (_usage == null)
        {
            var w = new UsageWindow { Owner = this };
            w.Closed += (_, _) => { if (ReferenceEquals(_usage, w)) _usage = null; };
            w.IsVisibleChanged += (_, _) => SetTipEnabled(!w.IsVisible);
            _usage = w;
        }
        _usage.Update(_snapshot, FooterLine(), _error);
        SetTipEnabled(false);
        _usage.ShowNear(this);
    }

    private void SetTipEnabled(bool enabled)
    {
        ToolTipService.SetIsEnabled(Card, enabled);
        if (!enabled) _tip.IsOpen = false;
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

    private sealed record LoadResult(UsageSnapshot? Snapshot, string? Error, IReadOnlyList<string> Dirs, IReadOnlyList<string> CfgPaths);

    public void RequestRefresh()
    {
        if (_loading)
        {
            _pending = true; 
            return;
        }
        
        _loading = true;
        _vm.Status = "updating…";
        var now = _fixedNow ?? DateTimeOffset.Now;
        PricingMode? pricing = _settings.Pricing switch
        {
            PricingChoice.Online => PricingMode.Online,
            PricingChoice.Offline => PricingMode.Offline,
            _ => null,
        };
        
        Task.Run(() =>
        {
            try
            {
                var usageSnapshot = _service.Load(now, null, pricing, null);
                var readOnlyList = _service.SessionDirectories();
                var configWatchPaths = _service.ConfigWatchPaths();
                return new LoadResult(usageSnapshot, null, readOnlyList, configWatchPaths);
            }
            catch (Exception ex)
            {
                return new LoadResult(null, ex.Message, [], []);
            }
        }).ContinueWith(t => Dispatcher.BeginInvoke(() =>
        {
            _loading = false;
            if (t.IsFaulted) 
                _error = t.Exception!.GetBaseException().Message;
            else
            {
                var r = t.Result;
                if (r.Snapshot != null)
                {
                    _snapshot = r.Snapshot;
                    _error = null;
                    ApplySnapshot(r.Snapshot);
                    UpdateWatchers(r.Dirs);
                    UpdateConfigWatchers(r.CfgPaths);
                }
                else _error = r.Error;
            }
            
            _vm.Error = _error;
            _vm.Status = _error != null ? "⚠ error" : "";
            UpdateTip();
            UpdateUsage();
            
            if (_pending)
            {
                _pending = false; 
                RequestRefresh();
            }
        }));
    }

    public void ReportError(string message)
    {
        _error = message;
        _vm.Error = message;
        _vm.Status = "⚠ error";
        UpdateTip();
        UpdateUsage();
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

    private void UpdateConfigWatchers(IReadOnlyList<string> paths)
    {
        var existing = paths.Where(p => Directory.Exists(Path.GetDirectoryName(p))).ToList();
        if (existing.SequenceEqual(_cfgWatched, StringComparer.OrdinalIgnoreCase)) return;
        foreach (var w in _cfgWatchers) w.Dispose();
        _cfgWatchers.Clear();
        _cfgWatched = existing;
        foreach (var p in _cfgWatched)
        {
            try
            {
                var w = new FileSystemWatcher(Path.GetDirectoryName(p)!, Path.GetFileName(p))
                {
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                };
                void Kick() => Dispatcher.BeginInvoke(() => { _debounce.Stop(); _debounce.Start(); });
                w.Created += (_, _) => Kick();
                w.Changed += (_, _) => Kick();
                w.Deleted += (_, _) => Kick();
                w.Renamed += (_, _) => Kick();
                w.EnableRaisingEvents = true;
                _cfgWatchers.Add(w);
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
            var footer = FooterText(s);
            root.Children.Add(new TextBlock { Text = footer, FontSize = 10, Foreground = Brushes.Gray, Margin = new Thickness(0, 8, 0, 0) });
        }
        else root.Children.Add(new TextBlock { Text = "No data yet" });
        if (_snapshot?.ConfigError is { } cfgErr)
            root.Children.Add(new TextBlock { Text = "Config error: " + cfgErr, Foreground = Brushes.IndianRed, FontSize = 11, MaxWidth = 380, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) });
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

    private string FooterText(UsageSnapshot s)
    {
        var footer = $"Updated {s.ComputedAt.ToLocalTime().ToString("HH:mm:ss", Inv)} · pricing "
                     + (s.EffectivePricing == PricingMode.Online ? "online" : "offline")
                     + (_settings.Pricing == PricingChoice.Auto ? " (auto)" : "");
        footer += "\nConfig: " + (s.ConfigPath ?? "none");
        if (s.UnpricedModels.Count > 0) footer += "\nUnpriced: " + string.Join(", ", s.UnpricedModels);
        return footer;
    }

    /// <summary>The flyout footer: the tooltip footer on one line, plus the config error.</summary>
    private string? FooterLine()
    {
        if (_snapshot is not { } s) return null;
        var line = FooterText(s).Replace("\n", " · ");
        if (s.ConfigError is { } err) line += " · Config error: " + err;
        return line;
    }

    private void UpdateUsage() => _usage?.Update(_snapshot, FooterLine(), _error);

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
        foreach (var w in _cfgWatchers) w.Dispose();
        _cfgWatchers.Clear();
        _tray.Dispose();
        try { _usage?.Close(); } catch { }
        _usage = null;
    }
}
