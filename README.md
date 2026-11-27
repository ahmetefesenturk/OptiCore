# OptiCore — Windows 11 Oyun, Geliştirici ve Ağ Optimizasyon Uygulaması

OptiCore; Windows 11 sisteminizi oyun ve oyun geliştirme (Unity, Unreal Engine, Visual Studio) için sade ve güvenli biçimde hızlandırmak, ping/jitter değerlerini iyileştirmek, arka plan RAM/GPU/internet yükünü azaltmak ve bozuk sistem dosyalarını onarmak için tasarlanmış tam yedekli bir masaüstü uygulamasıdır.

## Menüler ve Özellikler

1. **Genel Bakış**
   - İşlemci, ekran kartı, RAM, disk, ağ bağdaştırıcısı, ekran çözünürlüğü/Hz ve güç planını otomatik algılar (Intel/AMD/NVIDIA ve Laptop/Masaüstü uyumlu).
   - Anlık CPU, RAM, GPU, ping göstergeleri ile **Optimizasyon Skoru (`0–100`)** sunar.
   - **Tek Tıkla Optimize Et** butonu ile tek seferde güvenli optimizasyonları uygular.
   - **Oyun Oturumu / Oturumu Bitir** ve **Otomatik oyun hızlandırma** ile kayıtlı oyunlarınız açıldığında RAM temizler, arka plan Windows indirmelerini duraklatır ve oturum sırasında `0.5 ms` yüksek hassasiyetli zamanlayıcıyı etkinleştirir.
   - **Sistem Durumu** kontrol listesinde ekranınızın desteklediği en yüksek Hz değerinde çalışıp çalışmadığını da denetler.

2. **PC Hızlandır**
   - **Güvenlik & Bellek** kartı (VBS/Bellek Bütünlüğü, Sanal Bellek ve Hibernation durumunu salt okunur gösterir).
   - Nihai/Yüksek Performans güç planı, Core Parking kapatma, Windows Oyun Modu, Game DVR kapatma, Pencereli Oyun Optimizasyonu, Global `0.5 ms` Zamanlayıcı İsteği, Edge/Widgets arka plan kapatma, NTFS dosya erişim hızlandırma (`LastAccess` & `8.3`), USB/PCIe güç tasarrufu kapatma, Hibernation kapatma (Gelişmiş), HAGS, MMCSS oyun önceliği, `Win32PrioritySeparation`, görsel efektler, başlangıç gecikmesi, SSD için SysMain, gizlilik/telemetri ayarları ve telemetri zamanlı görevleri kapatma.
   - Her ayarın yanında `?` bilgi baloncuğu, risk rozeti (**Güvenli**, **Orta**, **Gelişmiş**) ve tek tıkla aç/kapa anahtarı bulunur.

3. **İnternet & Ping**
   - Çoklu hedef Ping & Jitter ölçümü (20 paket), özel oyun sunucusu ekleme ve **Oyun Bölgeleri** (Frankfurt, Viyana, Londra, İrlanda, Paris, Stockholm) ping testi.
   - DNS hız karşılaştırması (Cloudflare, Google, Quad9, AdGuard ve mevcut DNS) ve **En Hızlısını Uygula**.
   - **Bufferbloat & MTU**: İndirme yükü altında ping sıçraması testi ve parçalanmasız en iyi MTU bulucu.
   - **Ping'i İyileştir** butonu ile öncesi/sonrası karşılaştırmalı ağ optimizasyonu.
   - Anlık işlem bazlı ağ kullanımı tablosu ile gereksiz arka plan işlemlerini **Durdur** veya güvenlik duvarı üzerinden **Engelle**.
   - **Arka Plan İndirmelerini Durdur**: Teslim İyileştirme (`DoSvc`), `BITS` hizmetlerini durdurur ve Windows Update'i 7 gün duraklatır (geri alınabilir).
   - Ethernet için EEE/Green Ethernet, Flow Control, Interrupt Moderation ve oyunlarınız için **QoS DSCP 46** paket önceliği ayarları.

4. **GPU & Oyunlar**
   - İşlem bazlı anlık GPU ve VRAM kullanımını listeler; gereksiz arka plan uygulamalarını sonlandırabilir veya Güç Tasarrufu GPU'suna atayabilirsiniz.
   - **Oyunlarım** listesi ve otomatik **Steam oyun algılama** ile oyunları Yüksek Performans GPU'suna sabitler.
   - Ekran kartı üreticisine (NVIDIA / AMD / Intel) özel sürücü ayar önerilerini gösterir.
   - GPU MSI Mode (Düşük Kesme Gecikmesi), GPU TDR zaman aşımı (`TdrDelay=10`), MPO düzeltmesi, Geliştirici Modu, Uzun Dosya Yolları ve proje klasörleri için Defender dışlama yönetimi sunar.

5. **Temizlik**
   - **RAM ve Standby Bellek Temizleyici**: Çalışma kümelerini kırpar ve Windows Standby bellek listelerini boşaltır; isteğe bağlı %20 altı otomatik temizleme desteği içerir.
   - **Disk Temizliği**: Kullanıcı/Windows temp, Windows Update indirme önbelleği, DirectX/NVIDIA/AMD shader önbellekleri, çökme dökümleri, WER hata raporları, Discord önbelleği, tarayıcı önbelleği (şifre/çereze dokunmaz), geliştirici önbellekleri (NuGet/npm/Unity/Unreal), küçük resim önbelleği, Teslim İyileştirme önbelleği ve Geri Dönüşüm Kutusunu tarar ve temizler (`Prefetch` klasörüne dokunulmaz).
   - **Başlangıç Programları Yöneticisi**: Görev Yöneticisi ile uyumlu şekilde başlangıç uygulamalarını açıp kapatır.
   - **SSD Sağlığı & TRIM**: Disk sağlık, aşınma ve sıcaklık bilgisini gösterir; tek tıkla `C:` sürücüsünde TRIM çalıştırır.

6. **Onarım**
   - Canlı günlük akışlı: **Tam Onarım (`SFC -> DISM -> SFC`)**, `sfc /scannow`, `DISM /RestoreHealth`, `chkdsk C: /scan`, Ağ Yığını Sıfırlama, Windows Update Bileşen Sıfırlama, Simge Önbelleği Yenileme ve Microsoft Store (`wsreset.exe`) sıfırlama araçları.

7. **Geri Al & Ayarlar**
   - Yapılan her kayıt defteri, hizmet ve sistem değişikliğinin **ilk orijinal değerini** `%ProgramData%\OptiCore\backup.json` dosyasında saklar.
   - **Profili Dışa/İçe Aktar (`.json`)**: Ayar profilinizi başka bir bilgisayara taşıyın veya yedekleyin.
   - **Oyun Runtime & Güncellik Kontrolü**: VC++ 2015–2022 (x64/x86) ve DirectX Runtime durumunu denetler; `winget` ile güncellenebilir paketleri tarayıp isteğe bağlı günceller.
   - **Sistem Tepsisi**: Kapatınca tepsiye küçültme ve sağ tık menüsüyle arka planda sessiz çalışma.
   - **Tümünü Geri Al** ile her şeyi tek tıkla eski haline döndürebilir, yeni sistem geri yükleme noktası oluşturabilir, Windows Sistem Geri Yükleme'yi (`rstrui.exe`) ve işlem günlüğünü (`%ProgramData%\OptiCore\log.txt`) açabilirsiniz.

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

- **Anti-Cheat ve Oyun Koruması**: OptiCore oyun belleklerine, çekirdek sürücülerine veya Vanguard (`vgc`), EasyAntiCheat, BattlEye, FACEIT, EA Anti-Cheat gibi servislere **asla yazma/öncelik/kırpma tutamacı (handle) açmaz**. Oyun oturumu ve otomatik RAM temizleme yalnızca Windows Standby bellek listesini boşaltır (`NtSetSystemInformation`), çalışan oyunlara dokunmaz.
- **ETW Ağ İzleyici**: Çekirdek ağ izleme oturumu (`OptiCoreNet`) yalnızca **İnternet & Ping** sekmesi açıkken çalışır; başka sekmeye geçtiğinizde, tepsiye küçülttüğünüzde veya Oyun Oturumu başlattığınızda otomatik durdurulur.
- **Shader & Geliştirici Önbellekleri**: DirectX (`D3DSCache`), NVIDIA (`DXCache`/`GLCache`), AMD (`DxCache`) ve Unity/Unreal geliştirici önbellekleri varsayılan olarak **işaretsizdir** ve Tek Tıkla Optimizasyon tarafından **asla silinmez**. Böylece oyunlarda ve Unreal/Unity projelerinde gereksiz yeniden shader derlemesi yaşanmaz.
- **Akıllı Filtreleme**: Sürüm yayınlamada dijital imza bulunmadığı için başka bilgisayarda ilk açılışta SmartScreen uyarısı çıkarsa *Ek bilgi → Yine de çalıştır* seçilebilir.
