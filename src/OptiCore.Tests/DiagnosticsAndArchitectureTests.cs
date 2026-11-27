using System;
using System.IO;
using OptiCore.Core.Services;
using Xunit;

namespace OptiCore.Tests;

public sealed class DiagnosticsAndArchitectureTests
{
    [Theory]
    [InlineData("AMD Ryzen 7 7800X3D 8-Core Processor", 8, 16, "Tek CCD")]
    [InlineData("AMD Ryzen 9 7950X3D 16-Core Processor", 16, 32, "Çift CCD")]
    [InlineData("Intel(R) Core(TM) i7-14700K", 20, 28, "Hibrit P+E")]
    [InlineData("Intel(R) Core(TM) Ultra 7 265K", 20, 20, "Hibrit P+E")]
    [InlineData("AMD Ryzen 5 5600 6-Core Processor", 6, 12, "")]
    public void AnalyzeCpuArchitecture_ClassifiesX3DAndHybridCpus(string cpuName, int cores, int threads, string expectedFragment)
    {
        var note = SystemProfiler.AnalyzeCpuArchitecture(cpuName, cores, threads);
        if (string.IsNullOrEmpty(expectedFragment))
            Assert.Equal("", note);
        else
            Assert.Contains(expectedFragment, note, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BenchmarkSnapshotService_FormatsAndExportsHtmlComparison()
    {
        var before = new SystemProofSnapshot(new DateTime(2026, 11, 27, 18, 0, 0), 54, 10.50, 12.4, 2.1, 8, 10, 50);
        var after = new SystemProofSnapshot(new DateTime(2026, 11, 27, 18, 2, 0), 91, 14.25, 8.2, 0.9, 8, 36, 50);

        var text = BenchmarkSnapshotService.FormatComparisonReport(before, after);
        Assert.Contains("54/100", text);
        Assert.Contains("91/100", text);
        Assert.Contains("+37 puan", text);

        var htmlPath = Path.Combine(Path.GetTempPath(), $"OptiCore-ReportTest-{Guid.NewGuid():N}.html");
        try
        {
            BenchmarkSnapshotService.ExportHtmlReport(htmlPath, before, after);
            Assert.True(File.Exists(htmlPath));
            var html = File.ReadAllText(htmlPath);
            Assert.Contains("OptiCore v2.3", html);
            Assert.Contains("91/100", html);
        }
        finally
        {
            if (File.Exists(htmlPath)) File.Delete(htmlPath);
        }
    }
}
