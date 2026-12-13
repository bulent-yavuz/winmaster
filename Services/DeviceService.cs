using System.Management;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using WinMasterPro.Models;

namespace WinMasterPro.Services;

/// <summary>
/// Bilgisayara bağlı tüm aygıtları (yazıcı, tarayıcı, kamera, ses, ağ, ekran kartı...) ve sürücülerini
/// denetler; eksik / sorunlu olanları bulur; Windows Update'in sürücü kataloğundan sürücü arar ve kurar.
/// </summary>
public sealed class DeviceService
{
    // ================================================================== SINIFLAR → KATEGORİLER

    private sealed record ClassInfo(string Category, string Image);

    private static readonly Dictionary<string, ClassInfo> Classes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Printer"] = new("Yazıcılar", "yazici"),
        ["PrintQueue"] = new("Yazıcılar", "yazici"),
        ["WSDPrintDevice"] = new("Yazıcılar", "yazici"),
        ["Image"] = new("Tarayıcılar ve Görüntüleme Aygıtları", "tarayici"),
        ["Camera"] = new("Kameralar", "kamera"),
        ["WPD"] = new("Telefon, Fotoğraf Makinesi ve Taşınabilir Aygıtlar", "kamera"),
        ["Display"] = new("Ekran Kartları", "ekran_karti"),
        ["Monitor"] = new("Monitörler", "ekran"),
        ["Net"] = new("Ağ Bağdaştırıcıları", "ag"),
        ["Bluetooth"] = new("Bluetooth", "bluetooth"),
        ["MEDIA"] = new("Ses Aygıtları", "ses"),
        ["AudioEndpoint"] = new("Ses Aygıtları", "ses"),
        ["USB"] = new("USB Denetleyicileri ve Aygıtları", "usb"),
        ["USBDevice"] = new("USB Denetleyicileri ve Aygıtları", "usb"),
        ["HIDClass"] = new("Klavye, Fare ve Giriş Aygıtları", "klavye"),
        ["Keyboard"] = new("Klavye, Fare ve Giriş Aygıtları", "klavye"),
        ["Mouse"] = new("Klavye, Fare ve Giriş Aygıtları", "fare"),
        ["DiskDrive"] = new("Diskler ve Depolama", "disk"),
        ["CDROM"] = new("Diskler ve Depolama", "disk"),
        ["SCSIAdapter"] = new("Diskler ve Depolama", "disk"),
        ["HDC"] = new("Diskler ve Depolama", "disk"),
        ["Battery"] = new("Pil ve Güç", "pil"),
        ["Biometric"] = new("Güvenlik Aygıtları", "gizlilik"),
        ["SmartCardReader"] = new("Güvenlik Aygıtları", "gizlilik"),
        ["SecurityDevices"] = new("Güvenlik Aygıtları", "gizlilik"),
        ["Ports"] = new("Bağlantı Noktaları ve Modemler", "port"),
        ["Modem"] = new("Bağlantı Noktaları ve Modemler", "port"),
        ["Processor"] = new("İşlemci", "islemci")
    };

    /// <summary>Donanım olmayan, listeyi kalabalıklaştıran sınıflar (sorunlu değillerse gösterilmez).</summary>
    private static readonly HashSet<string> Hidden = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "SoftwareDevice", "SoftwareComponent", "Volume", "VolumeSnapshot", "Computer", "LegacyDriver",
        "Firmware", "Extension", "Endpoint", "NetService", "NetClient", "NetTrans", "DiskDrive.Volume", "PrintQueue", "Processor"
    };

    /// <summary>Sürücüsü eskiyince gerçekten fark yaratan sınıflar.</summary>
    private static readonly HashSet<string> AgingMatters = new(StringComparer.OrdinalIgnoreCase)
        { "Display", "Net", "MEDIA", "Bluetooth", "Printer", "Image", "Camera" };

    // ================================================================== AYGIT ENVANTERİ

    public Task<List<DeviceInfo>> GetDevicesAsync()
    {
        return Task.Run(() =>
        {
            // Sürücü bilgileri (aygıt kimliğine göre)
            var drivers = new Dictionary<string, (string Provider, string Version, DateTime Date, string Inf, bool Signed)>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using var ds = new ManagementObjectSearcher(@"root\cimv2",
                    "SELECT DeviceID, DriverProviderName, DriverVersion, DriverDate, InfName, IsSigned FROM Win32_PnPSignedDriver");
                using var dr = ds.Get();
                foreach (ManagementBaseObject d in dr)
                {
                    using (d)
                    {
                        var id = d["DeviceID"]?.ToString();
                        if (string.IsNullOrEmpty(id)) continue;
                        DateTime date = DateTime.MinValue;
                        try
                        {
                            var raw = d["DriverDate"]?.ToString();
                            if (!string.IsNullOrEmpty(raw)) date = ManagementDateTimeConverter.ToDateTime(raw);
                        }
                        catch
                        {
                            // tarih yok
                        }

                        bool signed = true;
                        try
                        {
                            if (d["IsSigned"] is bool b) signed = b;
                        }
                        catch
                        {
                            // imza bilgisi yok
                        }

                        drivers[id] = (d["DriverProviderName"]?.ToString() ?? "", d["DriverVersion"]?.ToString() ?? "", date,
                            d["InfName"]?.ToString() ?? "", signed);
                    }
                }
            }
            catch
            {
                // sürücü listesi alınamadıysa aygıtlar sürücü bilgisi olmadan listelenir
            }

            var list = new List<DeviceInfo>();
            using var searcher = new ManagementObjectSearcher(@"root\cimv2",
                "SELECT Name, DeviceID, PNPClass, Manufacturer, ConfigManagerErrorCode, HardwareID FROM Win32_PnPEntity");
            using var results = searcher.Get();
            foreach (ManagementBaseObject e in results)
            {
                using (e)
                {
                    var id = e["DeviceID"]?.ToString() ?? "";
                    var name = e["Name"]?.ToString() ?? "";
                    var cls = e["PNPClass"]?.ToString() ?? "";
                    var maker = e["Manufacturer"]?.ToString() ?? "";
                    int code = Convert.ToInt32(e["ConfigManagerErrorCode"] ?? 0);
                    var hardwareId = e["HardwareID"] is string[] ids && ids.Length > 0 ? ids[0] : "";

                    if (code == 0 && (Hidden.Contains(cls) || id.StartsWith(@"ROOT\", StringComparison.OrdinalIgnoreCase) ||
                                      id.StartsWith(@"SWD\", StringComparison.OrdinalIgnoreCase) || id.StartsWith(@"HTREE\", StringComparison.OrdinalIgnoreCase)))
                        continue;

                    bool hasDriver = drivers.TryGetValue(id, out var driver);
                    var vid = Regex.Match(id, @"VID_([0-9A-Fa-f]{4})");
                    if (vid.Success && PrinterService.Vendors.TryGetValue(vid.Groups[1].Value, out var vendorName) &&
                        (maker.Length == 0 || maker.StartsWith("(", StringComparison.Ordinal) || maker.Contains("Microsoft", StringComparison.OrdinalIgnoreCase)))
                        maker = vendorName;

                    var info = Classes.TryGetValue(cls, out var c) ? c
                        : code != 0 ? new ClassInfo("Tanınmayan ve Sorunlu Aygıtlar", "cokme")
                        : new ClassInfo("Diğer Aygıtlar", "islemci");
                    if (code != 0 && cls.Length == 0) info = new ClassInfo("Tanınmayan ve Sorunlu Aygıtlar", "cokme");

                    bool external = id.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase) ||
                                    id.StartsWith(@"USBPRINT\", StringComparison.OrdinalIgnoreCase) ||
                                    id.StartsWith(@"USBSTOR\", StringComparison.OrdinalIgnoreCase) ||
                                    id.StartsWith(@"BTH", StringComparison.OrdinalIgnoreCase) ||
                                    id.StartsWith(@"WPDBUSENUM", StringComparison.OrdinalIgnoreCase);

                    // --- Eksik / uyarı değerlendirmesi
                    string issue = "", kind = "ok";
                    var lower = name.ToLowerInvariant();
                    bool microsoftDriver = hasDriver && driver.Provider.Contains("Microsoft", StringComparison.OrdinalIgnoreCase);

                    if (code != 0)
                    {
                        issue = PrinterService.ErrorText(code);
                        kind = code == 22 ? "warn" : "bad";
                    }
                    else if (lower.Contains("microsoft basic display") || lower.Contains("temel görüntü"))
                    {
                        issue = "EKRAN KARTI SÜRÜCÜSÜ YÜKLÜ DEĞİL. Windows geçici temel sürücüyle çalışıyor: düşük çözünürlük, yavaş grafik, oyunlar ve video hızlandırma çalışmaz.";
                        kind = "bad";
                    }
                    else if (hasDriver && !driver.Signed)
                    {
                        issue = "Sürücünün dijital imzası yok. Kaynağını bilmiyorsanız üreticinin güncel sürücüsüyle değiştirin.";
                        kind = "warn";
                    }
                    else if (cls.Equals("MEDIA", StringComparison.OrdinalIgnoreCase) && microsoftDriver && lower.Contains("high definition audio"))
                    {
                        issue = "Ses kartı Microsoft'un genel sürücüsüyle çalışıyor. Ses var ama üreticinin sürücüsü kurulursa gürültü engelleme, ses efektleri ve doğru giriş/çıkış algılama çalışır.";
                        kind = "warn";
                    }
                    else if (cls.Equals("Printer", StringComparison.OrdinalIgnoreCase) && microsoftDriver)
                    {
                        issue = "Yazıcı Microsoft'un genel sınıf sürücüsüyle kurulu. Yazdırır ama tarama, mürekkep düzeyi, kâğıt türü gibi özellikler için üreticinin tam sürücüsü gerekir.";
                        kind = "warn";
                    }
                    else if (hasDriver && !microsoftDriver && AgingMatters.Contains(cls) && driver.Date > DateTime.MinValue &&
                             DateTime.Now - driver.Date > TimeSpan.FromDays(365 * 4))
                    {
                        issue = $"Sürücü {driver.Date:yyyy} tarihli ({(int)((DateTime.Now - driver.Date).TotalDays / 365)} yıllık). Çalışıyorsa zorunlu değil; sorun yaşıyorsanız güncelleyin.";
                        kind = "warn";
                    }

                    list.Add(new DeviceInfo
                    {
                        Name = name.Length > 0 ? name : "(adsız aygıt)",
                        DeviceId = id,
                        HardwareId = hardwareId,
                        ClassName = cls,
                        Category = info.Category,
                        Image = info.Image,
                        Manufacturer = maker,
                        ErrorCode = code,
                        ErrorText = PrinterService.ErrorText(code),
                        IsExternal = external,
                        DriverProvider = hasDriver ? driver.Provider : "",
                        DriverVersion = hasDriver ? driver.Version : "",
                        DriverDate = hasDriver ? driver.Date : DateTime.MinValue,
                        InfName = hasDriver ? driver.Inf : "",
                        IsSigned = !hasDriver || driver.Signed,
                        HasDriver = hasDriver && driver.Version.Length > 0,
                        Issue = issue,
                        BadgeKind = kind
                    });
                }
            }

            return list.OrderBy(d => d.BadgeKind == "bad" ? 0 : d.BadgeKind == "warn" ? 1 : 2)
                .ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        });
    }

    // ================================================================== DENETİM

    private static string StepsFor(DeviceInfo d)
    {
        if (d.ErrorCode == 22) return "Aygıtın kartındaki 'Aygıtı Etkinleştir' düğmesine basın.";
        if (d.ErrorCode is 43 or 10 or 24 or 45)
            return "1) Dış aygıtsa kabloyu çıkarıp başka bir porta takın; başka kablo deneyin.\n" +
                   "2) Aygıtın kartındaki 'Kaldır ve Yeniden Tanıt' düğmesine basın.\n" +
                   "3) Düzelmezse 'Windows Update'ten Sürücü Bul' ile ya da üreticinin paketini kurarak sürücüyü yenileyin.";
        return "1) 'Windows Update'ten Sürücü Bul' düğmesine basın: Microsoft'un kataloğunda bu aygıtın sürücüsü varsa listede çıkar ve tek tıkla kurulur.\n" +
               "2) Listede çıkmazsa aygıtın kartındaki 'Üretici Sürücüsünü İnternette Ara' düğmesiyle üreticinin destek sayfasını bulun, kurulum paketini indirip çalıştırın.\n" +
               "3) Sürücü dosyalarını bir klasöre indirdiyseniz 'Klasörden Sürücü Kur' ile o klasörü gösterin.";
    }

    /// <summary>Aygıt listesinden eksikleri ve genel durumu özetleyen bulgular üretir.</summary>
    public List<DiagnosisItem> Diagnose(IReadOnlyList<DeviceInfo> devices)
    {
        var items = new List<DiagnosisItem>();

        foreach (var d in devices.Where(d => d.BadgeKind == "bad"))
        {
            items.Add(new DiagnosisItem
            {
                Title = d.Name + (d.Manufacturer.Length > 0 && !d.Name.Contains(d.Manufacturer, StringComparison.OrdinalIgnoreCase) ? $"  ({d.Manufacturer})" : ""),
                Detail = d.Issue + (d.HardwareId.Length > 0 ? $"\nDonanım kimliği: {d.HardwareId}" : ""),
                Steps = StepsFor(d),
                BadgeKind = "bad",
                Image = d.Image
            });
        }

        foreach (var d in devices.Where(d => d.BadgeKind == "warn"))
        {
            items.Add(new DiagnosisItem
            {
                Title = d.Name,
                Detail = d.Issue,
                Steps = StepsFor(d),
                BadgeKind = "warn",
                Image = d.Image
            });
        }

        // Windows Update sürücü vermeyecek şekilde ayarlanmış mı?
        try
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = root.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate", false);
            if (Convert.ToInt32(key?.GetValue("ExcludeWUDriversInQualityUpdate", 0) ?? 0) == 1)
            {
                items.Add(new DiagnosisItem
                {
                    Title = "Windows Update ile sürücü yükleme ilkeyle kapatılmış",
                    Detail = "Yeni takılan aygıtların sürücüsü kendiliğinden gelmez. (İnce Ayarlar > Ağ & Güncelleme > 'Windows Update ile Sürücü Güncellemesini Engelle' açık.)",
                    Steps = "Yeni aygıtların otomatik tanınmasını istiyorsanız o ayarı kapatın. Buradaki 'Windows Update'ten Sürücü Bul' düğmesi bu ayardan bağımsız çalışır.",
                    BadgeKind = "warn",
                    Image = "guncelleme"
                });
            }
        }
        catch
        {
            // ilke okunamadı
        }

        int external = devices.Count(d => d.IsExternal);
        if (items.Count == 0)
        {
            items.Add(new DiagnosisItem
            {
                Title = "Tüm aygıtlar çalışıyor",
                Detail = $"{devices.Count} aygıt denetlendi ({external} tanesi USB / dış aygıt). Sürücüsü eksik, sorunlu ya da devre dışı aygıt yok.",
                BadgeKind = "ok",
                Image = "saglik"
            });
        }

        return items;
    }

    // ================================================================== WINDOWS UPDATE: SÜRÜCÜ ARA / KUR

    private const string MicrosoftUpdateServiceId = "7971f918-a847-4430-9279-4a52d1efe18d";
    private dynamic? _session;

    private static T Try<T>(Func<T> read, T fallback)
    {
        try
        {
            return read();
        }
        catch
        {
            return fallback;
        }
    }

    /// <summary>
    /// Windows Update Agent üzerinden bu bilgisayarın aygıtları için yayımlanmış, henüz kurulmamış
    /// sürücüleri arar. Sürücüler Microsoft'un imzalı kataloğundan gelir.
    /// </summary>
    public Task<List<DriverUpdateInfo>> SearchDriversAsync(Action<string> log)
    {
        return Task.Run(() =>
        {
            var type = Type.GetTypeFromProgID("Microsoft.Update.Session")
                       ?? throw new InvalidOperationException("Windows Update bileşeni bulunamadı.");
            dynamic session = Activator.CreateInstance(type)!;
            session.ClientApplicationID = "WinMasterPro";
            _session = session;

            const string criteria = "IsInstalled=0 and Type='Driver' and IsHidden=0";
            dynamic result;
            try
            {
                // Önce Microsoft Update (tam sürücü kataloğu)
                log("Microsoft Update sürücü kataloğu sorgulanıyor (bir-iki dakika sürebilir)...");
                dynamic searcher = session.CreateUpdateSearcher();
                searcher.ServerSelection = 3; // ssOthers
                searcher.ServiceID = MicrosoftUpdateServiceId;
                searcher.Online = true;
                result = searcher.Search(criteria);
            }
            catch (Exception first)
            {
                log("Microsoft Update yanıt vermedi (" + first.Message.Trim() + "); Windows Update deneniyor...");
                dynamic searcher = session.CreateUpdateSearcher();
                searcher.ServerSelection = 2; // ssWindowsUpdate
                searcher.Online = true;
                result = searcher.Search(criteria);
            }

            var list = new List<DriverUpdateInfo>();
            int count = (int)result.Updates.Count;
            for (int i = 0; i < count; i++)
            {
                dynamic u = result.Updates.Item(i);
                string cls = Try(() => (string)u.DriverClass, "") ?? "";
                var image = Classes.TryGetValue(cls, out var c) ? c.Image : "surucu";
                list.Add(new DriverUpdateInfo
                {
                    Title = Try(() => (string)u.Title, "Sürücü") ?? "Sürücü",
                    Model = Try(() => (string)u.DriverModel, "") ?? "",
                    Provider = Try(() => (string)u.DriverProvider, "") ?? Try(() => (string)u.DriverManufacturer, "") ?? "",
                    DriverClass = cls,
                    HardwareId = Try(() => (string)u.DriverHardwareID, "") ?? "",
                    Date = Try(() => (DateTime)u.DriverVerDate, DateTime.MinValue),
                    SizeBytes = Try(() => (long)(decimal)u.MaxDownloadSize, 0L),
                    Description = Try(() => (string)u.Description, "") ?? "",
                    Image = image,
                    Handle = u
                });
            }

            log($"{list.Count} sürücü bulundu.");
            return list;
        });
    }

    private static string ResultText(int code) => code switch
    {
        2 => "başarılı",
        3 => "başarılı (uyarılarla)",
        4 => "BAŞARISIZ",
        5 => "iptal edildi",
        _ => "kod " + code
    };

    /// <summary>Seçilen sürücüleri sırayla indirir ve kurar. Yeniden başlatma gerekip gerekmediğini döndürür.</summary>
    public Task<(int Installed, bool RebootRequired)> InstallDriversAsync(IReadOnlyList<DriverUpdateInfo> updates, Action<string> log,
        CancellationToken ct)
    {
        return Task.Run(() =>
        {
            dynamic session = _session ?? throw new InvalidOperationException("Önce sürücü araması yapın.");
            var collType = Type.GetTypeFromProgID("Microsoft.Update.UpdateColl")
                           ?? throw new InvalidOperationException("Windows Update bileşeni bulunamadı.");

            int installed = 0;
            bool reboot = false;

            foreach (var update in updates)
            {
                ct.ThrowIfCancellationRequested();
                if (update.Handle == null) continue;
                dynamic u = update.Handle;
                log($"══════ {update.Title} ══════");

                try
                {
                    if (!Try(() => (bool)u.EulaAccepted, true)) u.AcceptEula();

                    dynamic one = Activator.CreateInstance(collType)!;
                    one.Add(u);

                    update.State = "İndiriliyor...";
                    log("> İndiriliyor" + (update.SizeBytes > 0 ? $" ({Format.Bytes(update.SizeBytes)})" : "") + "...");
                    dynamic downloader = session.CreateUpdateDownloader();
                    downloader.Updates = one;
                    dynamic download = downloader.Download();
                    int downloadCode = (int)download.ResultCode;
                    log("  İndirme: " + ResultText(downloadCode));
                    if (downloadCode is not (2 or 3))
                    {
                        update.State = "İndirilemedi";
                        continue;
                    }

                    ct.ThrowIfCancellationRequested();
                    update.State = "Kuruluyor...";
                    log("> Kuruluyor...");
                    dynamic installer = session.CreateUpdateInstaller();
                    installer.Updates = one;
                    dynamic install = installer.Install();
                    int installCode = (int)install.ResultCode;
                    log("  Kurulum: " + ResultText(installCode));

                    if (installCode is 2 or 3)
                    {
                        installed++;
                        update.State = "KURULDU";
                        update.IsSelected = false;
                        if (Try(() => (bool)install.RebootRequired, false)) reboot = true;
                    }
                    else
                    {
                        int hr = Try(() => (int)install.GetUpdateResult(0).HResult, 0);
                        update.State = "Kurulamadı";
                        if (hr != 0) log($"  Hata kodu: 0x{hr:X8}");
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    update.State = "Hata";
                    log("  ✖ " + ex.Message.Trim());
                }
            }

            log($"✔ {installed} / {updates.Count} sürücü kuruldu." + (reboot ? "  Değişikliklerin tamamlanması için bilgisayarı yeniden başlatın." : ""));
            log("");
            return (installed, reboot);
        }, ct);
    }

    // ================================================================== AYGIT İŞLEMLERİ (pnputil)

    private static string Quote(string value)
    {
        if (value.Contains('"')) throw new ArgumentException("Geçersiz değer.");
        return "\"" + value + "\"";
    }

    public static RepairAction SetEnabled(DeviceInfo device, bool enable) => new()
    {
        Id = "pnp_toggle",
        Title = (enable ? "Aygıtı etkinleştir: " : "Aygıtı devre dışı bırak: ") + device.Name,
        Steps = new[] { new RepairStep("pnputil.exe", (enable ? "/enable-device " : "/disable-device ") + Quote(device.DeviceId)) }
    };

    public static RepairAction Reinstall(DeviceInfo device) => new()
    {
        Id = "pnp_reinstall",
        Title = "Kaldır ve yeniden tanıt: " + device.Name,
        Steps = new[]
        {
            new RepairStep("pnputil.exe", "/remove-device " + Quote(device.DeviceId), IgnoreExitCode: true),
            new RepairStep("pnputil.exe", "/scan-devices")
        }
    };

    /// <summary>Bir klasördeki (alt klasörler dahil) tüm sürücü .inf dosyalarını sürücü deposuna ekler ve uygun aygıtlara kurar.</summary>
    public static RepairAction InstallFromFolder(string folder) => new()
    {
        Id = "pnp_addfolder",
        Title = "Klasörden sürücü kur: " + folder,
        Steps = new[]
        {
            new RepairStep("pnputil.exe", "/add-driver " + Quote(System.IO.Path.Combine(folder, "*.inf")) + " /subdirs /install"),
            new RepairStep("pnputil.exe", "/scan-devices", IgnoreExitCode: true)
        }
    };

    /// <summary>Kurulu tüm üçüncü taraf sürücüleri bir klasöre yedekler (format sonrası geri kurmak için).</summary>
    public static RepairAction ExportDrivers(string folder) => new()
    {
        Id = "pnp_export",
        Title = "Sürücüleri yedekle: " + folder,
        Steps = new[] { new RepairStep("pnputil.exe", "/export-driver * " + Quote(folder)) }
    };

    public static readonly RepairAction Rescan = new()
    {
        Id = "pnp_rescan",
        Title = "Aygıtları yeniden tara",
        Steps = new[] { new RepairStep("pnputil.exe", "/scan-devices") }
    };

    /// <summary>Üreticinin sürücü sayfasını bulmak için tarayıcıda açılacak arama adresi.</summary>
    public static string SearchUrl(DeviceInfo device)
    {
        var name = device.Name;
        var maker = device.Manufacturer;
        var query = (maker.Length > 0 && !name.Contains(maker, StringComparison.OrdinalIgnoreCase) && !maker.StartsWith("(", StringComparison.Ordinal)
            ? maker + " " + name
            : name);
        // Adı olmayan (tanınmayan) aygıtta donanım kimliği aranır.
        if (device.HasProblem && device.HardwareId.Length > 0 && (name.StartsWith("(") || name.Contains("Unknown", StringComparison.OrdinalIgnoreCase) || name.Contains("Bilinmeyen", StringComparison.OrdinalIgnoreCase)))
            query = device.HardwareId;
        return "https://www.bing.com/search?q=" + Uri.EscapeDataString(query + " driver Windows " + (SystemInfoService.CurrentBuild >= 22000 ? "11" : "10"));
    }
}
