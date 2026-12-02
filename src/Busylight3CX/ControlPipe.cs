// Kleine Steuerschnittstelle zum laufenden Dienst: Status abfragen, DND schalten, beenden.
// Läuft über eine benannte Pipe, damit auch die Kommandozeile den Dienst erreicht.

using System.IO.Pipes;
using System.Text;

namespace Busylight3CX;

internal static class ControlPipe
{
    public const string PipeName = "busylight3cx.control";

    /// <summary>Client-Aufruf: schickt einen Befehl und liefert die Antwort des Dienstes.</summary>
    public static string? Send(string command, int timeoutMs = 3000)
    {
        NamedPipeClientStream? client = null;
        try
        {
            client = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.None);
            client.Connect(timeoutMs);
            // leaveOpen: die Pipe wird nur einmal geschlossen, sonst wirft das Aufräumen der
            // Writer/Reader, nachdem die Gegenseite die Pipe bereits beendet hat.
            using var writer = new StreamWriter(client, new UTF8Encoding(false), 1024, leaveOpen: true)
            {
                AutoFlush = true,
            };
            using var reader = new StreamReader(client, Encoding.UTF8, false, 1024, leaveOpen: true);
            writer.WriteLine(command);
            writer.Flush();
            return reader.ReadLine();
        }
        catch (Exception exc)
        {
            Console.Error.WriteLine($"Pipe-Fehler: {exc.GetType().Name}: {exc.Message}");
            return null;
        }
        finally
        {
            try
            {
                client?.Dispose();
            }
            catch
            {
                // Gegenseite hat die Pipe schon geschlossen - unkritisch
            }
        }
    }

    public static bool IsRunning() => Send("ping") is not null;

    /// <summary>Server-Schleife im Dienst; blockiert den Thread, bis der Dienst endet.</summary>
    public static void Serve(Func<string, string> handler, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.None);
                server.WaitForConnection();
                using var reader = new StreamReader(server, Encoding.UTF8);
                using var writer = new StreamWriter(server, new UTF8Encoding(false)) { AutoFlush = true };
                string? command = reader.ReadLine();
                string response;
                try
                {
                    response = handler(command ?? "");
                }
                catch (Exception exc)
                {
                    response = "Fehler: " + exc.Message;
                }
                writer.WriteLine(response);
                writer.Flush();
                // Ohne Drain kann die Antwort verloren gehen, weil der Server die Pipe sofort schließt
                try
                {
                    server.WaitForPipeDrain();
                }
                catch
                {
                    // Client hat schon aufgelegt
                }
            }
            catch (Exception)
            {
                if (token.IsCancellationRequested)
                    return;
                Thread.Sleep(200);
            }
        }
    }
}
