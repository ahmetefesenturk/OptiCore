using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OptiCore.Core.Models;
using OptiCore.Core.Tweaks;

namespace OptiCore.Core.Services;

public sealed record SystemProofSnapshot(
    DateTime CapturedAtLocal,
    int Score,
    double FreeRamGb,
    double PingMs,
    double JitterMs,
    int StartupCount,
    int AppliedTweaksCount,
    int TotalTweaksCount);

public static class BenchmarkSnapshotService
{
    public static async Task<SystemProofSnapshot> CaptureAsync(SystemProfile profile, CancellationToken ct = default)
    {
        var checklistTask = StatusService.EvaluateAsync(profile);
        var pingTask = PingTester.PingHostAsync("Cloudflare", "1.1.1.1", count: 6, ct);
        var startupTask = Task.Run(() => StartupManager.GetStartupEntries().Count(e => e.IsEnabled), ct);
        var mem = MemoryCleaner.GetMemoryStatus();

        var applicableTweaks = TweakCatalog.All.Where(t => t.Applicable(profile)).ToList();
        var appliedCountTask = Task.Run(() => applicableTweaks.Count(t =>
        {
            try { return t.GetState() == TweakState.Applied; }
            catch { return false; }
        }), ct);

        await Task.WhenAll(checklistTask, pingTask, startupTask, appliedCountTask).ConfigureAwait(false);

        var scoreItems = checklistTask.Result.Where(i => i.Key != "reboot").ToList();
        int score = scoreItems.Count == 0
            ? 100
            : (int)Math.Round(scoreItems.Count(i => i.IsOk) * 100.0 / scoreItems.Count);

        var ping = pingTask.Result;
        return new SystemProofSnapshot(
            DateTime.Now,
            score,
            Math.Round(mem.AvailableGb, 2),
            ping.Received > 0 ? ping.AvgMs : -1,
            ping.Received > 0 ? ping.JitterMs : -1,
            startupTask.Result,
            appliedCountTask.Result,
            applicableTweaks.Count);
    }

    public static string FormatComparisonReport(SystemProofSnapshot before, SystemProofSnapshot after)
    {
        var sb = new StringBuilder();
        sb.AppendLine("=== OptiCore Öncesi / Sonrası Kanıt Raporu ===");
        sb.AppendLine($"Önce : {before.CapturedAtLocal:dd.MM.yyyy HH:mm:ss}");
        sb.AppendLine($"Sonra: {after.CapturedAtLocal:dd.MM.yyyy HH:mm:ss}");
        sb.AppendLine();
        sb.AppendLine($"• Optimizasyon Skoru : {before.Score}/100  →  {after.Score}/100 ({FormatDelta(after.Score - before.Score, " puan")})");
        sb.AppendLine($"• Boş Bellek (RAM)   : {before.FreeRamGb:F2} GB  →  {after.FreeRamGb:F2} GB ({FormatDelta(after.FreeRamGb - before.FreeRamGb, " GB", "F2")})");
        sb.AppendLine($"• Aktif Ayarlar      : {before.AppliedTweaksCount}/{before.TotalTweaksCount}  →  {after.AppliedTweaksCount}/{after.TotalTweaksCount} ({FormatDelta(after.AppliedTweaksCount - before.AppliedTweaksCount, "")})");
        if (before.PingMs >= 0 && after.PingMs >= 0)
        {
            sb.AppendLine($"• 1.1.1.1 Ping       : {before.PingMs:F1} ms  →  {after.PingMs:F1} ms ({FormatDelta(after.PingMs - before.PingMs, " ms", "F1")})");
            sb.AppendLine($"• Jitter             : {before.JitterMs:F1} ms  →  {after.JitterMs:F1} ms ({FormatDelta(after.JitterMs - before.JitterMs, " ms", "F1")})");
        }
        sb.AppendLine($"• Başlangıç Öğeleri  : {before.StartupCount}  →  {after.StartupCount}");
        return sb.ToString();
    }

    public static void ExportHtmlReport(string filePath, SystemProofSnapshot before, SystemProofSnapshot after)
    {
        var pingBefore = before.PingMs >= 0 ? $"{before.PingMs:F1} ms" : "-";
        var pingAfter = after.PingMs >= 0 ? $"{after.PingMs:F1} ms" : "-";
        var jitterBefore = before.JitterMs >= 0 ? $"{before.JitterMs:F1} ms" : "-";
        var jitterAfter = after.JitterMs >= 0 ? $"{after.JitterMs:F1} ms" : "-";

        var html = $$"""
<!DOCTYPE html>
<html lang="tr">
<head>
<meta charset="utf-8" />
<title>OptiCore — Öncesi / Sonrası Raporu</title>
<style>
  body { font-family: 'Segoe UI', sans-serif; background: #0f172a; color: #e2e8f0; margin: 36px; }
  .card { max-width: 780px; margin: auto; background: #1e293b; border: 1px solid #334155; border-radius: 10px; padding: 24px; }
  h1 { color: #38bdf8; margin-top: 0; font-size: 22px; }
  table { width: 100%; border-collapse: collapse; margin-top: 16px; }
  th, td { text-align: left; padding: 10px 12px; border-bottom: 1px solid #334155; }
  th { color: #94a3b8; font-size: 13px; }
  .good { color: #34d399; font-weight: 600; }
</style>
</head>
<body>
<div class="card">
  <h1>OptiCore v2.3 — Öncesi / Sonrası Kanıt Raporu</h1>
  <p>Önce: {{WebUtility.HtmlEncode(before.CapturedAtLocal.ToString("dd.MM.yyyy HH:mm:ss"))}} &nbsp;|&nbsp; Sonra: {{WebUtility.HtmlEncode(after.CapturedAtLocal.ToString("dd.MM.yyyy HH:mm:ss"))}}</p>
  <table>
    <thead><tr><th>Metrik</th><th>Öncesi</th><th>Sonrası</th><th>Fark</th></tr></thead>
    <tbody>
      <tr><td>Optimizasyon Skoru</td><td>{{before.Score}}/100</td><td class="good">{{after.Score}}/100</td><td>{{WebUtility.HtmlEncode(FormatDelta(after.Score - before.Score, " puan"))}}</td></tr>
      <tr><td>Boş Bellek (RAM)</td><td>{{before.FreeRamGb:F2}} GB</td><td class="good">{{after.FreeRamGb:F2}} GB</td><td>{{WebUtility.HtmlEncode(FormatDelta(after.FreeRamGb - before.FreeRamGb, " GB", "F2"))}}</td></tr>
      <tr><td>Aktif Ayar Sayısı</td><td>{{before.AppliedTweaksCount}} / {{before.TotalTweaksCount}}</td><td class="good">{{after.AppliedTweaksCount}} / {{after.TotalTweaksCount}}</td><td>{{WebUtility.HtmlEncode(FormatDelta(after.AppliedTweaksCount - before.AppliedTweaksCount, ""))}}</td></tr>
      <tr><td>Ping (1.1.1.1)</td><td>{{pingBefore}}</td><td>{{pingAfter}}</td><td>{{(before.PingMs >= 0 && after.PingMs >= 0 ? WebUtility.HtmlEncode(FormatDelta(after.PingMs - before.PingMs, " ms", "F1")) : "-")}}</td></tr>
      <tr><td>Jitter</td><td>{{jitterBefore}}</td><td>{{jitterAfter}}</td><td>{{(before.JitterMs >= 0 && after.JitterMs >= 0 ? WebUtility.HtmlEncode(FormatDelta(after.JitterMs - before.JitterMs, " ms", "F1")) : "-")}}</td></tr>
      <tr><td>Aktif Başlangıç Öğesi</td><td>{{before.StartupCount}}</td><td>{{after.StartupCount}}</td><td>{{WebUtility.HtmlEncode(FormatDelta(after.StartupCount - before.StartupCount, ""))}}</td></tr>
    </tbody>
  </table>
</div>
</body>
</html>
""";
        File.WriteAllText(filePath, html, Encoding.UTF8);
    }

    private static string FormatDelta(double delta, string suffix, string format = "F0")
    {
        if (Math.Abs(delta) < 0.005)
            return $"0{suffix}";
        var sign = delta > 0 ? "+" : "";
        return $"{sign}{delta.ToString(format)}{suffix}";
    }
}
