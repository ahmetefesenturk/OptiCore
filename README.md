# OptiCore v2.4 — Windows 11 Oyun, Geliştirici ve Ağ Optimizasyon Uygulaması

OptiCore; Windows 11 sisteminizi oyun ve oyun geliştirme (Unity, Unreal Engine, Visual Studio) için sade, güvenli ve **sıfır arka plan yükü** ilkesiyle hızlandırmak, ping/jitter değerlerini iyileştirmek, disk/RAM temizliği yapmak ve bozuk sistem dosyalarını onarmak için tasarlanmış tam yedekli bir masaüstü uygulamasıdır.

- **Aç → İncele / Optimize Et / Temizle → Kapat:** Sistem tepsisinde bekleme, sürekli arka plan taraması veya oyun kapanana kadar açık kalma mekanizması yoktur; pencere kapatıldığında uygulama tamamen sonlanır.

## Menüler ve Özellikler

1. **Genel Bakış**
   - İşlemci, ekran kartı, RAM, disk, ağ bağdaştırıcısı, ekran çözünürlüğü/Hz ve güç planını otomatik algılar (Intel/AMD/NVIDIA ve Laptop/Masaüstü uyumlu).
   - Uygulama açıkken **CPU, RAM, GPU ve Ping için canlı 60 sn sparkline grafikleri**, sıcaklık izleme (NVIDIA SMI + AMD/Intel WDDM D3DKMT + CPU ACPI/ThermalZone) ve **Optimizasyon Skoru (`0–100`)** sunar.
   - **Tek Tıkla Optimize Et (Dry-Run + Kanıt Raporu)**: Önce değişecek ayarları önizletir, ardından uygular ve öncesi/sonrası skor, boş RAM ve ping kanıt raporunu (`.html`/`.txt`) sunar.
   - **Donanım & BIOS Sağlığı**: RAM XMP/EXPO durumu, Resizable BAR (ReBAR/SAM) ve CPU mimarisi (Tek/Çift CCD X3D, Intel Hibrit P+E) denetimi.
   - **Oyun Öncesi Hazırla & `--prep-game`**: Tek tıkla Standby RAM, indirme duraklatma ve DNS temizliği (isteğe bağlı masaüstü kısayolu ile pencere açmadan 2 sn'de çalışır ve kapanır).
   - **Kalıcı Çalışma Profilleri**: `Oyun / Geliştirici / Dengeli` profilleri tamamen kalıcı sistem ayarlarını uygular.

2. **PC Hızlandır**
   - Anlık arama kutusu ve `Tümü / Güvenli / Orta / Gelişmiş / Aktif` filtre çubuğu.
   - **Güvenlik & Bellek** kartı (VBS/Bellek Bütünlüğü, Bellek Sıkıştırma, Sanal Bellek ve Hibernation durumunu salt okunur gösterir).
   - Nihai/Yüksek Performans güç planı, Core Parking kapatma, Windows Oyun Modu, Game DVR kapatma, Pencereli Oyun Optimizasyonu, Global `0.5 ms` Zamanlayıcı İsteği, Edge/Widgets arka plan kapatma, NTFS dosya erişim hızlandırma (`LastAccess` & `8.3`), USB/PCIe güç tasarrufu kapatma, Hibernation kapatma (Gelişmiş), HAGS, MMCSS oyun önceliği, `Win32PrioritySeparation`, görsel efektler, başlangıç gecikmesi, SSD için SysMain, gizlilik/telemetri ayarları ve telemetri zamanlı görevleri kapatma.

3. **İnternet & Ping**
   - Çoklu hedef Ping & Jitter ölçümü (20 paket), özel oyun sunucusu ekleme ve **Oyun Bölgeleri** (Frankfurt, Viyana, Londra, İrlanda, Paris, Stockholm) ping testi.
   - DNS hız karşılaştırması (Cloudflare, Google, Quad9, AdGuard ve mevcut DNS) ve **En Hızlısını Uygula**.
   - **Bufferbloat, MTU Uygula & IPv4/IPv6 Kontrol**: Test edilen en iyi MTU'yu yedekli şekilde tek tıkla uygular/geri alır, şifreli DNS (DoH) şablonlarını yapılandırır, IPv4/IPv6 sağlığını ölçer ve **Hop / Traceroute Teşhisi** ile modem/ISS/sunucu gecikmesini gösterir.
   - **Wi-Fi Analizörü & Kablosuz Optimizasyon**: Ethernet kullanmayanlar için DFS kanal / RSSI / bant uyarısı, komşu kanal yoğunluğu tarayıcısı, 15 sn modem spike testi, kayıtlı Wi-Fi profillerinde otomatik bağlan kontrolü, Wi-Fi güç tasarrufu kaldırma, geri alınabilir sürücü Roaming/güç ayarı ve arka plan tarama duraklatma desteği.
   - Ethernet EEE/Green Ethernet, Flow Control, Interrupt Moderation ve oyunlarınız için **QoS DSCP 46** paket önceliği ayarları.

4. **GPU & Oyunlar**
   - İşlem bazlı anlık GPU ve VRAM kullanımını listeler.
   - **Oyunlarım** listesi ve çoklu platform oyun tarayıcısı (**Steam, Epic Games, Riot Games, Xbox / GamePass**) ile oyunları Yüksek Performans GPU'ya ve QoS DSCP 46 listesine ekler.
   - NVIDIA / AMD / Intel sürücü önerileri, GPU MSI Mode, TDR zaman aşımı (`TdrDelay=10`), MPO düzeltmesi, Geliştirici Modu, Uzun Dosya Yolları ve Defender dışlama yönetimi.

5. **Temizlik, Disk Analizi & Uygulamalar**
   - **RAM ve Standby Bellek Temizleyici**, **Disk & Önbellek Temizliği** (`Prefetch` korunur, shader/dev önbellekleri varsayılan seçili değildir), **Windows Gereksiz Uygulamaları**, **Başlangıç Programları**, **Büyük Dosya Tarayıcı**, **İsteğe Bağlı Arka Plan Hizmetleri** ve **SSD Sağlığı & TRIM**.
   - **Disk Analizi**: Tüm diskleri tarar, klasör içi gezinme ve en büyük dosyalar görünümüyle güvenli şekilde Geri Dönüşüm Kutusuna taşıma sunar.
   - **Uygulamalar & Artık Temizliği**: Kurulu desktop ve Microsoft Store (`Appx`) uygulamalarını kaldırır; dosyaları silinmiş **hayalet kayıtları** temizler, inatçı uygulamaları zorla kaldırır ve `ProgramData`/`AppData`/`Program Files` içindeki kaldırılmış uygulama artıklarını güvenle Geri Dönüşüm Kutusuna taşır.

6. **Onarım**
   - Canlı günlük akışlı: **Tam Onarım (`SFC -> DISM -> SFC`)**, `sfc /scannow`, `DISM /RestoreHealth`, `chkdsk C: /scan`, Ağ Yığını Sıfırlama, Windows Update Bileşen Sıfırlama, Simge Önbelleği Yenileme ve Microsoft Store (`wsreset.exe`) sıfırlama.

7. **Ayarlar & Geri Al**
   - **Koyu / Açık Tema**, **Türkçe / İngilizce (TR / EN) Dil** ve uygulama içi modern Toast bildirimleri / özel onay diyalogları.
   - **İsteğe Bağlı Sürüm Kontrolü**: Yalnızca kullanıcı tıkladığında GitHub Releases üzerinden yeni sürüm kontrolü yapar.
   - Atomik (`AtomicFile`) korumalı `%ProgramData%\OptiCore\backup.json` yedeği, 2 MB günlük döndürme (`log.prev.txt`), profil dışa/içe aktarma (`.json`), **Tümünü Geri Al** ve runtime/winget denetimi.

## Tek Tıkla Optimizasyon Ne Yapar?

1. İlk değişiklikten önce Windows Sistem Geri Yükleme Noktası oluşturur.
2. Yalnızca **Güvenli** ve donanımınıza uygun **Orta** düzey ayarları uygular (**Gelişmiş** ayarlar asla otomatik uygulanmaz).
3. Arka plan Windows indirmelerini duraklatır ve DNS önbelleğini temizler.
4. RAM / Standby belleği ve güvenli geçici dosyaları temizler.
5. Yeniden başlatma gereken bir ayar uygulanmışsa özet penceresinde bildirir.

## Güvenlik ve Geri Alma

- Uygulama yönetici yetkisiyle çalışır ve her oturumda ilk değişiklik öncesinde otomatik olarak `OptiCore` adlı bir **Sistem Geri Yükleme Noktası** oluşturur.
- İstediğiniz zaman **Geri Al & Ayarlar → Tümünü Geri Al** üzerinden tüm değişiklikleri geri alabilirsiniz.

## Anti-Cheat, Antivirüs ve Shader Önbellek Güvenliği

- **Anti-Cheat ve Oyun Koruması**: OptiCore oyun belleklerine, çekirdek sürücülerine veya Vanguard (`vgc`), EasyAntiCheat, BattlEye, FACEIT, EA Anti-Cheat gibi servislere **asla yazma/öncelik/kırpma tutamacı (handle) açmaz**. Oyun öncesi hazırlık yalnızca Windows Standby bellek listesini boşaltır (`NtSetSystemInformation`), çalışan oyunlara dokunmaz.
- **ETW Ağ İzleyici**: Çekirdek ağ izleme oturumu (`OptiCoreNet`) yalnızca **İnternet & Ping** sekmesi açıkken çalışır; başka sekmeye geçtiğinizde veya pencereyi kapattığınızda otomatik durdurulur.
- **Shader & Geliştirici Önbellekleri**: DirectX (`D3DSCache`), NVIDIA (`DXCache`/`GLCache`), AMD (`DxCache`) ve Unity/Unreal geliştirici önbellekleri varsayılan olarak **işaretsizdir** ve Tek Tıkla Optimizasyon tarafından **asla silinmez**. Böylece oyunlarda ve Unreal/Unity projelerinde gereksiz yeniden shader derlemesi yaşanmaz.
- **Akıllı Filtreleme**: Sürüm yayınlamada dijital imza bulunmadığı için başka bilgisayarda ilk açılışta SmartScreen uyarısı çıkarsa *Ek bilgi → Yine de çalıştır* seçilebilir.
