using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using WinMasterPro.Models;

namespace WinMasterPro.Services;

/// <summary>
/// Gereksiz Store uygulamalarını (bloatware) listeler/kaldırır ve geçici dosya, önbellek,
/// hata raporu gibi alanlarda derin temizlik yapar. Tüm işlemler canlı günlük üretir.
/// </summary>
public sealed class DebloatCleanerService
{
    // ================================================================== BİLİNEN PAKETLER

    private sealed record Known(string Pattern, string Friendly, string Recommendation, string Note);

    private const string Removable = "Kaldırılabilir";
    private const string Optional = "İsteğe bağlı";
    private const string Keep = "Dokunmayın";

    private static readonly Known[] KnownPackages =
    {
        new("Microsoft.BingNews", "Microsoft Haberler", Removable, "Haber akışı uygulaması."),
        new("Microsoft.BingWeather", "Hava Durumu", Optional, "Kullanmıyorsanız kaldırılabilir."),
        new("Microsoft.BingSearch", "Bing Arama", Removable, "Başlat menüsü web araması bileşeni."),
        new("Microsoft.GetHelp", "Yardım Al", Removable, "Microsoft destek uygulaması."),
        new("Microsoft.Getstarted", "İpuçları", Removable, "Tanıtım ve ipucu uygulaması."),
        new("Microsoft.MicrosoftSolitaireCollection", "Solitaire Collection", Removable, "Reklamlı kart oyunları."),
        new("Microsoft.MicrosoftOfficeHub", "Microsoft 365 (Office) Merkezi", Removable, "Yalnızca Office tanıtım/başlatma kısayoludur; kurulu Office'i etkilemez."),
        new("Microsoft.People", "Kişiler", Removable, "Eski kişi rehberi uygulaması."),
        new("Microsoft.WindowsFeedbackHub", "Geri Bildirim Merkezi", Removable, "Microsoft'a geri bildirim gönderme uygulaması."),
        new("Microsoft.WindowsMaps", "Haritalar", Removable, "Microsoft tarafından kullanımdan kaldırıldı."),
        new("Microsoft.ZuneMusic", "Medya Oynatıcı (Groove)", Optional, "Windows 11'de yeni Medya Oynatıcı bu pakettir."),
        new("Microsoft.ZuneVideo", "Filmler ve TV", Removable, "Eski video uygulaması."),
        new("Microsoft.YourPhone", "Telefon Bağlantısı", Optional, "Telefonunuzu bilgisayara bağlamıyorsanız kaldırılabilir."),
        new("Microsoft.MixedReality.Portal", "Karma Gerçeklik Portalı", Removable, "VR başlığınız yoksa gereksizdir."),
        new("Microsoft.SkypeApp", "Skype", Removable, "Skype hizmeti sonlandırıldı."),
        new("Clipchamp.Clipchamp", "Clipchamp Video Düzenleyici", Removable, "Web tabanlı video düzenleyici."),
        new("MicrosoftTeams", "Microsoft Teams (Kişisel)", Removable, "Kişisel Teams; iş/okul Teams'i ayrı kurulur."),
        new("MSTeams", "Microsoft Teams", Optional, "İş için kullanıyorsanız kaldırmayın."),
        new("Microsoft.Todos", "Microsoft To Do", Optional, "Yapılacaklar listesi."),
        new("Microsoft.PowerAutomateDesktop", "Power Automate", Removable, "Masaüstü otomasyon aracı."),
        new("Microsoft.549981C3F5F10", "Cortana", Removable, "Kullanımdan kaldırılmış sesli asistan."),
        new("Microsoft.Copilot", "Microsoft Copilot", Optional, "Yapay zekâ asistanı uygulaması."),
        new("Microsoft.Windows.DevHome", "Dev Home", Removable, "Geliştirici panosu; kullanımdan kaldırılıyor."),
        new("Microsoft.OutlookForWindows", "Outlook (Yeni)", Optional, "Posta/Takvim'in yerini alan web tabanlı Outlook."),
        new("microsoft.windowscommunicationsapps", "Posta ve Takvim", Removable, "Eski Posta/Takvim; desteği sona erdi."),
        new("Microsoft.3DBuilder", "3D Builder", Removable, "Eski 3B modelleme uygulaması."),
        new("Microsoft.Microsoft3DViewer", "3B Görüntüleyici", Removable, "3B model görüntüleyici."),
        new("Microsoft.Print3D", "Print 3D", Removable, "3B yazdırma uygulaması."),
        new("Microsoft.OneConnect", "Mobil Planlar", Removable, "Hücresel veri planı uygulaması."),
        new("Microsoft.Messaging", "Mesajlaşma", Removable, "Eski SMS uygulaması."),
        new("Microsoft.Office.OneNote", "OneNote (Store)", Optional, "Store sürümü OneNote."),
        new("Microsoft.MicrosoftStickyNotes", "Yapışkan Notlar", Optional, "Kullanmıyorsanız kaldırılabilir."),
        new("Microsoft.WindowsSoundRecorder", "Ses Kaydedici", Optional, "Kullanmıyorsanız kaldırılabilir."),
        new("Microsoft.WindowsAlarms", "Saat ve Alarmlar", Optional, "Kullanmıyorsanız kaldırılabilir."),
        new("Microsoft.WindowsCamera", "Kamera", Optional, "Web kamerası kullanmıyorsanız kaldırılabilir."),
        new("MicrosoftCorporationII.QuickAssist", "Hızlı Yardım", Optional, "Uzaktan yardım aracı."),
        new("MicrosoftCorporationII.MicrosoftFamily", "Microsoft Family", Removable, "Aile güvenliği uygulaması."),
        new("Microsoft.GamingApp", "Xbox Uygulaması", Optional, "Game Pass kullanmıyorsanız kaldırılabilir."),
        new("Microsoft.XboxApp", "Xbox Konsol Yardımcısı", Removable, "Eski Xbox uygulaması."),
        new("Microsoft.XboxGamingOverlay", "Xbox Game Bar", Optional, "Win+G kayıt/katman aracı; bazı oyunlar ister."),
        new("Microsoft.XboxGameOverlay", "Xbox Oyun Katmanı", Optional, "Game Bar bileşeni."),
        new("Microsoft.XboxSpeechToTextOverlay", "Xbox Konuşma Katmanı", Removable, "Oyun içi konuşma-metin katmanı."),
        new("Microsoft.Xbox.TCUI", "Xbox TCUI", Optional, "Xbox oturum açma arayüzü; Store oyunları kullanır."),
        new("Microsoft.XboxIdentityProvider", "Xbox Kimlik Sağlayıcı", Optional, "Store oyunlarında Xbox oturumu için gerekir."),
        new("Microsoft.Wallet", "Microsoft Pay", Removable, "Eski ödeme bileşeni."),
        new("Microsoft.NetworkSpeedTest", "Ağ Hız Testi", Removable, "Hız testi uygulaması."),
        new("Microsoft.News", "Microsoft News", Removable, "Haber uygulaması."),
        new("Microsoft.Whiteboard", "Whiteboard", Optional, "Dijital beyaz tahta."),
        new("Microsoft.MicrosoftJournal", "Journal", Removable, "Kalemle not uygulaması."),
        new("Microsoft.LinkedIn*", "LinkedIn", Removable, "Önceden yüklenmiş tanıtım uygulaması."),
        new("7EE7776C.LinkedInforWindows", "LinkedIn", Removable, "Önceden yüklenmiş tanıtım uygulaması."),
        new("king.com.*", "King Oyunları (Candy Crush vb.)", Removable, "Önceden yüklenmiş reklam oyunu."),
        new("SpotifyAB.SpotifyMusic", "Spotify", Optional, "Windows tarafından otomatik sabitlenmiş olabilir."),
        new("Disney.*", "Disney+", Removable, "Önceden yüklenmiş tanıtım uygulaması."),
        new("BytedancePte.Ltd.TikTok", "TikTok", Removable, "Önceden yüklenmiş tanıtım uygulaması."),
        new("Facebook.*", "Facebook / Instagram", Removable, "Önceden yüklenmiş tanıtım uygulaması."),
        new("FACEBOOK.*", "Facebook / Messenger", Removable, "Önceden yüklenmiş tanıtım uygulaması."),
        new("4DF9E0F8.Netflix", "Netflix", Optional, "Önceden yüklenmiş olabilir."),
        new("AmazonVideo.PrimeVideo", "Prime Video", Optional, "Önceden yüklenmiş olabilir."),
        new("5319275A.WhatsAppDesktop", "WhatsApp", Optional, "Kullanıyorsanız kaldırmayın."),
        new("McAfee*", "McAfee (deneme sürümü)", Removable, "Üretici tarafından yüklenmiş deneme güvenlik yazılımı."),
        new("*.McAfeeSecurity", "McAfee (deneme sürümü)", Removable, "Üretici tarafından yüklenmiş deneme güvenlik yazılımı."),

        // --- Korunması gerekenler ---
        new("Microsoft.WindowsStore", "Microsoft Store", Keep, "Kaldırılırsa uygulama kurulumu ve güncellemeler bozulur."),
        new("Microsoft.StorePurchaseApp", "Store Satın Alma", Keep, "Store bileşeni."),
        new("Microsoft.DesktopAppInstaller", "Uygulama Yükleyici (winget)", Keep, "MSIX/winget kurulumları için gerekir."),
        new("Microsoft.WindowsTerminal", "Windows Terminal", Keep, "Varsayılan terminal."),
        new("Microsoft.WindowsNotepad", "Not Defteri", Keep, "Sistem aracı."),
        new("Microsoft.Windows.Photos", "Fotoğraflar", Keep, "Varsayılan resim görüntüleyici."),
        new("Microsoft.WindowsCalculator", "Hesap Makinesi", Keep, "Sistem aracı."),
        new("Microsoft.Paint", "Paint", Keep, "Sistem aracı."),
        new("Microsoft.ScreenSketch", "Ekran Alıntısı Aracı", Keep, "Win+Shift+S ekran görüntüsü aracı."),
        new("Microsoft.SecHealthUI", "Windows Güvenliği", Keep, "Defender arayüzü."),
        new("Microsoft.HEIFImageExtension", "HEIF Görüntü Uzantısı", Keep, "Kodek."),
        new("Microsoft.HEVCVideoExtension", "HEVC Video Uzantısı", Keep, "Kodek."),
        new("Microsoft.WebpImageExtension", "WebP Görüntü Uzantısı", Keep, "Kodek."),
        new("Microsoft.WebMediaExtensions", "Web Medya Uzantıları", Keep, "Kodek."),
        new("Microsoft.VP9VideoExtensions", "VP9 Video Uzantıları", Keep, "Kodek."),
        new("Microsoft.AV1VideoExtension", "AV1 Video Uzantısı", Keep, "Kodek."),
        new("Microsoft.RawImageExtension", "RAW Görüntü Uzantısı", Keep, "Kodek."),
        new("Microsoft.MPEG2VideoExtension", "MPEG-2 Video Uzantısı", Keep, "Kodek."),
        new("Microsoft.AVCEncoderVideoExtension", "AVC Kodlayıcı", Keep, "Kodek."),
        new("MicrosoftWindows.Client.WebExperience", "Pencere Öğeleri Altyapısı", Keep, "Widgets altyapısı; kapatmak için İnce Ayarlar sekmesini kullanın."),
        new("MicrosoftWindows.CrossDevice", "Cihazlar Arası Deneyim", Keep, "Sistem bileşeni."),
        new("Microsoft.Winget.Source", "Winget Kaynağı", Keep, "winget bileşeni."),
        new("Microsoft.StartExperiencesApp", "Başlat Deneyimleri", Keep, "Sistem bileşeni."),
        new("Microsoft.ApplicationCompatibilityEnhancements", "Uyumluluk Geliştirmeleri", Keep, "Sistem bileşeni."),
        new("Microsoft.MicrosoftEdge.Stable", "Microsoft Edge", Keep, "WebView2 kullanan uygulamalar için gereklidir."),
        new("Microsoft.Win32WebViewHost", "WebView Ana Bilgisayarı", Keep, "Sistem bileşeni."),
        new("Microsoft.LanguageExperiencePack*", "Dil Paketi", Keep, "Görüntüleme dili."),
        new("NVIDIACorp.*", "NVIDIA Denetim Masası", Keep, "Ekran kartı sürücü bileşeni."),
        new("AdvancedMicroDevicesInc*", "AMD Yazılımı", Keep, "Ekran kartı sürücü bileşeni."),
        new("AppUp.Intel*", "Intel Grafik Yazılımı", Keep, "Sürücü bileşeni."),
        new("RealtekSemiconductorCorp.*", "Realtek Ses Konsolu", Keep, "Ses sürücü bileşeni."),
        new("DolbyLaboratories.*", "Dolby Ses", Keep, "Ses sürücü bileşeni.")
    };

    private static Known? Match(string name)
    {
        foreach (var k in KnownPackages)
        {
            if (k.Pattern.Contains('*'))
            {
                var regex = "^" + Regex.Escape(k.Pattern).Replace("\\*", ".*") + "$";
                if (Regex.IsMatch(name, regex, RegexOptions.IgnoreCase)) return k;
            }
            else if (k.Pattern.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return k;
            }
        }
        return null;
    }

    // ================================================================== UYGULAMALAR

    /// <summary>Geçerli kullanıcıya kurulu, kaldırılabilir Store paketlerini listeler.</summary>
    public async Task<List<AppxPackageInfo>> ListAppsAsync(CancellationToken ct = default)
    {
        const string script =
            "$p = @(Get-AppxPackage | Where-Object { -not $_.IsFramework -and -not $_.NonRemovable -and $_.SignatureKind -ne 'System' -and -not $_.IsResourcePackage } | " +
            "ForEach-Object { [pscustomobject]@{ Name = $_.Name; PackageFullName = $_.PackageFullName; Publisher = $_.Publisher; Version = [string]$_.Version } }); " +
            "ConvertTo-Json -InputObject $p -Compress";

        var (code, output) = await ProcessRunner.CapturePowerShellAsync(script, ct);
        var start = output.IndexOf('[');
        var end = output.LastIndexOf(']');
        if (start < 0 || end <= start)
            throw new InvalidOperationException("Uygulama listesi alınamadı (çıkış kodu " + code + "): " + output.Trim());

        var result = new List<AppxPackageInfo>();
        using var doc = JsonDocument.Parse(output[start..(end + 1)]);
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            string Get(string prop) =>
                item.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

            var name = Get("Name");
            if (name.Length == 0) continue;

            var known = Match(name);
            var publisher = Regex.Match(Get("Publisher"), @"CN=([^,]+)");
            result.Add(new AppxPackageInfo
            {
                Name = name,
                PackageFullName = Get("PackageFullName"),
                Publisher = publisher.Success ? publisher.Groups[1].Value : Get("Publisher"),
                Version = Get("Version"),
                FriendlyName = known?.Friendly ?? name,
                Recommendation = known?.Recommendation ?? "Bilinmiyor",
                Note = known?.Note ?? "Tanınmayan paket; ne olduğundan emin değilseniz kaldırmayın.",
                IsKnownBloat = known?.Recommendation == Removable,
                IsProtected = known?.Recommendation == Keep
            });
        }

        return result
            .OrderBy(a => a.Recommendation switch { Removable => 0, Optional => 1, "Bilinmiyor" => 2, _ => 3 })
            .ThenBy(a => a.FriendlyName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Seçilen paketleri kaldırır. allUsers=true ise paket tüm kullanıcılardan kaldırılır ve
    /// yeni kullanıcılara yeniden kurulmaması için sistem imajından da çıkarılır.
    /// </summary>
    public async Task<int> RemoveAppsAsync(IEnumerable<AppxPackageInfo> apps, bool allUsers, Action<string> log, CancellationToken ct)
    {
        int removed = 0;
        foreach (var app in apps)
        {
            ct.ThrowIfCancellationRequested();
            if (!Regex.IsMatch(app.Name, @"^[A-Za-z0-9._\-]+$"))
            {
                log($"! Atlandı (geçersiz paket adı): {app.Name}");
                continue;
            }

            log($"> Kaldırılıyor: {app.FriendlyName} ({app.Name})");
            string script = allUsers
                ? $"$ErrorActionPreference='Stop'; try {{ Get-AppxPackage -AllUsers -Name '{app.Name}' | Remove-AppxPackage -AllUsers; " +
                  $"Get-AppxProvisionedPackage -Online | Where-Object DisplayName -eq '{app.Name}' | Remove-AppxProvisionedPackage -Online | Out-Null; " +
                  "Write-Output 'TAMAM' } catch { Write-Output ('HATA: ' + $_.Exception.Message); exit 1 }"
                : $"$ErrorActionPreference='Stop'; try {{ Get-AppxPackage -Name '{app.Name}' | Remove-AppxPackage; " +
                  "Write-Output 'TAMAM' } catch { Write-Output ('HATA: ' + $_.Exception.Message); exit 1 }";

            var code = await ProcessRunner.RunPowerShellAsync(script, l => log("  " + l), ct);
            if (code == 0) removed++;
            else log($"  ! Kaldırılamadı (çıkış kodu {code}).");
        }

        log($"✔ {removed} uygulama kaldırıldı.");
        log("");
        return removed;
    }

    // ================================================================== DERİN TEMİZLİK

    public List<CleanupTarget> CreateTargets()
    {
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

        return new List<CleanupTarget>
        {
            new()
            {
                Id = "usertemp", Category = "Geçici Dosyalar", Image = "temizlik",
                Title = "Kullanıcı Geçici Dosyaları",
                Description = "Programların %TEMP% klasöründe bıraktığı geçici dosyalar. Kullanımda olanlar atlanır.",
                Paths = new[] { Path.GetTempPath().TrimEnd('\\') }, IsSelected = true
            },
            new()
            {
                Id = "wintemp", Category = "Geçici Dosyalar", Image = "bilgisayar",
                Title = "Windows Geçici Dosyaları",
                Description = @"C:\Windows\Temp altındaki kurulum ve servis artıkları.",
                Paths = new[] { Path.Combine(win, "Temp") }, IsSelected = true
            },
            new()
            {
                Id = "wer", Category = "Hata Kayıtları", Image = "rapor",
                Title = "Windows Hata Raporları",
                Description = "Çöken programlar için biriktirilmiş hata raporu arşivi ve kuyruğu.",
                Paths = new[]
                {
                    Path.Combine(programData, @"Microsoft\Windows\WER\ReportArchive"),
                    Path.Combine(programData, @"Microsoft\Windows\WER\ReportQueue"),
                    Path.Combine(programData, @"Microsoft\Windows\WER\Temp"),
                    Path.Combine(local, @"Microsoft\Windows\WER\ReportArchive"),
                    Path.Combine(local, @"Microsoft\Windows\WER\ReportQueue")
                },
                IsSelected = true
            },
            new()
            {
                Id = "dumps", Category = "Hata Kayıtları", Image = "cokme",
                Title = "Bellek Döküm Dosyaları",
                Description = "Mavi ekran ve program çökmelerinde oluşan döküm (.dmp) dosyaları. Bir çökmeyi inceletecekseniz silmeyin.",
                Paths = new[]
                {
                    Path.Combine(local, "CrashDumps"),
                    Path.Combine(win, "Minidump"),
                    Path.Combine(win, "LiveKernelReports"),
                    Path.Combine(win, "MEMORY.DMP")
                },
                IsSelected = true
            },
            new()
            {
                Id = "docache", Category = "Güncelleme Artıkları", Image = "ag",
                Title = "Teslim İyileştirme Önbelleği",
                Description = "Güncellemelerin diğer bilgisayarlarla paylaşılmak üzere tutulan kopyaları.",
                Paths = new[]
                {
                    Path.Combine(win, @"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache")
                },
                IsSelected = true
            },
            new()
            {
                Id = "wucache", Category = "Güncelleme Artıkları", Image = "guncelleme",
                Title = "Windows Update İndirme Önbelleği",
                Description = "Kurulmuş güncellemelerin indirme artıkları. Bekleyen bir güncelleme varsa yeniden indirilir.",
                Paths = new[] { Path.Combine(win, @"SoftwareDistribution\Download") }
            },
            new()
            {
                Id = "shadercache", Category = "Önbellekler", Image = "ekran_karti",
                Title = "DirectX Gölgelendirici Önbelleği",
                Description = "Oyunların derlenmiş shader önbelleği. Silinirse oyunlar ilk açılışta yeniden oluşturur; grafik bozulmalarını giderebilir.",
                Paths = new[] { Path.Combine(local, "D3DSCache") }
            },
            new()
            {
                Id = "thumbcache", Category = "Önbellekler", Image = "gezgin",
                Title = "Küçük Resim Önbelleği",
                Description = "Dosya Gezgini'nin önizleme resimleri. Silinirse klasörler ilk açılışta yeniden oluşturur.",
                Paths = new[] { Path.Combine(local, @"Microsoft\Windows\Explorer") }, Pattern = "thumbcache_*.db"
            },
            new()
            {
                Id = "prefetch", Category = "Önbellekler", Image = "baslangic",
                Title = "Prefetch Dosyaları",
                Description = "Programların hızlı açılması için tutulan izler. Silmek genellikle ÖNERİLMEZ; yalnızca sorun gidermek için kullanın.",
                Paths = new[] { Path.Combine(win, "Prefetch") }, Pattern = "*.pf"
            },
            new()
            {
                Id = "recyclebin", Category = "Geri Dönüşüm Kutusu", Image = "temizlik",
                Title = "Geri Dönüşüm Kutusu",
                Description = "Tüm sürücülerdeki Geri Dönüşüm Kutusu kalıcı olarak boşaltılır.",
                Special = "recyclebin"
            },
            new()
            {
                Id = "dism", Category = "Güncelleme Artıkları", Image = "disk",
                Title = "Bileşen Deposu Temizliği (WinSxS)",
                Description = "DISM ile eski güncelleme bileşenlerini kaldırır (StartComponentCleanup). Birkaç dakika sürebilir; boyutu önceden hesaplanamaz.",
                Special = "dism"
            }
        };
    }

    private static readonly EnumerationOptions Recursive = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint
    };

    private static IEnumerable<FileInfo> EnumerateFiles(CleanupTarget target)
    {
        foreach (var path in target.Paths)
        {
            if (File.Exists(path))
            {
                yield return new FileInfo(path);
                continue;
            }

            if (!Directory.Exists(path)) continue;

            IEnumerable<FileInfo> files;
            try
            {
                files = new DirectoryInfo(path).EnumerateFiles(target.Pattern, Recursive);
            }
            catch
            {
                continue;
            }

            foreach (var file in files) yield return file;
        }
    }

    /// <summary>Her hedefin kapladığı alanı hesaplar.</summary>
    public Task AnalyzeAsync(IEnumerable<CleanupTarget> targets, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            foreach (var target in targets)
            {
                ct.ThrowIfCancellationRequested();
                long size = 0;
                int count = 0;

                if (target.Special == "recyclebin")
                {
                    var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
                    if (SHQueryRecycleBin(null, ref info) == 0)
                    {
                        size = info.i64Size;
                        count = (int)Math.Min(int.MaxValue, info.i64NumItems);
                    }
                }
                else if (target.Special == "dism")
                {
                    size = -1;
                }
                else
                {
                    try
                    {
                        foreach (var file in EnumerateFiles(target))
                        {
                            try
                            {
                                size += file.Length;
                                count++;
                            }
                            catch
                            {
                                // erişilemeyen dosya
                            }
                        }
                    }
                    catch
                    {
                        // klasör taranamadı
                    }
                }

                target.SizeBytes = size;
                target.FileCount = count;
            }
        }, ct);
    }

    /// <summary>Seçili hedefleri temizler; kazanılan bayt miktarını döndürür.</summary>
    public async Task<long> CleanAsync(IEnumerable<CleanupTarget> targets, Action<string> log, CancellationToken ct)
    {
        long totalFreed = 0;

        foreach (var target in targets)
        {
            ct.ThrowIfCancellationRequested();
            log($"> {target.Title}");

            if (target.Special == "recyclebin")
            {
                var before = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
                SHQueryRecycleBin(null, ref before);
                // 0x7 = onay sorma + ilerleme gösterme + ses çalma
                SHEmptyRecycleBin(IntPtr.Zero, null, 0x7);
                totalFreed += before.i64Size;
                log($"  Geri Dönüşüm Kutusu boşaltıldı ({Format.Bytes(before.i64Size)}).");
                continue;
            }

            if (target.Special == "dism")
            {
                var code = await ProcessRunner.RunAsync("Dism.exe", "/Online /Cleanup-Image /StartComponentCleanup",
                    l => log("  " + l), ct);
                log(code == 0 ? "  Bileşen deposu temizlendi." : $"  ! DISM hata koduyla bitti: {code}");
                continue;
            }

            var (freed, deleted, skipped) = await Task.Run(() => DeleteFiles(target, ct), ct);
            totalFreed += freed;
            log($"  {deleted} dosya silindi, {Format.Bytes(freed)} kazanıldı" +
                (skipped > 0 ? $" ({skipped} dosya kullanımda olduğu için atlandı)." : "."));
        }

        log($"✔ Temizlik tamamlandı. Toplam kazanılan alan: {Format.Bytes(totalFreed)}");
        log("");
        return totalFreed;
    }

    private static (long Freed, int Deleted, int Skipped) DeleteFiles(CleanupTarget target, CancellationToken ct)
    {
        long freed = 0;
        int deleted = 0, skipped = 0;

        List<FileInfo> files;
        try
        {
            files = EnumerateFiles(target).ToList();
        }
        catch
        {
            return (0, 0, 0);
        }

        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var length = file.Length;
                if (file.IsReadOnly) file.IsReadOnly = false;
                file.Delete();
                freed += length;
                deleted++;
            }
            catch
            {
                skipped++;
            }
        }

        // Boşalan alt klasörleri de kaldır (kök klasörün kendisi korunur).
        if (target.Pattern == "*")
        {
            foreach (var root in target.Paths.Where(Directory.Exists))
            {
                try
                {
                    var dirs = Directory.EnumerateDirectories(root, "*", Recursive)
                        .OrderByDescending(d => d.Length)
                        .ToList();
                    foreach (var dir in dirs)
                    {
                        try
                        {
                            if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir, false);
                        }
                        catch
                        {
                            // dolu ya da kilitli klasör
                        }
                    }
                }
                catch
                {
                    // yoksay
                }
            }
        }

        return (freed, deleted, skipped);
    }

    // ================================================================== P/Invoke

    // x64'te varsayılan (8 bayt) hizalama kullanılır: yapı 24 bayttır. Uygulama x64 olarak derlenir.
    [StructLayout(LayoutKind.Sequential)]
    private struct SHQUERYRBINFO
    {
        public int cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string? pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? pszRootPath, uint dwFlags);
}
