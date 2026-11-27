using Microsoft.Win32;
using OptiCore.Core.Tweaks;
using Xunit;

namespace OptiCore.Tests;

public sealed class RegistryHelperTests
{
    [Fact]
    public void ValuesMatch_HandlesDWordQWordStringBinaryAndNull()
    {
        Assert.False(RegistryHelper.ValuesMatch(null, 1, RegistryValueKind.DWord));

        Assert.True(RegistryHelper.ValuesMatch(1, 1, RegistryValueKind.DWord));
        Assert.True(RegistryHelper.ValuesMatch("42", 42, RegistryValueKind.DWord));
        Assert.False(RegistryHelper.ValuesMatch("not-an-int", 42, RegistryValueKind.DWord));
        Assert.False(RegistryHelper.ValuesMatch(0, 1, RegistryValueKind.DWord));

        Assert.True(RegistryHelper.ValuesMatch(10_000_000_000L, 10_000_000_000L, RegistryValueKind.QWord));
        Assert.False(RegistryHelper.ValuesMatch(1L, 2L, RegistryValueKind.QWord));

        Assert.True(RegistryHelper.ValuesMatch("High", "high", RegistryValueKind.String));
        Assert.True(RegistryHelper.ValuesMatch("%SystemRoot%\\test", "%systemroot%\\test", RegistryValueKind.ExpandString));
        Assert.False(RegistryHelper.ValuesMatch("Low", "High", RegistryValueKind.String));

        Assert.True(RegistryHelper.ValuesMatch(new byte[] { 1, 2, 3 }, new byte[] { 1, 2, 3 }, RegistryValueKind.Binary));
        Assert.False(RegistryHelper.ValuesMatch(new byte[] { 1, 2 }, new byte[] { 1, 3 }, RegistryValueKind.Binary));
    }

    [Fact]
    public void ReadValue_NonExistentSubKey_ReturnsNull()
    {
        var result = RegistryHelper.ReadValue(
            RegistryHive.CurrentUser,
            @"Software\OptiCore\NonExistentTestKey_426225CF",
            "MissingValue");

        Assert.Null(result);
    }
}
