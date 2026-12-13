using System.IO;
using System.Management;
using System.ServiceProcess;
using Microsoft.Win32;
using WinMasterPro.Models;

namespace WinMasterPro.Services;

/// <summary>
/// Bilgisayarın güvenlik durumunu tek seferde denetler: virüs koruması, güvenlik duvarı, güncellemeler,
/// kullanıcı hesapları, uzaktan erişim kapıları, disk şifrelemesi. Yalnızca OKUR; hiçbir ayarı kendisi değiştirmez,
/// her bulgunun yanında ne yapılacağını ve ilgili Windows sayfasını gösterir.
/// </summary>
public sealed class SecurityAuditService
{
    public const string Protection = "Koruma", Updates = "Güncellemeler", Accounts = "Kullanıcı Hesapları",
        Remote = "Uzaktan Erişim", Hardware = "Şifreleme ve Donanım";

    public static readonly (string Name, string Image, string Description)[] Categories =
    {
        (Protection, "kalkan", "Virüs koruması, güvenlik duvarı, kullanıcı hesabı denetimi"),
        (Updates, "guncelleme", "Windows güncellemelerinin durumu"),
        (Accounts, "kullanici", "Parolasız hesaplar, konuk hesabı, otomatik oturum açma"),
        (Remote, "vpn", "Bu bilgisayara dışarıdan bağlanmayı sağlayan özellikler"),
        (Hardware, "kilit", "Disk şifrelemesi, güvenli önyükleme, TPM, geri yükleme noktaları")
    };

    public Task<List<DiagnosisItem>> RunAsync(CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            var items = new List<DiagnosisItem>();
            void Run(Action<List<DiagnosisItem>> check)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    check(items);
                }
                catch
                {
                    // tek denetim okunamadı; diğerleri sürer
                }
            }

            Run(Antivirus);
            Run(Defender);
            Run(Firewall);
            Run(Uac);
            Run(WindowsUpdate);
            Run(UserAccounts);
            Run(AutoLogon);
            Run(RemoteAccess);
            Run(Smb1);
            Run(BitLocker);
            Run(SecureBootAndTpm);
            Run(RestorePoints);
            return items;
        }, ct);
    }

    /// <summary>Puan: iyi bulgular / (iyi + uyarı + 2×sorun). Bilgi satırları sayılmaz.</summary>
    public static int Score(IEnumerable<DiagnosisItem> items)
    {
        int ok = 0, weight = 0;
        foreach (var item in items)
        {
            switch (item.BadgeKind)
            {
                case "ok": ok++; weight++; break;
                case "warn": weight++; break;
                case "bad": weight += 2; break;
            }
        }
        return weight == 0 ? 0 : (int)Math.Round(100.0 * ok / weight);
    }

    private static DiagnosisItem Item(string category, string image, string kind, string title, string detail, string steps = "",
        string actionText = "", string actionTarget = "") => new()
    {
        Category = category, Image = image, BadgeKind = kind, Title = title, Detail = detail, Steps = steps,
        ActionText = actionText, ActionTarget = actionTarget
    };

    private static object? Reg(string path, string name)
    {
        using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = root.OpenSubKey(path, false);
        return key?.GetValue(name);
    }

    private static bool KeyExists(string path)
    {
        using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = root.OpenSubKey(path, false);
        return key != null;
    }

    // ------------------------------------------------------------------ koruma

    /// <summary>Güvenlik Merkezi'nin productState değerini çözer: (etkin mi, tanımları güncel mi).</summary>
    public static (bool Enabled, bool UpToDate) DecodeProductState(uint state) =>
        (((state >> 8) & 0xFF) is 0x10 or 0x11, (state & 0xFF) == 0);

    private static void Antivirus(List<DiagnosisItem> items)
    {
        var products = new List<(string Name, bool Enabled, bool UpToDate)>();
        using (var searcher = new ManagementObjectSearcher(@"root\SecurityCenter2", "SELECT displayName, productState FROM AntiVirusProduct"))
        {
            foreach (ManagementBaseObject product in searcher.Get())
            {
                using (product)
                {
                    var (enabled, upToDate) = DecodeProductState(Convert.ToUInt32(product["productState"]));
                    products.Add((product["displayName"]?.ToString() ?? "Antivirüs", enabled, upToDate));
                }
            }
        }

        const string open = "windowsdefender://threat/";
        if (products.Count == 0)
        {
            items.Add(Item(Protection, "kalkan", "bad", "Virüs koruması bulunamadı",
                "Windows Güvenlik Merkezi kayıtlı bir antivirüs bildirmiyor.",
                "Windows Güvenliği'ni açıp Virüs ve tehdit koruması'nı etkinleştirin. Windows'un kendi koruması ücretsizdir ve çoğu kullanıcı için yeterlidir.",
                "Windows Güvenliği'ni Aç", open));
            return;
        }

        var active = products.Where(p => p.Enabled).ToList();
        var names = string.Join(", ", products.Select(p => p.Name + (p.Enabled ? " (etkin)" : " (kapalı)")));
        if (active.Count == 0)
            items.Add(Item(Protection, "kalkan", "bad", "Virüs koruması kapalı", "Kurulu: " + names,
                "Antivirüsünüzü açın ya da Windows Güvenliği'nde gerçek zamanlı korumayı etkinleştirin.", "Windows Güvenliği'ni Aç", open));
        else if (active.Any(p => !p.UpToDate))
            items.Add(Item(Protection, "kalkan", "warn", "Virüs tanımları güncel değil", "Kurulu: " + names,
                "Antivirüs programını açıp güncellemesini başlatın; eski tanımlar yeni tehditleri tanımaz.", "Windows Güvenliği'ni Aç", open));
        else
            items.Add(Item(Protection, "kalkan", "ok", "Virüs koruması etkin ve güncel", "Kurulu: " + names +
                (active.Count > 1 ? "\nİki antivirüs aynı anda etkin görünüyor; bu bilgisayarı yavaşlatabilir." : "")));
    }

    private static void Defender(List<DiagnosisItem> items)
    {
        using var searcher = new ManagementObjectSearcher(@"root\Microsoft\Windows\Defender",
            "SELECT AntivirusEnabled, RealTimeProtectionEnabled, AntivirusSignatureAge, QuickScanAge, IsTamperProtected FROM MSFT_MpComputerStatus");
        foreach (ManagementBaseObject status in searcher.Get())
        {
            using (status)
            {
                if (status["AntivirusEnabled"] is not true) return; // başka bir antivirüs görevde; Defender bilgisi yanıltır
                bool realtime = status["RealTimeProtectionEnabled"] is true;
                long signatureAge = Convert.ToInt64(status["AntivirusSignatureAge"] ?? 0L);
                long scanAge = Convert.ToInt64(status["QuickScanAge"] ?? 0L);
                bool tamper = status["IsTamperProtected"] is true;

                if (!realtime)
                    items.Add(Item(Protection, "kalkan", "bad", "Defender gerçek zamanlı koruma kapalı",
                        "Dosyalar açılırken ve indirilirken taranmıyor.", "Windows Güvenliği > Virüs ve tehdit koruması > Ayarları yönet > Gerçek zamanlı koruma'yı açın.",
                        "Windows Güvenliği'ni Aç", "windowsdefender://threat/"));
                else
                    items.Add(Item(Protection, "kalkan", signatureAge > 7 ? "warn" : "ok",
                        signatureAge > 7 ? $"Defender tanımları {signatureAge} gündür güncellenmemiş" : "Defender gerçek zamanlı koruma açık",
                        $"Tanımların yaşı: {signatureAge} gün  •  Kurcalama koruması: {(tamper ? "açık" : "kapalı")}",
                        signatureAge > 7 ? "Bu sayfadaki 'Defender Tanımlarını Güncelle' düğmesini kullanın." : ""));

                bool never = scanAge > 100000;
                if (never || scanAge > 30)
                    items.Add(Item(Protection, "arama", "warn", never ? "Hiç virüs taraması yapılmamış" : $"Son hızlı tarama {scanAge} gün önce",
                        "Gerçek zamanlı koruma yeni gelen dosyaları yakalar; önceden girmiş bir tehdidi bulmak için ara sıra tarama gerekir.",
                        "Bu sayfadaki 'Hızlı Virüs Taraması Başlat' düğmesini kullanın."));
            }
            return;
        }
    }

    private static void Firewall(List<DiagnosisItem> items)
    {
        const string root = @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\";
        var profiles = new[] { ("DomainProfile", "Etki alanı"), ("StandardProfile", "Özel ağ"), ("PublicProfile", "Ortak ağ") };
        var off = profiles.Where(p => Reg(root + p.Item1, "EnableFirewall") is int v && v == 0).Select(p => p.Item2).ToList();

        if (off.Count == 0)
            items.Add(Item(Protection, "guvenlik_duvari", "ok", "Windows Güvenlik Duvarı tüm ağ türlerinde açık", "Etki alanı, özel ağ ve ortak ağ profilleri etkin."));
        else
            items.Add(Item(Protection, "guvenlik_duvari", off.Contains("Ortak ağ") ? "bad" : "warn",
                "Güvenlik duvarı kapalı: " + string.Join(", ", off),
                "Başka bir güvenlik programı (antivirüs paketi) duvarı kendisi yönetiyorsa bu olağandır; yoksa bilgisayar ağdaki diğer cihazlara açıktır.",
                "Windows Güvenliği > Güvenlik duvarı ve ağ koruması'ndan kapalı profili açın.", "Güvenlik Duvarı Ayarlarını Aç", "windowsdefender://network/"));
    }

    private static void Uac(List<DiagnosisItem> items)
    {
        const string path = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System";
        bool enabled = Reg(path, "EnableLUA") is not int lua || lua != 0;
        int prompt = Reg(path, "ConsentPromptBehaviorAdmin") is int p ? p : 5;

        if (!enabled)
            items.Add(Item(Protection, "kullanici", "bad", "Kullanıcı Hesabı Denetimi (UAC) kapalı",
                "Programlar size sormadan yönetici yetkisiyle çalışabilir; zararlı yazılımların en çok işine yarayan ayardır.",
                "Denetim Masası > Kullanıcı Hesapları > Kullanıcı Hesabı Denetimi ayarlarını değiştir: kaydırıcıyı en az ikinci basamağa getirin ve yeniden başlatın.",
                "UAC Ayarlarını Aç", "UserAccountControlSettings.exe"));
        else if (prompt == 0)
            items.Add(Item(Protection, "kullanici", "warn", "UAC açık ama hiç onay sormuyor",
                "Yönetici yetkisi isteyen programlar onay penceresi çıkmadan yükseltiliyor.",
                "Kaydırıcıyı 'Yalnızca uygulamalar değişiklik yapmaya çalıştığında bildir' düzeyine getirin.", "UAC Ayarlarını Aç", "UserAccountControlSettings.exe"));
        else
            items.Add(Item(Protection, "kullanici", "ok", "Kullanıcı Hesabı Denetimi (UAC) açık", "Yönetici yetkisi isteyen programlar önce onayınızı alıyor."));
    }

    // ------------------------------------------------------------------ güncellemeler

    private static DateTime? LastUpdateDate()
    {
        try
        {
            var type = Type.GetTypeFromProgID("Microsoft.Update.Session");
            if (type != null)
            {
                dynamic session = Activator.CreateInstance(type)!;
                dynamic searcher = session.CreateUpdateSearcher();
                int count = searcher.GetTotalHistoryCount();
                if (count > 0)
                {
                    dynamic history = searcher.QueryHistory(0, Math.Min(count, 40));
                    DateTime? latest = null;
                    foreach (dynamic entry in history)
                    {
                        if ((int)entry.ResultCode != 2) continue; // 2 = başarılı
                        DateTime date = ((DateTime)entry.Date).ToLocalTime();
                        if (latest == null || date > latest) latest = date;
                    }
                    if (latest != null) return latest;
                }
            }
        }
        catch
        {
            // güncelleme geçmişi okunamadı; yedek yola geç
        }

        DateTime? newest = null;
        using var qfe = new ManagementObjectSearcher("SELECT InstalledOn FROM Win32_QuickFixEngineering");
        foreach (ManagementBaseObject fix in qfe.Get())
        {
            using (fix)
            {
                if (DateTime.TryParse(fix["InstalledOn"]?.ToString(), System.Globalization.CultureInfo.GetCultureInfo("en-US"),
                        System.Globalization.DateTimeStyles.None, out var date) && (newest == null || date > newest)) newest = date;
            }
        }
        return newest;
    }

    private static void WindowsUpdate(List<DiagnosisItem> items)
    {
        const string open = "ms-settings:windowsupdate";
        var last = LastUpdateDate();
        if (last == null)
            items.Add(Item(Updates, "guncelleme", "off", "Son güncelleme tarihi okunamadı", "Güncelleme geçmişi boş ya da erişilemiyor.", "", "Windows Update'i Aç", open));
        else
        {
            int days = (int)(DateTime.Now - last.Value).TotalDays;
            items.Add(Item(Updates, "guncelleme", days > 60 ? "bad" : days > 35 ? "warn" : "ok",
                days > 35 ? $"Windows {days} gündür güncellenmemiş" : "Windows güncellemeleri düzenli kuruluyor",
                $"Son başarılı güncelleme: {last:dd.MM.yyyy}",
                days > 35 ? "Windows Update'i açıp 'Güncelleştirmeleri denetle'ye basın. Güvenlik açıkları aylık güncellemelerle kapatılır." : "",
                days > 35 ? "Windows Update'i Aç" : "", days > 35 ? open : ""));
        }

        if (KeyExists(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired") ||
            KeyExists(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending"))
            items.Add(Item(Updates, "guc", "warn", "Yeniden başlatma bekleyen güncelleme var",
                "Kurulan güncellemeler bilgisayar yeniden başlatılana kadar tam etkinleşmez.", "Açık işlerinizi kaydedip bilgisayarı yeniden başlatın."));

        if (Reg(@"SOFTWARE\Microsoft\WindowsUpdate\UX\Settings", "PauseUpdatesExpiryTime") is string pause &&
            DateTime.TryParse(pause, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal, out var until) &&
            until > DateTime.UtcNow)
            items.Add(Item(Updates, "guncelleme", "warn", $"Güncellemeler {until.ToLocalTime():dd.MM.yyyy} tarihine kadar duraklatılmış",
                "Bu süre boyunca güvenlik güncellemeleri de kurulmaz.", "Windows Update'te 'Güncelleştirmeleri sürdür'e basın.", "Windows Update'i Aç", open));
    }

    // ------------------------------------------------------------------ hesaplar

    private static void UserAccounts(List<DiagnosisItem> items)
    {
        var noPassword = new List<string>();
        bool guestEnabled = false;
        int enabledCount = 0;
        using (var searcher = new ManagementObjectSearcher("SELECT Name, Disabled, PasswordRequired, SID FROM Win32_UserAccount WHERE LocalAccount = True"))
        {
            foreach (ManagementBaseObject user in searcher.Get())
            {
                using (user)
                {
                    if (user["Disabled"] is true) continue;
                    var sid = user["SID"]?.ToString() ?? "";
                    var name = user["Name"]?.ToString() ?? "";
                    if (sid.EndsWith("-501", StringComparison.Ordinal))
                    {
                        guestEnabled = true;
                        continue;
                    }
                    if (sid.EndsWith("-503", StringComparison.Ordinal) || sid.EndsWith("-504", StringComparison.Ordinal)) continue; // sistem hesapları
                    enabledCount++;
                    if (user["PasswordRequired"] is false) noPassword.Add(name);
                }
            }
        }

        const string open = "ms-settings:signinoptions";
        if (noPassword.Count > 0)
            items.Add(Item(Accounts, "kullanici", "warn", "Parolası zorunlu olmayan hesap: " + string.Join(", ", noPassword),
                "Bu hesaplar 'parola gerekmez' olarak işaretli; parolasız olabilirler. Parolasız hesapla bilgisayarın başına geçen herkes dosyalarınıza ulaşır.",
                "Hesaba parola ya da PIN verin. (Yalnızca Microsoft hesabıyla ya da PIN ile giriş yapıyorsanız bu uyarı yanıltıcı olabilir.)",
                "Oturum Açma Seçeneklerini Aç", open));
        else
            items.Add(Item(Accounts, "kullanici", "ok", "Etkin hesapların hepsinde parola zorunlu", $"{enabledCount} etkin yerel hesap denetlendi."));

        if (guestEnabled)
            items.Add(Item(Accounts, "kullanici", "bad", "Konuk hesabı açık",
                "Konuk hesabı parolasız oturum açmaya izin verir.", "Bilgisayar Yönetimi > Yerel Kullanıcılar ve Gruplar'dan Konuk (Guest) hesabını devre dışı bırakın.",
                "Kullanıcı Hesaplarını Aç", "netplwiz.exe"));

        int admins = 0;
        using (var groups = new ManagementObjectSearcher("SELECT * FROM Win32_Group WHERE LocalAccount = True AND SID = 'S-1-5-32-544'"))
        {
            foreach (ManagementObject group in groups.Get())
            {
                using (group)
                {
                    foreach (ManagementBaseObject member in group.GetRelated("Win32_UserAccount"))
                    {
                        using (member)
                        {
                            if (member["Disabled"] is not true) admins++;
                        }
                    }
                }
            }
        }
        if (admins > 2)
            items.Add(Item(Accounts, "kullanici", "warn", $"{admins} etkin yönetici hesabı var",
                "Yönetici hesabı her şeyi değiştirebilir; sayısı arttıkça risk artar.",
                "Günlük kullanım için standart kullanıcı hesabı açın, yönetici hesabını yalnızca kurulumlar için kullanın.", "Kullanıcı Hesaplarını Aç", "netplwiz.exe"));
    }

    private static void AutoLogon(List<DiagnosisItem> items)
    {
        const string path = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon";
        if (Reg(path, "AutoAdminLogon")?.ToString() != "1") return;

        // Parolanın kendisi OKUNMAZ; yalnızca kayıt defterinde düz metin olarak durup durmadığına bakılır.
        bool plain;
        using (var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
        using (var key = root.OpenSubKey(path, false))
            plain = key?.GetValueNames().Contains("DefaultPassword", StringComparer.OrdinalIgnoreCase) == true;

        items.Add(Item(Accounts, "kilit", plain ? "bad" : "warn",
            plain ? "Otomatik oturum açma etkin ve parola kayıt defterinde açık duruyor" : "Otomatik oturum açma etkin",
            "Bilgisayar açılınca parola sormadan masaüstüne geliyor." + (plain ? " Parola kayıt defterinde şifrelenmeden saklanıyor; bilgisayara erişen herkes okuyabilir." : ""),
            "Gelişmiş Kullanıcı Hesapları'nda 'Kullanıcıların bu bilgisayarı kullanması için kullanıcı adı ve parola girmeleri gerekir' kutusunu işaretleyin.",
            "Kullanıcı Hesaplarını Aç", "netplwiz.exe"));
    }

    // ------------------------------------------------------------------ uzaktan erişim

    private static void RemoteAccess(List<DiagnosisItem> items)
    {
        const string ts = @"SYSTEM\CurrentControlSet\Control\Terminal Server";
        bool rdp = Reg(ts, "fDenyTSConnections") is int deny && deny == 0;
        if (rdp)
        {
            bool nla = Reg(ts + @"\WinStations\RDP-Tcp", "UserAuthentication") is int auth && auth == 1;
            items.Add(Item(Remote, "vpn", nla ? "warn" : "bad", nla ? "Uzak Masaüstü açık" : "Uzak Masaüstü açık ve ağ düzeyinde kimlik doğrulama kapalı",
                "Bu bilgisayara ağdan Uzak Masaüstü ile bağlanılabilir. Modemde 3389 portu dışarı açıksa internetten sürekli parola denemesi yapılır.",
                "Kullanmıyorsanız kapatın. Kullanıyorsanız güçlü parola kullanın, 3389 portunu modemde dışarı açmayın; dışarıdan erişim için VPN kullanın.",
                "Uzak Masaüstü Ayarlarını Aç", "ms-settings:remotedesktop"));
        }
        else
        {
            items.Add(Item(Remote, "vpn", "ok", "Uzak Masaüstü kapalı", "Bu bilgisayara Uzak Masaüstü ile bağlanılamaz."));
        }

        if (Reg(@"SYSTEM\CurrentControlSet\Control\Remote Assistance", "fAllowToGetHelp") is int help && help == 1)
            items.Add(Item(Remote, "kullanici", "off", "Uzaktan Yardım davetleri açık",
                "Siz davet göndermedikçe kimse bağlanamaz; kullanmıyorsanız kapatabilirsiniz.",
                "Gelişmiş Sistem Özellikleri > Uzak sekmesinden kapatılır.", "Sistem Özelliklerini Aç", "SystemPropertiesRemote.exe"));

        try
        {
            using var service = new ServiceController("RemoteRegistry");
            if (service.Status == ServiceControllerStatus.Running)
                items.Add(Item(Remote, "kayit_defteri", "warn", "Uzak Kayıt Defteri servisi çalışıyor",
                    "Ağdaki yetkili bir kullanıcı bu bilgisayarın kayıt defterini uzaktan okuyup değiştirebilir.",
                    "Süreçler & Servisler sekmesinden 'RemoteRegistry' servisini durdurup başlangıcını Devre Dışı yapın (şirket ağında uzaktan yönetim kullanılıyorsa dokunmayın)."));
        }
        catch
        {
            // servis yok
        }
    }

    private static void Smb1(List<DiagnosisItem> items)
    {
        bool server = Reg(@"SYSTEM\CurrentControlSet\Services\LanmanServer\Parameters", "SMB1") is int smb && smb == 1;
        bool client = Reg(@"SYSTEM\CurrentControlSet\Services\mrxsmb10", "Start") is int start && start != 4;
        if (server || client)
            items.Add(Item(Remote, "ag", "warn", "Eski dosya paylaşım protokolü (SMB1) etkin",
                "SMB1, WannaCry gibi fidye yazılımlarının yayılmak için kullandığı eski protokoldür. Yalnızca çok eski yazıcı/tarayıcı ve NAS cihazları ister.",
                "Ağınızda eski bir cihaz 'klasöre tara' için buna ihtiyaç duymuyorsa Windows Özelliklerini Aç/Kapat'tan 'SMB 1.0/CIFS Dosya Paylaşımı Desteği'ni kaldırın.",
                "Windows Özelliklerini Aç", "OptionalFeatures.exe"));
        else
            items.Add(Item(Remote, "ag", "ok", "Eski dosya paylaşım protokolü (SMB1) kapalı", "Yalnızca güncel SMB sürümleri kullanılıyor."));
    }

    // ------------------------------------------------------------------ şifreleme ve donanım

    private static void BitLocker(List<DiagnosisItem> items)
    {
        var system = (Environment.GetEnvironmentVariable("SystemDrive") ?? "C:").ToUpperInvariant();
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\CIMV2\Security\MicrosoftVolumeEncryption",
                "SELECT DriveLetter, ProtectionStatus FROM Win32_EncryptableVolume");
            foreach (ManagementBaseObject volume in searcher.Get())
            {
                using (volume)
                {
                    if (!string.Equals(volume["DriveLetter"]?.ToString(), system, StringComparison.OrdinalIgnoreCase)) continue;
                    bool on = Convert.ToInt32(volume["ProtectionStatus"] ?? 0) == 1;
                    items.Add(on
                        ? Item(Hardware, "kilit", "ok", $"Sistem sürücüsü ({system}) BitLocker ile şifreli", "Bilgisayar çalınsa bile disk başka bir bilgisayarda okunamaz. Kurtarma anahtarınızı güvenli bir yerde saklayın.")
                        : Item(Hardware, "kilit", "off", $"Sistem sürücüsü ({system}) şifreli değil",
                            "Disk çıkarılıp başka bir bilgisayara takılırsa dosyalar parolasız okunabilir.",
                            "Dizüstü bilgisayarda ya da müşteri verisi tutulan bilgisayarda BitLocker'ı açmanız önerilir. Açmadan önce kurtarma anahtarını bilgisayarın DIŞINDA bir yere kaydedin.",
                            "BitLocker Ayarlarını Aç", "control.exe /name Microsoft.BitLockerDriveEncryption"));
                    return;
                }
            }
        }
        catch
        {
            // ad alanı yok: Windows Home
        }
        items.Add(Item(Hardware, "kilit", "off", "BitLocker bu Windows sürümünde yok ya da okunamadı",
            "Windows Home sürümünde BitLocker yerine bazı cihazlarda 'Cihaz şifrelemesi' bulunur.", "", "Cihaz Şifrelemesi Ayarlarını Aç", "ms-settings:deviceencryption"));
    }

    private static void SecureBootAndTpm(List<DiagnosisItem> items)
    {
        var secure = Reg(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State", "UEFISecureBootEnabled");
        if (secure is int value)
            items.Add(value == 1
                ? Item(Hardware, "bilgisayar", "ok", "Güvenli Önyükleme (Secure Boot) açık", "Açılışta yalnızca imzalı önyükleyiciler çalışabilir.")
                : Item(Hardware, "bilgisayar", "warn", "Güvenli Önyükleme (Secure Boot) kapalı",
                    "Açılış sırasında araya giren zararlı yazılımlara (bootkit) karşı koruma devre dışı.", "Bilgisayarın BIOS/UEFI ayarlarından Secure Boot'u etkinleştirin."));
        else
            items.Add(Item(Hardware, "bilgisayar", "off", "Güvenli Önyükleme desteklenmiyor ya da eski BIOS kipinde", "Bilgisayar UEFI yerine eski BIOS (Legacy) kipinde açılıyor olabilir."));

        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\CIMV2\Security\MicrosoftTpm", "SELECT IsEnabled_InitialValue, SpecVersion FROM Win32_Tpm");
            foreach (ManagementBaseObject tpm in searcher.Get())
            {
                using (tpm)
                {
                    bool enabled = tpm["IsEnabled_InitialValue"] is true;
                    var version = (tpm["SpecVersion"]?.ToString() ?? "").Split(',')[0].Trim();
                    items.Add(Item(Hardware, "islemci", enabled ? "ok" : "warn", enabled ? $"TPM güvenlik yongası etkin (sürüm {version})" : "TPM güvenlik yongası var ama kapalı",
                        "TPM; BitLocker, Windows Hello ve Windows 11 için gereklidir.", enabled ? "" : "BIOS/UEFI ayarlarından TPM'i (Intel PTT / AMD fTPM) etkinleştirin."));
                    return;
                }
            }
        }
        catch
        {
            // TPM ad alanı yok
        }
        items.Add(Item(Hardware, "islemci", "off", "TPM güvenlik yongası bulunamadı", "Eski bilgisayarlarda bulunmaz ya da BIOS'tan kapatılmıştır. Windows 11 için TPM 2.0 gerekir."));
    }

    private static void RestorePoints(List<DiagnosisItem> items)
    {
        bool enabled = new RestorePointService().IsProtectionEnabled();
        items.Add(enabled
            ? Item(Hardware, "yedek", "ok", "Sistem geri yükleme koruması açık", "Kötü giden bir sürücü ya da güncellemeden sonra Windows eski hâline döndürülebilir.")
            : Item(Hardware, "yedek", "warn", "Sistem geri yükleme koruması kapalı",
                "Geri yükleme noktası alınmıyor; bozulan bir kurulumdan geri dönüş yolu yok.", "Genel Bakış & Yedekleme sekmesinden korumayı açıp bir geri yükleme noktası oluşturun."));
    }

    // ------------------------------------------------------------------ eylemler

    private static string MpCmdRun => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Windows Defender", "MpCmdRun.exe");
    public static bool HasDefender => File.Exists(MpCmdRun);

    public static RepairAction QuickScan => new()
    {
        Id = "defender_quick", Category = "Güvenlik", Image = "kalkan", Title = "Hızlı Virüs Taraması",
        Description = "Windows Defender ile zararlı yazılımların en sık yerleştiği alanları tarar.", Duration = "2-15 dk",
        Steps = new[] { new RepairStep(MpCmdRun, "-Scan -ScanType 1", IgnoreExitCode: true) }
    };

    public static RepairAction UpdateSignatures => new()
    {
        Id = "defender_update", Category = "Güvenlik", Image = "kalkan", Title = "Defender Tanımlarını Güncelle",
        Description = "En yeni virüs tanımlarını Microsoft'tan indirir.", Duration = "1-3 dk",
        Steps = new[] { new RepairStep(MpCmdRun, "-SignatureUpdate", IgnoreExitCode: true) }
    };
}
