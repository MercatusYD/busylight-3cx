// Tray-Symbol, Menü und globaler Hotkey — ohne WinForms.
//
// Windows braucht für ein Tray-Symbol und für RegisterHotKey ein Fenster, das Meldungen
// entgegennimmt. Ein unsichtbares „Meldungsfenster" genügt dafür; die gesamte
// Oberflächen-Bibliothek (rund 30 MB Laufzeit) ist dafür nicht nötig.

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Busylight3CX;

internal sealed class TrayApp : IDisposable
{
    private const string WindowClass = "Busylight3CX.Meldungsfenster";
    private const int WmApp = 0x8000;
    private const int WmTrayCallback = WmApp + 1;
    private const int WmQuitRequested = WmApp + 2;
    private const int WmInvoke = WmApp + 3;
    private const int WmCommand = 0x0111;
    private const int WmClose = 0x0010;
    private const int WmDestroy = 0x0002;
    private const int WmHotkey = 0x0312;
    private const int WmLeftButtonUp = 0x0202;
    private const int WmRightButtonUp = 0x0205;
    private const int HotkeyId = 0x4B3C;

    private const int NimAdd = 0;
    private const int NimModify = 1;
    private const int NimDelete = 2;
    private const int NifMessage = 0x00000001;
    private const int NifIcon = 0x00000002;
    private const int NifTip = 0x00000004;
    private const int NifInfo = 0x00000010;
    private const int MfString = 0x00000000;
    private const int MfSeparator = 0x00000800;
    private const int TpmRightButton = 0x0002;
    private const int TpmReturnCommand = 0x0100;
    private const int IdiInformation = 32516;
    private static readonly IntPtr HwndMessage = new(-3);

    private const int CmdStatus = 1;
    private const int CmdDnd = 2;
    private const int CmdConfig = 3;
    private const int CmdLog = 4;
    private const int CmdRingtone = 6;
    private const int CmdQuit = 5;

    private readonly Daemon _daemon;
    private readonly Config _config;
    private readonly Action<string> _say;
    private readonly ConcurrentQueue<Action> _pending = new();
    private readonly WindowProcedure _procedure; // muss am Leben bleiben, sonst stürzt Windows ab
    private IntPtr _window;
    private bool _iconAdded;
    private bool _hotkeyRegistered;
    private bool _disposed;

    public TrayApp(Daemon daemon, Config config, Action<string> say)
    {
        _daemon = daemon;
        _config = config;
        _say = say;
        _procedure = WindowProc;
        _daemon.QuitRequested += RequestQuit;
        _daemon.StatusChanged += _ => UpdateTooltip(_daemon.StateName);
    }

    /// <summary>Legt Fenster, Tray-Symbol und Hotkey an und läuft, bis beendet wird.</summary>
    public void Run()
    {
        if (!CreateMessageWindow())
        {
            // Ohne Fenster läuft die Signalisierung weiter, nur ohne Symbol und Hotkey.
            _say("Hinweis: Tray-Symbol nicht verfügbar - die Signalisierung läuft trotzdem.");
            _daemon.WaitForQuit();
            return;
        }

        AddTrayIcon();
        RegisterGlobalHotkey();
        UpdateTooltip(_daemon.StateName);

        while (GetMessage(out Message message, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref message);
            DispatchMessage(ref message);
        }

        Dispose();
    }

    /// <summary>Führt eine Aktion im Oberflächen-Thread aus (z. B. Symboltext ändern).</summary>
    public void Post(Action action)
    {
        _pending.Enqueue(action);
        if (_window != IntPtr.Zero)
            PostMessage(_window, WmInvoke, IntPtr.Zero, IntPtr.Zero);
        else
            action();
    }

    private void RequestQuit()
    {
        if (_window != IntPtr.Zero)
            PostMessage(_window, WmQuitRequested, IntPtr.Zero, IntPtr.Zero);
    }

    private bool CreateMessageWindow()
    {
        IntPtr module = GetModuleHandle(null);
        var windowClass = new WindowClassEx
        {
            Size = Marshal.SizeOf<WindowClassEx>(),
            Procedure = _procedure,
            Instance = module,
            ClassName = WindowClass,
        };
        // 1410 = Klasse ist bereits registriert (passiert beim zweiten Versuch)
        if (RegisterClassEx(ref windowClass) == 0 && Marshal.GetLastWin32Error() != 1410)
            return false;

        _window = CreateWindowEx(0, WindowClass, "Busylight 3CX", 0, 0, 0, 0, 0, HwndMessage, IntPtr.Zero, module,
            IntPtr.Zero);
        return _window != IntPtr.Zero;
    }

    private void AddTrayIcon()
    {
        NotifyIconData data = NewIconData();
        data.Flags = NifMessage | NifIcon | NifTip;
        data.CallbackMessage = WmTrayCallback;
        data.Icon = LoadIcon(IntPtr.Zero, (IntPtr)IdiInformation);
        data.Tip = "Busylight 3CX";
        _iconAdded = ShellNotifyIcon(NimAdd, ref data);
        _say(_iconAdded ? "Tray-Symbol angelegt." : "Tray-Symbol konnte nicht angelegt werden.");
    }

    private void RegisterGlobalHotkey()
    {
        (uint modifiers, uint key) = ParseHotkey(_config.Hotkey);
        if (key == 0)
        {
            _say($"Hotkey '{_config.Hotkey}' nicht verstanden - es gibt keinen Schalter für Nicht stören.");
            return;
        }
        _hotkeyRegistered = RegisterHotKey(_window, HotkeyId, modifiers, key);
        _say(_hotkeyRegistered
            ? $"Hotkey {_config.Hotkey} registriert."
            : $"Hotkey {_config.Hotkey} konnte nicht belegt werden (schon vergeben?).");
    }

    private NotifyIconData NewIconData() => new()
    {
        Size = Marshal.SizeOf<NotifyIconData>(),
        Window = _window,
        Id = 1,
        Tip = string.Empty,
        Info = string.Empty,
        InfoTitle = string.Empty,
    };

    private void UpdateTooltip(string state)
    {
        string text = $"Busylight 3CX – {state}";
        if (text.Length > 63)
            text = text[..63];
        NotifyIconData data = NewIconData();
        data.Flags = NifTip;
        data.Tip = text;
        ShellNotifyIcon(NimModify, ref data);
    }

    private void ShowStatus()
    {
        string status = _daemon.StatusLine();
        NotifyIconData data = NewIconData();
        data.Flags = NifInfo;
        data.InfoTitle = "Busylight 3CX";
        data.Info = status.Length > 255 ? status[..255] : status;
        if (!ShellNotifyIcon(NimModify, ref data))
            _say(status);
    }

    private IntPtr WindowProc(IntPtr window, uint message, IntPtr wParam, IntPtr lParam)
    {
        switch (message)
        {
            case WmTrayCallback:
                int mouse = (int)lParam;
                if (mouse is WmRightButtonUp or WmLeftButtonUp)
                    ShowMenu();
                return IntPtr.Zero;

            case WmCommand:
                RunCommand((int)wParam & 0xFFFF);
                return IntPtr.Zero;

            case WmHotkey:
                if ((int)wParam == HotkeyId)
                    _daemon.ToggleDnd();
                return IntPtr.Zero;

            case WmInvoke:
                while (_pending.TryDequeue(out Action? action))
                    action();
                return IntPtr.Zero;

            case WmQuitRequested:
            case WmClose:
                Quit();
                return IntPtr.Zero;

            case WmDestroy:
                PostQuitMessage(0);
                return IntPtr.Zero;
        }
        return DefWindowProc(window, message, wParam, lParam);
    }

    private void ShowMenu()
    {
        IntPtr menu = CreatePopupMenu();
        if (menu == IntPtr.Zero)
            return;
        try
        {
            AppendMenu(menu, MfString, CmdStatus, "Status anzeigen");
            AppendMenu(menu, MfSeparator, 0, null);
            AppendMenu(menu, MfString, CmdDnd, _daemon.Dnd ? "Nicht stören aus" : "Nicht stören an");
            AppendMenu(menu, MfString, CmdRingtone,
                _daemon.RingtoneOn ? "Klingelton ausschalten" : "Klingelton einschalten");
            AppendMenu(menu, MfString, CmdConfig, "Konfiguration öffnen");
            AppendMenu(menu, MfString, CmdLog, "Protokoll öffnen");
            AppendMenu(menu, MfSeparator, 0, null);
            AppendMenu(menu, MfString, CmdQuit, "Beenden");

            GetCursorPos(out Point cursor);
            // Ohne SetForegroundWindow verschwindet das Menü beim ersten Klick daneben.
            SetForegroundWindow(_window);
            int command = TrackPopupMenu(menu, TpmRightButton | TpmReturnCommand, cursor.X, cursor.Y, 0, _window,
                IntPtr.Zero);
            if (command > 0)
                RunCommand(command);
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    private void RunCommand(int command)
    {
        switch (command)
        {
            case CmdStatus:
                ShowStatus();
                break;
            case CmdDnd:
                _daemon.ToggleDnd();
                break;
            case CmdRingtone:
                _daemon.ToggleRingtone();
                break;
            case CmdConfig:
                OpenPath(Config.FilePath);
                break;
            case CmdLog:
                OpenPath(_config.LogFilePath);
                break;
            case CmdQuit:
                Quit();
                break;
        }
    }

    private void Quit()
    {
        _daemon.Dispose();
        if (_window != IntPtr.Zero)
            DestroyWindow(_window);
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

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        if (_iconAdded)
        {
            NotifyIconData data = NewIconData();
            ShellNotifyIcon(NimDelete, ref data);
            _iconAdded = false;
        }
        if (_hotkeyRegistered)
        {
            UnregisterHotKey(_window, HotkeyId);
            _hotkeyRegistered = false;
        }
        if (_window != IntPtr.Zero)
        {
            DestroyWindow(_window);
            _window = IntPtr.Zero;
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
                    else if (Enum.TryParse(rawPart, true, out ConsoleKey parsed))
                        key = (uint)parsed;
                    break;
            }
        }
        return (modifiers, key);
    }

    // ------------------------------------------------------------------ Windows-Aufrufe

    private delegate IntPtr WindowProcedure(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public IntPtr Window;
        public uint Id;
        public IntPtr WParam;
        public IntPtr LParam;
        public uint Time;
        public Point Position;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClassEx
    {
        public int Size;
        public int Style;
        public WindowProcedure Procedure;
        public int ClassExtra;
        public int WindowExtra;
        public IntPtr Instance;
        public IntPtr Icon;
        public IntPtr Cursor;
        public IntPtr Background;
        public string? MenuName;
        public string? ClassName;
        public IntPtr SmallIcon;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public int Size;
        public IntPtr Window;
        public int Id;
        public int Flags;
        public int CallbackMessage;
        public IntPtr Icon;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Tip;

        public int State;
        public int StateMask;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string Info;

        public int TimeoutOrVersion;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string InfoTitle;

        public int InfoFlags;
        public Guid Item;
        public IntPtr BalloonIcon;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? moduleName);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassEx(ref WindowClassEx windowClass);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowEx(int extendedStyle, string className, string windowName, int style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr window);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProc(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetMessage(out Message message, IntPtr window, uint first, uint last);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref Message message);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DispatchMessage(ref Message message);

    [DllImport("user32.dll")]
    private static extern void PostQuitMessage(int exitCode);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr window, int id);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadIcon(IntPtr instance, IntPtr iconName);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenu(IntPtr menu, int flags, int id, string? text);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr menu);

    [DllImport("user32.dll")]
    private static extern int TrackPopupMenu(IntPtr menu, int flags, int x, int y, int reserved, IntPtr window,
        IntPtr rect);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Point point);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr window);

    // Achtung: Die Funktion heisst Shell_NotifyIconW - der Unterstrich gehoert dazu.
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "Shell_NotifyIconW")]
    private static extern bool ShellNotifyIcon(int message, ref NotifyIconData data);
}
