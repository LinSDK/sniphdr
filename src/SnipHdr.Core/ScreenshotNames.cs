namespace SnipHdr.Core;

/// <summary>File names Windows uses in Pictures\Screenshots.</summary>
public static class ScreenshotNames
{
    /// <summary>Snipping Tool's auto-save name, e.g. "Screenshot 2026-12-05 013528.png", made unique with " (2)", " (3)", ...</summary>
    public static string ForSnip(DateTime time, Func<string, bool> exists)
    {
        string stem = $"Screenshot {time:yyyy-MM-dd HHmmss}";
        string name = stem + ".png";
        for (int copy = 2; exists(name); copy++)
            name = $"{stem} ({copy}).png";
        return name;
    }

    /// <summary>
    /// Win+PrtScn's numbered name. <paramref name="index"/> is Explorer's ScreenshotIndex (the next number to use);
    /// numbers already taken are skipped. Returns the name and the index to store for next time.
    /// </summary>
    public static (string Name, int NextIndex) Numbered(int index, Func<string, bool> exists)
    {
        int n = Math.Max(index, 1);
        while (exists($"Screenshot ({n}).png"))
            n++;
        return ($"Screenshot ({n}).png", n + 1);
    }
}
