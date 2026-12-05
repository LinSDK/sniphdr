using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace SnipHdr.App.Overlay;

/// <summary>
/// Windows' own colour names ("Light blue", "Dark gray"): the ones Snipping Tool's colour picker shows.
/// They come from the WinRT class Windows.UI.ColorHelper, which lives in Windows.UI.Xaml.dll and only works on a
/// thread where XAML has been initialised. The .NET projection leaves it out, so it is called through its ABI
/// on a dedicated STA thread that starts XAML once.
/// </summary>
internal static class ColorNames
{
    private static readonly BlockingCollection<(uint Color, TaskCompletionSource<string> Result)> Requests = [];
    private static readonly ConcurrentDictionary<uint, string> Cache = [];
    private static readonly Lazy<Thread> Worker = new(StartWorker);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int ToDisplayNameMethod(IntPtr self, uint color, out IntPtr name);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int InitializeForCurrentThreadMethod(IntPtr self, out IntPtr manager);

    /// <summary>Starts the worker early, so XAML is ready by the time the first name is needed.</summary>
    public static void Warm() => _ = Worker.Value;

    /// <summary>The name, or an empty string if Windows could not provide one in time.</summary>
    public static string Get(byte r, byte g, byte b)
    {
        uint color = 0xFFu | (uint)r << 8 | (uint)g << 16 | (uint)b << 24; // Windows.UI.Color is A, R, G, B bytes
        if (Cache.TryGetValue(color, out string? cached))
            return cached;

        _ = Worker.Value;
        var result = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        Requests.Add((color, result));
        return result.Task.Wait(TimeSpan.FromSeconds(2)) ? result.Task.Result : string.Empty;
    }

    private static Thread StartWorker()
    {
        var thread = new Thread(Run) { IsBackground = true, Name = "Colour names" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return thread;
    }

    private static void Run()
    {
        IntPtr helper = IntPtr.Zero;
        try
        {
            IntPtr xaml = Factory("Windows.UI.Xaml.Hosting.WindowsXamlManager", new Guid("28258A12-7D82-505B-B210-712B04A58882"));
            Method<InitializeForCurrentThreadMethod>(xaml)(xaml, out _); // kept alive for the thread's lifetime
            helper = Factory("Windows.UI.ColorHelper", new Guid("24D9AF02-6EB0-4B94-855C-FCF0818D9A16"));
        }
        catch
        {
            helper = IntPtr.Zero;
        }

        ToDisplayNameMethod? toDisplayName = helper == IntPtr.Zero ? null : Method<ToDisplayNameMethod>(helper);
        foreach ((uint color, TaskCompletionSource<string> result) in Requests.GetConsumingEnumerable())
        {
            string name = string.Empty;
            if (toDisplayName is not null && toDisplayName(helper, color, out IntPtr text) >= 0)
            {
                IntPtr buffer = WindowsGetStringRawBuffer(text, out uint length);
                name = Marshal.PtrToStringUni(buffer, (int)length);
                WindowsDeleteString(text);
            }

            Cache[color] = name;
            result.TrySetResult(name);
        }
    }

    private static IntPtr Factory(string className, Guid iid)
    {
        Marshal.ThrowExceptionForHR(WindowsCreateString(className, className.Length, out IntPtr classId));
        try
        {
            Marshal.ThrowExceptionForHR(RoGetActivationFactory(classId, ref iid, out IntPtr factory));
            return factory;
        }
        finally
        {
            WindowsDeleteString(classId);
        }
    }

    /// <summary>The first method after IInspectable's six.</summary>
    private static T Method<T>(IntPtr instance) where T : Delegate
        => Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), 6 * IntPtr.Size));

    [DllImport("combase.dll")] private static extern int RoGetActivationFactory(IntPtr classId, ref Guid iid, out IntPtr factory);
    [DllImport("combase.dll", CharSet = CharSet.Unicode)] private static extern int WindowsCreateString(string source, int length, out IntPtr hstring);
    [DllImport("combase.dll")] private static extern int WindowsDeleteString(IntPtr hstring);
    [DllImport("combase.dll")] private static extern IntPtr WindowsGetStringRawBuffer(IntPtr hstring, out uint length);
}
