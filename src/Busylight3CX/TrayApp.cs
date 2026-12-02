// Tray-Symbol und globaler Hotkey (DND-Schalter).

using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Busylight3CX;

internal sealed class TrayApp : Form
{
    private const int WmHotkey = 0x0312;
    private const int HotkeyId = 0x4B3C;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint key);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private readonly Daemon _daemon;
    private readonly Config _config;
    private readonly NotifyIcon _icon;
    private bool _hotkeyRegistered;

    public TrayApp(Daemon daemon, Config config)
    {
        _daemon = daemon;
        _config = config;

        ShowInTaskbar = false;
        WindowState = FormWindowState.Minimized;
        Visible = false;
        Text = "Busylight 3CX";

        // Symbol zuerst anlegen, damit der Menücode es schon benutzen kann
        _icon = new NotifyIcon
        {
            Icon = SystemIcons.Information,
            Text = "Busylight 3CX",
            Visible = true,
        };
        _icon.DoubleClick += (_, _) => ShowStatus();

        var menu = new ContextMenuStrip();
        menu.Items.Add("Status anzeigen", null, (_, _) => ShowStatus());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Nicht stören ein/aus", null, (_, _) => _daemon.ToggleDnd());
        menu.Items.Add("Konfiguration öffnen", null, (_, _) => OpenPath(Config.FilePath));
        menu.Items.Add("Protokoll öffnen", null, (_, _) => OpenPath(_config.LogFilePath));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Beenden", null, (_, _) =>
        {
            _daemon.Dispose();
            _icon.Visible = false;
            Application.Exit();
        });

        _icon.ContextMenuStrip = menu;

        _daemon.StatusChanged += name => UpdateTooltip(name);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        (uint modifiers, uint key) = ParseHotkey(_config.Hotkey);
        _hotkeyRegistered = RegisterHotKey(Handle, HotkeyId, modifiers, key);
        UpdateTooltip(_daemon.StateName);
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == WmHotkey && message.WParam.ToInt32() == HotkeyId)
            _daemon.ToggleDnd();
        base.WndProc(ref message);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (_hotkeyRegistered)
            UnregisterHotKey(Handle, HotkeyId);
        _icon.Visible = false;
        base.OnFormClosing(e);
    }

    private void UpdateTooltip(string state)
    {
        string text = $"Busylight 3CX – {state}";
        if (text.Length > 63)
            text = text[..63];
        _icon.Text = text;
    }

    private void ShowStatus()
    {
        string status = _daemon.StatusLine();
        _icon.BalloonTipTitle = "Busylight 3CX";
        _icon.BalloonTipText = status;
        _icon.ShowBalloonTip(5000);
    }

    private static void OpenPath(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch
        {
            // Öffnen ist Komfort
        }
    }

    internal static (uint Modifiers, uint Key) ParseHotkey(string text)
    {
        uint modifiers = 0x4000; // MOD_NOREPEAT
        uint key = 0;
        foreach (string rawPart in text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (rawPart.ToLowerInvariant())
            {
                case "ctrl":
                case "control":
                    modifiers |= 0x0002;
                    break;
                case "alt":
                    modifiers |= 0x0001;
                    break;
                case "shift":
                    modifiers |= 0x0004;
                    break;
                case "win":
                    modifiers |= 0x0008;
                    break;
                default:
                    if (rawPart.Length == 1)
                        key = char.ToUpperInvariant(rawPart[0]);
                    else if (Enum.TryParse(rawPart, true, out Keys parsed))
                        key = (uint)parsed;
                    break;
            }
        }
        return (modifiers, key);
    }
}
