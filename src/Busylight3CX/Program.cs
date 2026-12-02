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
                case "--ringtone":
                    return Forward(args.Length > 1 ? $"ringtone {args[1]}" : "ringtone toggle");
                case "--install-autostart":
                    return InstallAutostart();
                case "--uninstall-autostart":
                    return UninstallAutostart();
                case "--light":
                    return LightTest(args);
                case "--ring":
                    return RingTest(args, single: true);
                case "--ring-test":
                    return RingTest(args, single: false);
                case "--ring-alle":
                    return RingSequence(args);
                case "--ring-reihe":
                    return RingRange(args);
                case "--melodie":
                    return MelodyTest(args);
                case "--reset":
                    return ResetDevice();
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
        using var tray = new TrayApp(daemon, config, message =>
        {
            log.Write(message);
            Console.WriteLine(message);
        });
        daemon.AttachUi(tray.Post);
        daemon.Start();

        tray.Run();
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

    /// <summary>Setzt das Gerät zurück (beendet z. B. einen laufenden Klingelton).</summary>
    private static int ResetDevice()
    {
        var light = new LightController(Config.Load(), Console.WriteLine);
        if (!light.EnsureOpen())
        {
            Console.WriteLine("Licht nicht gefunden.");
            return 1;
        }
        for (int i = 0; i < 3; i++)
        {
            light.ApplyRaw(KuandoFrames.Reset());
            Thread.Sleep(300);
        }
        light.ApplyRaw(KuandoFrames.Jump(0, 0, 0));
        Console.WriteLine("Gerät zurückgesetzt, Licht aus.");
        return 0;
    }

    /// <summary>Hörtest für den eingebauten Lautsprecher des Kuando-Lichts.</summary>
    private static int RingTest(string[] args, bool single)
    {
        Config config = Config.Load();
        var light = new LightController(config, Console.WriteLine);
        if (!light.EnsureOpen())
        {
            Console.WriteLine("Licht nicht gefunden.");
            return 1;
        }

        // Eine Reihe von Möglichkeiten durchspielen: Herstellerwerte (17-27) und kleine Indizes (0-8).
        List<(string Name, int Tone)> tests = single
            ? [(args.Length > 1 ? args[1] : "TelephoneOriginal", ParseTone(args.Length > 1 ? args[1] : "23"))]
            : [
                ("Index 17 (Zaehlung ueber Herstellerwert/8)", 17),
                ("Index 23 (TelephoneOriginal)", 23),
                ("Index 27 (Buzz)", 27),
                ("Index 3 (kleine Zaehlung)", 3),
                ("Index 8", 8),
            ];
        int volume = args.Length > 2 && int.TryParse(args[2], out int v) ? Math.Clamp(v, 0, 7) : 1;
        // Der Ton darf ausklingen (Plenom-Toene sind mehrere Sekunden lang), aber nie
        // länger als 15 Sekunden laufen.
        int seconds = args.Length > 3 && int.TryParse(args[3], out int s) ? Math.Clamp(s, 1, 15) : 1;
        // Höchstens 5 Auslösungen - danach ist garantiert Schluss.
        int repeats = args.Length > 4 && int.TryParse(args[4], out int r) ? Math.Clamp(r, 1, 5) : 1;
        // Ein-Zeit in Zehntelsekunden (0 = wie bisher, laesst die Melodie nicht durchlaufen)
        int onTime = args.Length > 5 && int.TryParse(args[5], out int ot) ? Math.Clamp(ot, 0, 255) : 0;

        foreach ((string name, int tone) in tests)
        {
            Console.WriteLine($"-- {name}: Klingelton {tone}, Lautstaerke {volume}, {seconds}s, {repeats}x, Ein-Zeit {onTime}");
            light.Apply((0, 0, 0), force: true);
            // Bewusst begrenzt: wenige Auslösungen mit sofortigem Stumm danach. Ein mehrfach
            // ausgelöster Ton klingt länger/melodischer, darf aber nie zum Dauerlauf werden.
            for (int round = 0; round < repeats; round++)
            {
                light.ApplyRaw(KuandoFrames.JumpWithTone(0, 0, 0, tone, volume, onTime: (byte)onTime));
                Thread.Sleep(seconds * 1000);
                StopTone(light);
                Thread.Sleep(700);
            }
            Thread.Sleep(1200);
        }
        Console.WriteLine("Ende der Tonprobe. Bitte sagen, bei welchem Eintrag es geklungen hat.");
        return 0;
    }

    /// <summary>
    /// Spielt alle Klingeltöne der Reihe nach, jeden genau EINMAL, mit Pause dazwischen.
    /// Gedacht zum leisen Durchhören am Arbeitsplatz (Standard: Lautstärke 1).
    /// </summary>
    private static int RingSequence(string[] args)
    {
        var light = new LightController(Config.Load(), Console.WriteLine);
        if (!light.EnsureOpen())
        {
            Console.WriteLine("Licht nicht gefunden.");
            return 1;
        }

        (string Name, int Tone)[] tones =
        [
            ("OpenOffice", 17),
            ("Quiet", 18),
            ("Funky", 19),
            ("Fairy Tale", 20),
            ("Kuando Train", 21),
            ("Telephone Nordic", 22),
            ("Telephone Original", 23),
            ("Telephone Pick Me Up", 24),
            ("Buzz", 27),
        ];
        int volume = args.Length > 1 && int.TryParse(args[1], out int v) ? Math.Clamp(v, 0, 7) : 1;
        int seconds = args.Length > 2 && int.TryParse(args[2], out int s) ? Math.Clamp(s, 1, 3) : 1;
        int pause = args.Length > 3 && int.TryParse(args[3], out int p) ? Math.Clamp(p, 1, 10) : 3;

        Console.WriteLine($"{tones.Length} Klingeltoene, Lautstaerke {volume}, je {seconds}s, {pause}s Pause.");
        light.Apply((0, 0, 0), force: true);
        int number = 0;
        foreach ((string name, int tone) in tones)
        {
            number++;
            Console.WriteLine($"[{number}] {name}  (Tonwert {tone})");
            light.ApplyRaw(KuandoFrames.JumpWithTone(0, 0, 0, tone, volume));
            Thread.Sleep(seconds * 1000);
            StopTone(light);
            Thread.Sleep(pause * 1000);
        }
        Console.WriteLine("Alle durch. Bitte die Nummern nennen, die zu hoeren waren.");
        return 0;
    }

    /// <summary>Spielt eine Tonfolge vor (mehrere Töne hintereinander, wie früher beim Klingeln).</summary>
    private static int MelodyTest(string[] args)
    {
        var light = new LightController(Config.Load(), Console.WriteLine);
        if (!light.EnsureOpen())
        {
            Console.WriteLine("Licht nicht gefunden.");
            return 1;
        }

        int volume = args.Length > 1 && int.TryParse(args[1], out int v) ? Math.Clamp(v, 0, 7) : 2;
        int[] tones = args.Length > 2
            ? args[2].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(part => int.TryParse(part, out int t) ? Math.Clamp(t, 0, 31) : 0).ToArray()
            : [22, 23, 24, 27];
        int seconds = args.Length > 3 && int.TryParse(args[3], out int s) ? Math.Clamp(s, 1, 15) : 6;

        Console.WriteLine($"Melodie aus {tones.Length} Toenen ({string.Join(", ", tones)}), Lautstaerke {volume}, max {seconds}s");
        light.Apply((0, 0, 0), force: true);
        light.ApplyRaw(KuandoFrames.Melody(tones, volume));
        Thread.Sleep(seconds * 1000);
        StopTone(light);
        Console.WriteLine("Ende der Melodie.");
        return 0;
    }

    /// <summary>Fährt einen Wertebereich durch (z. B. 0-15), um den richtigen Aufruf zu finden.</summary>
    private static int RingRange(string[] args)
    {
        if (args.Length < 3 || !int.TryParse(args[1], out int from) || !int.TryParse(args[2], out int to))
        {
            Console.WriteLine("Aufruf: Busylight3CX --ring-reihe VON BIS [Lautstaerke 0-7] [Sekunden 1-3] [Pause 1-10]");
            return 1;
        }
        from = Math.Clamp(from, 0, 31);
        to = Math.Clamp(to, from, 31);
        int volume = args.Length > 3 && int.TryParse(args[3], out int v) ? Math.Clamp(v, 0, 7) : 1;
        int seconds = args.Length > 4 && int.TryParse(args[4], out int s) ? Math.Clamp(s, 1, 3) : 1;
        int pause = args.Length > 5 && int.TryParse(args[5], out int q) ? Math.Clamp(q, 1, 10) : 3;

        var light = new LightController(Config.Load(), Console.WriteLine);
        if (!light.EnsureOpen())
        {
            Console.WriteLine("Licht nicht gefunden.");
            return 1;
        }

        Console.WriteLine($"Werte {from}-{to}, Lautstaerke {volume}, je {seconds}s, {pause}s Pause.");
        light.Apply((0, 0, 0), force: true);
        for (int tone = from; tone <= to; tone++)
        {
            Console.WriteLine($"[{tone}]");
            light.ApplyRaw(KuandoFrames.JumpWithTone(0, 0, 0, tone, volume));
            Thread.Sleep(seconds * 1000);
            StopTone(light);
            Thread.Sleep(pause * 1000);
        }
        Console.WriteLine("Reihe durch.");
        return 0;
    }

    /// <summary>Schaltet einen laufenden Ton sicher stumm: Ton aus, Farbe aus, Lebenszeichen.</summary>
    private static void StopTone(LightController light)
    {
        light.ApplyRaw(KuandoFrames.JumpWithTone(0, 0, 0, 0, 0));
        light.ApplyRaw(KuandoFrames.Jump(0, 0, 0));
        Thread.Sleep(150);
        light.ApplyRaw(KuandoFrames.KeepAlive(15));
    }

    private static int ParseTone(string value) => value.ToLowerInvariant() switch
    {
        "openoffice" => 17,
        "quiet" => 18,
        "funky" => 19,
        "fairytale" => 20,
        "kuandotrain" => 21,
        "telephonenordic" => 22,
        "telephoneoriginal" => 23,
        "telephonepickmeup" => 24,
        "buzz" => 27,
        _ => int.TryParse(value, out int index) ? index : 23,
    };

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
            --dnd on|off|toggle  Nicht-stoeren schalten
            --ringtone on|off|toggle
                                 Klingelton schalten
            --quit               Dienst beenden
            --light R,G,B [Sek]  Licht direkt testen (ohne Telefonie)
            --ring TON [Stufe] [Sek] [Anzahl] [Ein-Zeit]
                                 Klingelton probehören, z. B. --ring kuandotrain 1 8 1 100
            --ring-alle [Stufe]  alle neun Toene der Reihe nach
            --reset              Geraet zuruecksetzen (beendet einen laufenden Ton)
            --install-autostart  Autostart beim Anmelden einrichten
            --uninstall-autostart
            """);
    }
}
