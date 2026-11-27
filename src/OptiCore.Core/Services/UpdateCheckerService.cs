using System;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using OptiCore.Core.Infrastructure;

namespace OptiCore.Core.Services;

public sealed record UpdateCheckResult(
    bool Success,
    bool UpdateAvailable,
    string CurrentVersion,
    string? LatestVersion,
    string? ReleaseUrl,
    string Message);

public static class UpdateCheckerService
{
    public const string CurrentVersion = "2.4.0";
    public const string ReleasesApiUrl = "https://api.github.com/repos/ahmetefesenturk/OptiCore/releases/latest";
    public const string ReleasesPageUrl = "https://github.com/ahmetefesenturk/OptiCore/releases";

    private static readonly HttpClient Client = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd($"OptiCore/{CurrentVersion}");
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    public static async Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken ct = default)
    {
        try
        {
            using var resp = await Client.GetAsync(ReleasesApiUrl, ct).ConfigureAwait(false);
            if (resp.StatusCode == HttpStatusCode.NotFound)
            {
                return new UpdateCheckResult(
                    Success: true,
                    UpdateAvailable: false,
                    CurrentVersion,
                    LatestVersion: null,
                    ReleaseUrl: ReleasesPageUrl,
                    Message: $"Güncel sürüm kullanılıyor (v{CurrentVersion}). GitHub'da henüz yayınlanmış bir sürüm paketi bulunmuyor.");
            }

            if (!resp.IsSuccessStatusCode)
            {
                return new UpdateCheckResult(
                    Success: false,
                    UpdateAvailable: false,
                    CurrentVersion,
                    LatestVersion: null,
                    ReleaseUrl: ReleasesPageUrl,
                    Message: $"GitHub sürüm kontrolü yanıt vermedi (HTTP {(int)resp.StatusCode}).");
            }

            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var tag = root.TryGetProperty("tag_name", out var tagProp) ? tagProp.GetString() : null;
            var htmlUrl = root.TryGetProperty("html_url", out var urlProp) ? urlProp.GetString() : ReleasesPageUrl;

            if (string.IsNullOrWhiteSpace(tag))
            {
                return new UpdateCheckResult(
                    Success: false,
                    UpdateAvailable: false,
                    CurrentVersion,
                    null,
                    ReleasesPageUrl,
                    "Sürüm bilgisi okunamadı.");
            }

            bool newer = IsNewerVersion(tag, CurrentVersion);
            var cleanTag = tag.Trim().TrimStart('v', 'V');
            var msg = newer
                ? $"Yeni sürüm mevcut: v{cleanTag} (Mevcut: v{CurrentVersion})"
                : $"En güncel sürümü kullanıyorsunuz (v{CurrentVersion}).";

            return new UpdateCheckResult(true, newer, CurrentVersion, cleanTag, htmlUrl, msg);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Sürüm kontrolü hatası: {ex.Message}");
            return new UpdateCheckResult(
                Success: false,
                UpdateAvailable: false,
                CurrentVersion,
                null,
                ReleasesPageUrl,
                $"Sürüm kontrolü yapılamadı: {ex.Message}");
        }
    }

    internal static bool IsNewerVersion(string? latestTag, string currentVersion)
    {
        if (!TryParseSemanticVersion(latestTag, out var latest)
            || !TryParseSemanticVersion(currentVersion, out var current))
            return false;

        return latest > current;
    }

    private static bool TryParseSemanticVersion(string? raw, out Version parsed)
    {
        parsed = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var clean = raw.Trim().TrimStart('v', 'V');
        var dashIdx = clean.IndexOf('-');
        if (dashIdx > 0)
            clean = clean[..dashIdx];

        if (Version.TryParse(clean, out var v) && v != null)
        {
            parsed = new Version(
                Math.Max(0, v.Major),
                Math.Max(0, v.Minor),
                Math.Max(0, v.Build));
            return true;
        }
        return false;
    }
}
