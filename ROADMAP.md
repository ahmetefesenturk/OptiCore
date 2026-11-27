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
- [x] **Sistem tepsisini kaldır:** `src/OptiCore.App/Infrastructure/TrayIconHelper.cs` dosyasını, `MainWindow.xaml` içindeki *"Tepsiye Küçült"* butonunu, `SettingsView.xaml` içindeki *"Kapatınca sistem tepsisine küçült"* seçeneğini ve `SettingsStore.MinimizeToTrayEnabled` ayarını kaldır; `X`'e basıldığında uygulama tamamen çıksın.
- [x] **Otomatik arka plan taramalarını kaldır:** `OverviewView.xaml` içindeki *"Otomatik oyun hızlandırma"* (`AutoGameBoostEnabled`), `CleanupView.xaml` içindeki *"Otomatik temizle (boş RAM %20 altı)"* (`AutoRamCleanEnabled`) ve `MainWindow.xaml.cs` içindeki ilgili arka plan kontrol döngülerini kaldır.
- [x] **`Oyun Oturumu` → `Oyun Öncesi Hazırla`:** Sürekli açık kalmayı gerektiren `0.5 ms` oturum zamanlayıcısı yerine, tek tıkla **Standby RAM temizle + arka plan indirmelerini duraklat + DNS önbelleğini temizle** adımlarını uygulayıp oyuna geçmeye hazır hale getiren tek seferlik aksiyon (`GameBoostService`) yap.
- [x] **Kalıcı çalışma profilleri:** `WorkProfileService` (`Oyun / Geliştirici / Dengeli`) tamamen kalıcı sistem ayarlarını uygulayacak şekilde güncelle (açık oturum bağımlılığı olmadan).
- [x] **Dokümantasyon & Doğrulama:** `README.md` ve `OptiCore.SelfTest` kontrollerini güncelle, derle, test et, commit & `git push`.

---

## Faz 3 — Yeni Özellikler (Yalnızca Uygulama Açıkken)
- [x] **Canlı mini grafikler (Sparklines):** Genel Bakış ekranında yalnızca uygulama açıkken son 60 saniyenin CPU, RAM, GPU ve Ping grafiğini saf hafif WPF (`Polyline`/`Canvas`) ile çiz.
- [x] **CPU + AMD / Intel / NVIDIA sıcaklık izleme:** `src/OptiCore.Core/Services/ThermalMonitorService.cs` içine CPU sıcaklığı ve NVIDIA dışındaki GPU üreticileri (AMD / Intel) için destek ekle; uygulama kapanırken sensör kaynaklarını temiz kapat.
- [x] **Çoklu platform oyun tarayıcı:** `src/OptiCore.Core/Services/GpuMonitor.cs` ve `GpuGamesView` içinde Steam'e ek olarak **Epic Games, Riot Games ve Xbox/GamePass** oyunlarını da algılayıp Yüksek Performans GPU + QoS DSCP 46 listesine ekle.
- [x] **Ayar arama & risk/durum filtresi:** `PcTweaksView` ve diğer ayar listelerine anlık arama kutusu ile `Tümü / Güvenli / Orta / Gelişmiş / Aktif` filtreleri ekle.
- [x] **Doğrulama & Commit:** Derleme, `dotnet test`, `OptiCore.SelfTest`, ardından commit & `git push`.

---

## Faz 4 — Modern Arayüz (UI/UX) ve İsteğe Bağlı Güncelleme
- [x] **Uygulama içi Toast ve özel diyaloglar:** Klasik `MessageBox.Show` pencerelerini koyu temayla uyumlu özel onay diyalogları ve bildirim (Toast) sistemiyle değiştir.
- [x] **Tema ve dil desteği:** Koyu / Açık tema ile Türkçe / İngilizce (TR / EN) dil altyapısı ve Ayarlar sayfasından seçim.
- [x] **İsteğe bağlı sürüm kontrolü:** Ayarlar sayfasında yalnızca kullanıcı bastığında GitHub Releases (`ahmetefesenturk/OptiCore`) üzerinden yeni sürüm kontrol eden buton ekle (arka planda otomatik istek atmaz).
- [x] **Sürüm `v2.2` yayını:** Sürüm etiketini güncelle, self-contained `publish` çıktısını doğrula, commit & `git push`.

---

## Faz 5 (v2.3 — S++ Sıfır Risk + Güvenli Paket & Uygulama/Artık Kaldırıcı)
- [x] **Donanım & BIOS Teşhisleri:** RAM XMP/EXPO hız kontrolü, Resizable BAR (ReBAR/SAM) kontrolü ve CPU mimari notu (Tek/Çift CCD X3D, Intel Hibrit P+E).
- [x] **Güvenli Giriş Ayarları:** Fare ivmelenmesi kapatma (`pc-mouse-raw`) ve klavye tekrar gecikmesi/hızı (`pc-keyboard-fast`).
- [x] **Güvenli Ağ S++:** Optimal MTU tek tıkla uygula/geri al, şifreli DNS (DoH) desteği, Hop / Traceroute teşhisi ve IPv4/IPv6 sağlık kontrolü.
- [x] **Dry-Run, Kanıt Raporu & CLI:** *Tek Tıkla Optimize Et* öncesi Dry-Run önizleme, öncesi/sonrası `.html`/`.txt` kanıt raporu ve `--prep-game` masaüstü kısayol modu.
- [x] **Uygulamalar & Artık Temizliği (`AppsView`):** Kurulu / Store (Appx) / Hayalet kayıt tespiti, inatçı uygulama zorla kaldırma ve kaldırılmış programların klasör artıklarını Geri Dönüşüm Kutusuna taşıma.
- [x] **%100 TR/EN Tweak Çevirisi & CI/CD:** Tüm 50 ayar için `TweakLocalizer` ve `.github/workflows/release.yml` otomatik release akışı.

---

## Faz 6 (v2.4 — Wi-Fi & Kablosuz Oyuncu Optimizasyon Paketi)
- [x] **Wi-Fi Analizörü & Teşhis (`WifiOptimizerService`):** Canlı bant/kanal/DFS/RSSI analizi, komşu kanal yoğunluğu & en sakin kanal önerisi, 15 sn modem spike dedektörü ve kayıtlı Wi-Fi profil otomatik bağlan yönetimi.
- [x] **Tam Geri Alınabilir Wi-Fi Ayarları:** Windows güç planında Wi-Fi maksimum performans (`net-wifi-power-max`, Güvenli), sürücü Roaming & güç tasarrufu (`net-wifi-roam-power`, Orta, tam kayıt defteri + sürücü yedeği) ve arka plan ağ taraması duraklatma (`net-wifi-bgscan-off`, Orta, tam geri alınabilir).

---

## Proje & Repo Bilgisi
- **Çalışma Klasörü:** `C:\Dev\OptiCore`
- **GitHub Remote:** `https://github.com/ahmetefesenturk/OptiCore.git` (`main`)
- **Hedef Framework:** `.NET 10` (`net10.0-windows`)
