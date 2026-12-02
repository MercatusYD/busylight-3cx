// Installationsprogramm für die Anrufsignalisierung "Busylight 3CX".
//
// Aufgaben:
//   * laufende Instanzen beenden
//   * alte Kuando-/Plenom-Software entfernen (kuandoHUB, Busylight for 3CX TAPI)
//   * prüfen, ob der 3CX-TAPI-Treiber vorhanden ist
//   * Programmdateien nach "Programme\Busylight3CX" schreiben
//   * Autostart für alle Benutzer einrichten (HKLM\...\Run)
//   * Eintrag in der Softwareliste anlegen (Deinstallation möglich)
//
// Aufruf:  Busylight3CX-Setup.exe            Installation (fragt einmal nach)
//          Busylight3CX-Setup.exe /quiet     ohne Rückfragen
//          Busylight3CX-Setup.exe /uninstall entfernen

using System.Diagnostics;
using System.IO.Compression;
using System.Security.Principal;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Busylight3CX.Setup;

internal static class Program
{
    private const string ProductName = "Busylight 3CX";
    private const string Publisher = "Mercatus Finanz";
    private const string Version = "1.0.0";
    private const string RunValueName = "Busylight3CX";
    private const string RunKeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string UninstallKeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Busylight3CX";
    private const string ProcessName = "Busylight3CX";
    private const string PipeName = "busylight3cx.control";

    /// <summary>Namensbestandteile der abzulösenden Fremdsoftware.</summary>
    private static readonly string[] VendorPatterns = ["kuando", "busylight", "plenom"];

    private static bool _quiet;
    private static List<string> _report = [];

    private static int Main(string[] args)
    {
        _quiet = args.Any(a => a.Equals("/quiet", StringComparison.OrdinalIgnoreCase) ||
                              a.Equals("/q", StringComparison.OrdinalIgnoreCase));
        bool uninstall = args.Any(a => a.Equals("/uninstall", StringComparison.OrdinalIgnoreCase));

        Console.OutputEncoding = System.Text.Encoding.UTF8;
        Console.WriteLine($"{ProductName} {Version} — {(uninstall ? "Deinstallation" : "Installation")}");
        Console.WriteLine();

        if (!IsElevated())
        {
            Console.WriteLine("Dieses Programm braucht erweiterte Rechte. Bitte mit „Als Administrator ausführen“ starten.");
            return 1;
        }

        try
        {
            return uninstall ? Uninstall() : Install();
        }
        catch (Exception exc)
        {
            Console.WriteLine();
            Console.WriteLine("FEHLER: " + exc.Message);
            return 1;
        }
        finally
        {
            WriteLog();
        }
    }

    // ------------------------------------------------------------------ Installation

    private static int Install()
    {
        string installDir = InstallDirectory();
        Console.WriteLine($"Zielordner: {installDir}");
        Console.WriteLine();
        Console.WriteLine("Geplant:");
        Console.WriteLine("  1. laufende Signalisierung beenden");
        Console.WriteLine("  2. alte Kuando-/Plenom-Software entfernen");
        Console.WriteLine("  3. prüfen, ob der 3CX-TAPI-Treiber vorhanden ist");
        Console.WriteLine("  4. Programmdateien schreiben und Autostart einrichten");
        Console.WriteLine();

        if (!_quiet && !Confirm("Jetzt installieren?"))
            return 3;

        Step("Laufende Signalisierung beenden", StopRunning);
        Step("Alte Kuando-/Plenom-Software entfernen", RemoveVendorSoftware);
        Step("3CX-TAPI-Treiber prüfen", VerifyTapiDriver);
        Step("Programmdateien schreiben", () => ExtractPayload(installDir));
        // Reste einer früheren Benutzerinstallation räumt die Anwendung selbst weg: Dieses
        // Programm läuft erhöht und damit unter Umständen im Profil eines anderen Kontos.
        Step("Autostart für alle Benutzer einrichten", SetAutostart);
        Step("Eintrag in der Softwareliste anlegen", RegisterUninstallEntry);

        Console.WriteLine();
        Console.WriteLine("Fertig. Die Signalisierung wird für den angemeldeten Benutzer gestartet.");
        Console.WriteLine($"Status jederzeit abfragbar mit:  \"{Path.Combine(installDir, ProcessName + ".exe")}\" --status");
        StartForCurrentUser(Path.Combine(installDir, ProcessName + ".exe"));
        return 0;
    }

    private static int Uninstall()
    {
        if (!_quiet && !Confirm("Signalisierung entfernen?"))
            return 3;

        Step("Laufende Signalisierung beenden", StopRunning);
        Step("Autostart entfernen", () =>
        {
            using RegistryKey? run = Registry.LocalMachine.OpenSubKey(RunKeyPath, writable: true);
            if (run?.GetValue(RunValueName) is not null)
            {
                run.DeleteValue(RunValueName);
                Console.WriteLine("    Autostart-Eintrag entfernt.");
            }
            using RegistryKey? runUser = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (runUser?.GetValue(RunValueName) is not null)
                runUser.DeleteValue(RunValueName);
        });
        Step("Programmdateien entfernen", () =>
        {
            string dir = InstallDirectory();
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
                Console.WriteLine("    " + dir + " gelöscht.");
            }
        });
        Step("Eintrag aus der Softwareliste entfernen", () =>
        {
            Registry.LocalMachine.DeleteSubKeyTree(UninstallKeyPath, throwOnMissingSubKey: false);
        });

        Console.WriteLine();
        Console.WriteLine("Entfernt. Einstellungen und Protokoll bleiben unter %APPDATA%\\Busylight3CX erhalten.");
        return 0;
    }

    // ------------------------------------------------------------------ Einzelschritte

    private static void StopRunning()
    {
        // Zuerst höflich fragen (der Dienst räumt dann selbst auf), dann hart beenden.
        try
        {
            using var client = new System.IO.Pipes.NamedPipeClientStream(".", PipeName,
                System.IO.Pipes.PipeDirection.InOut);
            client.Connect(2000);
            using var writer = new StreamWriter(client, new System.Text.UTF8Encoding(false), 1024, leaveOpen: true)
            {
                AutoFlush = true,
            };
            writer.WriteLine("quit");
            Thread.Sleep(500);
        }
        catch
        {
            // Läuft nicht oder antwortet nicht — dann eben hart.
        }

        int stopped = 0;
        for (int round = 1; round <= 10; round++)
        {
            Process[] running = Process.GetProcessesByName(ProcessName);
            if (running.Length == 0)
                break;
            foreach (Process process in running)
            {
                try
                {
                    process.Kill();
                    process.WaitForExit(5000);
                    stopped++;
                }
                catch (Exception exc)
                {
                    Console.WriteLine($"    Konnte Prozess {process.Id} nicht beenden: {exc.Message}");
                }
            }
            Thread.Sleep(1000);
        }
        Console.WriteLine(stopped == 0 ? "    Es lief keine Instanz." : $"    {stopped} Instanz(en) beendet.");
    }

    /// <summary>Sucht installierte Kuando-/Plenom-Pakete und entfernt sie still.</summary>
    private static void RemoveVendorSoftware()
    {
        List<(string Name, string UninstallString)> found = FindVendorProducts();
        if (found.Count == 0)
        {
            Console.WriteLine("    Nichts gefunden — die alte Software ist schon weg.");
            return;
        }

        foreach ((string name, string uninstallString) in found)
        {
            Console.WriteLine($"    gefunden: {name}");
            Match guid = Regex.Match(uninstallString, @"\{[0-9A-Fa-f\-]{36}\}");
            if (!guid.Success)
            {
                Console.WriteLine("      Kein MSI-Paket — bitte von Hand entfernen.");
                continue;
            }

            var info = new ProcessStartInfo("msiexec.exe", $"/X{guid.Value} /qn /norestart")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using Process process = Process.Start(info)!;
            process.WaitForExit(600_000);
            Console.WriteLine(process.ExitCode == 0
                ? "      entfernt."
                : $"      msiexec meldete Code {process.ExitCode} — bitte prüfen.");
        }
    }

    private static List<(string, string)> FindVendorProducts()
    {
        List<(string, string)> result = [];
        RegistryView[] views = [RegistryView.Registry64, RegistryView.Registry32];
        foreach (RegistryView view in views)
        {
            foreach (bool machine in (bool[])[true, false])
            {
                RegistryHive hive = machine ? RegistryHive.LocalMachine : RegistryHive.CurrentUser;
                using RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, view);
                using RegistryKey? uninstall = baseKey.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
                if (uninstall is null)
                    continue;
                foreach (string sub in uninstall.GetSubKeyNames())
                {
                    using RegistryKey? entry = uninstall.OpenSubKey(sub);
                    string? display = entry?.GetValue("DisplayName") as string;
                    string? command = (entry?.GetValue("UninstallString") ?? entry?.GetValue("QuietUninstallString")) as string;
                    if (display is null || command is null)
                        continue;
                    if (display.Contains(ProductName, StringComparison.OrdinalIgnoreCase))
                        continue; // unser eigener Eintrag
                    if (VendorPatterns.Any(pattern => display.Contains(pattern, StringComparison.OrdinalIgnoreCase)))
                        result.Add((display, command));
                }
            }
        }
        return result;
    }

    private static void VerifyTapiDriver()
    {
        string ini = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "3CXMultiLineTapi", "3CXTAPI.ini");
        if (File.Exists(ini))
        {
            Console.WriteLine("    Der 3CX-TAPI-Treiber ist eingerichtet.");
            return;
        }

        Console.WriteLine("    HINWEIS: Der 3CX-TAPI-Treiber wurde nicht gefunden.");
        Console.WriteLine("    Ohne ihn leuchtet nichts. Bitte im 3CX-Programm unter Einstellungen →");
        Console.WriteLine("    Integration den TAPI-Treiber installieren und die Nebenstelle hinterlegen.");
    }

    private static void ExtractPayload(string installDir)
    {
        Directory.CreateDirectory(installDir);
        string target = Path.Combine(installDir, ProcessName + ".exe");

        System.Reflection.Assembly assembly = System.Reflection.Assembly.GetExecutingAssembly();
        string? resource = assembly.GetManifestResourceNames()
            .FirstOrDefault(name => name.EndsWith(".gz", StringComparison.OrdinalIgnoreCase));
        if (resource is null)
            throw new InvalidOperationException("Die Programmmdatei fehlt in diesem Installationsprogramm.");

        // Erst entpacken, dann ersetzen: So bleibt bei einem Abbruch die alte Fassung heil.
        string temporary = target + ".neu";
        using (Stream packed = assembly.GetManifestResourceStream(resource)!)
        using (var gunzip = new GZipStream(packed, CompressionMode.Decompress))
        using (FileStream file = File.Create(temporary))
        {
            gunzip.CopyTo(file);
        }

        WaitUntilReplaceable(target);
        File.Move(temporary, target, overwrite: true);
        Console.WriteLine($"    {target} ({new FileInfo(target).Length / 1024 / 1024} MB)");
    }

    /// <summary>
    /// Wartet, bis eine eben beendete Instanz ihre Programmdatei freigegeben hat. Direkt nach
    /// dem Beenden ist sie unter Windows noch kurz gesperrt (das Programm wird noch entladen,
    /// Virenschutz liest mit) - ohne Warten bricht die Installation ab.
    /// </summary>
    private static void WaitUntilReplaceable(string path)
    {
        for (int attempt = 1; attempt <= 60; attempt++)
        {
            try
            {
                if (File.Exists(path))
                {
                    using FileStream probe = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                }
                return;
            }
            catch (IOException)
            {
                if (attempt == 1)
                    Console.WriteLine("    Die vorige Fassung wird noch freigegeben, einen Moment ...");
                Thread.Sleep(1000);
            }
        }
        throw new IOException(
            "Die Programmdatei ist weiterhin gesperrt. Bitte den Rechner neu starten und die Installation wiederholen.");
    }

    private static void SetAutostart()
    {
        string exe = Path.Combine(InstallDirectory(), ProcessName + ".exe");
        using RegistryKey run = Registry.LocalMachine.CreateSubKey(RunKeyPath, writable: true);
        run.SetValue(RunValueName, $"\"{exe}\"");
        Console.WriteLine("    Autostart für alle Benutzer gesetzt.");
    }

    private static void RegisterUninstallEntry()
    {
        string exe = Path.Combine(InstallDirectory(), ProcessName + ".exe");
        string setup = Environment.ProcessPath ?? "";
        using RegistryKey key = Registry.LocalMachine.CreateSubKey(UninstallKeyPath, writable: true);
        key.SetValue("DisplayName", ProductName);
        key.SetValue("DisplayVersion", Version);
        key.SetValue("Publisher", Publisher);
        key.SetValue("InstallLocation", InstallDirectory());
        key.SetValue("DisplayIcon", exe);
        key.SetValue("UninstallString", $"\"{setup}\" /uninstall");
        key.SetValue("QuietUninstallString", $"\"{setup}\" /uninstall /quiet");
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        key.SetValue("EstimatedSize", new FileInfo(exe).Length / 1024, RegistryValueKind.DWord);
        Console.WriteLine("    In der Softwareliste eintragen.");
    }

    /// <summary>
    /// Startet die Signalisierung als angemeldeter Benutzer. Wichtig: nicht aus diesem
    /// erhöhten Prozess heraus, sonst liefe der Dienst mit Administratorrechten und
    /// schriebe Einstellungen ins falsche Profil — deshalb über den Explorer.
    /// </summary>
    private static void StartForCurrentUser(string exe)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{exe}\"") { UseShellExecute = false });
            Thread.Sleep(1500);
            Console.WriteLine(Process.GetProcessesByName(ProcessName).Length > 0
                ? "    Läuft."
                : "    Startet spätestens bei der nächsten Anmeldung.");
        }
        catch (Exception exc)
        {
            Console.WriteLine("    Start nicht möglich: " + exc.Message);
        }
    }

    // ------------------------------------------------------------------ Hilfsmittel

    private static void Step(string title, Action action)
    {
        Console.WriteLine("→ " + title);
        try
        {
            action();
            _report.Add("OK   " + title);
        }
        catch (Exception exc)
        {
            Console.WriteLine("    FEHLER: " + exc.Message);
            _report.Add("FEHL " + title + ": " + exc.Message);
            throw;
        }
    }

    private static bool Confirm(string question)
    {
        Console.Write(question + " [J/n] ");
        string? answer = Console.ReadLine();
        return answer is null || answer.Length == 0 || answer.StartsWith('j') || answer.StartsWith('J') ||
               answer.StartsWith('y') || answer.StartsWith('Y');
    }

    private static bool IsElevated()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static string InstallDirectory() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), ProcessName);

    /// <summary>Protokoll nach ProgramData — dort ist es unabhängig vom Konto auffindbar.</summary>
    private static void WriteLog()
    {
        try
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), ProductName);
            Directory.CreateDirectory(dir);
            File.AppendAllLines(Path.Combine(dir, "setup.log"),
                [$"--- {DateTime.Now:yyyy-MM-dd HH:mm:ss} ---", .. _report, ""]);
        }
        catch
        {
            // Das Protokoll ist Beiwerk.
        }
    }
}
