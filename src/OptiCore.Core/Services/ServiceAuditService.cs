using System;
using System.Collections.Generic;
using System.Linq;
using System.ServiceProcess;
using Microsoft.Win32;
using OptiCore.Core.Infrastructure;
using OptiCore.Core.Tweaks;

namespace OptiCore.Core.Services;

public sealed class OptionalServiceItem
{
    public string ServiceName { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string Description { get; init; } = "";
    public int StartMode { get; init; }
    public string StartModeDisplay => StartMode switch
    {
        2 => "Otomatik",
        3 => "Elle",
        4 => "Devre Dışı",
        _ => "Bilinmiyor"
    };
    public string StatusDisplay { get; init; } = "";
    public bool CanSetManual => StartMode == 2;
    public string ActionButtonText => StartMode == 2 ? "Elle Yap" : "Otomatik Yap";
}

public static class ServiceAuditService
{
    private static readonly Dictionary<string, (string Title, string Desc)> ExactCatalog = new(StringComparer.OrdinalIgnoreCase)
    {
        ["MapsBroker"] = ("İndirilen Haritalar Yöneticisi", "Windows Haritalar çevrimdışı harita güncelleme hizmeti; kullanmıyorsanız Elle moduna alınabilir."),
        ["Spooler"] = ("Yazdırma Biriktiricisi (Print Spooler)", "Yazıcı ve sanal PDF yazdırma kuyruğunu yönetir; hiç yazıcı kullanmıyorsanız Elle yapılabilir."),
        ["Fax"] = ("Windows Faks Hizmeti", "Faks gönderme/alma hizmeti; ihtiyaç yoksa Elle modunda durabilir."),
        ["RemoteRegistry"] = ("Uzaktan Kayıt Defteri", "Ağ üzerinden kayıt defteri erişimi sağlar; ev kullanıcıları için Elle veya kapalı kalması güvenlidir."),
        ["RetailDemo"] = ("Perakende Demo Hizmeti", "Mağaza teşhir cihazları içindir; normal bilgisayarda gereksizdir."),
        ["WMPNetworkSvc"] = ("Media Player Ağ Paylaşımı", "Windows Media Player medya paylaşım hizmeti; kullanılmıyorsa Elle yapılabilir."),
        ["WerSvc"] = ("Windows Hata Raporlama", "Çökme raporlarını işleyen hizmet; yalnızca gerektiğinde başlaması için Elle yapılabilir."),
        ["edgeupdate"] = ("Microsoft Edge Güncelleyici", "Edge'in arka plan güncelleme hizmeti; Edge açıkken yine güncellenir."),
        ["edgeupdatem"] = ("Microsoft Edge Güncelleyici (Elle)", "Edge bakım güncelleme hizmeti; Elle modunda güvenle kalabilir."),
        ["gupdate"] = ("Google Güncelleyici (gupdate)", "Chrome arka plan güncelleyicisi; Chrome açıldığında zaten güncellenir."),
        ["gupdatem"] = ("Google Güncelleyici (Elle)", "Chrome yardımcı güncelleyici hizmeti."),
        ["AdobeARMservice"] = ("Adobe Acrobat Güncelleyici", "Adobe Reader/Acrobat arka plan güncelleyicisi; açılış yükünü azaltmak için Elle yapılabilir."),
        ["MozillaMaintenance"] = ("Mozilla Bakım Hizmeti", "Firefox sessiz güncelleme hizmeti; Elle modunda güvenle kalabilir."),
        ["BraveElevationService"] = ("Brave Güncelleme Yükseltme Hizmeti", "Brave tarayıcı arka plan güncelleme hizmeti; Elle moduna alınabilir."),
        ["XblAuthManager"] = ("Xbox Live Kimlik Doğrulama", "Xbox girişi gerektiğinde otomatik başlar; açılışta sürekli açık kalması gerekmez."),
        ["XblGameSave"] = ("Xbox Live Oyun Kaydı", "Xbox bulut kayıt eşitlemesi; oyun başlatıldığında otomatik devreye girer."),
        ["XboxNetApiSvc"] = ("Xbox Live Ağ Hizmeti", "Xbox ağ özellikleri için gerektiğinde otomatik başlar."),
        ["XboxGipSvc"] = ("Xbox Aksesuar Yönetimi", "Xbox kontrolcüsü bağlı değilken Elle modunda bekleyebilir.")
    };

    private static (string Title, string Desc)? MatchCatalog(string serviceName, string displayName)
    {
        if (ExactCatalog.TryGetValue(serviceName, out var exact))
            return exact;

        if (serviceName.StartsWith("GoogleUpdaterService", StringComparison.OrdinalIgnoreCase)
            || serviceName.StartsWith("GoogleUpdaterInternalService", StringComparison.OrdinalIgnoreCase))
        {
            return (displayName, "Google Chrome arka plan güncelleyici hizmeti; yalnızca gerektiğinde çalışması için Elle moduna alınabilir.");
        }

        return null;
    }

    public static List<OptionalServiceItem> ScanOptionalServices()
    {
        var list = new List<OptionalServiceItem>();
        ServiceController[] services;
        try { services = ServiceController.GetServices(); }
        catch { return list; }

        foreach (var sc in services)
        {
            try
            {
                var match = MatchCatalog(sc.ServiceName, sc.DisplayName);
                if (match == null) continue;

                int startMode = ReadStartMode(sc.ServiceName);
                if (startMode <= 0) continue;

                list.Add(new OptionalServiceItem
                {
                    ServiceName = sc.ServiceName,
                    DisplayName = match.Value.Title,
                    Description = match.Value.Desc,
                    StartMode = startMode,
                    StatusDisplay = sc.Status == ServiceControllerStatus.Running ? "Çalışıyor" : "Durduruldu"
                });
            }
            catch { }
            finally
            {
                sc.Dispose();
            }
        }

        return list
            .OrderBy(s => s.StartMode == 2 ? 0 : 1)
            .ThenBy(s => s.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public static void ToggleManualMode(string serviceName, bool setManual)
    {
        var origStart = ReadStartMode(serviceName);
        if (origStart > 0)
            BackupStore.EnsureCustomBackup("opt-svc-" + serviceName, origStart.ToString(), serviceName, "İsteğe bağlı hizmet");

        var modeArg = setManual ? "demand" : "auto";
        var res = ProcessRunner.RunSync("sc.exe", $"config \"{serviceName}\" start= {modeArg}", 15000);
        if (res.ExitCode != 0)
            throw new InvalidOperationException($"'{serviceName}' hizmeti güncellenemedi (Çıkış kodu: {res.ExitCode}).");

        if (setManual)
        {
            try { ServiceHelper.StopService(serviceName); } catch { }
        }
        AppLogger.Info($"İsteğe bağlı hizmet güncellendi: {serviceName} -> {modeArg}");
    }

    private static int ReadStartMode(string serviceName)
    {
        try
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = hklm.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{serviceName}", false);
            var val = key?.GetValue("Start");
            return val != null ? Convert.ToInt32(val) : -1;
        }
        catch
        {
            return -1;
        }
    }
}
