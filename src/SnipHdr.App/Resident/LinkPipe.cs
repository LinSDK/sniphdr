using System.IO.Pipes;
using System.Runtime.InteropServices;

namespace SnipHdr.App.Resident;

/// <summary>
/// The per-user pipe the ms-screenclip handler uses to pass links to the running app. One line in (the link),
/// one line back ("ok"). The handler must use the same name: SnipHDR.Resident.{session id}.
/// </summary>
internal static class LinkPipe
{
    public static string Name => $"SnipHDR.Resident.{System.Diagnostics.Process.GetCurrentProcess().SessionId}";

    /// <summary>Serves links on a background thread, calling <paramref name="received"/> for each.</summary>
    public static void Serve(Action<string> received)
    {
        string name = Name;
        var thread = new Thread(() =>
        {
            while (true)
            {
                try
                {
                    using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 4, PipeTransmissionMode.Byte, PipeOptions.CurrentUserOnly);
                    server.WaitForConnection();
                    using var reader = new StreamReader(server, leaveOpen: true);
                    using var writer = new StreamWriter(server, leaveOpen: true) { AutoFlush = true };
                    string? link = reader.ReadLine();
                    if (!string.IsNullOrWhiteSpace(link))
                        received(link.Trim());
                    writer.WriteLine("ok");
                }
                catch (Exception e) when (e is IOException or ObjectDisposedException)
                {
                    Program.Log($"link pipe: {e.Message}");
                }
            }
        }) { IsBackground = true, Name = "Link pipe" };
        thread.Start();
    }

    /// <summary>Hands a link to the app that is already running. False if none answers.</summary>
    public static bool Send(string link, int timeoutMs = 300)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", Name, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
            client.Connect(timeoutMs);
            if (GetNamedPipeServerProcessId(client.SafePipeHandle.DangerousGetHandle(), out uint serverId))
                AllowSetForegroundWindow(serverId); // so its overlay may come to the front
            using var writer = new StreamWriter(client, leaveOpen: true) { AutoFlush = true };
            using var reader = new StreamReader(client, leaveOpen: true);
            writer.WriteLine(link);
            return reader.ReadLine() == "ok";
        }
        catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    [DllImport("kernel32.dll")] private static extern bool GetNamedPipeServerProcessId(IntPtr pipe, out uint processId);
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(uint processId);
}
