using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using HardwareMonitor.Core;
using Microsoft.Win32;

namespace HardwareMonitor.App;

/// <summary>The icon with its menu and the notifications. Everything here runs on the window thread.</summary>
sealed partial class TrayIcon : IDisposable
{
    readonly NotifyIcon _icon;
    readonly Icon _appIcon;
    readonly Preferences _preferences;
    readonly ToolStripMenuItem _temperatureItem, _notificationsItem, _autostartItem, _logItem;
    nint _drawn;
    (string? Text, bool Alert, bool LightTaskbar) _shown;

    public TrayIcon(Preferences preferences, LogSwitch log, TrayPanel panel, Action openDashboard, Action exit)
    {
        _preferences = preferences;
        using (Stream stream = System.Windows.Application.GetResourceStream(new Uri("/HardwareMonitor;component/App.ico", UriKind.Relative)).Stream)
            _appIcon = new Icon(stream, SystemInformation.SmallIconSize);

        _temperatureItem = new ToolStripMenuItem("Show the temperature in the icon", null, (_, _) => preferences.Change(s => s with { TemperatureInTray = !s.TemperatureInTray }));
        _notificationsItem = new ToolStripMenuItem("Notify me when a part is too hot", null, (_, _) => preferences.Change(s => s with { Notifications = !s.Notifications }));
        _autostartItem = new ToolStripMenuItem("Start with Windows", null, (_, _) => SwitchAutostart());
        _logItem = new ToolStripMenuItem("Record a log", null, (_, _) => log.Toggle());
        var open = new ToolStripMenuItem("Open dashboard", null, (_, _) => openDashboard());
        open.Font = new Font("Segoe UI", 10, FontStyle.Bold); // Windows marks the double-click action this way.
        var menu = new ContextMenuStrip { Renderer = new MenuRenderer(), Font = new Font("Segoe UI", 10) };
        menu.Items.AddRange([open, _logItem, new ToolStripSeparator(), _temperatureItem, _notificationsItem, _autostartItem, new ToolStripSeparator(),
            new ToolStripMenuItem("Exit", null, (_, _) => exit())]);
        menu.Opening += (_, _) =>
        {
            _temperatureItem.Checked = preferences.Current.TemperatureInTray;
            _notificationsItem.Checked = preferences.Current.Notifications;
            _autostartItem.Checked = Autostart.IsOn;
            _logItem.Checked = log.IsOn;
            menu.BackColor = MenuRenderer.Colour("Surface");
            menu.ForeColor = MenuRenderer.Colour("Ink");
        };

        // Windows does not let Explorer tell an app with admin rights that the taskbar was rebuilt, unless the app asks for it.
        ChangeWindowMessageFilter(RegisterWindowMessage("TaskbarCreated"), 1);
        _icon = new NotifyIcon { Icon = _appIcon, Text = "Hardware monitor", ContextMenuStrip = menu, Visible = true };

        // Pressing the button already takes the focus from an open panel and so hides it. The click must not open it again.
        bool closing = false;
        _icon.MouseDown += (_, _) => closing = panel.IsVisible || Environment.TickCount64 - panel.HiddenAt < 250;
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            if (closing) panel.Dismiss();
            else panel.Open();
        };
        _icon.MouseDoubleClick += (_, e) => { if (e.Button == MouseButtons.Left) openDashboard(); };
        _icon.BalloonTipClicked += (_, _) => openDashboard();
    }

    public void Notify(string title, string text, bool warning = true) => _icon.ShowBalloonTip(10_000, title, text, warning ? ToolTipIcon.Warning : ToolTipIcon.Info);

    async void SwitchAutostart()
    {
        if (!Autostart.IsOn && !Autostart.CanTurnOn)
        {
            Notify("Install the app first", "Starting with Windows uses admin rights, which is only safe from the Program Files folder. Run install.ps1 to put the app there.");
            return;
        }
        bool on = !Autostart.IsOn;
        switch (await Autostart.Switch(on))
        {
            case true when on: Notify("Starts with Windows", "From the next login on, Hardware monitor waits in the tray.", warning: false); break;
            case false: Notify("Nothing was changed", $"Starting with Windows could not be turned {(on ? "on" : "off")}."); break;
        }
    }

    public void Update(TrayView view)
    {
        string tooltip = view.Tooltip.Length <= 127 ? view.Tooltip : view.Tooltip[..127]; // The longest that Windows takes.
        if (_icon.Text != tooltip) _icon.Text = tooltip;

        string? text = view.Alert ? view.Temperature ?? "!" : _preferences.Current.TemperatureInTray ? view.Temperature : null;
        bool lightTaskbar = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 1) is not 0;
        if (_shown == (text, view.Alert, lightTaskbar)) return;
        _shown = (text, view.Alert, lightTaskbar);

        nint old = _drawn;
        _drawn = 0;
        if (text is null) _icon.Icon = _appIcon;
        else
        {
            using Bitmap picture = Draw(text, view.Alert, lightTaskbar, SystemInformation.SmallIconSize.Width);
            _drawn = picture.GetHicon();
            _icon.Icon = Icon.FromHandle(_drawn);
        }
        if (old != 0) DestroyIcon(old);
    }

    /// <summary>Digits as large as the icon allows: in the taskbar's text colour, or white on red during an alert.</summary>
    internal static Bitmap Draw(string text, bool alert, bool lightTaskbar, int size)
    {
        var picture = new Bitmap(size, size);
        using Graphics g = Graphics.FromImage(picture);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        if (alert)
        {
            using var red = new SolidBrush(Color.FromArgb(0xC9, 0x2A, 0x2B));
            using var back = new GraphicsPath();
            back.AddRoundedRectangle(new RectangleF(0, 0, size, size), new SizeF(size / 3f, size / 3f));
            g.FillPath(red, back);
        }
        using var digits = new GraphicsPath(FillMode.Winding); // The strokes of this font overlap, which would otherwise leave holes.
        using var font = new FontFamily("Bahnschrift");
        digits.AddString(text, font, (int)FontStyle.Bold, 100, PointF.Empty, StringFormat.GenericTypographic);
        RectangleF bounds = digits.GetBounds();
        float margin = alert ? size * 0.12f : 0, room = size - 2 * margin;
        float scale = Math.Min(room / bounds.Width, room * 0.85f / bounds.Height);
        using var fit = new Matrix();
        fit.Translate(size / 2f, size / 2f);
        fit.Scale(scale, scale);
        fit.Translate(-bounds.X - bounds.Width / 2, -bounds.Y - bounds.Height / 2);
        digits.Transform(fit);
        g.FillPath(alert || !lightTaskbar ? Brushes.White : Brushes.Black, digits);
        return picture;
    }

    public void Dispose()
    {
        _icon.Visible = false; // Otherwise it stays until the pointer moves over it.
        _icon.ContextMenuStrip?.Dispose();
        _icon.Dispose();
        _appIcon.Dispose();
        if (_drawn != 0) DestroyIcon(_drawn);
    }

    /// <summary>Gives the menu the colours of the window.</summary>
    sealed class MenuRenderer : ToolStripProfessionalRenderer
    {
        public static Color Colour(string brush)
        {
            var c = ((System.Windows.Media.SolidColorBrush)System.Windows.Application.Current.FindResource(brush)).Color;
            return Color.FromArgb(c.A, c.R, c.G, c.B);
        }

        static void Fill(ToolStripItemRenderEventArgs e, Rectangle area, string brush)
        {
            using var fill = new SolidBrush(Colour(brush));
            e.Graphics.FillRectangle(fill, area);
        }

        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            using var line = new Pen(Colour("Line"));
            e.Graphics.DrawRectangle(line, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (e.Item.Selected) Fill(e, new Rectangle(2, 0, e.Item.Width - 3, e.Item.Height), "Selected");
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e) => Fill(e, new Rectangle(1, e.Item.Height / 2, e.Item.Width - 1, 1), "Line");

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var pen = new Pen(Colour("Trace"), Math.Max(2, e.ImageRectangle.Width / 8f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            RectangleF r = e.ImageRectangle;
            e.Graphics.DrawLines(pen, [new PointF(r.X + r.Width * 0.2f, r.Y + r.Height * 0.55f), new PointF(r.X + r.Width * 0.42f, r.Y + r.Height * 0.75f), new PointF(r.X + r.Width * 0.82f, r.Y + r.Height * 0.28f)]);
        }
    }

    [DllImport("user32.dll")]
    static extern bool DestroyIcon(nint icon);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll")]
    static extern bool ChangeWindowMessageFilter(uint message, uint action);
}
