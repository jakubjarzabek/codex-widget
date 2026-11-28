using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace CodexWidget;

/// <summary>Tray icon with the same menu as the card's context menu.</summary>
public sealed class TrayIcon : IDisposable
{
    private readonly NotifyIcon _icon;
    private readonly ToolStripMenuItem _top, _auto, _online, _offline;

    public TrayIcon(Action refresh, Action<bool> setTop, Action<bool> setAuto, Action<bool> setOnline, Action exit)
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("Refresh now", null, (_, _) => refresh());
        _top = new ToolStripMenuItem("Always on top");
        _top.Click += (_, _) => setTop(!_top.Checked);
        _auto = new ToolStripMenuItem("Start with Windows");
        _auto.Click += (_, _) => setAuto(!_auto.Checked);
        menu.Items.Add(_top);
        menu.Items.Add(_auto);
        _online = new ToolStripMenuItem("Pricing: Online");
        _online.Click += (_, _) => setOnline(true);
        _offline = new ToolStripMenuItem("Pricing: Offline");
        _offline.Click += (_, _) => setOnline(false);
        menu.Items.Add(_online);
        menu.Items.Add(_offline);
        menu.Items.Add("Exit", null, (_, _) => exit());

        _icon = new NotifyIcon { Icon = CreateIcon(), ContextMenuStrip = menu, Text = "Codex today", Visible = true };
    }

    public void Sync(bool top, bool auto, bool online)
    {
        _top.Checked = top;
        _auto.Checked = auto;
        _online.Checked = online;
        _offline.Checked = !online;
    }

    public void SetText(string text) => _icon.Text = text.Length > 63 ? text[..63] : text;

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr handle);

    private static Icon CreateIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using var path = new GraphicsPath();
            const int r = 8, s = 31;
            path.AddArc(0, 0, r * 2, r * 2, 180, 90);
            path.AddArc(s - r * 2, 0, r * 2, r * 2, 270, 90);
            path.AddArc(s - r * 2, s - r * 2, r * 2, r * 2, 0, 90);
            path.AddArc(0, s - r * 2, r * 2, r * 2, 90, 90);
            path.CloseFigure();
            using var fill = new SolidBrush(Color.FromArgb(255, 30, 120, 90));
            g.FillPath(fill, path);
            using var font = new Font("Segoe UI", 18, FontStyle.Bold, GraphicsUnit.Pixel);
            using var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString("C", font, Brushes.White, new RectangleF(0, 0, 32, 32), fmt);
        }
        var h = bmp.GetHicon();
        try { return (Icon)Icon.FromHandle(h).Clone(); }
        finally { DestroyIcon(h); }
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}
