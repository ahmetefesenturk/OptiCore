using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace OptiCore.Core.Infrastructure;

public sealed record ProcessResult(int ExitCode, string StdOut, string StdErr);

public static class ProcessRunner
{
    static ProcessRunner()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    private static Encoding GetOemEncoding()
    {
        try
        {
            return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
        }
        catch
        {
            return Encoding.UTF8;
        }
    }

    public static ProcessResult RunSync(string fileName, string arguments, int timeoutMs = 30000, bool useUtf8 = false)
    {
        return RunAsync(fileName, arguments, null, CancellationToken.None, timeoutMs, useUtf8)
            .GetAwaiter()
            .GetResult();
    }

    public static ProcessResult RunPowerShellSync(string script, int timeoutMs = 45000)
    {
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(
            "$ProgressPreference = 'SilentlyContinue'; [Console]::OutputEncoding = [System.Text.Encoding]::UTF8; " + script));
        return RunSync("powershell.exe",
            $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}",
            timeoutMs,
            useUtf8: true);
    }

    public static Task<ProcessResult> RunPowerShellAsync(
        string script,
        IProgress<string>? progress = null,
        CancellationToken ct = default,
        int timeoutMs = 300000)
    {
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(
            "$ProgressPreference = 'SilentlyContinue'; [Console]::OutputEncoding = [System.Text.Encoding]::UTF8; " + script));
        return RunAsync("powershell.exe",
            $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}",
            progress,
            ct,
            timeoutMs,
            useUtf8: true);
    }

    private static string ResolveExecutablePath(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName) || fileName.IndexOfAny(['\\', '/']) >= 0)
            return fileName;

        if (fileName.Equals("powershell", StringComparison.OrdinalIgnoreCase)
            || fileName.Equals("powershell.exe", StringComparison.OrdinalIgnoreCase))
        {
            var psPath = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
            if (File.Exists(psPath))
                return psPath;
        }

        var candidate = fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? fileName
            : fileName + ".exe";
        var sysPath = Path.Combine(Environment.SystemDirectory, candidate);
        return File.Exists(sysPath) ? sysPath : fileName;
    }

    public static async Task<ProcessResult> RunAsync(
        string fileName,
        string arguments,
        IProgress<string>? progress = null,
        CancellationToken ct = default,
        int timeoutMs = 300000,
        bool useUtf8 = false,
        Encoding? outputEncoding = null)
    {
        var resolvedFile = ResolveExecutablePath(fileName);
        var encoding = outputEncoding ?? (useUtf8 ? Encoding.UTF8 : GetOemEncoding());
        var psi = new ProcessStartInfo
        {
            FileName = resolvedFile,
            Arguments = arguments,
            WorkingDirectory = Environment.SystemDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = encoding,
            StandardErrorEncoding = encoding
        };

        using var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
        var outSb = new StringBuilder();
        var errSb = new StringBuilder();

        proc.OutputDataReceived += (_, e) =>
        {
            if (e.Data == null) return;
            var cleaned = e.Data.Replace("\0", string.Empty);
            if (string.IsNullOrWhiteSpace(cleaned)) return;
            lock (outSb) outSb.AppendLine(cleaned);
            progress?.Report(cleaned);
        };

        proc.ErrorDataReceived += (_, e) =>
        {
            if (e.Data == null) return;
            var cleaned = e.Data.Replace("\0", string.Empty);
            if (string.IsNullOrWhiteSpace(cleaned)) return;
            if (cleaned.Trim().Equals("#< CLIXML", StringComparison.OrdinalIgnoreCase)
                || (cleaned.TrimStart().StartsWith("<Objs ", StringComparison.OrdinalIgnoreCase)
                    && !cleaned.Contains("S=\"Error\"", StringComparison.OrdinalIgnoreCase)))
                return;
            lock (errSb) errSb.AppendLine(cleaned);
            progress?.Report($"[HATA] {cleaned}");
        };

        try
        {
            proc.Start();
        }
        catch (Win32Exception ex)
        {
            var detail = ex.NativeErrorCode switch
            {
                5 => $"'{fileName}' başlatılırken erişim engellendi (güvenlik ilkesi veya antivirüs engellemiş olabilir).",
                2 => $"'{fileName}' aracı sistemde bulunamadı.",
                740 => $"'{fileName}' çalıştırmak için yönetici yetkisi gerekli.",
                _ => $"'{fileName}' başlatılamadı: {ex.Message}"
            };
            throw new InvalidOperationException(detail, ex);
        }

        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linkedCts.CancelAfter(timeoutMs);

        try
        {
            await proc.WaitForExitAsync(linkedCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            throw;
        }

        // Wait briefly for async output flush
        await Task.Delay(50, CancellationToken.None).ConfigureAwait(false);
        return new ProcessResult(proc.ExitCode, outSb.ToString(), errSb.ToString());
    }
}
