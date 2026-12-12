using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SnipHdr.App.Output;

/// <summary>
/// Presses Snipping Tool's own Text Extractor button in its overlay, through UI Automation (Windows' accessibility
/// interface, as a screen reader would). Snipping Tool has no link that opens its overlay in Text Extractor mode, and
/// its Win+Shift+T shortcut is optional and often taken by PowerToys, so this is the dependable way in.
/// </summary>
/// <remarks>
/// Checked on Snipping Tool 11.2608: the overlay is a "XamlWindow" of SnippingTool.exe. Its Color picker and Text
/// extractor buttons share the automation id <c>AuxiliaryModeToolbarItemsButton</c>, and their names follow the
/// Windows display language, so each candidate is pressed in turn until Text Extractor's own "Copy all text" button
/// (<c>TextExtractorCopyAllTextButton</c>) appears; a wrong guess is undone with the overlay's Back button.
/// If nothing works, Snipping Tool's overlay stays open, so Text Extractor is one click away.
/// </remarks>
internal static class SnippingToolButtons
{
    private const string ToolButtonId = "AuxiliaryModeToolbarItemsButton", TextExtractorReadyId = "TextExtractorCopyAllTextButton", BackButtonId = "BackButton";

    /// <summary>Waits for Snipping Tool's overlay and switches it to Text Extractor. Returns what happened, for the log.</summary>
    public static string OpenTextExtractor()
    {
        try
        {
            // UI Automation is best used from a multithreaded apartment; the overlay job runs in a single-threaded one.
            Task<string> task = Task.Run(Run);
            return task.Wait(TimeSpan.FromSeconds(10)) ? task.Result : "timed out";
        }
        catch (Exception e)
        {
            return $"failed: {e.GetBaseException().Message}";
        }
    }

    private static string Run()
    {
        var clock = Stopwatch.StartNew();
        var automation = (IUIAutomation)new CUIAutomation();
        IUIAutomationCondition all = automation.CreateTrueCondition();

        // The overlay comes up within about half a second; its buttons a moment later.
        IntPtr window = IntPtr.Zero;
        List<IUIAutomationElement> candidates = [];
        while (clock.ElapsedMilliseconds < 5000)
        {
            window = window == IntPtr.Zero ? FindOverlay() : window;
            if (window != IntPtr.Zero)
            {
                candidates = Find(automation.ElementFromHandle(window), all, ToolButtonId);
                if (candidates.Count > 0)
                    break;
            }

            Thread.Sleep(50);
        }

        if (window == IntPtr.Zero)
            return $"Snipping Tool's overlay didn't appear in {clock.ElapsedMilliseconds} ms";
        if (candidates.Count == 0)
            return $"no Text Extractor button found in {clock.ElapsedMilliseconds} ms";

        // A name containing "extract" (English and several other languages) is tried first, then the rest from the
        // last: Text Extractor comes after the colour picker on the toolbar.
        IEnumerable<IUIAutomationElement> ordered = candidates.OrderByDescending(c => Name(c).Contains("xtract", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(candidates.IndexOf);
        foreach (IUIAutomationElement button in ordered)
        {
            string name = Name(button);
            Invoke(button);
            IUIAutomationElement root = automation.ElementFromHandle(window);
            for (int i = 0; i < 30; i++)
            {
                if (Find(root, all, TextExtractorReadyId).Count > 0)
                    return $"on, pressed '{name}' after {clock.ElapsedMilliseconds} ms";
                Thread.Sleep(50);
            }

            // Not Text Extractor (the colour picker, most likely): back to the main toolbar and try the next one.
            if (Find(root, all, BackButtonId).FirstOrDefault() is { } back)
            {
                Invoke(back);
                Thread.Sleep(200);
            }
        }

        return $"pressed {candidates.Count} button(s), none opened Text Extractor";
    }

    /// <summary>Snipping Tool's overlay: the foreground window if it is one, otherwise any visible one.</summary>
    private static IntPtr FindOverlay()
    {
        IntPtr foreground = GetForegroundWindow();
        if (IsOverlay(foreground))
            return foreground;

        IntPtr found = IntPtr.Zero;
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || !IsOverlay(hwnd))
                return true;
            found = hwnd;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    private static bool IsOverlay(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
            return false;
        var name = new char[64];
        int length = GetClassName(hwnd, name, name.Length);
        if (new string(name, 0, length) != "XamlWindow")
            return false;
        GetWindowThreadProcessId(hwnd, out uint pid);
        try
        {
            using Process process = Process.GetProcessById((int)pid);
            return process.ProcessName.Equals("SnippingTool", StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static List<IUIAutomationElement> Find(IUIAutomationElement root, IUIAutomationCondition all, string automationId)
    {
        var found = new List<IUIAutomationElement>();
        IUIAutomationElementArray elements = root.FindAll(TreeScopeDescendants, all);
        for (int i = 0; i < elements.Length; i++)
        {
            IUIAutomationElement element = elements.GetElement(i);
            if (element.CurrentAutomationId == automationId)
                found.Add(element);
        }

        return found;
    }

    private static string Name(IUIAutomationElement element)
    {
        try
        {
            return element.CurrentName ?? "";
        }
        catch (COMException)
        {
            return "";
        }
    }

    private static void Invoke(IUIAutomationElement element)
        => ((IUIAutomationInvokePattern)element.GetCurrentPattern(InvokePatternId)).Invoke();

    // ----- UI Automation (UIAutomationClient.h); unused methods keep their slots so the vtable lines up -----

    private const int TreeScopeDescendants = 4, InvokePatternId = 10000;

    [ComImport, Guid("ff48dba4-60ef-4201-aa87-54103eef594e")]
    private class CUIAutomation;

    [ComImport, Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomation
    {
        void CompareElements();
        void CompareRuntimeIds();
        void GetRootElement();
        IUIAutomationElement ElementFromHandle(IntPtr hwnd);
        void ElementFromPoint();
        void GetFocusedElement();
        void GetRootElementBuildCache();
        void ElementFromHandleBuildCache();
        void ElementFromPointBuildCache();
        void GetFocusedElementBuildCache();
        void CreateTreeWalker();
        void get_ControlViewWalker();
        void get_ContentViewWalker();
        void get_RawViewWalker();
        void get_RawViewCondition();
        void get_ControlViewCondition();
        void get_ContentViewCondition();
        void CreateCacheRequest();
        IUIAutomationCondition CreateTrueCondition();
    }

    [ComImport, Guid("352ffba8-0973-437c-a61f-f64cafd81df9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationCondition;

    [ComImport, Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationElement
    {
        void SetFocus();
        void GetRuntimeId();
        void FindFirst();
        IUIAutomationElementArray FindAll(int scope, IUIAutomationCondition condition);
        void FindFirstBuildCache();
        void FindAllBuildCache();
        void BuildUpdatedCache();
        void GetCurrentPropertyValue();
        void GetCurrentPropertyValueEx();
        void GetCachedPropertyValue();
        void GetCachedPropertyValueEx();
        void GetCurrentPatternAs();
        void GetCachedPatternAs();
        [return: MarshalAs(UnmanagedType.IUnknown)]
        object GetCurrentPattern(int patternId);
        void GetCachedPattern();
        void GetCachedParent();
        void GetCachedChildren();
        int CurrentProcessId { get; }
        int CurrentControlType { get; }
        string CurrentLocalizedControlType { [return: MarshalAs(UnmanagedType.BStr)] get; }
        string CurrentName { [return: MarshalAs(UnmanagedType.BStr)] get; }
        string CurrentAcceleratorKey { [return: MarshalAs(UnmanagedType.BStr)] get; }
        string CurrentAccessKey { [return: MarshalAs(UnmanagedType.BStr)] get; }
        int CurrentHasKeyboardFocus { get; }
        int CurrentIsKeyboardFocusable { get; }
        int CurrentIsEnabled { get; }
        string CurrentAutomationId { [return: MarshalAs(UnmanagedType.BStr)] get; }
    }

    [ComImport, Guid("14314595-b4bc-4055-95f2-58f2e42c9855"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationElementArray
    {
        int Length { get; }
        IUIAutomationElement GetElement(int index);
    }

    [ComImport, Guid("fb377fbe-8ea6-46d5-9c73-6499642d3059"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationInvokePattern
    {
        void Invoke();
    }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr parameter);

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, char[] name, int length);
}
