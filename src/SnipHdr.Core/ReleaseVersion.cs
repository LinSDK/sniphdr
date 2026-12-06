namespace SnipHdr.Core;

/// <summary>Release numbers as GitHub release tags carry them ("v0.0.3"), for the update check.</summary>
public static class ReleaseVersion
{
    /// <summary>Reads "v1.2.3" or "1.2.3" (a missing patch counts as 0); null for anything else, such as "nightly".</summary>
    public static Version? Parse(string? tag)
    {
        string text = (tag ?? "").Trim().TrimStart('v', 'V');
        int suffix = text.IndexOfAny(['-', '+']); // "1.2.3-beta": the update check only offers full releases anyway
        if (suffix >= 0)
            text = text[..suffix];
        return Version.TryParse(text, out Version? version) ? Normalize(version) : null;
    }

    /// <summary>Whether <paramref name="latest"/> is a later release than <paramref name="current"/> (major.minor.patch).</summary>
    public static bool IsNewer(Version latest, Version current) => Normalize(latest) > Normalize(current);

    /// <summary>Three parts: "0.0.3" and assembly version "0.0.3.0" compare equal.</summary>
    public static Version Normalize(Version version) => new(version.Major, version.Minor, Math.Max(version.Build, 0));
}
