// Einstiegspunkt: Dienst starten oder per Kommandozeile mit dem laufenden Dienst sprechen.

using System.Diagnostics;
using Microsoft.Win32;

namespace Busylight3CX;

internal static class Program
{
    private const string AutostartTaskName = "Busylight3CX";
    private const string AutostartKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length > 0)
        {
            try
            {
                Console.OutputEncoding = System.Text.Encoding.UTF8;
            }
            catch
            {
                // Konsole kann die Kodierung nicht immer setzen
            }
        }

        if (args.Length > 0)
        {
            string command = args[0].ToLowerInvariant();
            switch (command)
            {
                case "--help":
                case "-h":
                case "/?":
                    PrintHelp();
                    return 0;
                case "--status":
                    return Forward("status");
                case "--dnd":
                    return Forward(args.Length > 1 ? $"dnd {args[1]}" : "dnd toggle");
                case "--quit":
                    return Forward("quit");
                case "--install-autostart":
                    return InstallAutostart();
                case "--uninstall-autostart":
                    return UninstallAutostart();
                case "--light":
                    return LightTest(args);
            }
        }

        // Nur ein Dienst gleichzeitig - sonst schreiben zwei Programme aufs Licht
        using var single = new Mutex(true, "Local\\Busylight3CX.daemon", out bool isFirst);
        if (!isFirst)
        {
            Console.WriteLine("Der Dienst läuft bereits. Status mit --status.");
            return 1;
        }

        Config config = Config.Load();
        Log log = new(config.LogFilePath);
        RemoveLegacyUserInstall(log);
        log.Write($"--- Start (Version {typeof(Program).Assembly.GetName().Version}) ---");

        using var daemon = new Daemon(config, log);
        using var tray = new TrayApp(daemon, config);
        daemon.AttachUi(action =>
        {
            if (tray.IsHandleCreated)
                tray.BeginInvoke(action);
            else
                action();
        });
        daemon.Start();

        Application.Run(tray);
        return 0;
    }

    /// <summary>
    /// Entfernt Reste einer früheren Benutzerinstallation (Autostart-Eintrag im Benutzerzweig
    /// und der frühere Ordner unter %LOCALAPPDATA%\Programs). Das muss im Benutzerkontext
    /// geschehen: Ein erhöhtes Installationsprogramm läuft unter Umständen im Profil eines
    /// anderen Kontos und träfe den falschen Zweig.
    /// </summary>
    private static void RemoveLegacyUserInstall(Log log)
    {
        string current = Environment.ProcessPath ?? string.Empty;
        try
        {
            using RegistryKey? run = Registry.CurrentUser.OpenSubKey(AutostartKey, writable: true);
            if (run?.GetValue(AutostartTaskName) is string value &&
                !value.Trim('"').Equals(current, StringComparison.OrdinalIgnoreCase))
            {
                run.DeleteValue(AutostartTaskName);
                log.Write($"Alter Autostart-Eintrag (Benutzer) entfernt: {value}");
            }
        }
        catch (Exception exc)
        {
            log.Write("Alter Autostart-Eintrag konnte nicht entfernt werden: " + exc.Message);
        }

        string legacy = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs", AutostartTaskName);
        if (!Directory.Exists(legacy))
            return;
        if (Path.GetDirectoryName(current)?.Equals(legacy, StringComparison.OrdinalIgnoreCase) == true)
            return; // wir laufen selbst von dort

        for (int attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                Directory.Delete(legacy, recursive: true);
                log.Write("Frühere Programmdateien entfernt: " + legacy);
                return;
            }
            catch (Exception exc)
            {
                if (attempt == 3)
                    log.Write($"Frühere Programmdateien ({legacy}) bitte von Hand löschen: {exc.Message}");
                else
                    Thread.Sleep(1500); // das alte Programm beendet sich gerade noch
            }
        }
    }

    private static int Forward(string command)
    {
        string? response = ControlPipe.Send(command);
        if (response is null)
        {
            Console.WriteLine("Der Dienst läuft nicht (keine Antwort).");
            return 1;
        }
        Console.WriteLine(response);
        return 0;
    }

    private static int LightTest(string[] args)
    {
        Config config = Config.Load();
        if (args.Length < 2)
        {
            Console.WriteLine("Aufruf: Busylight3CX --light R,G,B [Sekunden] [blink:anMs,ausMs | pulse:periodenMs]");
            return 1;
        }
        string[] parts = args[1].Split(',');
        if (parts.Length != 3 || !int.TryParse(parts[0], out int r) || !int.TryParse(parts[1], out int g) ||
            !int.TryParse(parts[2], out int b))
        {
            Console.WriteLine("Farbwerte als R,G,B (0-255) angeben, z.B. 255,0,0");
            return 1;
        }
        int seconds = args.Length > 2 && int.TryParse(args[2], out int parsed) ? parsed : 5;
        (int On, int Off) blink = (0, 0);
        int pulse = 0;
        if (args.Length > 3)
        {
            string effect = args[3];
            if (effect.StartsWith("pulse:", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(effect[6..], out int pulseMs))
                pulse = pulseMs;
            else
            {
                string[] blinkParts = effect.Replace("blink:", "", StringComparison.OrdinalIgnoreCase).Split(',');
                if (blinkParts.Length == 2 && int.TryParse(blinkParts[0], out int blinkOn) &&
                    int.TryParse(blinkParts[1], out int blinkOff))
                    blink = (blinkOn, blinkOff);
            }
        }

        var light = new LightController(config, Console.WriteLine);
        if (!light.EnsureOpen())
        {
            Console.WriteLine("Licht nicht gefunden.");
            return 1;
        }

        Console.WriteLine(pulse > 0
            ? $"Farbe rgb({r},{g},{b}) fadet alle {pulse}ms sanft auf und ab, {seconds}s ..."
            : blink.On > 0
                ? $"Farbe rgb({r},{g},{b}) blinkt {blink.On}ms an / {blink.Off}ms aus, {seconds}s ..."
                : $"Farbe rgb({r},{g},{b}) gesetzt, halte {seconds}s ...");
        DateTime start = DateTime.UtcNow;
        DateTime end = start.AddSeconds(seconds);
        bool? lit = null;
        (int R, int G, int B)? lastFade = null;
        while (DateTime.UtcNow < end)
        {
            if (pulse > 0)
            {
                double phase = (DateTime.UtcNow - start).TotalMilliseconds % pulse / pulse;
                double level = phase < 0.5 ? phase * 2 : (1 - phase) * 2;
                (int R, int G, int B) faded = ((int)Math.Round(r * level), (int)Math.Round(g * level),
                    (int)Math.Round(b * level));
                if (lastFade != faded)
                {
                    light.Apply(faded, force: true);
                    Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] rgb({faded.R},{faded.G},{faded.B})");
                    lastFade = faded;
                }
                Thread.Sleep(60);
            }
            else
            {
                bool now = true;
                if (blink.On > 0)
                {
                    int phase = (int)((DateTime.UtcNow - start).TotalMilliseconds % (blink.On + blink.Off));
                    now = phase < blink.On;
                }
                if (lit is null || now != lit)
                {
                    light.Apply(now ? (r, g, b) : (0, 0, 0), force: true);
                    Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] {(now ? "an " : "aus")}");
                    lit = now;
                }
                Thread.Sleep(50);
            }
            light.KeepAliveIfDue();
        }
        light.Apply((0, 0, 0), force: true);
        Console.WriteLine("Licht aus.");
        return 0;
    }

    /// <summary>Autostart über den Benutzer-Zweig der Registry - dafür sind keine Adminrechte nötig.</summary>
    private static int InstallAutostart()
    {
        string exe = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName ?? "";
        if (exe.Length == 0)
        {
            Console.WriteLine("Programmpfad nicht ermittelbar.");
            return 1;
        }
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(AutostartKey, writable: true)
                            ?? Registry.CurrentUser.CreateSubKey(AutostartKey);
            key!.SetValue(AutostartTaskName, $"\"{exe}\"", RegistryValueKind.String);
            Console.WriteLine($"Autostart eingerichtet (Anmeldung): {exe}");
            return 0;
        }
        catch (Exception exc)
        {
            Console.WriteLine("Autostart konnte nicht eingerichtet werden: " + exc.Message);
            return 1;
        }
    }

    private static int UninstallAutostart()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(AutostartKey, writable: true);
            if (key?.GetValue(AutostartTaskName) is null)
            {
                Console.WriteLine("Kein Autostart-Eintrag vorhanden.");
                return 0;
            }
            key.DeleteValue(AutostartTaskName);
            Console.WriteLine("Autostart entfernt.");
            return 0;
        }
        catch (Exception exc)
        {
            Console.WriteLine("Autostart konnte nicht entfernt werden: " + exc.Message);
            return 1;
        }
    }

    private static void PrintHelp()
    {
        Console.WriteLine("""
            Busylight 3CX – Anrufsignalisierung über die 3CX-TAPI-Leitung

            Ohne Argumente       Dienst starten (Tray-Symbol, DND-Hotkey)
            --status             aktuellen Zustand abfragen
            --dnd on|off|toggle  Nicht-stören schalten
            --quit               Dienst beenden
            --light R,G,B [Sek]  Licht direkt testen (ohne Telefonie)
            --install-autostart  Autostart beim Anmelden einrichten
            --uninstall-autostart
            """);
    }
}
