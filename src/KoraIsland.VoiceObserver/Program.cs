using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;

[assembly: InternalsVisibleTo("KoraIsland.VoiceObserver.Tests")]

namespace KoraIsland.VoiceObserver;

internal static class Program
{
    [MTAThread]
    private static int Main()
    {
        try
        {
            using var input = Console.OpenStandardInput();
            using var output = Console.OpenStandardOutput();
            var protocol = new Protocol(input, output);
            using var worker = new Worker(protocol);
            ulong expected = 1;
            bool ready = false;
            while (true)
            {
                Request? request;
                try { request = protocol.Read(); }
                catch (JsonException) { protocol.Fault(); continue; }
                if (request is null) return 0;
                if (request.Seq != expected) { protocol.Fault(); continue; }
                expected++;
                if (!ready)
                {
                    if (request.T != "hello" || request.V != 1) { protocol.Fault(); continue; }
                    ready = true; protocol.Send("ready", v: 1); continue;
                }
                if (request.T == "shutdown") return 0;
                if (request.T is not ("prepare" or "dispatching" or "finish" or "cancel") || request.Obs == 0)
                {
                    protocol.Fault(); continue;
                }
                if (request.T == "prepare" && (request.Hwnd == 0 || request.Pid <= 0 || request.Pstart == 0
                    || request.Text is null || request.Text.Length > Protocol.MaxDeliveryUtf16 || !Protocol.ValidUtf16(request.Text)))
                {
                    protocol.Fault(); continue;
                }
                if (!worker.TrySubmit(request))
                {
                    if (request.T == "prepare") protocol.Send("prepared", request.Obs, false, Reasons.Busy, reads: worker.Reads);
                    else protocol.Send("error", code: Reasons.Busy);
                }
            }
        }
        catch (EndOfStreamException) { return 2; }
        catch (InvalidDataException) { return 2; }
        catch (IOException) { return 0; }
        catch { return 2; }
    }
}
