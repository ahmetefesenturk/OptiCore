using OptiCore.Core.Services;
using Xunit;

namespace OptiCore.Tests;

public sealed class UpdateCheckerTests
{
    [Theory]
    [InlineData("v2.4.0", "2.3.0", true)]
    [InlineData("v3.0.0", "2.3.0", true)]
    [InlineData("2.3.1", "2.3.0", true)]
    [InlineData("v2.3.0", "2.3.0", false)]
    [InlineData("2.2.9", "2.3.0", false)]
    [InlineData("v2.3.0-beta.1", "2.3.0", false)]
    [InlineData("v2.4.0-rc1", "2.3.0", true)]
    [InlineData("", "2.3.0", false)]
    [InlineData(null, "2.3.0", false)]
    public void IsNewerVersion_ComparesSemanticVersionsCorrectly(string? latestTag, string current, bool expected)
    {
        Assert.Equal(expected, UpdateCheckerService.IsNewerVersion(latestTag, current));
    }
}
