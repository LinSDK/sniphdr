using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Windows.System;

// Windows starts this for every ms-screenclip link (Win+Shift+S, and PrtScn when Windows routes it there).
// It hands the link to the running SnipHDR app over a per-user pipe, starts the app if it isn't running,
// and as a last resort passes the link to Snipping Tool so the shortcut always does something.

const string SnippingToolFamily = "Microsoft.ScreenSketch_8wekyb3d8bbwe";

var started = Stopwatch.GetTimestamp();
string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SnipHDR");
string logPath = Path.Combine(folder, "handler.log");
Directory.CreateDirectory(folder);

void Log(string line)
{
    try
    {
        File.AppendAllText(logPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {line}{Environment.NewLine}");
    }
    catch (IOException)
    {
    }
}

double Elapsed() => Stopwatch.GetElapsedTime(started).TotalMilliseconds;

string link = args.Length > 0 ? args[0] : "";
Log($"launch pid={Environment.ProcessId} link=[{link}]");
if (!link.StartsWith("ms-screenclip:", StringComparison.OrdinalIgnoreCase))
{
    Log("  not an ms-screenclip link; nothing to do");
    return 1;
}

// 1. The app is running: give it the link and the right to bring its overlay to the front.
// It replies "ok" when it takes the link, or "forward" when it doesn't (switched off, HDR off, recording and the
// other Snipping Tool tools): then this handler opens Snipping Tool, since Windows gave it, not the background app,
// the right to bring a window to the front.
string pipeName = $"SnipHDR.Resident.{Process.GetCurrentProcess().SessionId}";
string? reply = SendToApp(200);
if (reply == "ok")
{
    Log($"  passed to SnipHDR after {Elapsed():0} ms");
    return 0;
}

// 2. Not running: start it with the link.
string? appPath = Registry.GetValue(@"HKEY_CURRENT_USER\Software\SnipHDR", "AppPath", null) as string;
if (reply == "forward")
{
    Log($"  SnipHDR passed it back after {Elapsed():0} ms");
}
else if (appPath is not null && File.Exists(appPath))
{
    try
    {
        AllowSetForegroundWindow(-1 /* ASFW_ANY */);
        var start = new ProcessStartInfo(appPath) { UseShellExecute = false };
        start.ArgumentList.Add("--resident");
        start.ArgumentList.Add("--uri");
        start.ArgumentList.Add(link);
        Process.Start(start);
        Log($"  started SnipHDR ({appPath}) after {Elapsed():0} ms");
        return 0;
    }
    catch (Exception e)
    {
        Log($"  starting SnipHDR failed: {e.Message}");
    }
}
else
{
    Log("  SnipHDR's app path is unknown or missing");
}

// 3. Snipping Tool: SnipHDR passed the link back, or isn't there. Naming its package skips the default handler, so this can't loop back here.
try
{
    bool launched = await Launcher.LaunchUriAsync(new Uri(link), new LauncherOptions { TargetApplicationPackageFamilyName = SnippingToolFamily });
    Log($"  forwarded to Snipping Tool: {launched} after {Elapsed():0} ms");
    return launched ? 0 : 2;
}
catch (Exception e)
{
    Log($"  forward failed: {e.GetType().Name}: {e.Message}");
    return 3;
}

string? SendToApp(int timeoutMs)
{
    try
    {
        using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
        client.Connect(timeoutMs);
        if (GetNamedPipeServerProcessId(client.SafePipeHandle.DangerousGetHandle(), out uint serverId))
            AllowSetForegroundWindow((int)serverId);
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

[DllImport("kernel32.dll")]
static extern bool GetNamedPipeServerProcessId(IntPtr pipe, out uint processId);

[DllImport("user32.dll")]
static extern bool AllowSetForegroundWindow(int processId);
