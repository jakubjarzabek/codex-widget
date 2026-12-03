using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CodexWidget;

/// <summary>Tray icon with the same menu as the card's context menu.</summary>
public sealed class TrayIcon : IDisposable
{
    private const int CallbackMessage = Native.WM_APP + 1;
    private static readonly uint TaskbarCreated = Native.RegisterWindowMessageW("TaskbarCreated");

    private readonly HwndSource _source;
    private readonly ContextMenu _menu;
    private readonly MenuItem _top, _auto, _pAuto, _online, _offline;
    private readonly IntPtr _hIcon;
    private bool _disposed;

    public TrayIcon(Action refresh, Action<bool> setTop, Action<bool> setAuto, Action<PricingChoice> setPricing, Action exit)
    {
        _menu = new ContextMenu();
        var refreshItem = new MenuItem { Header = "Refresh now" };
        refreshItem.Click += (_, _) => refresh();
        _top = new MenuItem { Header = "Always on top" };
        _top.Click += (_, _) => setTop(!_top.IsChecked);
        _auto = new MenuItem { Header = "Start with Windows" };
        _auto.Click += (_, _) => setAuto(!_auto.IsChecked);
        _pAuto = new MenuItem { Header = "Pricing: Auto (ccusage.json)" };
        _pAuto.Click += (_, _) => setPricing(PricingChoice.Auto);
        _online = new MenuItem { Header = "Pricing: Online" };
        _online.Click += (_, _) => setPricing(PricingChoice.Online);
        _offline = new MenuItem { Header = "Pricing: Offline" };
        _offline.Click += (_, _) => setPricing(PricingChoice.Offline);
        var exitItem = new MenuItem { Header = "Exit" };
        exitItem.Click += (_, _) => exit();
        foreach (var item in new[] { refreshItem, _top, _auto, _pAuto, _online, _offline, exitItem })
            _menu.Items.Add(item);

        _hIcon = CreateIcon();

        // Hidden top-level window (not HWND_MESSAGE) so it receives the TaskbarCreated broadcast.
        _source = new HwndSource(new HwndSourceParameters("CodexWidgetTray")
        {
            WindowStyle = unchecked((int)0x80000000), // WS_POPUP, not visible
            ExtendedWindowStyle = 0x80, // WS_EX_TOOLWINDOW
            Width = 0,
            Height = 0,
            PositionX = 0,
            PositionY = 0,
        });
        _source.AddHook(WndProc);
        Notify(Native.NIM_ADD, Native.NIF_MESSAGE | Native.NIF_ICON | Native.NIF_TIP, "Codex today");
    }

    public void Sync(bool top, bool auto, PricingChoice pricing)
    {
        _top.IsChecked = top;
        _auto.IsChecked = auto;
        _pAuto.IsChecked = pricing == PricingChoice.Auto;
        _online.IsChecked = pricing == PricingChoice.Online;
        _offline.IsChecked = pricing == PricingChoice.Offline;
    }

    public void SetText(string text)
    {
        if (_disposed) return;
        Notify(Native.NIM_MODIFY, Native.NIF_TIP, text.Length > 63 ? text[..63] : text);
    }

    private void Notify(int message, int flags, string tip)
    {
        var data = new Native.NOTIFYICONDATAW
        {
            cbSize = Marshal.SizeOf<Native.NOTIFYICONDATAW>(),
            hWnd = _source.Handle,
            uID = 1,
            uFlags = flags,
            uCallbackMessage = CallbackMessage,
            hIcon = _hIcon,
            szTip = tip,
            szInfo = "",
            szInfoTitle = "",
        };
        try { Native.Shell_NotifyIconW(message, ref data); }
        catch (Exception) { }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == CallbackMessage && (int)(lParam.ToInt64() & 0xFFFF) == Native.WM_RBUTTONUP)
        {
            ShowMenu();
            handled = true;
        }
        else if ((uint)msg == TaskbarCreated && TaskbarCreated != 0)
        {
            Notify(Native.NIM_ADD, Native.NIF_MESSAGE | Native.NIF_ICON | Native.NIF_TIP, "Codex today");
        }
        return IntPtr.Zero;
    }

    private void ShowMenu()
    {
        if (_disposed || _menu.IsOpen) return;
        // Become the foreground app first (the tray click allows it), so the menu can take keyboard focus when it opens
        // and closes on a click elsewhere.
        Native.SetForegroundWindow(_source.Handle);
        _menu.Placement = PlacementMode.MousePoint;
        _menu.IsOpen = true;
    }

    private static IntPtr CreateIcon()
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(30, 120, 90)), null, new Rect(0, 0, 31, 31), 8, 8);
            var ft = new FormattedText("C", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
                18, Brushes.White, 1.0);
            dc.DrawText(ft, new Point((32 - ft.Width) / 2, (32 - ft.Height) / 2));
        }
        var bmp = new RenderTargetBitmap(32, 32, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(visual);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var ms = new MemoryStream();
        enc.Save(ms);
        var bytes = ms.ToArray();
        return Native.CreateIconFromResourceEx(bytes, (uint)bytes.Length, true, 0x00030000, 32, 32, 0);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _menu.IsOpen = false;
        Notify(Native.NIM_DELETE, 0, "");
        _disposed = true;
        if (_hIcon != IntPtr.Zero) Native.DestroyIcon(_hIcon);
        _source.RemoveHook(WndProc);
        _source.Dispose();
    }
}
