<p align="center"><img src="docs/banner.png" alt="WinMaster Pro" width="100%"></p>

# WinMaster Pro

Windows 10 / 11 için bakım, onarım ve ayar merkezi: ince ayarlar, başlangıç analizi, onarım, temizlik, ağ, yazıcı, sürücü,
disk sağlığı, güvenlik denetimi ve sistem raporu tek uygulamada. Arayüz Türkçedir.

- **Şeffaf:** her ayarın tam kayıt defteri yolu, şu anki değeri ve Windows varsayılanı görünür.
- **Geri alınabilir:** kayıt defterine yazan her işlemden önce yedek alınır; silinen kullanıcı dosyaları Geri Dönüşüm Kutusu'na gider.
- **Sessizce bir şey yapmaz:** geri alınamayan işlemler onay ister; telemetri yoktur.

`.NET 8` · `WPF` · `WPF-UI` · `CommunityToolkit.Mvvm`

<p align="center"><img src="docs/ozellikler.png" alt="17 sekme" width="100%"></p>

## İndir ve çalıştır

1. [Releases](../../releases) sayfasından `WinMasterPro-v1.8.0-win-x64.zip` dosyasını indirin ve bir klasöre çıkarın.
2. `WinMasterPro.exe` dosyasını çalıştırın. Uygulama açılışta yönetici izni ister (HKLM, servisler, SFC/DISM ve geri yükleme noktası için zorunlu).

**Gereken:** Windows 10 / 11 (64 bit) ve [.NET 8 Masaüstü Çalışma Zamanı](https://dotnet.microsoft.com/download/dotnet/8.0)
(yüklü değilse uygulama ilk açılışta indirme sayfasını gösterir).

> Uygulama imzalı değildir; Windows SmartScreen ilk çalıştırmada "Windows kişisel bilgisayarınızı korudu" uyarısı gösterebilir.
> Kaynak kodu bu depodadır; isterseniz aşağıdaki adımlarla kendiniz derleyebilirsiniz.

## Kaynaktan derleme

**Gereken:** [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

- En kolayı: `derle-ve-calistir.bat` dosyasına çift tıklayın.
- Elle: `dotnet build WinMasterPro.csproj -c Release` ardından `bin\Release\net8.0-windows\WinMasterPro.exe`
- Visual Studio 2022: `WinMasterPro.sln` dosyasını açıp F5.

<!-- EKRAN GÖRÜNTÜLERİ: docs/ekran-goruntuleri klasörüne kendi ekran görüntülerinizi koyduktan sonra bu bloğun başındaki ve
     sonundaki yorum işaretlerini silin.

## Ekran görüntüleri

| Genel Bakış | Güvenlik Denetimi |
|---|---|
| ![Genel Bakış](docs/ekran-goruntuleri/01-genel-bakis.png) | ![Güvenlik Denetimi](docs/ekran-goruntuleri/02-guvenlik.png) |

| Disk & Depolama | Ağ & İnternet Merkezi |
|---|---|
| ![Disk](docs/ekran-goruntuleri/03-disk.png) | ![Ağ](docs/ekran-goruntuleri/04-ag.png) |
-->

## Sekmeler

| # | Sekme | Ne yapar |
|---|-------|----------|
| 1 | Genel Bakış & Yedekleme | Sistem özeti, hızlı sağlık taraması (disk, bellek, SMART, Defender, bekleyen yeniden başlatma, çökmeler), geri yükleme noktası, kayıt defteri yedek yöneticisi |
| 2 | Şeffaf Regedit & İnce Ayarlar | 59 ayar; kategori filtresi, arama, her kartta tam yol / şu anki değer / varsayılan, tek tıkla aç-kapat, "Regedit'te Aç" |
| 3 | Gizli Kodlar & Araçlar | 42 araç; "Şimdi Çalıştır", "Masaüstüne Kısayol Oluştur", "Komutu Kopyala" |
| 4 | Başlangıç & Fazlalık Analizcisi | Run anahtarları + Başlangıç klasörleri + Görev Zamanlayıcı + servisler; bozuk kayıtlar kırmızı, imzasızlar sarı; devre dışı bırak / sil |
| 5 | Hatalı Programlar & Onarım | Olay 1000/1002 kayıtları ve Türkçe teşhis; canlı terminalli SFC, DISM, ağ, Windows Update, simge önbelleği, chkdsk, Store onarımı |
| 6 | Debloat & Derin Temizlik | Store uygulamalarını kaldırma; geçici dosya, hata raporu, döküm, önbellek, Geri Dönüşüm Kutusu ve WinSxS temizliği |
| 7 | Ağ & İnternet Merkezi | İnternet hız testi (indirme, yükleme, gecikme, jitter), canlı ağ hızı, modem bilgileri (UPnP), bağdaştırıcılar, Wi-Fi (sinyal, kayıtlı ağlar ve parolaları, çevredeki ağlar), Bluetooth cihazları, ağdaki cihazlar, DNS değiştirme ve hız karşılaştırması, açık portlar, ping / tracert / nslookup |
| 8 | Çift Dosya & Resim Bulucu | İçeriğe göre çift dosya bulma (SHA-256), görsel parmak iziyle benzer resim bulma, en büyük dosyalar; seçilenler Geri Dönüşüm Kutusu'na taşınır |
| 9 | Yazıcı Merkezi | Sorun tespiti (servis, yazıcılar, kuyruk, USB), USB'de görünen ve tanınmayan aygıtlar, yazıcı ayarları ve durumu, işleri iptal etme, takılan kuyruğu zorla temizleme, tercihleri sıfırlama, yazdırma sistemini sıfırlama, hata kayıtları |
| 10 | Aygıtlar & Sürücüler | Tüm aygıtların denetimi (sürücüsüz, sorunlu, devre dışı, temel/eski sürücülü aygıtlar ve ne yapılacağı), Windows Update kataloğundan eksik sürücüleri bulma, indirme ve kurma, indirilen sürücü klasöründen kurma, kurulu sürücüleri yedekleme, aygıtı açma/kapama ve sürücüsünü yeniden kurma, donanım kimliğiyle üretici sürücüsü arama |
| 11 | Dosya Araçları | Gereksiz dosya tarayıcı (geçici/yedek artıkları, yarım indirmeler, eski günlükler, eski kurulum dosyaları, boş dosya ve klasörler; Geri Dönüşüm Kutusu'na), dosya düzenleyici (türe ya da tarihe göre klasörleme, önizleme, tek tıkla geri alma), dosya parçalayıcı (üzerine yazarak kalıcı silme, 1/3/7 geçiş), boş alanı silme |
| 12 | Kurulu Programlar | Kurulu tüm programlar kategorilere ayrılmış olarak: ne işe yaradığı, sürümü, yayıncısı, kurulum tarihi, boyutu, 32/64 bit, şu an çalışıp çalışmadığı; arama, son 30 günde kurulanlar, kaldırma, kurulum klasörünü açma, listeyi Excel'e (CSV) aktarma |
| 13 | Görünüm & Kilit Ekranı | Masaüstü arka planı (resim, yerleşim, düz renk), koyu tema ve saydamlık, ekranın kapanma ve uyku süreleri (prizde / pilde), ekran koruyucu, hareketsizlikte otomatik kilit, kilitliyken ekranın kapanma süresi, uyanınca parola sorma, kilit ekranı resmi, kilit ekranı bildirim / ipucu / bulanıklık ayarları |
| 14 | Disk & Depolama | Disk sağlığı (Windows'un değerlendirmesi, sıcaklık, SSD yıpranması, çalışma saati, düzeltilemeyen hatalar), sürücülerin doluluğu, "yerimi ne dolduruyor" analizi (klasör klasör içine girerek), hata taraması, iyileştirme (TRIM / birleştirme) |
| 15 | Güvenlik Denetimi | Tek taramada: antivirüs ve Defender durumu, güvenlik duvarı, UAC, Windows güncellemeleri, parolasız / konuk / yönetici hesapları, otomatik oturum açma, Uzak Masaüstü, SMB1, BitLocker, Secure Boot, TPM, geri yükleme koruması; 100 üzerinden puan, her bulguda ne yapılacağı ve ilgili ayar sayfası; hızlı virüs taraması, tanım güncelleme |
| 16 | Süreçler & Servisler | Çalışan programlar (bellek, işlemci, üretici, dosya yolu), sonlandırma; Windows servisleri dört grupta (kapatılması düşünülebilecekler, sonradan kurulanlar, çalışan, durmuş), başlat / durdur, başlangıç türünü değiştirme; kapatma zamanlayıcısı |
| 17 | Sistem Raporu | Bilgisayarın tam dökümü: donanım (işlemci, bellek modülleri, anakart, ekran kartı), Windows ve lisans durumu, diskler, ağ, güvenlik denetimi, sorunlu aygıtlar, kurulu programlar; tek HTML dosyası olarak Masaüstü'ne kaydedilir |

## Arayüz mantığı

Her sayfa kategorilere ayrılmıştır ve kategoriler kapalı gelir: önce yalnızca başlıkları görürsünüz.
Kategoriye tıklayınca içindeki öğelerin adları, öğeye tıklayınca ayrıntısı (açıklama, kayıt defteri yolu, düğmeler) açılır.
Her kategori ve öğenin yanında, işlemin bilgisayarın hangi bölümüyle ilgili olduğunu gösteren bir görsel bulunur.
Arama kutusuna yazdığınızda eşleşen kategoriler kendiliğinden açılır.

## Güvenlik ağları

- Her kayıt defteri değişikliğinden **önce** etkilenen değerlerin yedeği alınır:
  `%ProgramData%\WinMasterPro\Backups\*.json` (uygulama içinden geri yükleme) ve `*.reg` (çift tıklayarak geri alma).
- Silinen başlangıç kayıtları `Backups\Baslangic` altına yedeklenir.
- Geri alınamayan işlemler (uygulama kaldırma, dosya temizliği, kayıt silme) onay ister.
- Beklenmeyen hatalar `%ProgramData%\WinMasterPro\hata.log` dosyasına yazılır.

## Bilinmesi gerekenler

- **Etki sütunu tahminidir.** Görev Yöneticisi'nin ölçtüğü başlangıç etkisi dışarıya açık değildir; dosya boyutundan tahmin edilir.
- **İmza denetimi gömülü imzaya bakar**, sertifika zincirini doğrulamaz. Windows'un katalog imzalı kendi dosyaları
  "Windows bileşeni" olarak gösterilir.
- **HKCU ayarları, uygulamayı yükselten hesaba yazılır.** Standart kullanıcıyken başka bir yönetici hesabının
  parolasıyla yükseltirseniz HKCU ayarları o yönetici hesabına uygulanır.
- Bazı ayarlar sürüme bağlıdır; kartta gereken en düşük Windows yapı numarası belirtilir.
- **Hız testi** Cloudflare'in herkese açık sunucularına (speed.cloudflare.com) karşı yapılır; hızlı hatlarda birkaç yüz MB veri kullanabilir.
  Dış IP ve servis sağlayıcı bilgisi de aynı servisten sorgulanır.
- **Güvenlik taraması** bu bilgisayarın açık portlarını risk düzeyiyle listeler ve tek tıkla Windows Güvenlik Duvarı'nda engeller
  (kural adı "WinMasterPro Engel ..."; "Engeli Kaldır" ile silinir). Modemde UPnP ile açılmış port yönlendirmelerini listeler ve kaldırır,
  modemin açık servislerini yerel ağdan tarar. Modeme parola gönderilmez; elle girilmiş yönlendirmeler ve DMZ yalnızca modem arayüzünde görünür.
- **VPN:** etkin VPN bağdaştırıcıları, tam / bölünmüş tünel, kurulu VPN istemcileri, Windows'ta kayıtlı VPN bağlantıları (bağlan / kes)
  ve ağ geçidindeki cihazın kimliği (ör. Berqnet) gösterilir. Kendi istemcisiyle çalışan VPN'ler yalnızca durum olarak izlenir.
- **Yazıcı sorun tespiti** Windows'un aygıtı USB'de görüp görmediğini ayırt eder: hiç görünmüyorsa sorun kablo / port / yazıcıdadır,
  "sorunlu aygıt" olarak görünüyorsa sürücü eksiktir; sürücü Aygıtlar & Sürücüler sekmesinden aranıp kurulabilir.
  "Takılanları Zorla Temizle" TÜM yazıcıların bekleyen işlerini siler. Onarımların hiçbiri kurulu yazıcı ya da sürücü silmez.
- **Takılan yazdırma işleri:** "Takılanları Zorla Temizle" yazdırma servisini durdurur, durmuyorsa servisi sonlandırır, tüm kuyruk
  klasörlerini boşaltır, servisi başlatır ve kuyruğu yeniden sayar. İş hâlâ duruyorsa terminal nedenini yazar (işi gönderen program
  açık, iş yazıcının kendi belleğinde ya da yazıcı başka bir bilgisayarda paylaşılıyor).
- **Sürücü bulma** Windows Update kataloğunu kullanır; orada yalnızca üreticinin Microsoft'a gönderdiği temel sürücüler bulunur.
  Tarama yazılımı, mürekkep göstergesi gibi ekleri içeren tam paket üreticinin sitesindedir; "Üretici Sürücüsünü Ara" düğmesi
  aygıtın modeliyle aramayı tarayıcıda açar. İnternetten rastgele "sürücü indirici" programları kullanılmaz.
- **Ağdaki cihazları tanıma** tahmindir: açık servisler, NetBIOS adı, UPnP tanıtımı ve web arayüzü başlığına bakılır. Telefon ve
  tabletler kendini tanıtmaz. Başka bir bilgisayarın kurulum tarihi, kayıtlı sahibi ve oturum açan kullanıcısı yalnızca sizin
  kullanıcınız o bilgisayarda da yöneticiyse ve güvenlik duvarı izin veriyorsa okunur. Windows'un büyük sürüm güncellemeleri
  kurulum tarihini yeniler; "kayıtlı sahip" kurulumda yazılan addır, çoğu bilgisayarda genel bir değerdir.
- **Dosya parçalayıcı geri alınamaz.** Dosyanın üzerine rastgele veri yazar, adını ve tarihini bozar, sonra siler; iki kez onay ister.
  SSD ve USB belleklerde aygıt, üzerine yazılan veriyi başka bir hücreye yazabildiği için sonuç garanti değildir; kesin çözüm sürücü
  şifrelemesidir (BitLocker). Dosyanın buluttaki, yedekteki ya da e-postadaki kopyaları silinmez. Sürücü kökü, Windows, program
  klasörleri ve Masaüstü / Belgeler gibi ana klasörlerin kendisi parçalanamaz.
- **Dosya düzenleyici** yalnızca seçilen klasörün içindeki dosyaları taşır; alt klasörlere, kısayollara ve gizli dosyalara dokunmaz,
  hiçbir dosyanın üzerine yazmaz. Her düzenleme `%ProgramData%\WinMasterPro\Duzenleme` altına kaydedilir ve geri alınabilir.
- **Gereksiz dosya tarayıcı** kullanıcı klasörleri içindir; son 24 saatte değişen dosyaları ve yazılım projesi klasörlerini
  (bin, obj, node_modules, .git) atlar. Windows'un kendi geçici dosyaları Debloat sekmesindedir.
- **Kurulu programlarda** kategori ve "ne işe yarar" açıklaması programın adı ve yayıncısından tahmin edilir; tanınmayanlar
  "Diğer Programlar" grubuna düşer. "Çalışıyor" bilgisi, kurulum klasöründen çalışan bir süreç olup olmadığına bakar.
- **Görünüm & Kilit Ekranı:** arka plan ve ekran koruyucu o an oturum açmış kullanıcı için değişir; uygulama başka bir yönetici
  hesabının parolasıyla açıldıysa değişiklik o hesaba uygulanır. Otomatik kilit bilgisayar yeniden başlatılınca etkinleşir ve
  tüm kullanıcılar için geçerlidir. Kilit ekranı resmi Windows'un cihaz yönetimi anahtarıyla sabitlenir: Microsoft bunu Pro,
  Enterprise ve Education için belgeler, Home'da ve bazı Windows 11 yapılarında etkisiz kalabilir; sabitken Ayarlar'daki seçenek
  kilitlenir, "Sabitlemeyi Kaldır" geri alır. Uygulama parola ya da PIN'e dokunmaz; onlar Windows'un kendi sayfasından değişir.
- **Disk sağlığı** diskin kendi bildirdiği sayaçlardan okunur; bazı USB, RAID ve eski diskler sıcaklık ya da yıpranma bildirmez.
  "Sağlıklı" görünen disk de habersiz arızalanabilir. Yer analizi hiçbir şey silmez.
- **Güvenlik Denetimi yalnızca okur**, hiçbir ayarı kendisi değiştirmez. Puan, denetlenen ayarların ne kadarının yerinde olduğunu
  gösterir; virüs taramasının yerini tutmaz. Otomatik oturum açmada parolanın kendisi okunmaz, yalnızca kayıt defterinde açık
  durup durmadığına bakılır.
- **Süreçler & Servisler:** Windows'un çalışması için gereken süreçler sonlandırılamaz, gereken servisler değiştirilemez. Servis
  başlangıç türü değişmeden önce kayıt defteri yedeği alınır. "Kapatılması düşünülebilecek" servislerin her birinde ne zaman
  dokunulmaması gerektiği yazar; liste öneridir, uygulama kendiliğinden hiçbir servisi kapatmaz.
- **Sistem Raporu** hiçbir yere gönderilmez. İçinde bilgisayar adı, seri numarası, kullanıcı adı, IP / MAC adresleri ve kurulu
  programlar bulunur; ürün anahtarının yalnızca son 5 hanesi yazılır.
- **Buluttaki dosyalar** (OneDrive'da "yalnızca çevrimiçi") çift dosya taramasında okunmaz; okumak onları indirmeye başlatırdı.
- **Modem bilgileri** UPnP ile, parola gerekmeden okunur: marka, model, seri no, dış IP, bağlantı süresi, hattın en yüksek hızı.
  Modemde UPnP kapalıysa yalnızca adres, MAC ve gecikme görünür. SNR / hat zayıflaması gibi değerler markaya özeldir, okunmaz.
- **Wi-Fi bilgileri** `netsh wlan` çıktısından, Windows'un kendi dilindeki etiketlerle gelir. Kayıtlı ağların parolaları yalnızca siz
  "Ayrıntıları ve Parolayı Göster" düğmesine bastığınızda okunur ve hiçbir yere kaydedilmez.
- **Bluetooth:** klasik cihazlar bağlı/eşleşmiş durumuyla listelenir ve eşleşmeleri kaldırılabilir; Bluetooth LE cihazları yalnızca listelenir.
- **Benzer resimler** görsel parmak iziyle (dHash) bulunur; art arda çekilmiş çok benzer kareler de aynı kümeye düşebilir.
- Home sürümünde `gpedit.msc`, `secpol.msc`, `lusrmgr.msc` bulunmaz.

## Yeni ayar / araç eklemek

Kod değiştirmeye gerek yoktur: `Data/tweaks.json` ya da `Data/hidden_tools.json` dosyasına kayıt ekleyin.
Şema için `CLAUDE.md` dosyasına bakın.

## Klasör yapısı

```
Data/         tweaks.json, hidden_tools.json
Models/       veri sınıfları
Services/     RegistryTweakService, StartupScannerService, CrashDetectiveService,
              SystemRepairService, DebloatCleanerService, RestorePointService, SystemInfoService,
              NetworkInfoService, SpeedTestService, UpnpService, BluetoothService, SecurityService, PrinterService,
              DuplicateFinderService, ImageHashService
ViewModels/   9 sayfa + MainViewModel
Views/        9 sayfa (XAML)
Controls/     ExpanderCard, RevealPanel, AnimatedImage, TransitionContentControl (açılır kartlar ve canlandırmalar)
Converters/   dönüştürücüler
Assets/Images 48 bileşen görseli (exe içine gömülür)
```

## Lisans

[MIT](LICENSE) lisansıyla yayımlanmıştır: herkes ücretsiz kullanabilir, değiştirebilir ve dağıtabilir; yazılım "olduğu gibi" sunulur, garanti verilmez.
