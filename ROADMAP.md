# OptiCore v2.2 Geliştirme Yol Haritası

## Tasarım İlkesi (On-Demand / Sıfır Arka Plan Yükü)
- OptiCore **"aç → incele / optimize et / temizle → kapat"** mantığıyla çalışır.
- Sistem tepsisinde bekleme, sürekli arka plan taraması veya oyun kapanana kadar açık kalma mekanizması **bulunmaz**; kullanıcı pencereyi kapattığında uygulama tamamen kapanır.
- Canlı grafikler, sıcaklık sensörü ve ağ izleme gibi özellikler **yalnızca pencere açıkken** çalışır ve kapanışta kaynakları temiz şekilde serbest bırakır.

---

## Faz 1 — Altyapı, Güvenilirlik ve Hata Düzeltmeleri
- [x] **Atomik dosya yazımı:** `src/OptiCore.Core/Infrastructure/BackupStore.cs` ve `src/OptiCore.Core/Infrastructure/SettingsStore.cs` içinde geçici dosya (`.tmp`) üzerinden atomik değiştirme ile elektrik kesintisi/çökme anında `backup.json` ve `settings.json` bozulmasını önle.
- [x] **Log döndürme (Log Rotation):** `src/OptiCore.Core/Infrastructure/AppLogger.cs` içine boyut sınırı ekle (ör. 2 MB üzeri `log.prev.txt` olarak arşivle).
- [x] **Modüler tweak kataloğu:** 1326 satırlık `src/OptiCore.Core/Tweaks/TweakCatalog.cs` dosyasını `TweakCatalog.All` API uyumluluğunu koruyarak kategori bazlı dosyalara böl:
  - `PcTweaks.cs`
  - `PrivacyTweaks.cs`
  - `NetworkTweaks.cs`
  - `GpuTweaks.cs`
  - `DevTweaks.cs`
- [x] **SelfTest bulgularını düzelt:**
  - `src/OptiCore.Core/Services/SystemHealthService.cs` içinde boş dönen `ReadMemoryCompression()` okumasını düzelt.
  - `priv-sched-tasks` durumunun `State=Unknown` dönmesini güvenilir fallback ile düzelt.
- [x] **Birim testleri (`src/OptiCore.Tests`):** `xUnit` projesi ekleyip `BackupStore`, `RegistryHelper`, `DiskAnalyzerService` ve `TweakCatalog` tutarlılık testlerini yaz.
- [x] **Doğrulama & Commit:** `dotnet build OptiCore.slnx -c Release`, `dotnet test`, `OptiCore.SelfTest` (20/20), ardından commit & `git push`.

---

## Faz 2 — Arka Plan / Sürekli Çalışan Özelliklerin Temizlenmesi
- [ ] **Sistem tepsisini kaldır:** `src/OptiCore.App/Infrastructure/TrayIconHelper.cs` dosyasını, `MainWindow.xaml` içindeki *"Tepsiye Küçült"* butonunu, `SettingsView.xaml` içindeki *"Kapatınca sistem tepsisine küçült"* seçeneğini ve `SettingsStore.MinimizeToTrayEnabled` ayarını kaldır; `X`'e basıldığında uygulama tamamen çıksın.
- [ ] **Otomatik arka plan taramalarını kaldır:** `OverviewView.xaml` içindeki *"Otomatik oyun hızlandırma"* (`AutoGameBoostEnabled`), `CleanupView.xaml` içindeki *"Otomatik temizle (boş RAM %20 altı)"* (`AutoRamCleanEnabled`) ve `MainWindow.xaml.cs` içindeki ilgili arka plan kontrol döngülerini kaldır.
- [ ] **`Oyun Oturumu` → `Oyun Öncesi Hazırla`:** Sürekli açık kalmayı gerektiren `0.5 ms` oturum zamanlayıcısı yerine, tek tıkla **Standby RAM temizle + arka plan indirmelerini duraklat + DNS önbelleğini temizle** adımlarını uygulayıp oyuna geçmeye hazır hale getiren tek seferlik aksiyon (`GameBoostService`) yap.
- [ ] **Kalıcı çalışma profilleri:** `WorkProfileService` (`Oyun / Geliştirici / Dengeli`) tamamen kalıcı sistem ayarlarını uygulayacak şekilde güncelle (açık oturum bağımlılığı olmadan).
- [ ] **Dokümantasyon & Doğrulama:** `README.md` ve `OptiCore.SelfTest` kontrollerini güncelle, derle, test et, commit & `git push`.

---

## Faz 3 — Yeni Özellikler (Yalnızca Uygulama Açıkken)
- [ ] **Canlı mini grafikler (Sparklines):** Genel Bakış ekranında yalnızca uygulama açıkken son 60 saniyenin CPU, RAM, GPU ve Ping grafiğini saf hafif WPF (`Polyline`/`Canvas`) ile çiz.
- [ ] **CPU + AMD / Intel / NVIDIA sıcaklık izleme:** `src/OptiCore.Core/Services/ThermalMonitorService.cs` içine CPU sıcaklığı ve NVIDIA dışındaki GPU üreticileri (AMD / Intel) için destek ekle; uygulama kapanırken sensör kaynaklarını temiz kapat.
- [ ] **Çoklu platform oyun tarayıcı:** `src/OptiCore.Core/Services/GpuMonitor.cs` ve `GpuGamesView` içinde Steam'e ek olarak **Epic Games, Riot Games ve Xbox/GamePass** oyunlarını da algılayıp Yüksek Performans GPU + QoS DSCP 46 listesine ekle.
- [ ] **Ayar arama & risk/durum filtresi:** `PcTweaksView` ve diğer ayar listelerine anlık arama kutusu ile `Tümü / Güvenli / Orta / Gelişmiş / Aktif` filtreleri ekle.
- [ ] **Doğrulama & Commit:** Derleme, `dotnet test`, `OptiCore.SelfTest`, ardından commit & `git push`.

---

## Faz 4 — Modern Arayüz (UI/UX) ve İsteğe Bağlı Güncelleme
- [ ] **Uygulama içi Toast ve özel diyaloglar:** Klasik `MessageBox.Show` pencerelerini koyu temayla uyumlu özel onay diyalogları ve bildirim (Toast) sistemiyle değiştir.
- [ ] **Tema ve dil desteği:** Koyu / Açık tema ile Türkçe / İngilizce (TR / EN) dil altyapısı ve Ayarlar sayfasından seçim.
- [ ] **İsteğe bağlı sürüm kontrolü:** Ayarlar sayfasında yalnızca kullanıcı bastığında GitHub Releases (`ahmetefesenturk/OptiCore`) üzerinden yeni sürüm kontrol eden buton ekle (arka planda otomatik istek atmaz).
- [ ] **Sürüm `v2.2` yayını:** Sürüm etiketini güncelle, self-contained `publish` çıktısını doğrula, commit & `git push`.

---

## Proje & Repo Bilgisi
- **Çalışma Klasörü:** `C:\Dev\OptiCore`
- **GitHub Remote:** `https://github.com/ahmetefesenturk/OptiCore.git` (`main`)
- **Hedef Framework:** `.NET 10` (`net10.0-windows`)
