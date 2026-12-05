using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using static GameTtsOverlay.App.UiLocalizationHelper;
using Forms = System.Windows.Forms;
using WpfApp = System.Windows.Application;

namespace GameTtsOverlay.App;

/// <summary>
/// Manages the Windows system tray icon and localized context menu.
/// </summary>
public sealed class TrayIconManager : IDisposable
{
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(nint hIcon);

    private readonly Forms.NotifyIcon _notifyIcon;
    private readonly Icon _icon;
    private readonly Forms.ToolStripMenuItem _statusItem;
    private readonly Forms.ToolStripMenuItem _openOverlayItem;
    private readonly Forms.ToolStripMenuItem _stopSpeechItem;
    private readonly Forms.ToolStripMenuItem _passthroughItem;
    private readonly Forms.ToolStripMenuItem _pttItem;
    private readonly Forms.ToolStripMenuItem _settingsItem;
    private readonly Forms.ToolStripMenuItem _exitItem;
    private bool _disposed;

    public TrayIconManager(
        Action onOpenOverlay,
        Action onStopSpeech,
        Action<bool> onTogglePassthrough,
        Action<bool> onTogglePtt,
        Action onOpenSettings,
        Action onExit)
    {
        _icon = CreateTrayIcon();

        _statusItem = new Forms.ToolStripMenuItem(L("Tray.StatusStarting")) { Enabled = false };
        _openOverlayItem = new Forms.ToolStripMenuItem(L("Tray.OpenOverlay"), null, (_, _) => onOpenOverlay());
        _stopSpeechItem = new Forms.ToolStripMenuItem(L("Tray.StopSpeech"), null, (_, _) => onStopSpeech());

        _passthroughItem = new Forms.ToolStripMenuItem(L("Tray.Passthrough")) { CheckOnClick = true };
        _passthroughItem.Click += (_, _) => onTogglePassthrough(_passthroughItem.Checked);

        _pttItem = new Forms.ToolStripMenuItem(L("Tray.Ptt")) { CheckOnClick = true };
        _pttItem.Click += (_, _) => onTogglePtt(_pttItem.Checked);

        _settingsItem = new Forms.ToolStripMenuItem(L("Tray.Settings"), null, (_, _) => onOpenSettings());
        _exitItem = new Forms.ToolStripMenuItem(L("Tray.Exit"), null, (_, _) => onExit());

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add(_statusItem);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(_openOverlayItem);
        menu.Items.Add(_stopSpeechItem);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(_passthroughItem);
        menu.Items.Add(_pttItem);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(_settingsItem);
        menu.Items.Add(_exitItem);

        _notifyIcon = new Forms.NotifyIcon
        {
            Icon = _icon,
            Text = "Anti-Silence — Gaming TTS Overlay",
            ContextMenuStrip = menu,
            Visible = true
        };

        _notifyIcon.DoubleClick += (_, _) => onOpenOverlay();
    }

    public void RefreshLocalization()
    {
        if (_disposed) return;
        _openOverlayItem.Text = L("Tray.OpenOverlay");
        _stopSpeechItem.Text = L("Tray.StopSpeech");
        _passthroughItem.Text = L("Tray.Passthrough");
        _pttItem.Text = L("Tray.Ptt");
        _settingsItem.Text = L("Tray.Settings");
        _exitItem.Text = L("Tray.Exit");
    }

    public void UpdateState(string statusText, bool passthroughEnabled, bool pttEnabled)
    {
        if (_disposed) return;

        _statusItem.Text = statusText;
        _passthroughItem.Checked = passthroughEnabled;
        _pttItem.Checked = pttEnabled;

        var tooltip = $"Anti-Silence — {statusText}";
        _notifyIcon.Text = tooltip.Length <= 63 ? tooltip : tooltip[..63];
    }

    public void ShowBalloon(string title, string message, Forms.ToolTipIcon icon = Forms.ToolTipIcon.Info)
    {
        if (_disposed) return;
        _notifyIcon.ShowBalloonTip(3000, title, message, icon);
    }

    private static Icon CreateTrayIcon()
    {
        try
        {
            var res = WpfApp.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"));
            if (res?.Stream is not null)
            {
                using (res.Stream)
                {
                    return new Icon(res.Stream, new Size(32, 32));
                }
            }
        }
        catch
        {
        }

        using var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        using var bgBrush = new SolidBrush(Color.FromArgb(24, 28, 38));
        using var borderPen = new Pen(Color.FromArgb(86, 182, 245), 2f);
        g.FillEllipse(bgBrush, 2, 2, 28, 28);
        g.DrawEllipse(borderPen, 2, 2, 28, 28);

        using var wavePen = new Pen(Color.FromArgb(120, 220, 255), 2.4f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round
        };
        g.DrawLine(wavePen, 10, 12, 10, 20);
        g.DrawLine(wavePen, 16, 8, 16, 24);
        g.DrawLine(wavePen, 22, 12, 22, 20);

        var hIcon = bmp.GetHicon();
        try
        {
            return (Icon)Icon.FromHandle(hIcon).Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _icon.Dispose();
    }
}
