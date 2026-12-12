using System.IO.Pipes;
using System.Runtime.InteropServices;

namespace SnipHdr.App.Resident;

/// <summary>
/// The per-user pipe the ms-screenclip handler uses to pass links to the running app. One line in (the link),
/// one line back: "ok" (SnipHDR takes it) or "forward" (SnipHDR is off, or it's for Snipping Tool: the sender opens
/// Snipping Tool itself, since Windows gave the sender, not the tray app, the right to bring a window to the front).
/// The handler must use the same name and replies: SnipHDR.Resident.{session id}.
/// </summary>
internal static class LinkPipe
{
    public static string Name => $"SnipHDR.Resident.{System.Diagnostics.Process.GetCurrentProcess().SessionId}";

    /// <summary>
    /// Serves links on a background thread, calling <paramref name="received"/> for each; it returns whether SnipHDR
    /// takes the link (otherwise the sender forwards it to Snipping Tool).
    /// </summary>
    public static void Serve(Func<string, bool> received)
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
                    bool taken = string.IsNullOrWhiteSpace(link) || received(link.Trim());
                    writer.WriteLine(taken ? Taken : Forward);
                }
                catch (Exception e) when (e is IOException or ObjectDisposedException)
                {
                    Program.Log($"link pipe: {e.Message}");
                }
            }
        }) { IsBackground = true, Name = "Link pipe" };
        thread.Start();
    }

    public const string Taken = "ok", Forward = "forward";

    /// <summary>Not a link: "show your menu", sent when SnipHDR is opened again while it's running.</summary>
    public const string ShowMenu = "sniphdr:menu";

    /// <summary>Hands a link to the app that is already running: its reply (<see cref="Taken"/> or <see cref="Forward"/>), or null if none answers.</summary>
    public static string? Send(string link, int timeoutMs = 300)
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
            return reader.ReadLine();
        }
        catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    [DllImport("kernel32.dll")] private static extern bool GetNamedPipeServerProcessId(IntPtr pipe, out uint processId);
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(uint processId);
}
