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
    private const string Version = "1.1.1";
    private const string RunValueName = "Busylight3CX";
    private const string RunKeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string UninstallKeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Busylight3CX";
    private const string ProcessName = "Busylight3CX";
    private const string PipeName = "busylight3cx.control";

    /// <summary>Namensbestandteile der abzulösenden Fremdsoftware.</summary>
    private static readonly string[] VendorPatterns = ["kuando", "busylight", "plenom"];

    /// <summary>Prozessnamen der alten Software - laufende Programme blockieren jede Entfernung.</summary>
    private static readonly string[] VendorProcessNames =
    [
        "Busylight_3CX_TAPI", "kuandoHUB", "kuandoHUB_x64", "BusyLight4OfficeIM", "BusyLight4OfficeIMExe",
        "BusylightTrayIcon", "KuandoBox", "PlenomBusylight",
    ];

    /// <summary>Ordner, die die alte Software hinterlässt (unter Programme, ProgramData und im Profil).</summary>
    private static readonly string[] VendorFolderNames =
    [
        "Busylight for 3CX TAPI", "kuandoHUB", "Kuando Busylight", "Busylight UC", "Busylight4Office",
        "Plenom", "Plenom Busylight",
    ];

    private static readonly RegistryView[] Views = [RegistryView.Registry64, RegistryView.Registry32];

    /// <summary>Hinweise, die im Protokoll als WARN erscheinen (kein Abbruch der Installation).</summary>
    private static readonly List<string> _warnings = [];

    private static bool _quiet;

    private static int Main(string[] args)
    {
        _quiet = args.Any(a => a.Equals("/quiet", StringComparison.OrdinalIgnoreCase) ||
                              a.Equals("/q", StringComparison.OrdinalIgnoreCase));
        bool uninstall = args.Any(a => a.Equals("/uninstall", StringComparison.OrdinalIgnoreCase));
        bool check = args.Any(a => a.Equals("/pruefen", StringComparison.OrdinalIgnoreCase) ||
                                   a.Equals("/check", StringComparison.OrdinalIgnoreCase));

        int result = 1;
        try
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            string vorhaben = check ? "Prüflauf" : uninstall ? "Deinstallation" : "Installation";
            Console.WriteLine($"{ProductName} {Version} — {vorhaben}");
            Console.WriteLine();

            // Sofort ins Protokoll schreiben und jeden Schritt einzeln nachtragen: Bricht das
            // Programm mittendrin ab, sieht man im Protokoll wenigstens, wie weit es kam.
            LogLine($"--- {DateTime.Now:yyyy-MM-dd HH:mm:ss} --- {Version} {vorhaben}");
            AppDomain.CurrentDomain.UnhandledException += (_, ereignis) =>
                LogLine("ABSTURZ: " + (ereignis.ExceptionObject as Exception)?.ToString());

            if (!IsElevated())
            {
                Console.WriteLine("Dieses Programm braucht erweiterte Rechte. Bitte mit „Als Administrator ausführen“ starten.");
                LogLine("FEHL Keine erweiterten Rechte.");
                return 1;
            }

            result = check ? CheckOnly() : uninstall ? Uninstall() : Install();
            return result;
        }
        catch (Exception exc)
        {
            Console.WriteLine();
            Console.WriteLine("FEHLER: " + exc.Message);
            LogLine("ABBRUCH: " + exc);
            return 1;
        }
        finally
        {
            LogLine("=== Ende (" + result + ") ===");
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

    /// <summary>Liste der Windows-Zweige, in denen Software stehen kann: alle Benutzer,
    /// das angemeldete Konto und jedes geladene Benutzerprofil.</summary>
    private static IEnumerable<(RegistryHive Hive, string Prefix, string Label)> RegistryBranches()
    {
        yield return (RegistryHive.LocalMachine, "", "für alle Benutzer");
        yield return (RegistryHive.CurrentUser, "", "angemeldetes Konto");
        string[] sids;
        try
        {
            sids = Registry.Users.GetSubKeyNames();
        }
        catch
        {
            sids = [];
        }
        foreach (string sid in sids)
        {
            if (!sid.StartsWith("S-1-5-21", StringComparison.Ordinal))
                continue; // nur echte Benutzerkonten
            yield return (RegistryHive.Users, sid + @"\", "anderes Benutzerkonto");
        }
    }

    private static RegistryKey? OpenUninstall(RegistryHive hive, RegistryView view, string prefix)
    {
        try
        {
            return RegistryKey.OpenBaseKey(hive, view)
                .OpenSubKey(prefix + @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Entfernt die alte Kuando-/Plenom-Software gründlich. Wichtig: Das Programm läuft erhöht
    /// und damit womöglich unter einem anderen Konto als dem, das die alte Software installiert
    /// hat - deshalb werden ALLE geladenen Benutzerzweige durchsucht und am Ende wird
    /// nachgeprüft. Erst wenn danach nichts mehr da ist, gilt der Schritt als erledigt.
    /// </summary>
    private static void RemoveVendorSoftware()
    {
        StopVendorProcesses();
        int removed = RemoveVendorMsiPackages();
        RemoveVendorAutostart();
        RemoveVendorServices();
        RemoveVendorServiceProviders();
        int rests = RemoveVendorFolders();

        List<string> remaining = FindVendorProducts();
        Console.WriteLine($"    Ergebnis: {removed} Paket(e) entfernt, {rests} Ordnerrest(e) beseitigt.");
        if (remaining.Count > 0)
        {
            foreach (string name in remaining)
                Console.WriteLine("    ACHTUNG, noch vorhanden: " + name);
            Warn($"{remaining.Count} alte(s) Paket(e) blieben übrig: {string.Join(", ", remaining)}");
        }
    }

    /// <summary>Beendet laufende Programme der alten Software - sie blockieren jede Entfernung.</summary>
    private static void StopVendorProcesses()
    {
        int stopped = 0;
        foreach (string name in VendorProcessNames)
        {
            foreach (Process process in Process.GetProcessesByName(name))
            {
                try
                {
                    process.Kill();
                    process.WaitForExit(5000);
                    stopped++;
                }
                catch
                {
                    // Läuft unter einem anderen Konto oder ist schon weg - nicht schlimm.
                }
            }
        }
        if (stopped > 0)
            Console.WriteLine($"    {stopped} laufende(s) Programm(e) der Altsoftware beendet.");
    }

    /// <summary>Entfernt die MSI-Pakete der Altsoftware. Liefert die Anzahl der bestätigten Entfernungen.</summary>
    private static int RemoveVendorMsiPackages()
    {
        int removed = 0;
        HashSet<string> gesehen = new(StringComparer.OrdinalIgnoreCase);
        foreach ((RegistryHive hive, string prefix, string label) in RegistryBranches())
        {
            foreach (RegistryView view in Views)
            {
                using RegistryKey? uninstall = OpenUninstall(hive, view, prefix);
                if (uninstall is null)
                    continue;
                foreach (string sub in uninstall.GetSubKeyNames())
                {
                    using RegistryKey? entry = uninstall.OpenSubKey(sub);
                    string? display = entry?.GetValue("DisplayName") as string;
                    string? command = (entry?.GetValue("UninstallString") ??
                                       entry?.GetValue("QuietUninstallString")) as string;
                    if (display is null || command is null)
                        continue;
                    if (display.Contains(ProductName, StringComparison.OrdinalIgnoreCase))
                        continue; // unser eigener Eintrag
                    if (!VendorPatterns.Any(pattern => display.Contains(pattern, StringComparison.OrdinalIgnoreCase)))
                        continue;
                    // Derselbe Eintrag erscheint in der 64- und der 32-Bit-Ansicht - nur einmal behandeln.
                    if (!gesehen.Add(sub + "|" + display))
                        continue;

                    Console.WriteLine($"    gefunden: {display} ({label})");
                    // Der Unterschlüssel ist bei MSI-Paketen die Produktkennung - auch dann,
                    // wenn im UninstallString keine geschweifte Kennung steht.
                    Match guid = Regex.Match(command, @"{[0-9A-Fa-f\-]{36}}");
                    string? code = sub.StartsWith("{", StringComparison.Ordinal) && sub.EndsWith("}", StringComparison.Ordinal)
                        ? sub
                        : guid.Success ? guid.Value : null;
                    if (code is null)
                    {
                        Console.WriteLine("      Kein MSI-Paket — bitte von Hand entfernen.");
                        Warn($"{display} ist kein MSI-Paket und muss von Hand entfernt werden.");
                        continue;
                    }

                    (bool ok, string note) = UninstallMsi(code);
                    Console.WriteLine("      " + note);
                    if (ok)
                        removed++;
                    else
                        Warn($"{display}: {note}");
                }
            }
        }
        return removed;
    }

    /// <summary>Führt die MSI-Deinstallation aus und prüft die Rückmeldung (zweiter Versuch inklusive).</summary>
    private static (bool Ok, string Note) UninstallMsi(string productCode)
    {
        for (int attempt = 1; attempt <= 2; attempt++)
        {
            try
            {
                var info = new ProcessStartInfo("msiexec.exe", $"/X{productCode} /qn /norestart")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                using Process process = Process.Start(info)!;
                if (!process.WaitForExit(600_000))
                {
                    process.Kill();
                    return (false, "msiexec antwortet nicht — bitte von Hand entfernen.");
                }
                int code = process.ExitCode;
                // 3010 = entfernt, Neustart empfohlen; 1605/1614 = war nicht (mehr) installiert
                if (code is 0 or 3010)
                    return (true, "entfernt.");
                if (code is 1605 or 1614)
                    return (true, "war bereits entfernt.");
                if (attempt == 1)
                {
                    Console.WriteLine($"      msiexec-Code {code}, zweiter Versuch ...");
                    Thread.Sleep(3000);
                    continue;
                }
                return (false, $"msiexec-Code {code} — bitte von Hand entfernen.");
            }
            catch (Exception exc)
            {
                return (false, "msiexec nicht ausführbar: " + exc.Message);
            }
        }
        return (false, "nicht entfernt.");
    }

    /// <summary>Entfernt Autostart-Einträge der Altsoftware in allen Zweigen.</summary>
    private static void RemoveVendorAutostart()
    {
        int removed = 0;
        foreach ((RegistryHive hive, string prefix, string label) in RegistryBranches())
        {
            foreach (RegistryView view in Views)
            {
                try
                {
                    using RegistryKey? run = RegistryKey.OpenBaseKey(hive, view)
                        .OpenSubKey(prefix + RunKeyPath, writable: true);
                    if (run is null)
                        continue;
                    foreach (string name in run.GetValueNames())
                    {
                        if (name.Equals(RunValueName, StringComparison.OrdinalIgnoreCase))
                            continue; // unser eigener Eintrag
                        string? value = run.GetValue(name) as string;
                        if (value is null)
                            continue;
                        if (!VendorPatterns.Any(pattern =>
                                name.Contains(pattern, StringComparison.OrdinalIgnoreCase) ||
                                value.Contains(pattern, StringComparison.OrdinalIgnoreCase)))
                            continue;
                        run.DeleteValue(name);
                        removed++;
                        Console.WriteLine($"      Autostart entfernt ({label}): {name}");
                    }
                }
                catch
                {
                    // Zweig nicht lesbar - egal
                }
            }
        }
        if (removed > 0)
            Console.WriteLine($"    {removed} Autostart-Eintrag/Einträge der Altsoftware entfernt.");
    }

    /// <summary>Sucht Dienste der Altsoftware in der Diensteliste und löscht sie.</summary>
    private static void RemoveVendorServices()
    {
        foreach (RegistryView view in Views)
        {
            RegistryKey? services = null;
            try
            {
                services = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view)
                    .OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
            }
            catch
            {
                // nicht lesbar
            }
            if (services is null)
                continue;
            using (services)
            {
                foreach (string name in services.GetSubKeyNames())
                {
                    if (name.Equals(ProcessName, StringComparison.OrdinalIgnoreCase))
                        continue;
                    string imagePath = "";
                    try
                    {
                        using RegistryKey? service = services.OpenSubKey(name);
                        imagePath = service?.GetValue("ImagePath") as string ?? "";
                    }
                    catch
                    {
                        continue;
                    }
                    if (!VendorPatterns.Any(pattern =>
                            name.Contains(pattern, StringComparison.OrdinalIgnoreCase) ||
                            imagePath.Contains(pattern, StringComparison.OrdinalIgnoreCase)))
                        continue;
                    Console.WriteLine($"    Dienst der Altsoftware gefunden: {name}");
                    try
                    {
                        using Process sc = Process.Start(new ProcessStartInfo("sc.exe", $"stop \"{name}\"" )
                        {
                            UseShellExecute = false,
                            CreateNoWindow = true,
                        })!;
                        sc.WaitForExit(30_000);
                        using Process del = Process.Start(new ProcessStartInfo("sc.exe", $"delete \"{name}\"")
                        {
                            UseShellExecute = false,
                            CreateNoWindow = true,
                        })!;
                        del.WaitForExit(30_000);
                        Console.WriteLine("      Dienst entfernt.");
                    }
                    catch (Exception exc)
                    {
                        Console.WriteLine("      Dienst konnte nicht entfernt werden: " + exc.Message);
                        Warn($"Dienst {name} blieb bestehen.");
                    }
                }
            }
        }
    }

    /// <summary>Entfernt TAPI-Treiber-Einträge der Altsoftware (z. B. Atapi.dll).</summary>
    private static void RemoveVendorServiceProviders()
    {
        const string keyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Telephony\Service Providers";
        string[] own = ["plenom", "kuando", "atapi"];
        foreach (RegistryView view in Views)
        {
            try
            {
                using RegistryKey? providers = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view)
                    .OpenSubKey(keyPath, writable: true);
                if (providers is null)
                    continue;
                foreach (string name in providers.GetSubKeyNames().ToArray())
                {
                    using RegistryKey? provider = providers.OpenSubKey(name);
                    if (provider is null)
                        continue;
                    string content = string.Join(" ",
                        provider.GetValueNames().Select(v => provider.GetValue(v) as string ?? ""));
                    if (!own.Any(pattern => name.Contains(pattern, StringComparison.OrdinalIgnoreCase) ||
                                            content.Contains(pattern, StringComparison.OrdinalIgnoreCase)))
                        continue;
                    Console.WriteLine($"    Alte TAPI-Anmeldung gefunden: {name}");
                    providers.DeleteSubKeyTree(name, throwOnMissingSubKey: false);
                    Console.WriteLine("      entfernt.");
                }
            }
            catch (Exception exc)
            {
                Warn("Alte TAPI-Anmeldung nicht prüfbar: " + exc.Message);
            }
        }
    }

    /// <summary>Räumt liegen gebliebene Programmordner der Altsoftware weg.</summary>
    private static int RemoveVendorFolders()
    {
        int removed = 0;
        foreach (string dir in VendorFolderPaths())
        {
            if (!Directory.Exists(dir))
                continue;
            try
            {
                Directory.Delete(dir, recursive: true);
                removed++;
                Console.WriteLine($"    Ordnerrest entfernt: {dir}");
            }
            catch (Exception exc)
            {
                Console.WriteLine($"    Ordnerrest blieb liegen: {dir} ({exc.Message})");
                Warn($"Ordner {dir} blieb liegen.");
            }
        }
        return removed;
    }

    /// <summary>
    /// Alle Orte, an denen die Altsoftware Ordner hinterlässt. Wichtig: Das Setup läuft erhöht
    /// womöglich unter einem anderen Konto - deshalb werden die Profilordner ALLER Benutzer
    /// durchsucht, nicht nur der eigene.
    /// </summary>
    private static IEnumerable<string> VendorFolderPaths()
    {
        List<string> roots =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        ];

        foreach (string profile in UserProfiles())
        {
            roots.Add(Path.Combine(profile, "AppData", "Roaming"));
            roots.Add(Path.Combine(profile, "AppData", "Local", "Programs"));
        }

        foreach (string root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
            foreach (string name in VendorFolderNames)
                yield return Path.Combine(root, name);
    }

    /// <summary>Alle Benutzerprofilordner (C:\Users\...).</summary>
    private static IEnumerable<string> UserProfiles()
    {
        string users = Path.Combine(Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles))!, "Users");
        string[] found;
        try
        {
            found = Directory.GetDirectories(users);
        }
        catch
        {
            found = [];
        }
        foreach (string dir in found)
        {
            string name = Path.GetFileName(dir);
            if (name.Equals("Public", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Default", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("All Users", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Default User", StringComparison.OrdinalIgnoreCase))
                continue;
            yield return dir;
        }
    }

    /// <summary>Sucht die Altsoftware - in allen Benutzerzweigen und in beiden Ansichten.</summary>
    private static List<string> FindVendorProducts()
    {
        List<string> result = [];
        foreach ((RegistryHive hive, string prefix, string label) in RegistryBranches())
        {
            foreach (RegistryView view in Views)
            {
                using RegistryKey? uninstall = OpenUninstall(hive, view, prefix);
                if (uninstall is null)
                    continue;
                foreach (string sub in uninstall.GetSubKeyNames())
                {
                    using RegistryKey? entry = uninstall.OpenSubKey(sub);
                    string? display = entry?.GetValue("DisplayName") as string;
                    string? command = (entry?.GetValue("UninstallString") ??
                                       entry?.GetValue("QuietUninstallString")) as string;
                    if (display is null || command is null)
                        continue;
                    if (display.Contains(ProductName, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (!VendorPatterns.Any(pattern => display.Contains(pattern, StringComparison.OrdinalIgnoreCase)))
                        continue;
                    if (result.Any(entry => entry.StartsWith(display + " (", StringComparison.OrdinalIgnoreCase)))
                        continue; // nur einmal melden
                    result.Add($"{display} ({label})");
                }
            }
        }
        return result.Distinct().ToList();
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

        const string resource = "Busylight3CX.payload.gz";
        System.Reflection.Assembly assembly = System.Reflection.Assembly.GetExecutingAssembly();
        if (assembly.GetManifestResourceStream(resource) is null)
            throw new InvalidOperationException("Die Programmdatei fehlt in diesem Installationsprogramm.");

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
        int warningsBefore = _warnings.Count;
        try
        {
            action();
            // "OK" darf nur dastehen, wenn der Schritt wirklich erledigt ist: Wurde unterwegs
            // etwas als unvollständig gemeldet, erscheint der Schritt im Protokoll als WARN.
            if (_warnings.Count > warningsBefore)
            {
                foreach (string warning in _warnings.Skip(warningsBefore))
                    LogLine("WARN " + title + ": " + warning);
            }
            else
            {
                LogLine("OK   " + title);
            }
        }
        catch (Exception exc)
        {
            Console.WriteLine("    FEHLER: " + exc.Message);
            LogLine("FEHL " + title + ": " + exc.Message);
            throw;
        }
    }

    /// <summary>Nur nachsehen, nichts ändern: zeigt, was an Altsoftware noch auf dem Rechner ist.</summary>
    private static int CheckOnly()
    {
        Console.WriteLine("Prüfbericht — es wird nichts geändert.");
        Console.WriteLine();

        List<string> products = FindVendorProducts();
        Console.WriteLine($"Altsoftware in der Softwareliste: {(products.Count == 0 ? "keine" : products.Count + " Eintrag/Einträge")}");
        foreach (string product in products)
            Console.WriteLine("  * " + product);

        List<string> folders = VendorFolderPaths().Where(Directory.Exists).ToList();
        Console.WriteLine();
        Console.WriteLine($"Programmordner der Altsoftware: {(folders.Count == 0 ? "keine" : folders.Count.ToString())}");
        foreach (string folder in folders)
            Console.WriteLine("  * " + folder);

        List<string> running = [];
        foreach (string name in VendorProcessNames)
            running.AddRange(Process.GetProcessesByName(name).Select(p => $"{name} (PID {p.Id})"));
        Console.WriteLine();
        Console.WriteLine($"Laufende Programme der Altsoftware: {(running.Count == 0 ? "keine" : running.Count.ToString())}");
        foreach (string process in running)
            Console.WriteLine("  * " + process);

        Console.WriteLine();
        string exe = Path.Combine(InstallDirectory(), ProcessName + ".exe");
        Console.WriteLine("Eigene Installation: " + (File.Exists(exe)
            ? $"{exe} ({new FileInfo(exe).Length / 1024 / 1024} MB)"
            : "noch nicht installiert"));

        LogLine($"PRUEFLAUF: {products.Count} Eintrag/Einträge, {folders.Count} Ordner, {running.Count} Prozess(e)");
        return 0;
    }

    /// <summary>Etwas ist nicht vollständig gelungen: im Protokoll als WARN sichtbar, ohne die
    /// Installation abzubrechen.</summary>
    private static void Warn(string message)
    {
        Console.WriteLine("    HINWEIS: " + message);
        _warnings.Add(message);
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

    /// <summary>Schreibt eine Zeile sofort ins Protokoll (ProgramData, kontounabhängig).</summary>
    private static void LogLine(string line)
    {
        try
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), ProductName);
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "setup.log"), line + Environment.NewLine);
        }
        catch
        {
            // Das Protokoll ist Beiwerk.
        }
    }
}
