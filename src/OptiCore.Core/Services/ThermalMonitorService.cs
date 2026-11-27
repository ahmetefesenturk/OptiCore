using System;
using System.Globalization;
using System.IO;
using OptiCore.Core.Infrastructure;

namespace OptiCore.Core.Services;

public sealed record ThermalSnapshot(
    bool Available,
    double? GpuTempC,
    double? GpuUtilPercent,
    int? GpuClockMhz,
    double? GpuPowerWatts,
    bool IsHot,
    bool IsThrottlingRisk);

public static class ThermalMonitorService
{
    public static ThermalSnapshot Sample()
    {
        try
        {
            var smiPath = Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe");
            if (!File.Exists(smiPath))
                return new ThermalSnapshot(false, null, null, null, null, false, false);

            var res = ProcessRunner.RunSync(
                smiPath,
                "--query-gpu=temperature.gpu,utilization.gpu,clocks.current.graphics,power.draw --format=csv,noheader,nounits",
                timeoutMs: 2500);

            if (res.ExitCode != 0 || string.IsNullOrWhiteSpace(res.StdOut))
                return new ThermalSnapshot(false, null, null, null, null, false, false);

            var firstLine = res.StdOut.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)[0];
            var parts = firstLine.Split(',');
            if (parts.Length < 4)
                return new ThermalSnapshot(false, null, null, null, null, false, false);

            double? temp = double.TryParse(parts[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var tVal) ? tVal : null;
            double? util = double.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var uVal) ? uVal : null;
            int? clock = int.TryParse(parts[2].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var cVal) ? cVal : null;
            double? power = double.TryParse(parts[3].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var pVal) ? pVal : null;

            return new ThermalSnapshot(
                temp.HasValue || clock.HasValue,
                temp,
                util,
                clock,
                power,
                temp >= 80.0,
                temp >= 88.0);
        }
        catch
        {
            return new ThermalSnapshot(false, null, null, null, null, false, false);
        }
    }

    public static void Shutdown()
    {
    }
}
