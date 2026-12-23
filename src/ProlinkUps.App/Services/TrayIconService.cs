using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using ProlinkUps.Core.Models;

namespace ProlinkUps.App.Services;

/// <summary>
/// Manages the Windows system tray icon (dynamically rendered status badge), live telemetry
/// context menu (including Input/Output V & W), and balloon fallback notifications.
/// All WinForms/GDI+ types are isolated to this class.
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _contextMenu;
    private readonly Font _statusFont;
    private readonly ToolStripMenuItem _statusItem;
    private readonly ToolStripMenuItem _inputItem;
    private readonly ToolStripMenuItem _outputItem;
    private readonly ToolStripMenuItem _batteryItem;
    private Icon? _currentIcon;
    private bool _disposed;

    public event Action? OpenRequested;
    public event Action? BatteryTestRequested;
    public event Action? ExitRequested;

    public TrayIconService()
    {
        _contextMenu = new ContextMenuStrip();
        _statusFont = new Font(_contextMenu.Font, FontStyle.Bold);

        _statusItem = new ToolStripMenuItem("Status: Connecting...")
        {
            Enabled = false,
            Font = _statusFont
        };
        _inputItem = new ToolStripMenuItem("Input:  -- V  |  -- W") { Enabled = false };
        _outputItem = new ToolStripMenuItem("Output: -- V  |  -- W") { Enabled = false };
        _batteryItem = new ToolStripMenuItem("Battery: -- V  |  --%") { Enabled = false };

        _contextMenu.Items.Add(_statusItem);
        _contextMenu.Items.Add(_inputItem);
        _contextMenu.Items.Add(_outputItem);
        _contextMenu.Items.Add(_batteryItem);
        _contextMenu.Items.Add(new ToolStripSeparator());
        _contextMenu.Items.Add("Open Dashboard", null, (_, _) => OpenRequested?.Invoke());
        _contextMenu.Items.Add("Run 10s Battery Test", null, (_, _) => BatteryTestRequested?.Invoke());
        _contextMenu.Items.Add(new ToolStripSeparator());
        _contextMenu.Items.Add("Exit", null, (_, _) => ExitRequested?.Invoke());

        _currentIcon = RenderStatusIcon(UpsPowerMode.Disconnected, 0);
        _notifyIcon = new NotifyIcon
        {
            Icon = _currentIcon,
            Text = "Prolink UPS Monitor — Connecting...",
            ContextMenuStrip = _contextMenu,
            Visible = true
        };
        _notifyIcon.MouseClick += (_, args) =>
        {
            if (args.Button == MouseButtons.Left)
                OpenRequested?.Invoke();
        };
    }

    public void UpdateTelemetry(UpsTelemetry? telemetry, bool isConnected)
    {
        if (_disposed) return;

        var mode = isConnected && telemetry != null ? telemetry.PowerMode : UpsPowerMode.Disconnected;
        var battPct = telemetry?.BatteryPercent ?? 0;

        var newIcon = RenderStatusIcon(mode, battPct);
        var oldIcon = _currentIcon;
        _currentIcon = newIcon;
        _notifyIcon.Icon = newIcon;
        oldIcon?.Dispose();

        string tip;
        if (!isConnected || telemetry == null)
        {
            _statusItem.Text = "Status: Disconnected";
            _inputItem.Text = "Input:  -- V  |  -- W";
            _outputItem.Text = "Output: -- V  |  -- W";
            _batteryItem.Text = "Battery: -- V  |  --%";
            tip = "Prolink UPS Monitor — Disconnected";
        }
        else
        {
            var modeText = mode switch
            {
                UpsPowerMode.Online => "Online (AC Mains)",
                UpsPowerMode.AvrBoostBuck => "AVR Active",
                UpsPowerMode.OnBattery => "ON BATTERY",
                UpsPowerMode.Testing => "Self-Test Active",
                UpsPowerMode.Fault => "UPS FAULT",
                _ => "Disconnected"
            };

            _statusItem.Text = $"Status: {modeText}";
            _inputItem.Text = telemetry.IsUtilityFail
                ? $"Input:  {telemetry.InputVoltage:F1} V  |  0 W (AC Lost)"
                : $"Input:  {telemetry.InputVoltage:F1} V  |  ~{telemetry.EstimatedInputWatts:F0} W  ({telemetry.InputFrequency:F1} Hz)";
            _outputItem.Text = $"Output: {telemetry.OutputVoltage:F1} V  |  ~{telemetry.EstimatedWatts:F0} W  ({telemetry.LoadPercent}% load)";
            _batteryItem.Text = $"Battery: {telemetry.BatteryVoltage:F1} V  |  {telemetry.BatteryPercent:F0}%  (~{telemetry.EstimatedRuntimeMinutes:F0} min)";

            tip = $"{modeText} | In ~{telemetry.EstimatedInputWatts:F0}W | Out ~{telemetry.EstimatedWatts:F0}W ({telemetry.LoadPercent}%) | Batt {telemetry.BatteryPercent:F0}% (~{telemetry.EstimatedRuntimeMinutes:F0}m)";
        }

        // NotifyIcon.Text has a hard 127-char limit on Windows
        _notifyIcon.Text = tip.Length > 127 ? tip[..127] : tip;
    }

    public void ShowBalloon(string title, string message, bool isError = false)
    {
        if (_disposed) return;
        var icon = isError ? ToolTipIcon.Warning : ToolTipIcon.Info;
        _notifyIcon.ShowBalloonTip(5000, title, message, icon);
    }

    private static Icon RenderStatusIcon(UpsPowerMode mode, double batteryPercent)
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            var accent = mode switch
            {
                UpsPowerMode.Online => Color.FromArgb(16, 185, 129),       // Emerald
                UpsPowerMode.AvrBoostBuck => Color.FromArgb(245, 158, 11), // Amber
                UpsPowerMode.OnBattery => Color.FromArgb(239, 68, 68),     // Red
                UpsPowerMode.Testing => Color.FromArgb(56, 189, 248),      // Sky
                UpsPowerMode.Fault => Color.FromArgb(220, 38, 38),         // Crimson
                _ => Color.FromArgb(100, 116, 139)                         // Slate
            };

            using (var bgBrush = new SolidBrush(Color.FromArgb(24, 24, 27)))
                g.FillEllipse(bgBrush, 1, 1, 30, 30);

            using (var ringPen = new Pen(accent, 2.5f))
                g.DrawEllipse(ringPen, 2.5f, 2.5f, 27, 27);

            using (var capBrush = new SolidBrush(Color.FromArgb(220, 220, 230)))
                g.FillRectangle(capBrush, 13, 7, 6, 2);

            using (var outlinePen = new Pen(Color.FromArgb(220, 220, 230), 1.5f))
                g.DrawRectangle(outlinePen, 10, 9, 12, 16);

            var fillRatio = mode == UpsPowerMode.Disconnected ? 0.0 : Math.Clamp(batteryPercent / 100.0, 0.1, 1.0);
            var fillHeight = (int)Math.Round(12 * fillRatio);
            if (fillHeight > 0)
            {
                using var fillBrush = new SolidBrush(accent);
                g.FillRectangle(fillBrush, 12, 11 + (12 - fillHeight), 8, fillHeight);
            }
        }

        var hIcon = bmp.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(hIcon);
            return (Icon)temp.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _contextMenu.Dispose();
        _statusFont.Dispose();
        _currentIcon?.Dispose();
    }
}
