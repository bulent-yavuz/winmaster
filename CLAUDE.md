# WinMaster Pro - Mimari Kurallar

> Not: Proje oluşturulurken oturumda bir CLAUDE.md bulunamadı. Bu dosya, kodun fiilen uyduğu
> kuralları belgeler; kendi kurallarınız farklıysa bu dosyayı güncelleyin, kod buna göre uyarlanır.

## Teknoloji
- .NET 8, WPF (`net8.0-windows`, x64), C# 12, `Nullable` açık.
- Arayüz: WPF-UI (Fluent, koyu tema). MVVM: CommunityToolkit.Mvvm (`[ObservableProperty]`, `[RelayCommand]`).
- Sistem erişimi: `Microsoft.Win32.Registry`, `System.Management` (WMI), `System.ServiceProcess.ServiceController`,
  `System.Diagnostics.Eventing.Reader`.
- Uygulama `app.manifest` ile **yönetici** olarak çalışır.

## Katmanlar (bağımlılık yönü yalnızca aşağı doğru)
```
Views (XAML)  →  ViewModels  →  Services  →  Models
                                    ↑
                                Data/*.json
```
- **Models/** - Düz veri sınıfları. İş mantığı yok. Arayüzde değişen alanlar `ObservableObject`.
- **Services/** - Tüm Windows erişimi burada. WPF türlerine (Window, MessageBox, Dispatcher) BAĞIMLI OLMAZ.
  Uzun işler `Task` döndürür, canlı çıktı `Action<string>` ile aktarılır, iptal `CancellationToken` ile yapılır.
- **ViewModels/** - Durum + komutlar. Kayıt defterine / dosya sistemine doğrudan dokunmaz, servis çağırır.
  Onay pencereleri yalnızca `Dialogs` üzerinden açılır.
- **Views/** - Yalnızca XAML + boş code-behind. Mantık yok; her şey bağlama (binding) ile.
- **Controls/** - Yeniden kullanılan denetimler: `ExpanderCard` (açılır kart), `RevealPanel` (canlandırmalı açılma),
  `TransitionContentControl` (sayfa geçişi). Canlandırmalar bu denetimlerin kodundadır, XAML'e dağıtılmaz.
- **Converters/** - Değer dönüştürücüler ve ekli davranışlar.
- **Assets/Images/** - Bileşen görselleri (PNG, exe içine gömülü). Kodda yalnızca anahtarları kullanılır (ör. `"islemci"`).

## Arayüz kuralları
1. **Önce yalnızca başlıklar:** Her sayfa kategorilere ayrılır ve kategoriler KAPALI gelir. Kullanıcı kategoriye
   tıklayınca öğelerin başlıkları, öğeye tıklayınca ayrıntısı açılır. Ayrıntı (açıklama, yol, düğmeler) başlıkta gösterilmez.
2. **Her iş bir kategoridedir:** Ayarlar, araçlar, başlangıç kayıtları, onarımlar ve temizlik alanları türüne göre
   gruplanır. Kategorisiz, düz liste eklenmez. Tüm sayfalar aynı `GroupViewModel<T>` + `ExpanderCard` yapısını kullanır.
3. **Her kategori ve öğenin görseli vardır:** Görsel, işlemin bilgisayarın hangi bölümüyle ilgili olduğunu gösterir
   (işlemci, disk, ağ, ekran kartı, fare, klavye...). JSON'da `image` alanı, kodda `Image` anahtarıdır.
4. **Her geçiş canlandırılır:** Kart açılıp kapanması, ok dönüşü, üzerine gelme, kartların belirmesi ve sekme değişimi.
   Sayfa başlığında ve açılan her kategorinin tepesinde o konunun büyük, canlı görseli (`AnimatedImage`) durur.
5. **Sık kullanılan tek eylem başlıkta durur** (anahtar, "Çalıştır", "Kaldır" kutusu); diğer eylemler ayrıntının içindedir.

## Dış bağlantılar
Uygulama yalnızca kullanıcı bir düğmeye bastığında dışarı çıkar ve yalnızca şuralara:
- `speed.cloudflare.com` - hız testi (`/__down`, `/__up`) ve dış IP / servis sağlayıcı bilgisi (`/meta`).
- Yerel ağ - UPnP (SSDP çoklu yayın + modemin tanım dosyası), ping taraması, DNS sunucularına tek sorgu.
- Ağ geçidi (modem / güvenlik duvarı) - açık servis taraması ve yönetim sayfasının başlığı. Modeme parola GÖNDERİLMEZ.
- Yerel ağdaki cihazlar - tanımlama için kısa port yoklaması, NetBIOS ad sorgusu (UDP 137), web arayüzü başlığı; kullanıcı
  isterse tek bir bilgisayara uzak WMI sorgusu (geçerli Windows oturumuyla; parola sorulmaz, saklanmaz).
- Windows Update / Microsoft Update - sürücü arama, indirme ve kurma (Windows Update Agent üzerinden; uygulama kendisi dosya indirmez).
- `bing.com` araması - "Üretici Sürücüsünü Ara" ve programlardaki "İnternette Ara" düğmeleriyle yalnızca tarayıcıda açılır.
- `grc.com/shieldsup` - yalnızca kullanıcı düğmeye basınca tarayıcıda açılır; uygulama bu siteyle konuşmaz.
Başka bir sunucuya veri gönderilmez; telemetri yoktur. Yeni bir dış adres eklenecekse buraya yazılır.

## Denetim, süreç ve rapor sayfaları
- **Güvenlik Denetimi salt okunurdur.** `SecurityAuditService` hiçbir ayar yazmaz; bulgular `DiagnosisItem` olarak döner ve
  düzeltme için Windows'un ilgili sayfası açılır. Parola, anahtar gibi gizli değerler OKUNMAZ (yalnızca var olup olmadığına bakılır).
- Değerlendirme kuralları saf işlevlerdedir ve Linux'ta sınanır: `DiskService.Build`, `SecurityAuditService.DecodeProductState`,
  `SecurityAuditService.Score`, `ProcessService.Classify`, `ReportService.BuildHtml`. Eşik değiştirilecekse buradan değiştirilir.
- Sonlandırılamayan süreçler `ProcessService.Critical`, değiştirilemeyen servisler `ProcessService.ProtectedServices`
  listesindedir; arayüz bu listeleri aşan bir yol sunmaz. Servis önerileri `Advisories` tablosundadır.
- Rapor HTML'i tek dosyadır, dış kaynak (betik, yazı tipi, resim) içermez ve her değer `WebUtility.HtmlEncode` ile kaçırılır.
  Rapora tam ürün anahtarı, parola ya da Wi-Fi parolası yazılmaz.

## Görünüm ve kilit ayarları
- Kayıt defteriyle yapılan aç/kapa ayarları (koyu tema, kilit ekranı bildirimleri...) koda yazılmaz; `tweaks.json`'a eklenir ve
  sayfada `TweakItemViewModel` ile gösterilir. Sayfa yalnızca kimliklerini (`id`) bilir.
- Anahtar olmayan ayarlar (arka plan, ekran koruyucu, otomatik kilit, kilit ekranı resmi) `PersonalizationService` içindedir ve
  yazmadan önce `RegistryTweakService.CreateBackup` çağırır.
- Güç süreleri yalnızca `powercfg` ile değiştirilir. powercfg çıktısı Windows'un diline göre değiştiği için etiketlere değil
  sıraya bakılır (`ParsePowerIndexes`). Okunamayan değer arayüzde "hiçbir zaman" gibi gösterilip sessizce geri yazılmaz.
- Uygulama parola, PIN ya da hesap bilgisi okumaz, sormaz, değiştirmez; yalnızca Windows'un ilgili sayfasını açar.

## Dosya araçları
- **Parçalayıcı, "dosya silme geri alınabilir olmalı" kuralının TEK istisnasıdır** ve bu yüzden: iki ayrı onay ister, yalnızca
  kullanıcının listeye tek tek eklediği yollarda çalışır, `FileShredderService.WhyNotAllowed` ile korunan yolları reddeder,
  bağlantı noktalarının (junction / sembolik bağ) içine girmez. Başka hiçbir özellik kullanıcı dosyasını kalıcı silmez.
- Düzenleyici önce plan çıkarır (`Plan`), kullanıcı onaylayınca uygular (`ApplyAsync`) ve her taşımayı geri alma kaydına yazar.
  Dosyanın üzerine yazan ya da kayıt tutmadan taşıyan bir yol eklenmez.
- Program sınıflandırması `InstalledProgramsService.Rules` tablosundadır; yeni program türü = tabloya satır. Kısa anahtarlar
  yalnızca sözcük başında eşleşir ("git", "Digital" içinde eşleşmez).

## Sürücüler ve yazdırma kuyruğu
- Sürücü yalnızca Windows Update Agent ya da kullanıcının gösterdiği klasörden (`pnputil`) kurulur. Uygulama internetten
  kendi başına sürücü dosyası indirmez; üçüncü taraf sürücü sitelerine bağlanmaz.
- Yazdırma kuyruğu onarımları komut satırıyla değil `PrinterService.RunSpoolerRepairAsync` ile yapılır: servis durmazsa
  süreç sonlandırılır, sonuç kuyruğu yeniden sayarak DOĞRULANIR. Doğrulanmayan işlem "başarılı" diye bildirilmez.

## Değişmez kurallar
1. **Veri güdümlü:** İnce ayarlar ve gizli araçlar koda gömülmez; `Data/tweaks.json` ve
   `Data/hidden_tools.json` dosyalarından okunur. Yeni ayar eklemek = JSON'a kayıt eklemek.
2. **Şeffaflık:** Her ayar kartı tam kayıt defteri yolunu, değer adını, türünü, şu anki değeri,
   açık değerini ve Windows varsayılanını gösterir. Durum her zaman kayıt defterinden okunur, bellekte tutulmaz.
3. **Önce yedek:** Kayıt defterine yazan her işlem, yazmadan ÖNCE etkilenen değerlerin JSON + REG yedeğini alır
   (`%ProgramData%\WinMasterPro\Backups`). Silinen başlangıç kayıtları da yedeklenir.
4. **Geri alınamaz işlemler onaysız yapılmaz:** Uygulama kaldırma, dosya silme, kayıt silme ve servis kapatma
   öncesinde kullanıcıya ne olacağı açıkça yazılıp onay alınır.
5. **Arayüz donmaz:** Tarama, WMI, PowerShell ve komut satırı işleri arka planda çalışır.
6. **Dosya silme geri alınabilir olmalı:** Kullanıcı dosyaları (çift dosya, resim) kalıcı silinmez, Geri Dönüşüm
   Kutusu'na taşınır. Kalıcı silme yalnızca geçici dosya / önbellek temizliğinde ve onayla yapılır.
7. **Hata yutulmaz, gösterilir:** Servisler istisna fırlatır; ViewModel yakalar ve durum satırında / pencerede Türkçe gösterir.
   Tarama döngülerinde tek bir öğenin okunamaması taramayı durdurmaz.
8. **Dil:** Tüm arayüz metinleri, açıklamalar ve kod yorumları Türkçe.
9. **Türkçe kültür tuzağı:** Karşılaştırmalarda `StringComparison.OrdinalIgnoreCase`, dönüşümlerde
   `ToLowerInvariant/ToUpperInvariant` kullanılır (I/İ sorunu).

## tweaks.json şeması
Kök nesnede `categories` listesi kategorilerin sırasını, görselini ve açıklamasını verir:
`{ "name": "Performans", "image": "islemci", "description": "..." }`. Aşağıdaki, `tweaks` listesindeki tek kayıttır.
```jsonc
{
  "id": "benzersiz_kimlik",
  "name": "Görünen ad",
  "category": "Kategori",
  "description": "Türkçe açıklama",
  "image": "islemci",                  // Assets/Images/islemci.png
  "risk": "Düşük | Orta | Yüksek",
  "restart": "Yok | Explorer | Oturum | Yeniden Başlatma",
  "minBuild": 0,                       // 0 = tüm sürümler, 22000 = Windows 11+
  "actions": [{
    "hive": "HKCU | HKLM",
    "path": "Software\\...",
    "name": "DeğerAdı",                // "" = (Varsayılan)
    "type": "DWord | QWord | String | ExpandString",
    "enabledValue": 1,                 // ayar AÇIK iken yazılır
    "defaultValue": null,              // Windows varsayılanı; null = değer yoktur (silinir)
    "deleteKeyOnDefault": "Software\\...", // isteğe bağlı: varsayılana dönerken silinecek anahtar
    "note": "isteğe bağlı açıklama"
  }]
}
```

## Derleme
```
dotnet build WinMasterPro.csproj -c Release
```
