using SnipHdr.Core;

namespace SnipHdr.Core.Tests;

public class ReleaseVersionTests
{
    [Theory]
    [InlineData("v0.0.3", "0.0.3")]
    [InlineData("0.0.3", "0.0.3")]
    [InlineData("V1.2", "1.2.0")]
    [InlineData(" v0.1.0 ", "0.1.0")]
    [InlineData("v1.0.0-beta.2", "1.0.0")]
    public void ReadsReleaseTags(string tag, string expected)
        => Assert.Equal(Version.Parse(expected), ReleaseVersion.Parse(tag));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("nightly")]
    [InlineData("v")]
    public void RejectsOtherTags(string? tag) => Assert.Null(ReleaseVersion.Parse(tag));

    [Theory]
    [InlineData("0.0.3", "0.0.2.0", true)]  // assembly versions have four parts
    [InlineData("0.0.3", "0.0.3.0", false)]
    [InlineData("0.0.2", "0.0.3.0", false)]
    [InlineData("0.1.0", "0.0.9.0", true)]
    [InlineData("0.0.10", "0.0.9.0", true)] // numeric, not text, order
    public void ComparesVersions(string latest, string current, bool newer)
        => Assert.Equal(newer, ReleaseVersion.IsNewer(Version.Parse(latest), Version.Parse(current)));
}
