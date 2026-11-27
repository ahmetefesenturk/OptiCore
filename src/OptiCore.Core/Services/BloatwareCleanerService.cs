using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OptiCore.Core.Infrastructure;

namespace OptiCore.Core.Services;

public sealed class BloatwareAppItem
{
    public string PackageName { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string Description { get; init; } = "";
    public bool Recommended { get; init; }
    public string CategoryLabel => Recommended ? "Önerilen" : "İsteğe Bağlı";
    public bool IsSelected { get; set; }
}

public sealed record BloatwareRemoveResult(int RemovedCount, int FailedCount, List<string> Errors);

/// <summary>
/// Curated, safe cleaner for Windows 10/11 preinstalled bloatware apps.
/// System frameworks, Microsoft Store, GPU control panels, codecs, GamingServices,
/// and user-installed apps are never included in the catalog.
/// </summary>
public static class BloatwareCleanerService
{
    private sealed record CatalogEntry(
        string PackageName,
        string DisplayName,
        string Description,
        bool Recommended);

    private static readonly CatalogEntry[] Catalog =
    [
        // Recommended (safe preinstalled Windows bloatware)
        new("Clipchamp.Clipchamp", "Clipchamp (Video Düzenleyici)",
            "Windows ile gelen video düzenleme uygulaması; ihtiyaç halinde Microsoft Store'dan geri yüklenebilir.", true),
        new("Microsoft.BingNews", "Microsoft Haberler (Bing News)",
            "Arka planda haber akışı çeken uygulama; ihtiyaç halinde Microsoft Store'dan geri yüklenebilir.", true),
        new("Microsoft.BingWeather", "MSN Hava Durumu",
            "Windows varsayılan hava durumu uygulaması; ihtiyaç halinde Microsoft Store'dan geri yüklenebilir.", true),
        new("Microsoft.BingSearch", "Bing Web Arama Eklentisi",
            "Windows Başlat aramasına Bing web sonuçları ekleyen paket; ihtiyaç halinde Microsoft Store'dan geri yüklenebilir.", true),
        new("Microsoft.BingFinance", "MSN Finans",
            "Borsa ve finans takip uygulaması; ihtiyaç halinde Microsoft Store'dan geri yüklenebilir.", true),
        new("Microsoft.BingSports", "MSN Spor",
            "Spor haberleri ve skor uygulaması; ihtiyaç halinde Microsoft Store'dan geri yüklenebilir.", true),
        new("Microsoft.GetHelp", "Yardım Al (Get Help)",
            "Microsoft destek yönlendirme aracı; ihtiyaç halinde Microsoft Store'dan geri yüklenebilir.", true),
        new("Microsoft.Getstarted", "Windows İpuçları (Tips)",
            "Windows başlangıç ipuçları ve tanıtım uygulaması; ihtiyaç halinde Microsoft Store'dan geri yüklenebilir.", true),
        new("Microsoft.WindowsFeedbackHub", "Geri Bildirim Merkezi",
            "Microsoft'a hata ve telemetri geri bildirimi gönderen uygulama; ihtiyaç halinde Microsoft Store'dan geri yüklenebilir.", true),
        new("Microsoft.MicrosoftOfficeHub", "Microsoft 365 (Office Hub)",
            "Office abonelik tanıtım ve başlatıcı uygulaması (kurulu Office programlarınızı silmez); Store'dan geri yüklenebilir.", true),
        new("Microsoft.OutlookForWindows", "Yeni Outlook",
            "Windows 11 ile otomatik yüklenen web tabanlı Outlook istemcisi; ihtiyaç halinde Microsoft Store'dan geri yüklenebilir.", true),
        new("Microsoft.PowerAutomateDesktop", "Power Automate Desktop",
            "Kullanılmıyorsa gereksiz yer kaplayan masaüstü otomasyon aracı; Microsoft Store'dan geri yüklenebilir.", true),
        new("MicrosoftCorporationII.QuickAssist", "Hızlı Yardım (Quick Assist)",
            "Uzaktan masaüstü yardım uygulaması; ihtiyaç halinde Microsoft Store'dan geri yüklenebilir.", true),
        new("Microsoft.Windows.DevHome", "Windows Dev Home",
            "Windows geliştirici pano uygulaması (geliştirme araçlarınızı etkilemez); Store'dan geri yüklenebilir.", true),
        new("Microsoft.MicrosoftSolitaireCollection", "Microsoft Solitaire",
            "Reklamlı klasik kart oyunları paketi; ihtiyaç halinde Microsoft Store'dan geri yüklenebilir.", true),
        new("Microsoft.Copilot", "Microsoft Copilot",
            "Windows yerleşik yapay zeka asistan paketi; ihtiyaç halinde Microsoft Store'dan geri yüklenebilir.", true),
        new("Microsoft.549981C3F5F10", "Cortana",
            "Eski Windows sesli asistan paketi; ihtiyaç halinde Microsoft Store'dan geri yüklenebilir.", true),
        new("Microsoft.People", "Kişiler (People)",
            "Eski kişiler rehberi uygulaması; ihtiyaç halinde Microsoft Store'dan geri yüklenebilir.", true),
        new("Microsoft.WindowsMaps", "Haritalar (Maps)",
            "Çevrimdışı harita verisi tutabilen Windows Haritalar uygulaması; Store'dan geri yüklenebilir.", true),
        new("Microsoft.MixedReality.Portal", "Karma Gerçeklik Portalı",
            "VR/WMR başlıkları için portal (VR kullanmıyorsanız gereksizdir); Store'dan geri yüklenebilir.", true),
        new("Microsoft.SkypeApp", "Skype",
            "Windows ile gelen Skype uygulaması; ihtiyaç halinde Microsoft Store'dan geri yüklenebilir.", true),
        new("MSTeams", "Microsoft Teams",
            "Windows ile hazır gelen Teams istemcisi; ihtiyaç halinde Microsoft Store'dan geri yüklenebilir.", true),
        new("Microsoft.Todos", "Microsoft To Do",
            "Yapılacaklar listesi uygulaması; ihtiyaç halinde Microsoft Store'dan geri yüklenebilir.", true),
        new("Microsoft.YourPhone", "Telefon Bağlantısı (Phone Link)",
            "Telefonla bildirim/çağrı eşitleme hizmeti (kullanmıyorsanız arka plan yükünü azaltır); Store'dan geri yüklenebilir.", true),
        new("MicrosoftWindows.CrossDevice", "Cihazlar Arası Deneyim",
            "Telefon ve cihaz senkronizasyonu yardımcı paketi; ihtiyaç halinde Microsoft Store'dan geri yüklenebilir.", true),
        new("MicrosoftWindows.Client.WebExperience", "Windows Widget Paketi",
            "Görev çubuğu haber ve widget paneli altyapısı; ihtiyaç halinde Microsoft Store'dan geri yüklenebilir.", true),

        // Optional (useful built-in tools / Xbox overlays — unchecked by default)
        new("Microsoft.MicrosoftStickyNotes", "Yapışkan Notlar (Sticky Notes)",
            "Masaüstü yapışkan notlar uygulaması; kullanmıyorsanız kaldırabilir veya Store'dan geri yükleyebilirsiniz.", false),
        new("Microsoft.WindowsAlarms", "Saat & Alarmlar",
            "Windows saat, alarm ve zamanlayıcı uygulaması; ihtiyaç halinde Microsoft Store'dan geri yüklenebilir.", false),
        new("Microsoft.WindowsSoundRecorder", "Ses Kaydedici",
            "Basit mikrofon ses kayıt uygulaması; ihtiyaç halinde Microsoft Store'dan geri yüklenebilir.", false),
        new("Microsoft.ZuneMusic", "Medya Oynatıcı (Media Player)",
            "Windows yerleşik ses ve video oynatıcısı; ihtiyaç halinde Microsoft Store'dan geri yüklenebilir.", false),
        new("Microsoft.ZuneVideo", "Filmler ve TV",
            "Windows yerleşik video oynatıcısı; ihtiyaç halinde Microsoft Store'dan geri yüklenebilir.", false),
        new("Microsoft.WindowsCamera", "Windows Kamera",
            "Web kamerası test ve kayıt uygulaması; ihtiyaç halinde Microsoft Store'dan geri yüklenebilir.", false),
        new("Microsoft.WindowsCommunicationsApps", "Posta ve Takvim",
            "Eski yerleşik e-posta ve takvim uygulaması; ihtiyaç halinde Microsoft Store'dan geri yüklenebilir.", false),
        new("Microsoft.XboxGamingOverlay", "Xbox Game Bar (Win+G)",
            "Win+G oyun arayüzü ve ekran kaydı; kullanıyorsanız kaldırmayın (Microsoft Store'dan geri yüklenebilir).", false),
        new("Microsoft.GamingApp", "Xbox Uygulaması",
            "PC Game Pass ve Microsoft Store oyun başlatıcısı; Game Pass kullanıyorsanız kaldırmayın (Store'dan geri yüklenebilir).", false)
    ];

    public static async Task<List<BloatwareAppItem>> ScanInstalledAsync(CancellationToken ct = default)
    {
        var res = await ProcessRunner.RunPowerShellAsync(
            "(Get-AppxPackage | Where-Object { -not $_.IsFramework -and -not $_.NonRemovable }).Name",
            null,
            ct,
            timeoutMs: 30000).ConfigureAwait(false);

        var installed = new HashSet<string>(
            res.StdOut.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim())
                .Where(s => s.Length > 0),
            StringComparer.OrdinalIgnoreCase);

        return Catalog
            .Where(c => installed.Contains(c.PackageName))
            .OrderByDescending(c => c.Recommended)
            .ThenBy(c => c.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .Select(c => new BloatwareAppItem
            {
                PackageName = c.PackageName,
                DisplayName = c.DisplayName,
                Description = c.Description,
                Recommended = c.Recommended,
                IsSelected = c.Recommended
            })
            .ToList();
    }

    public static async Task<BloatwareRemoveResult> RemoveSelectedAsync(
        IEnumerable<BloatwareAppItem> items,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        var targets = items.Where(i => i.IsSelected).ToList();
        if (targets.Count == 0)
            return new BloatwareRemoveResult(0, 0, new List<string>());

        RestorePointService.EnsureSessionRestorePoint(out _);

        int removed = 0;
        int failed = 0;
        var errors = new List<string>();

        foreach (var item in targets)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report($"Kaldırılıyor: {item.DisplayName}");

            try
            {
                var escaped = item.PackageName.Replace("'", "''");
                var script = $@"
$n = '{escaped}'
Get-AppxPackage -Name $n -ErrorAction SilentlyContinue | Remove-AppxPackage -ErrorAction SilentlyContinue
Get-AppxPackage -AllUsers -Name $n -ErrorAction SilentlyContinue | Remove-AppxPackage -AllUsers -ErrorAction SilentlyContinue
Get-AppxProvisionedPackage -Online -ErrorAction SilentlyContinue | Where-Object {{ $_.DisplayName -eq $n }} | Remove-AppxProvisionedPackage -Online -ErrorAction SilentlyContinue | Out-Null
if (Get-AppxPackage -Name $n -ErrorAction SilentlyContinue) {{ Write-Output 'STILL_INSTALLED' }} else {{ Write-Output 'REMOVED' }}";

                var res = await ProcessRunner.RunPowerShellAsync(script, null, ct, timeoutMs: 45000).ConfigureAwait(false);
                if (res.StdOut.Contains("REMOVED", StringComparison.Ordinal))
                {
                    removed++;
                }
                else
                {
                    failed++;
                    errors.Add($"{item.DisplayName}: Windows kaldırmaya izin vermedi.");
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                failed++;
                errors.Add($"{item.DisplayName}: {ex.Message}");
            }
        }

        AppLogger.Info($"Bloatware temizliği tamamlandı: {removed} kaldırıldı, {failed} başarısız.");
        return new BloatwareRemoveResult(removed, failed, errors);
    }
}
