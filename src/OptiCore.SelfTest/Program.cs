using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using OptiCore.Core.Infrastructure;
using OptiCore.Core.Services;
using OptiCore.Core.Tweaks;

namespace OptiCore.SelfTest;

internal static class Program
{
    private static async Task<int> Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        int passed = 0;
        int total = 0;

        try
        {
            Console.WriteLine("=== OptiCore SelfTest (Kapsamlı Salt Okunur Doğrulama) ===");

            // 1. SystemProfile
            total++;
            var profile = SystemProfiler.Collect();
            Console.WriteLine($"[1] CPU: {profile.CpuName} ({profile.CpuVendor}, {profile.CpuCores}C/{profile.CpuThreads}T, {profile.CpuMaxClockMhz} MHz)");
            if (!string.IsNullOrEmpty(profile.CpuArchitectureNote))
                Console.WriteLine($"    CPU Arch: {profile.CpuArchitectureNote}");
            Console.WriteLine($"    IsLaptop: {profile.IsLaptop}, RAM: {profile.TotalRamDisplay} ({profile.RamGeneration} {profile.RamSpeedMhz} MHz, XMP={profile.RamXmpLikelyEnabled})");
            Console.WriteLine($"    ReBAR: Enabled={profile.ResizableBarEnabled} ({profile.ResizableBarSizeMb} MB)");
            Console.WriteLine($"    OS: {profile.OsCaption} (Build {profile.OsBuild}), BIOS: {profile.BiosReleaseDate?.ToString("dd.MM.yyyy") ?? "-"}, SSD TRIM={profile.SsdTrimEnabled}");
            if (!string.IsNullOrEmpty(profile.AmdChipsetStatus))
                Console.WriteLine($"    AMD Chipset: {profile.AmdChipsetStatus}");
            Console.WriteLine($"    PowerPlan: {profile.ActivePowerPlanName} ({profile.ActivePowerPlanGuid})");
            Console.WriteLine($"    SystemDriveIsSsd: {profile.SystemDriveIsSsd}");
            foreach (var gpu in profile.Gpus)
                Console.WriteLine($"    GPU: {gpu.Name} [{gpu.Vendor}] VRAM={gpu.VramDisplay} Driver={gpu.DriverVersion} ({gpu.DriverDate?.ToString("dd.MM.yyyy") ?? "-"})");
            foreach (var disk in profile.Disks)
                Console.WriteLine($"    Disk: {disk.FriendlyName} [{disk.MediaType}] {disk.SizeDisplay}");
            if (profile.ActiveAdapter != null)
                Console.WriteLine($"    Network: {profile.ActiveAdapter.Name} ({profile.ActiveAdapter.SpeedDisplay}) DNS={string.Join(",", profile.ActiveAdapter.DnsServers)}");
            if (string.IsNullOrWhiteSpace(profile.CpuName))
                throw new InvalidOperationException("SystemProfiler CPU adı boş döndü.");
            passed++;

            // 2. GetState() for every tweak
            total++;
            Console.WriteLine($"\n[2] --- Tweak Durumları ({TweakCatalog.All.Count} ayar) ---");
            if (TweakCatalog.All.Count < 61)
                throw new InvalidOperationException($"Beklenen en az 61 ayar yerine {TweakCatalog.All.Count} bulundu.");
            foreach (var tweak in TweakCatalog.All)
            {
                var applicable = tweak.Applicable(profile);
                var state = tweak.GetState();
                Console.WriteLine($"  [{tweak.Category,-7}] [{tweak.Risk,-8}] Applicable={applicable,-5} State={state,-10} | {tweak.Id}: {tweak.Title}");
            }
            passed++;

            // 3. 5-ping test to 1.1.1.1
            total++;
            Console.WriteLine("\n[3] --- Ping Testi (1.1.1.1, 5 paket) ---");
            var pingRes = await PingTester.PingHostAsync("Cloudflare", "1.1.1.1", count: 5);
            Console.WriteLine($"  1.1.1.1 -> Avg={pingRes.AvgMs} ms, Min={pingRes.MinMs} ms, Max={pingRes.MaxMs} ms, Jitter={pingRes.JitterMs} ms, Loss={pingRes.LossPercent}%");
            passed++;

            // 4. DNS Benchmark
            total++;
            Console.WriteLine("\n[4] --- DNS Karşılaştırma (İlk 3) ---");
            var dnsResults = await PingTester.BenchmarkDnsAsync();
            foreach (var d in dnsResults.Take(3))
                Console.WriteLine($"  {d.ProviderName} ({d.PrimaryIp}): Reachable={d.Reachable}, Avg={d.AvgMs:F1} ms");
            if (dnsResults.Count == 0)
                throw new InvalidOperationException("DNS benchmark boş sonuç döndürdü.");
            passed++;

            // 5. EU Game Regions Ping
            total++;
            Console.WriteLine("\n[5] --- Avrupa Oyun Bölgeleri (2 paket) ---");
            var regionPings = await PingTester.RunGameRegionsSuiteAsync(count: 2);
            foreach (var r in regionPings)
                Console.WriteLine($"  {r.Label} ({r.Host}): Avg={r.AvgMs:F1} ms, Jitter={r.JitterMs:F1} ms, Loss={r.LossPercent:F0}%");
            if (regionPings.Count == 0)
                throw new InvalidOperationException("Oyun bölgesi ping listesi boş döndü.");
            passed++;

            // 6. GpuMonitor sample & Multi-platform game detection
            total++;
            Console.WriteLine("\n[6] --- GPU Örneklem & Çoklu Platform Oyun Tarama ---");
            var gpuSample = await GpuMonitor.SampleAsync();
            Console.WriteLine($"  Supported={gpuSample.Supported}, TotalGpu={gpuSample.TotalGpuPercent}%");
            foreach (var p in gpuSample.Processes.Take(5))
                Console.WriteLine($"    PID={p.Pid} {p.ProcessName}: GPU={p.GpuPercent}%, VRAM={p.DedicatedVramMb} MB");
            var installedGames = GpuMonitor.DetectAllInstalledGames();
            var byPlatform = installedGames.GroupBy(g => g.Platform).Select(g => $"{g.Key}={g.Count()}");
            Console.WriteLine($"  Bulunan oyun adayı ({installedGames.Count}): {(installedGames.Count > 0 ? string.Join(", ", byPlatform) : "Yok")}");
            passed++;

            // 7. DiskCleaner scan only
            total++;
            Console.WriteLine("\n[7] --- Disk Temizlik Taraması ---");
            var diskScan = await DiskCleaner.ScanAsync();
            foreach (var cat in diskScan)
                Console.WriteLine($"  {cat.Title}: {cat.SizeDisplay} ({cat.FileCount} dosya) [Varsayılan={cat.IsSelected}]");
            if (diskScan.Any(c => c.Id is "dx-cache" or "nv-cache" or "amd-cache" or "dev-caches" && c.IsSelected))
                throw new InvalidOperationException("Güvenlik hatası: Shader/Dev önbelleği varsayılan seçili geldi.");
            passed++;

            // 8. BloatwareCleanerService scan only
            total++;
            Console.WriteLine("\n[8] --- Windows Gereksiz Uygulamalar Taraması ---");
            var bloatItems = await BloatwareCleanerService.ScanInstalledAsync();
            Console.WriteLine($"  Kaldırılabilir katalogda bulunan: {bloatItems.Count} ({bloatItems.Count(b => b.Recommended)} önerilen)");
            foreach (var b in bloatItems.Take(10))
                Console.WriteLine($"    [{(b.Recommended ? "Önerilen" : "İsteğe Bağlı")}] {b.DisplayName} ({b.PackageName})");
            passed++;

            // 9. StartupManager list
            total++;
            Console.WriteLine("\n[9] --- Başlangıç Programları ---");
            var startups = StartupManager.GetStartupEntries();
            Console.WriteLine($"  Toplam: {startups.Count} öğe");
            foreach (var s in startups.Take(6))
                Console.WriteLine($"    [{(s.IsEnabled ? "Açık" : "Kapalı")}] {s.Name} ({s.Location})");
            passed++;

            // 10. GlobalMemoryStatusEx
            total++;
            Console.WriteLine("\n[10] --- Bellek Durumu ---");
            var mem = MemoryCleaner.GetMemoryStatus();
            Console.WriteLine($"  RAM: {mem.UsedGb:F2}/{mem.TotalGb:F2} GB (Boş: {mem.AvailableGb:F2} GB, Kullanım: %{mem.UsedPercent})");
            passed++;

            // 11. SystemHealthService
            total++;
            Console.WriteLine("\n[11] --- Sistem Sağlığı (VBS/HVCI/PageFile/Hibernation) ---");
            var health = SystemHealthService.Collect();
            Console.WriteLine($"  VBS={health.VbsEnabled}, HVCI={health.HvciMemoryIntegrityEnabled}, MemCompression={health.MemoryCompressionEnabled}, PageFile={health.PageFileUsedMb}/{health.PageFileAllocatedMb} MB, Hibernation={health.HibernationEnabled}");
            passed++;

            // 12. StorageHealthService
            total++;
            Console.WriteLine("\n[12] --- Disk Sağlığı ---");
            foreach (var d in StorageHealthService.GetDiskHealth(profile))
                Console.WriteLine($"  {d.Name} [{d.MediaType}] Health={d.HealthStatus} Wear={d.WearDisplay} Temp={d.TempDisplay}");
            passed++;

            // 13. StatusService checklist evaluation
            total++;
            Console.WriteLine("\n[13] --- Genel Bakış Kontrol Listesi (StatusService) ---");
            var checklist = await StatusService.EvaluateAsync(profile, null, gpuSample, diskScan);
            foreach (var item in checklist)
                Console.WriteLine($"  [{(item.IsOk ? "OK   " : "UYARI")}] {item.Title} — {item.Detail}");
            if (checklist.Count == 0)
                throw new InvalidOperationException("StatusService boş kontrol listesi döndürdü.");
            passed++;

            // 14. NetworkDiagnostics (MTU + IPv4/IPv6)
            total++;
            Console.WriteLine("\n[14] --- MTU & IPv4/IPv6 Sağlık Testi ---");
            var mtu = await NetworkDiagnostics.FindOptimalMtuAsync();
            Console.WriteLine($"  {mtu.SummaryText}");
            var ipHealth = await NetworkDiagnostics.CheckIpStackHealthAsync();
            Console.WriteLine($"  {ipHealth.SummaryText}");
            passed++;

            // 15. RuntimeCheckService & Repair tool presence
            total++;
            Console.WriteLine("\n[15] --- Oyun Runtime & Onarım Araçları Kontrolü ---");
            var rt = RuntimeCheckService.CheckInstalledRuntimes();
            Console.WriteLine($"  VC++ x64={rt.HasVcRedistX64} ({rt.VcX64Version}), VC++ x86={rt.HasVcRedistX86} ({rt.VcX86Version}), DirectX9={rt.HasDirectX9}, winget={rt.WingetAvailable}");
            foreach (var exe in new[] { "sfc.exe", "DISM.exe", "WSReset.exe", "ipconfig.exe", "netsh.exe", "rstrui.exe" })
            {
                var p = Path.Combine(Environment.SystemDirectory, exe);
                Console.WriteLine($"  System32\\{exe}: {File.Exists(p)}");
            }
            var repVol = ProcessRunner.RunPowerShellSync("(Get-Command Repair-Volume -ErrorAction SilentlyContinue) -ne $null", 10000);
            Console.WriteLine($"  Repair-Volume cmdlet: {repVol.StdOut.Trim()}");
            passed++;

            // 16. DisplayInfo, TimerResolution & Profile Export roundtrip (temp file)
            total++;
            Console.WriteLine("\n[16] --- Ekran, Zamanlayıcı & Profil Dışa Aktarım Testi ---");
            var disp = DisplayInfoService.GetDisplayInfo();
            Console.WriteLine($"  Ekran: {disp.SummaryText}, CanIncreaseHz={disp.CanIncreaseHz}");
            Console.WriteLine($"  Zamanlayıcı Çözünürlüğü: {TimerResolutionService.GetCurrentResolutionMs()} ms");
            var tempJson = Path.Combine(Path.GetTempPath(), $"OptiCore-SelfTest-{Guid.NewGuid():N}.json");
            try
            {
                var exported = ProfilePortabilityService.ExportProfile(tempJson, profile);
                var loaded = JsonSerializer.Deserialize<OptiCoreExportProfile>(File.ReadAllText(tempJson));
                if (loaded == null || loaded.AppliedTweakIds.Count != exported.AppliedTweakIds.Count)
                    throw new InvalidOperationException("Profil JSON doğrulaması başarısız.");
                Console.WriteLine($"  Profil JSON dışa aktarım OK ({exported.AppliedTweakIds.Count} aktif ayar)");
            }
            finally
            {
                if (File.Exists(tempJson)) File.Delete(tempJson);
            }
            passed++;

            // 17. ThermalMonitorService
            total++;
            Console.WriteLine("\n[17] --- CPU & GPU Termal & Saat İzleme ---");
            var thermal = ThermalMonitorService.Sample();
            Console.WriteLine($"  Available={thermal.Available}, GPU={thermal.GpuTempC}°C [{thermal.GpuSource ?? "-"}], CPU={thermal.CpuTempC}°C [{thermal.CpuSource ?? "-"}], Clock={thermal.GpuClockMhz} MHz, Power={thermal.GpuPowerWatts} W, Hot={thermal.IsHot}, Throttling={thermal.IsThrottlingRisk}");
            ThermalMonitorService.Shutdown();
            passed++;

            // 18. LargeFileScannerService
            total++;
            Console.WriteLine("\n[18] --- Büyük Dosya Taraması (Kullanıcı Klasörü 200 MB+) ---");
            var largeFiles = await LargeFileScannerService.ScanAsync(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), 200L * 1024 * 1024, maxResults: 5);
            Console.WriteLine($"  Bulunan büyük dosya (ilk 5 gösteriliyor): {largeFiles.Count}");
            foreach (var lf in largeFiles)
                Console.WriteLine($"    {lf.FileName} — {lf.SizeDisplay} ({lf.FolderPath})");
            passed++;

            // 19. ServiceAuditService
            total++;
            Console.WriteLine("\n[19] --- İsteğe Bağlı Arka Plan Hizmetleri Taraması ---");
            var optServices = ServiceAuditService.ScanOptionalServices();
            Console.WriteLine($"  Katalogdaki hizmet sayısı: {optServices.Count} ({optServices.Count(s => s.CanSetManual)} Otomatik)");
            foreach (var sv in optServices.Take(8))
                Console.WriteLine($"    {sv.ServiceName} ({sv.DisplayName}): {sv.StartModeDisplay} / {sv.StatusDisplay}");
            passed++;

            // 20. DiskAnalyzerService
            total++;
            Console.WriteLine("\n[20] --- Disk Analizi Servisi ---");
            var drives = DiskAnalyzerService.GetAvailableDrives();
            if (drives.Count == 0)
                throw new InvalidOperationException("Hiç disk bulunamadı.");
            foreach (var d in drives)
                Console.WriteLine($"  Disk: {d.DisplayTitle} [{d.DriveFormat}] {d.UsageSummary} ({d.PercentText})");
            var downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            if (!DiskAnalyzerService.IsProtectedSystemPath(@"C:\Windows") || !DiskAnalyzerService.IsProtectedSystemPath(@"C:\")
                || DiskAnalyzerService.IsProtectedSystemPath(Path.Combine(downloads, "test.zip")))
                throw new InvalidOperationException("Korunan sistem yolu kontrolü beklenen sonucu vermedi.");
            if (Directory.Exists(downloads))
            {
                var dlScan = await DiskAnalyzerService.ScanFolderAsync(downloads);
                Console.WriteLine($"  Downloads tarandı: {dlScan.RootNode.SizeDisplay} ({dlScan.TotalFiles} dosya, {dlScan.Elapsed.TotalMilliseconds:F0} ms)");
                foreach (var child in dlScan.RootNode.Children.Take(3))
                    Console.WriteLine($"    {child.Name} [{child.TypeLabel}] — {child.SizeDisplay} ({child.PercentDisplay})");
            }
            passed++;

            // 21. AppUninstallerService (Salt okunur kurulu + hayalet kayıt taraması)
            total++;
            Console.WriteLine("\n[21] --- Uygulama & Hayalet Kayıt Tarama ---");
            var installedApps = AppUninstallerService.ScanInstalledAndGhostApps();
            Console.WriteLine($"  Toplam kayıt: {installedApps.Count} (Kurulu: {installedApps.Count(a => a.Kind == AppEntryKind.Installed)}, Hayalet: {installedApps.Count(a => a.Kind == AppEntryKind.GhostRegistry)}, Korumalı: {installedApps.Count(a => a.IsProtected)})");
            passed++;

            // 22. WifiOptimizerService (Salt okunur Wi-Fi teşhis & profil sayısı)
            total++;
            Console.WriteLine("\n[22] --- Wi-Fi Analizörü & Kayıtlı Profiller ---");
            var wifiInfo = WifiOptimizerService.GetActiveWifiInfo();
            var wifiProfiles = WifiOptimizerService.GetSavedProfiles();
            Console.WriteLine(wifiInfo.Connected
                ? $"  Bağlı: {wifiInfo.Ssid} [{wifiInfo.WifiGeneration}, {wifiInfo.Band}, Kanal {wifiInfo.Channel}{(wifiInfo.IsDfsChannel ? " DFS" : "")}, %{wifiInfo.SignalPercent}, {wifiInfo.RssiDbm} dBm, RSC={wifiInfo.RscEnabled}, AutoConfig={wifiInfo.AutoConfigEnabled}], Kayıtlı Profil: {wifiProfiles.Count}"
                : $"  Wi-Fi bağlı değil (Kayıtlı Profil: {wifiProfiles.Count})");
            passed++;

            // 23. TroubleshooterService & DiagnosticBundleService (Salt okunur olay günlüğü & log okuma)
            total++;
            Console.WriteLine("\n[23] --- Sorun Dedektifi & Tanılama Günlüğü ---");
            var report = await TroubleshooterService.ScanSystemErrorsAsync(hoursBack: 24);
            var recentSuspects = TroubleshooterService.GetSuspectsForSymptom(TroubleshootSymptom.RecentChanges);
            var logLines = DiagnosticBundleService.ReadRecentLogLines(20);
            Console.WriteLine($"  {report.SummaryText} (Şüpheli listesi: {recentSuspects.Count}, Son log satırı: {logLines.Count})");
            passed++;

            Console.WriteLine($"\nSelfTest başarıyla tamamlandı: {passed}/{total} kontrol geçti.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"SelfTest HATASI ({passed}/{total} geçti): {ex}");
            return 1;
        }
    }
}
