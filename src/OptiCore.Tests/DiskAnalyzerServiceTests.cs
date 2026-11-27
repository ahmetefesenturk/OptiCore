using System;
using System.IO;
using System.Threading.Tasks;
using OptiCore.Core.Services;
using Xunit;

namespace OptiCore.Tests;

public sealed class DiskAnalyzerServiceTests
{
    [Fact]
    public void IsProtectedSystemPath_ProtectsCriticalPathsAndAllowsNormalTempFiles()
    {
        Assert.True(DiskAnalyzerService.IsProtectedSystemPath(""));
        Assert.True(DiskAnalyzerService.IsProtectedSystemPath("   "));
        Assert.True(DiskAnalyzerService.IsProtectedSystemPath(@"C:\"));
        Assert.True(DiskAnalyzerService.IsProtectedSystemPath(Environment.GetFolderPath(Environment.SpecialFolder.Windows)));
        Assert.True(DiskAnalyzerService.IsProtectedSystemPath(Environment.SystemDirectory));
        Assert.True(DiskAnalyzerService.IsProtectedSystemPath(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)));
        Assert.True(DiskAnalyzerService.IsProtectedSystemPath(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
        Assert.True(DiskAnalyzerService.IsProtectedSystemPath(@"C:\$Recycle.Bin"));
        Assert.True(DiskAnalyzerService.IsProtectedSystemPath(@"C:\pagefile.sys"));
        Assert.True(DiskAnalyzerService.IsProtectedSystemPath(@"C:\hiberfil.sys"));

        var normalTempFile = Path.Combine(Path.GetTempPath(), "OptiCoreNormalTest", "sample.zip");
        Assert.False(DiskAnalyzerService.IsProtectedSystemPath(normalTempFile));
    }

    [Fact]
    public async Task ScanFolderAsync_ComputesExactSizesSortingAndRemoveNodeUpdatesAncestors()
    {
        var root = Path.Combine(Path.GetTempPath(), $"OptiCore-DiskTest-{Guid.NewGuid():N}");
        var subLarge = Path.Combine(root, "LargeDir");
        var subSmall = Path.Combine(root, "SmallDir");
        Directory.CreateDirectory(subLarge);
        Directory.CreateDirectory(subSmall);

        try
        {
            await File.WriteAllBytesAsync(Path.Combine(subLarge, "a.bin"), new byte[4096]);
            await File.WriteAllBytesAsync(Path.Combine(subLarge, "b.bin"), new byte[2048]);
            await File.WriteAllBytesAsync(Path.Combine(subSmall, "c.bin"), new byte[1024]);

            var result = await DiskAnalyzerService.ScanFolderAsync(root);

            Assert.Equal(7168, result.RootNode.SizeBytes);
            Assert.Equal(3, result.TotalFiles);
            Assert.Equal(2, result.RootNode.Children.Count);

            var firstChild = result.RootNode.Children[0];
            var secondChild = result.RootNode.Children[1];
            Assert.Equal("LargeDir", firstChild.Name);
            Assert.Equal(6144, firstChild.SizeBytes);
            Assert.Equal("SmallDir", secondChild.Name);
            Assert.Equal(1024, secondChild.SizeBytes);
            Assert.InRange(firstChild.PercentOfParent, 85.0, 86.0);

            DiskAnalyzerService.RemoveNodeFromTree(firstChild);

            Assert.Equal(1024, result.RootNode.SizeBytes);
            Assert.Equal(1, result.RootNode.FileCount);
            Assert.Single(result.RootNode.Children);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }
}
