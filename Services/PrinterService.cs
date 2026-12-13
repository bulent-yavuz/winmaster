using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.Management;
using System.ServiceProcess;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using WinMasterPro.Models;

namespace WinMasterPro.Services;

/// <summary>
/// Yazıcılar, yazdırma kuyruğu, yazdırma biriktiricisi (Spooler) ve USB'den takılan yazıcı
/// aygıtlarıyla ilgili okuma, iptal, sıfırlama ve sorun tespiti işlemleri.
/// </summary>
public sealed class PrinterService
{
    private readonly RegistryTweakService _registry;

    public PrinterService(RegistryTweakService registry)
    {
        _registry = registry;
    }

    // ================================================================== YAZICILAR

    private static readonly string[] VirtualMarkers =
        { "pdf", "xps", "onenote", "fax", "faks", "microsoft print", "send to", "snagit", "anydesk", "document writer" };

    public Task<List<PrinterInfo>> GetPrintersAsync()
    {
        return Task.Run(() =>
        {
            var jobs = ReadJobs();
            var list = new List<PrinterInfo>();

            using var searcher = new ManagementObjectSearcher(@"root\cimv2", "SELECT * FROM Win32_Printer");
            using var results = searcher.Get();
            foreach (ManagementBaseObject p in results)
            {
                using (p)
                {
                    string S(string name)
                    {
                        try
                        {
                            return p[name]?.ToString()?.Trim() ?? "";
                        }
                        catch
                        {
                            return "";
                        }
                    }

                    bool B(string name) => bool.TryParse(S(name), out var b) && b;
                    int I(string name) => int.TryParse(S(name), out var i) ? i : 0;

                    var name = S("Name");
                    if (name.Length == 0) continue;

                    int status = I("PrinterStatus");
                    int error = I("DetectedErrorState");
                    int extended = I("ExtendedPrinterStatus");
                    bool offline = B("WorkOffline") || status == 7 || extended == 7 || error == 9;
                    bool hasError = error is 4 or 6 or 7 or 8 or 10 or 11 || extended is 9 or 10 or 11 or 12 or 13;

                    var errorText = error switch
                    {
                        3 => "Kâğıt azalıyor",
                        4 => "KÂĞIT YOK",
                        5 => "Toner / mürekkep azalıyor",
                        6 => "TONER / MÜREKKEP YOK",
                        7 => "KAPAK AÇIK",
                        8 => "KÂĞIT SIKIŞTI",
                        9 => "Çevrimdışı",
                        10 => "SERVİS GEREKİYOR",
                        11 => "Çıkış tepsisi dolu",
                        _ => ""
                    };
                    var statusText = errorText.Length > 0 ? errorText
                        : offline ? "Çevrimdışı"
                        : extended == 8 ? "Duraklatıldı"
                        : status switch
                        {
                            3 => "Hazır",
                            4 => "Yazdırıyor",
                            5 => "Isınıyor",
                            6 => "Yazdırma durdu",
                            _ => "Durum bilinmiyor"
                        };

                    var lower = (name + " " + S("DriverName")).ToLowerInvariant();
                    var port = S("PortName");
                    int count = jobs.Count(j => j.Printer.Equals(name, StringComparison.OrdinalIgnoreCase));

                    var details = new List<InfoPair>();
                    void Add(string label, string value)
                    {
                        if (!string.IsNullOrWhiteSpace(value)) details.Add(new InfoPair(label, value));
                    }

                    Add("Durum", statusText);
                    Add("Sürücü", S("DriverName"));
                    Add("Bağlantı noktası", port + PortHint(port));
                    Add("Bağlantı türü", B("Network") ? "Ağ yazıcısı" : port.StartsWith("USB", StringComparison.OrdinalIgnoreCase) ? "USB" : "Yerel");
                    Add("Varsayılan yazıcı", B("Default") ? "Evet" : "Hayır");
                    Add("Çevrimdışı kullan", B("WorkOffline") ? "AÇIK (yazıcı çevrimdışı çalışmaya zorlanmış)" : "Kapalı");
                    Add("Paylaşım", B("Shared") ? "Paylaşılıyor: " + S("ShareName") : "Paylaşılmıyor");
                    Add("Konum", S("Location"));
                    Add("Açıklama", S("Comment"));
                    Add("Yazdırma işlemcisi", S("PrintProcessor"));
                    var res = S("HorizontalResolution");
                    if (res.Length > 0 && res != "0") Add("Çözünürlük", $"{res} x {S("VerticalResolution")} dpi");
                    Add("Kuyruktaki iş", count.ToString());

                    list.Add(new PrinterInfo
                    {
                        Name = name,
                        Driver = S("DriverName"),
                        Port = port,
                        IsDefault = B("Default"),
                        IsOffline = offline,
                        HasError = hasError,
                        IsNetwork = B("Network"),
                        IsVirtual = VirtualMarkers.Any(lower.Contains) || port.Equals("PORTPROMPT:", StringComparison.OrdinalIgnoreCase) || port.Equals("nul:", StringComparison.OrdinalIgnoreCase),
                        StatusText = statusText,
                        JobCount = count,
                        Details = details
                    });
                }
            }

            return list.OrderBy(p => p.IsVirtual).ThenByDescending(p => p.IsDefault)
                .ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        });
    }

    private static string PortHint(string port)
    {
        if (port.StartsWith("USB", StringComparison.OrdinalIgnoreCase)) return "  (USB sanal yazıcı bağlantı noktası)";
        if (port.StartsWith("WSD", StringComparison.OrdinalIgnoreCase)) return "  (ağ üzerinden WSD)";
        if (port.StartsWith("IP_", StringComparison.OrdinalIgnoreCase) || Regex.IsMatch(port, @"^\d+\.\d+\.\d+\.\d+")) return "  (ağ, TCP/IP)";
        if (port.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) return "  (paralel)";
        return "";
    }

    /// <summary>Adı verilen yazıcının WMI nesnesini bulur (WQL kaçış sorunlarına girmemek için ada göre süzülür).</summary>
    private static ManagementObject FindPrinter(string name)
    {
        using var searcher = new ManagementObjectSearcher(@"root\cimv2", "SELECT * FROM Win32_Printer");
        foreach (ManagementObject p in searcher.Get())
        {
            if (string.Equals(p["Name"]?.ToString(), name, StringComparison.OrdinalIgnoreCase)) return p;
            p.Dispose();
        }
        throw new InvalidOperationException("Yazıcı bulunamadı: " + name);
    }

    private static Task InvokeAsync(string printer, string method, string failure)
    {
        return Task.Run(() =>
        {
            using var p = FindPrinter(printer);
            var result = Convert.ToUInt32(p.InvokeMethod(method, null) ?? 0u);
            if (result != 0) throw new InvalidOperationException($"{failure} (kod {result}).");
        });
    }

    public Task SetDefaultAsync(string printer) => InvokeAsync(printer, "SetDefaultPrinter", "Varsayılan yazıcı ayarlanamadı");
    public Task PrintTestPageAsync(string printer) => InvokeAsync(printer, "PrintTestPage", "Test sayfası gönderilemedi");
    public Task CancelAllJobsAsync(string printer) => InvokeAsync(printer, "CancelAllJobs", "İşler iptal edilemedi");
    public Task PauseAsync(string printer) => InvokeAsync(printer, "Pause", "Yazıcı duraklatılamadı");
    public Task ResumeAsync(string printer) => InvokeAsync(printer, "Resume", "Yazıcı sürdürülemedi");

    /// <summary>Windows'un kendi yazıcı pencerelerini açar: kuyruk (/o), özellikler (/p), tercihler (/e).</summary>
    public void OpenPrintUi(string printer, string verb)
    {
        if (printer.Contains('"')) throw new ArgumentException("Geçersiz yazıcı adı.");
        ProcessRunner.ShellStart("rundll32.exe", $"printui.dll,PrintUIEntry /{verb} /n \"{printer}\"");
    }

    /// <summary>Yazıcıyı Windows'tan kaldırır (sürücüsü kalır).</summary>
    public Task RemovePrinterAsync(string printer)
    {
        return Task.Run(() =>
        {
            using var p = FindPrinter(printer);
            p.Delete();
        });
    }

    /// <summary>
    /// Kullanıcının bu yazıcı için kaydettiği yazdırma tercihlerini (kâğıt boyutu, kalite, çift taraf...)
    /// siler; yazıcı sürücünün varsayılanlarına döner. Silmeden önce yedeği alınır.
    /// </summary>
    public string ResetPreferences(string printer)
    {
        var values = new[]
        {
            ("HKCU", @"Printers\DevModePerUser", printer),
            ("HKCU", @"Printers\DevModes2", printer)
        };
        var backup = _registry.CreateBackup(values, "Yazıcı tercihleri sıfırlandı: " + printer, "YAZICI_TERCIH");

        using var root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Default);
        foreach (var (_, path, name) in values)
        {
            using var key = root.OpenSubKey(path, true);
            if (key?.GetValue(name) != null) key.DeleteValue(name, false);
        }
        return backup;
    }

    // ================================================================== YAZDIRMA KUYRUĞU

    private static string JobStatus(uint mask, string fallback)
    {
        var parts = new List<string>();
        if ((mask & 2) != 0) parts.Add("HATA");
        if ((mask & 512) != 0) parts.Add("Engellendi");
        if ((mask & 1024) != 0) parts.Add("Kullanıcı müdahalesi gerekiyor");
        if ((mask & 64) != 0) parts.Add("Kâğıt bitti");
        if ((mask & 32) != 0) parts.Add("Yazıcı çevrimdışı");
        if ((mask & 4) != 0) parts.Add("Siliniyor");
        if ((mask & 1) != 0) parts.Add("Duraklatıldı");
        if ((mask & 16) != 0) parts.Add("Yazdırılıyor");
        if ((mask & 8) != 0) parts.Add("Biriktiriliyor");
        if ((mask & 128) != 0) parts.Add("Yazdırıldı");
        if ((mask & 2048) != 0) parts.Add("Yeniden başlatılıyor");
        return parts.Count > 0 ? string.Join(", ", parts) : fallback.Length > 0 ? fallback : "Bekliyor";
    }

    private static List<PrintJobInfo> ReadJobs()
    {
        var list = new List<PrintJobInfo>();
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\cimv2", "SELECT * FROM Win32_PrintJob");
            using var results = searcher.Get();
            foreach (ManagementBaseObject j in results)
            {
                using (j)
                {
                    // Name = "Yazıcı Adı, 12"
                    var full = j["Name"]?.ToString() ?? "";
                    var comma = full.LastIndexOf(',');
                    var printer = comma > 0 ? full[..comma].Trim() : full;
                    int id = Convert.ToInt32(j["JobId"] ?? 0);
                    uint mask = 0;
                    try
                    {
                        mask = Convert.ToUInt32(j["StatusMask"] ?? 0u);
                    }
                    catch
                    {
                        // maske yok
                    }

                    DateTime submitted = DateTime.MinValue;
                    try
                    {
                        var raw = j["TimeSubmitted"]?.ToString();
                        if (!string.IsNullOrEmpty(raw)) submitted = ManagementDateTimeConverter.ToDateTime(raw);
                    }
                    catch
                    {
                        // tarih çözülemedi
                    }

                    // Hata / engel bitleri ya da 10 dakikadır "siliniyor" durumunda kalan iş takılmış sayılır.
                    bool stuck = (mask & (2 | 512 | 1024 | 32 | 64)) != 0 ||
                                 ((mask & 4) != 0 && submitted > DateTime.MinValue && DateTime.Now - submitted > TimeSpan.FromMinutes(10));

                    list.Add(new PrintJobInfo
                    {
                        Printer = printer,
                        JobId = id,
                        Document = j["Document"]?.ToString() ?? "",
                        Owner = j["Owner"]?.ToString() ?? "",
                        StatusText = JobStatus(mask, j["JobStatus"]?.ToString() ?? ""),
                        IsStuck = stuck,
                        TotalPages = Convert.ToInt32(j["TotalPages"] ?? 0),
                        SizeBytes = Convert.ToInt64(j["Size"] ?? 0),
                        Submitted = submitted
                    });
                }
            }
        }
        catch
        {
            // biriktirici kapalıyken sorgu hata verir: boş liste
        }
        return list.OrderBy(j => j.Printer).ThenBy(j => j.JobId).ToList();
    }

    public Task<List<PrintJobInfo>> GetJobsAsync() => Task.Run(ReadJobs);

    /// <summary>Tek bir yazdırma işini iptal eder.</summary>
    public Task CancelJobAsync(PrintJobInfo job)
    {
        return Task.Run(() =>
        {
            using var searcher = new ManagementObjectSearcher(@"root\cimv2", "SELECT * FROM Win32_PrintJob");
            foreach (ManagementObject j in searcher.Get())
            {
                using (j)
                {
                    var full = j["Name"]?.ToString() ?? "";
                    if (Convert.ToInt32(j["JobId"] ?? 0) == job.JobId && full.StartsWith(job.Printer, StringComparison.OrdinalIgnoreCase))
                    {
                        j.Delete();
                        return;
                    }
                }
            }
            throw new InvalidOperationException("İş kuyrukta bulunamadı (zaten bitmiş olabilir).");
        });
    }

    // ================================================================== BİRİKTİRİCİ (SPOOLER) ONARIMI

    // Bu üç onarımın adımları komut satırıyla değil aşağıdaki kodla yürütülür (bkz. RunSpoolerRepairAsync):
    // takılan bir iş çoğu zaman biriktirici sürecini de kilitler ve "net stop spooler" sonuçsuz kalır.
    public static readonly RepairAction RestartSpooler = new()
    {
        Id = "spooler_restart",
        Title = "Yazdırma Biriktiricisini Yeniden Başlat",
        Description = "Yazdırma servisini durdurup yeniden başlatır; servis yanıt vermiyorsa sürecini zorla kapatır. Yazıcının 'çevrimdışı' görünmesi ve işlerin gitmemesi durumunda ilk denenecek adımdır. Kuyruktaki belgeler korunur.",
        Duration = "15 sn"
    };

    public static readonly RepairAction ForceClearQueue = new()
    {
        Id = "spooler_clear",
        Title = "Takılan İşleri Zorla Temizle",
        Description = "İptal edilemeyen, 'siliniyor' durumunda kalan işler için: servisi durdurur (durmuyorsa sürecini zorla kapatır), kuyruk klasörlerindeki tüm bekleyen belgeleri siler ve servisi yeniden başlatır. TÜM yazıcıların bekleyen işleri silinir.",
        Duration = "20 sn"
    };

    public static readonly RepairAction RescanDevices = new()
    {
        Id = "pnp_rescan",
        Title = "Aygıtları Yeniden Tara",
        Description = "Windows'a takılı donanımı yeniden taratır (Aygıt Yöneticisi'ndeki 'Donanım değişikliklerini tara' ile aynı). Yeni takılan yazıcının görünmemesi durumunda kullanılır.",
        Duration = "10 sn",
        Steps = new[] { new RepairStep("pnputil.exe", "/scan-devices") }
    };

    public static readonly RepairAction FullReset = new()
    {
        Id = "spooler_full",
        Title = "Yazdırma Sistemini Tam Sıfırla",
        Description = "Sırasıyla: servisi durdurur, tüm bekleyen işleri siler, servisi 'otomatik başlat' yapar, yeniden başlatır ve aygıtları yeniden taratır. Kurulu yazıcılar ve sürücüler SİLİNMEZ.",
        Duration = "40 sn"
    };

    public IReadOnlyList<RepairAction> RepairActions { get; } = new[] { RestartSpooler, ForceClearQueue, RescanDevices, FullReset };

    public static bool IsSpoolerRepair(RepairAction action) => action.Id is "spooler_restart" or "spooler_clear" or "spooler_full";

    /// <summary>Kuyruk dosyalarının tutulduğu klasörler (varsayılan + kayıt defterinde özelleştirilmiş olanlar).</summary>
    private static List<string> SpoolDirectories()
    {
        var dirs = new List<string>
        {
            Path.Combine(Environment.SystemDirectory, "spool", "PRINTERS")
        };
        try
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var printers = root.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Print\Printers", false);
            if (printers != null)
            {
                void Add(object? value)
                {
                    var dir = Environment.ExpandEnvironmentVariables(value?.ToString() ?? "").Trim();
                    if (dir.Length > 3 && !dirs.Contains(dir, StringComparer.OrdinalIgnoreCase)) dirs.Add(dir);
                }

                Add(printers.GetValue("DefaultSpoolDirectory"));
                foreach (var name in printers.GetSubKeyNames())
                {
                    using var printer = printers.OpenSubKey(name, false);
                    Add(printer?.GetValue("SpoolDirectory"));
                }
            }
        }
        catch
        {
            // varsayılan klasörle devam
        }
        return dirs;
    }

    private static void KillProcesses(string name, Action<string> log)
    {
        foreach (var process in System.Diagnostics.Process.GetProcessesByName(name))
        {
            try
            {
                process.Kill();
                process.WaitForExit(5000);
                log($"  {name}.exe süreci zorla kapatıldı (PID {process.Id}).");
            }
            catch (Exception ex)
            {
                log($"  ! {name}.exe kapatılamadı: {ex.Message}");
            }
            finally
            {
                process.Dispose();
            }
        }
    }

    /// <summary>Biriktiriciyi durdurur; 12 saniyede durmazsa (takılmışsa) sürecini zorla kapatır.</summary>
    private static void StopSpooler(Action<string> log)
    {
        using var service = new ServiceController("Spooler");
        if (service.Status != ServiceControllerStatus.Stopped)
        {
            log("> Yazdırma Biriktiricisi durduruluyor...");
            try
            {
                if (service.Status != ServiceControllerStatus.StopPending) service.Stop();
                service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(12));
                log("  Servis durdu.");
            }
            catch (Exception ex)
            {
                log("  ! Servis normal yoldan durmadı (" + ex.Message.Trim() + "); süreç zorla kapatılıyor.");
            }
        }
        else
        {
            log("> Yazdırma Biriktiricisi zaten durmuş.");
        }

        // Servis dursa da durmasa da kuyruk dosyalarını kilitleyebilecek süreçler kapatılır.
        KillProcesses("spoolsv", log);
        KillProcesses("PrintIsolationHost", log);
        KillProcesses("printfilterpipelinesvc", log);
        Thread.Sleep(800);
    }

    private static void StartSpooler(Action<string> log)
    {
        using var service = new ServiceController("Spooler");
        log("> Yazdırma Biriktiricisi başlatılıyor...");
        service.Refresh();
        if (service.Status is ServiceControllerStatus.Stopped or ServiceControllerStatus.StopPending)
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    service.Refresh();
                    if (service.Status == ServiceControllerStatus.Stopped) service.Start();
                    service.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(15));
                    break;
                }
                catch (Exception ex) when (attempt < 2)
                {
                    log("  ! Başlatılamadı (" + ex.Message.Trim() + "); yeniden deneniyor...");
                    Thread.Sleep(1500);
                }
            }
        }
        else
        {
            service.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(15));
        }
        log("  Servis çalışıyor.");
    }

    /// <summary>Kuyruk klasörlerindeki tüm bekleyen iş dosyalarını siler. (Silinen, silinemeyen) sayısını döndürür.</summary>
    private static (int Deleted, int Failed) DeleteSpoolFiles(Action<string> log)
    {
        int deleted = 0, failed = 0;
        foreach (var dir in SpoolDirectories())
        {
            if (!Directory.Exists(dir))
            {
                log($"> Kuyruk klasörü yok: {dir}");
                continue;
            }

            log($"> Kuyruk klasörü temizleniyor: {dir}");
            foreach (var file in Directory.EnumerateFiles(dir))
            {
                try
                {
                    File.SetAttributes(file, FileAttributes.Normal);
                    File.Delete(file);
                    deleted++;
                }
                catch (Exception ex)
                {
                    failed++;
                    log($"  ! Silinemedi: {Path.GetFileName(file)}  ({ex.Message.Trim()})");
                }
            }
        }
        log($"  {deleted} kuyruk dosyası silindi" + (failed > 0 ? $", {failed} dosya silinemedi." : "."));
        return (deleted, failed);
    }

    /// <summary>
    /// Biriktirici onarımlarını yürütür ve SONUCU DOĞRULAR: işlem bitince kuyrukta kalan iş sayısını
    /// yeniden okur. Kuyruk boşaldıysa true döner.
    /// </summary>
    public Task<bool> RunSpoolerRepairAsync(RepairAction action, Action<string> log, CancellationToken ct)
    {
        return Task.Run(() =>
        {
            log($"══════ {action.Title} ══════");
            int before = ReadJobs().Count;
            if (action.Id != "spooler_restart") log($"Başlangıçta kuyruktaki iş sayısı: {before}");

            StopSpooler(log);
            ct.ThrowIfCancellationRequested();

            int failed = 0;
            if (action.Id is "spooler_clear" or "spooler_full")
                failed = DeleteSpoolFiles(log).Failed;

            if (action.Id == "spooler_full")
            {
                try
                {
                    using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                    using var key = root.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\Spooler", true);
                    key?.SetValue("Start", 2, RegistryValueKind.DWord);
                    log("> Servis 'otomatik başlat' olarak ayarlandı.");
                }
                catch (Exception ex)
                {
                    log("  ! Başlangıç türü ayarlanamadı: " + ex.Message);
                }
            }

            StartSpooler(log);
            Thread.Sleep(2500); // biriktirici yazıcıları ve kuyruğu yeniden yüklesin

            if (action.Id == "spooler_restart")
            {
                log("✔ Yazdırma Biriktiricisi yeniden başlatıldı.");
                log("");
                return true;
            }

            var remaining = ReadJobs();
            if (remaining.Count == 0 && failed == 0)
            {
                log($"✔ Kuyruk boşaldı ({before} iş temizlendi).");
                log("");
                return true;
            }

            log($"✖ Kuyrukta hâlâ {remaining.Count} iş görünüyor:");
            foreach (var job in remaining.Take(8)) log($"    {job.Printer}: {job.Title}  [{job.StatusText}]");
            log("  Olası nedenler ve yapılacaklar:");
            log("   1) Belgeyi gönderen program (Word, tarayıcı, muhasebe programı) hâlâ açık ve işi yeniden gönderiyor: o programı kapatıp bu düğmeye yeniden basın.");
            log("   2) İş yazıcının kendi belleğine geçmiş: yazıcıyı kapatın, 30 saniye bekleyip açın (ya da yazıcının üzerindeki İptal düğmesine basın).");
            log("   3) Ağdaki başka bir bilgisayarın paylaştığı yazıcıysa kuyruk o bilgisayardadır; temizlik orada yapılmalıdır.");
            log("");
            return false;
        }, ct);
    }

    /// <summary>Sorunlu aygıtı Windows'tan kaldırır ve donanımı yeniden taratır; aygıt takılıysa baştan tanınır.</summary>
    public static RepairAction ReinstallDevice(UsbDeviceInfo device)
    {
        if (device.DeviceId.Contains('"')) throw new ArgumentException("Geçersiz aygıt kimliği.");
        return new RepairAction
        {
            Id = "pnp_reinstall",
            Title = "Aygıtı Kaldır ve Yeniden Tanıt: " + device.Name,
            Description = "Aygıt kaydı silinir, ardından donanım yeniden taranır.",
            Duration = "20 sn",
            Steps = new[]
            {
                new RepairStep("pnputil.exe", $"/remove-device \"{device.DeviceId}\"", IgnoreExitCode: true),
                new RepairStep("pnputil.exe", "/scan-devices")
            }
        };
    }

    // ================================================================== USB / AYGITLAR

    public static readonly Dictionary<string, string> Vendors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["04A9"] = "Canon", ["03F0"] = "HP", ["04B8"] = "Epson", ["04F9"] = "Brother", ["04E8"] = "Samsung",
        ["043D"] = "Lexmark", ["0482"] = "Kyocera", ["05CA"] = "Ricoh", ["0924"] = "Xerox", ["04DA"] = "Panasonic",
        ["06BC"] = "OKI", ["132B"] = "Konica Minolta", ["232B"] = "Pantum", ["0A5F"] = "Zebra", ["0DD4"] = "Custom"
    };

    private static readonly string[] PrinterBrands =
        { "canon", "epson", "brother", "lexmark", "kyocera", "ricoh", "xerox", "pantum", "pixma", "laserjet", "deskjet", "officejet", "i-sensys", "imageclass", "ecotank" };

    /// <summary>Aynı üreticinin yazıcı OLMAYAN aygıtlarını (klavye, fare, kamera, telefon...) elemek için.</summary>
    private static readonly HashSet<string> NonPrinterClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "HIDClass", "Keyboard", "Mouse", "Bluetooth", "Net", "Camera", "AudioEndpoint", "MEDIA", "DiskDrive", "Monitor",
        "Display", "Biometric", "SmartCardReader", "Modem", "Ports", "Battery", "System", "Volume", "SoftwareDevice", "WPD"
    };

    /// <summary>Aygıt Yöneticisi hata kodunun Türkçe açıklaması.</summary>
    public static string ErrorText(int code) => code switch
    {
        0 => "",
        1 => "Aygıt doğru yapılandırılmamış.",
        10 => "Aygıt başlatılamıyor (sürücü ya da donanım sorunu).",
        14 => "Aygıtın çalışması için bilgisayarın yeniden başlatılması gerekiyor.",
        18 => "Sürücülerin yeniden yüklenmesi gerekiyor.",
        19 => "Kayıt defterindeki yapılandırma bilgisi bozuk.",
        22 => "Aygıt devre dışı bırakılmış.",
        24 => "Aygıt yok, düzgün çalışmıyor ya da sürücüleri eksik.",
        28 => "SÜRÜCÜ YÜKLÜ DEĞİL. Windows aygıtı görüyor ama ne olduğunu bilmiyor.",
        31 => "Windows gereken sürücüleri yükleyemediği için aygıt çalışmıyor.",
        32 => "Aygıtın sürücüsü (servisi) devre dışı.",
        39 => "Sürücü bozuk ya da eksik.",
        43 => "Aygıt sorun bildirdiği için durduruldu (USB aygıtı tanınmadı: çoğunlukla kablo, port ya da güç sorunu).",
        45 => "Aygıt şu anda bilgisayara bağlı değil.",
        52 => "Sürücünün dijital imzası doğrulanamıyor.",
        _ => "Aygıt Yöneticisi hata kodu " + code + "."
    };

    /// <summary>Yazıcıyla ilgili takılı aygıtları ve sorunlu tüm USB aygıtlarını listeler.</summary>
    public Task<List<UsbDeviceInfo>> GetDevicesAsync()
    {
        return Task.Run(() =>
        {
            var list = new List<UsbDeviceInfo>();
            using var searcher = new ManagementObjectSearcher(@"root\cimv2",
                "SELECT Name, DeviceID, PNPClass, Manufacturer, ConfigManagerErrorCode FROM Win32_PnPEntity");
            using var results = searcher.Get();
            foreach (ManagementBaseObject d in results)
            {
                using (d)
                {
                    var id = d["DeviceID"]?.ToString() ?? "";
                    var name = d["Name"]?.ToString() ?? "";
                    var cls = d["PNPClass"]?.ToString() ?? "";
                    var maker = d["Manufacturer"]?.ToString() ?? "";
                    int code = Convert.ToInt32(d["ConfigManagerErrorCode"] ?? 0);

                    var vid = Regex.Match(id, @"VID_([0-9A-Fa-f]{4})");
                    var vendor = vid.Success && Vendors.TryGetValue(vid.Groups[1].Value, out var v) ? v : "";
                    var text = (name + " " + maker).ToLowerInvariant();

                    bool isUsb = id.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase) || id.StartsWith(@"USBPRINT\", StringComparison.OrdinalIgnoreCase);
                    bool otherKind = NonPrinterClasses.Contains(cls);
                    bool printerRelated =
                        id.StartsWith(@"USBPRINT\", StringComparison.OrdinalIgnoreCase) ||
                        vendor.Length > 0 && !otherKind ||
                        cls.Equals("Printer", StringComparison.OrdinalIgnoreCase) ||
                        cls.Equals("Image", StringComparison.OrdinalIgnoreCase) && PrinterBrands.Any(text.Contains) ||
                        isUsb && !otherKind && (text.Contains("print") || text.Contains("yazdır") || text.Contains("yazıcı") || PrinterBrands.Any(text.Contains));

                    // Yazıcıyla ilgili her aygıt + sorunlu her USB aygıtı (tanınmayan yazıcı burada çıkar).
                    if (!printerRelated && !(isUsb && code != 0)) continue;
                    // Yazdırma kuyrukları (yazılım aygıtı) zaten "Yazıcılarım" listesinde var.
                    if (cls.Equals("PrintQueue", StringComparison.OrdinalIgnoreCase) && code == 0) continue;

                    list.Add(new UsbDeviceInfo
                    {
                        Name = name.Length > 0 ? name : "(adsız aygıt)",
                        DeviceId = id,
                        Vendor = vendor.Length > 0 ? vendor : maker,
                        ClassName = cls.Length > 0 ? cls : "sınıfı belirsiz",
                        ErrorCode = code,
                        ErrorText = ErrorText(code),
                        IsPrinterRelated = printerRelated
                    });
                }
            }

            return list.OrderByDescending(d => d.HasProblem).ThenByDescending(d => d.IsPrinterRelated)
                .ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        });
    }

    // ================================================================== HATA GÜNLÜĞÜ

    /// <summary>Windows'un yazdırma günlüğündeki (PrintService/Admin) son hata ve uyarılar.</summary>
    public Task<List<InfoPair>> GetRecentErrorsAsync(int max = 12, int days = 14)
    {
        return Task.Run(() =>
        {
            var list = new List<InfoPair>();
            try
            {
                var query = new EventLogQuery("Microsoft-Windows-PrintService/Admin", PathType.LogName, "*[System[(Level=1 or Level=2 or Level=3)]]")
                {
                    ReverseDirection = true
                };
                using var reader = new EventLogReader(query);
                var limit = DateTime.Now.AddDays(-days);
                for (var record = reader.ReadEvent(); record != null && list.Count < max; record = reader.ReadEvent())
                {
                    using (record)
                    {
                        var time = record.TimeCreated ?? DateTime.MinValue;
                        if (time < limit) break;
                        string message;
                        try
                        {
                            message = record.FormatDescription() ?? "";
                        }
                        catch
                        {
                            message = "";
                        }
                        if (message.Length > 400) message = message[..400] + "…";
                        list.Add(new InfoPair($"{time:dd.MM.yyyy HH:mm}  •  olay {record.Id}", message.Length > 0 ? message : "(açıklama okunamadı)"));
                    }
                }
            }
            catch
            {
                // günlük kapalı ya da okunamıyor
            }
            return list;
        });
    }

    // ================================================================== SORUN TESPİTİ

    private const string UsbPhysicalSteps =
        "1) Yazıcının AÇIK olduğundan ve ekranında / ışıklarında hata olmadığından emin olun.\n" +
        "2) USB kablosunu iki uçtan çıkarıp yeniden takın. Kabloyu çoklayıcı (hub) ya da ön panel yerine kasanın ARKASINDAKİ bir porta doğrudan takın; farklı bir port deneyin.\n" +
        "3) Başka bir USB kablosu deneyin: yazıcı kablosu kare uçludur (USB A-B) ve çoğu yazıcının kutusundan çıkmaz; 3 metreden uzun ya da yalnızca şarj amaçlı kablolar çalışmaz.\n" +
        "4) Kabloyu taktıktan sonra 'Aygıtları Yeniden Tara' düğmesine basın ve bu taramayı yeniden çalıştırın.\n" +
        "5) Hâlâ hiçbir aygıt görünmüyorsa yazıcıyı başka bir bilgisayarda deneyin: orada da görünmüyorsa sorun yazıcının USB girişinde ya da kablodadır.";

    private const string DriverSteps =
        "1) Üreticinin sitesinden TAM modelinize ait sürücü / kurulum paketini indirin (ör. Canon'un destek sayfasında model adını aratın). Windows sürümünüzü (64 bit) seçin.\n" +
        "2) Kurulumu çalıştırın. Birçok kurulum programı USB kablosunu ancak 'şimdi bağlayın' dediğinde takmanızı ister: önce kabloyu çıkarın, program istediğinde takın.\n" +
        "3) Kurulum bitince bu aygıtın kartındaki 'Aygıtı Kaldır ve Yeniden Tanıt' düğmesine basın; aygıt bu kez sürücüsüyle tanınır.\n" +
        "4) Kolay yol: 'Aygıtlar & Sürücüler' sekmesindeki 'Windows Update'ten Sürücü Bul' düğmesi, Microsoft'un sürücü kataloğunda bu aygıt için sürücü varsa bulup kurar.";

    /// <summary>Yazdırma sistemini baştan sona denetler ve bulguları çözüm adımlarıyla döndürür.</summary>
    public async Task<List<DiagnosisItem>> DiagnoseAsync()
    {
        var items = new List<DiagnosisItem>();

        // --- 1) Biriktirici servisi
        bool spoolerRunning = false;
        try
        {
            using var service = new ServiceController("Spooler");
            spoolerRunning = service.Status == ServiceControllerStatus.Running;
            int start = 2;
            try
            {
                using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                using var key = root.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\Spooler", false);
                start = Convert.ToInt32(key?.GetValue("Start", 2) ?? 2);
            }
            catch
            {
                // başlangıç türü okunamadı
            }

            if (!spoolerRunning)
            {
                items.Add(new DiagnosisItem
                {
                    Title = "Yazdırma Biriktiricisi ÇALIŞMIYOR",
                    Detail = "Bu servis çalışmadan hiçbir yazıcı görünmez ve hiçbir belge yazdırılamaz." +
                             (start == 4 ? " Servis ayrıca DEVRE DIŞI bırakılmış." : ""),
                    Steps = "Onarım bölümünden 'Yazdırma Sistemini Tam Sıfırla' düğmesine basın: servisi otomatiğe alıp başlatır.",
                    BadgeKind = "bad",
                    Image = "servis"
                });
            }
            else
            {
                items.Add(new DiagnosisItem
                {
                    Title = "Yazdırma Biriktiricisi çalışıyor",
                    Detail = start == 2 ? "Servis çalışıyor ve Windows açılışında otomatik başlıyor." : "Servis çalışıyor ama otomatik başlamaya ayarlı değil.",
                    Steps = start == 2 ? "" : "'Yazdırma Sistemini Tam Sıfırla' servisi otomatik başlatmaya alır.",
                    BadgeKind = start == 2 ? "ok" : "warn",
                    Image = "servis"
                });
            }
        }
        catch (Exception ex)
        {
            items.Add(new DiagnosisItem { Title = "Yazdırma Biriktiricisi okunamadı", Detail = ex.Message, BadgeKind = "warn", Image = "servis" });
        }

        // --- 2) Yazıcılar
        var printers = new List<PrinterInfo>();
        if (spoolerRunning)
        {
            try
            {
                printers = await GetPrintersAsync();
            }
            catch
            {
                // liste alınamadı
            }
        }

        var real = printers.Where(p => !p.IsVirtual).ToList();
        if (spoolerRunning && real.Count == 0)
        {
            items.Add(new DiagnosisItem
            {
                Title = "Kurulu gerçek yazıcı yok",
                Detail = "Windows'ta yalnızca sanal yazıcılar (PDF, XPS, Faks) var; fiziksel bir yazıcı kurulmamış.",
                Steps = "Aşağıdaki USB bulgularına bakın: yazıcı Windows'a hiç ulaşmıyor mu, yoksa ulaşıyor da sürücüsü mü yok, oradan anlaşılır.",
                BadgeKind = "warn"
            });
        }

        foreach (var p in real.Where(p => p.HasError || p.IsOffline))
        {
            items.Add(new DiagnosisItem
            {
                Title = $"{p.Name}: {p.StatusText}",
                Detail = p.HasError
                    ? "Yazıcı bir donanım durumu bildiriyor."
                    : "Windows yazıcıya ulaşamıyor. Yazıcı kapalı, kablosu çıkmış, ağdan düşmüş ya da 'Çevrimdışı kullan' seçeneği açık olabilir.",
                Steps = p.HasError
                    ? "Yazıcının üzerindeki uyarıyı giderin (kâğıt, kartuş, kapak, sıkışma), ardından kuyruktaki işi yeniden gönderin."
                    : "1) Yazıcıyı kapatıp açın, kabloyu / Wi-Fi bağlantısını denetleyin.\n" +
                      "2) 'Yazdırma Biriktiricisini Yeniden Başlat' düğmesine basın.\n" +
                      "3) Yazıcının kartındaki 'Kuyruğu Aç' penceresinde Yazıcı menüsünden 'Yazıcıyı Çevrimdışı Kullan' işaretini kaldırın.\n" +
                      (p.IsNetwork || p.Port.StartsWith("WSD", StringComparison.OrdinalIgnoreCase) || p.Port.StartsWith("IP_", StringComparison.OrdinalIgnoreCase)
                          ? "4) Ağ yazıcısıysa IP adresi değişmiş olabilir: yazıcıdan ağ yapılandırma sayfası yazdırıp bağlantı noktasındaki adresle karşılaştırın."
                          : "4) USB yazıcıysa kabloyu başka bir porta takın."),
                BadgeKind = p.HasError ? "bad" : "warn"
            });
        }

        if (real.Count > 0 && !printers.Any(p => p.IsDefault && !p.IsVirtual))
        {
            items.Add(new DiagnosisItem
            {
                Title = "Varsayılan yazıcı gerçek bir yazıcı değil",
                Detail = "Belgeler varsayılan olarak " + (printers.FirstOrDefault(p => p.IsDefault)?.Name ?? "hiçbir yazıcıya") + " gidiyor; 'yazdırdım ama çıkmadı' sorununun yaygın nedenidir.",
                Steps = "Yazıcılarım listesinde yazıcınızı açıp 'Varsayılan Yap' düğmesine basın.",
                BadgeKind = "warn"
            });
        }

        // --- 3) Kuyruk
        var jobs = spoolerRunning ? await GetJobsAsync() : new List<PrintJobInfo>();
        int stuck = jobs.Count(j => j.IsStuck);
        if (stuck > 0)
        {
            items.Add(new DiagnosisItem
            {
                Title = $"{stuck} yazdırma işi takılmış",
                Detail = "Takılan bir iş, arkasındaki tüm belgelerin yazdırılmasını engeller: " +
                         string.Join("; ", jobs.Where(j => j.IsStuck).Take(4).Select(j => $"{j.Title} ({j.StatusText})")),
                Steps = "1) Yazdırma Kuyruğu bölümünden işi 'İptal Et' ile silin.\n2) Silinmiyorsa ya da 'siliniyor' durumunda kalıyorsa 'Takılan İşleri Zorla Temizle' düğmesini kullanın.",
                BadgeKind = "bad",
                Image = "kuyruk"
            });
        }
        else if (spoolerRunning)
        {
            items.Add(new DiagnosisItem
            {
                Title = jobs.Count == 0 ? "Yazdırma kuyruğu boş" : $"Kuyrukta {jobs.Count} iş var, takılan yok",
                Detail = "Bekleyen ya da takılmış belge sorunu görünmüyor.",
                BadgeKind = "ok",
                Image = "kuyruk"
            });
        }

        // --- 4) USB / aygıtlar
        List<UsbDeviceInfo> devices;
        try
        {
            devices = await GetDevicesAsync();
        }
        catch
        {
            devices = new List<UsbDeviceInfo>();
        }

        var related = devices.Where(d => d.IsPrinterRelated).ToList();
        var broken = devices.Where(d => d.HasProblem).ToList();

        foreach (var d in broken)
        {
            bool driver = d.ErrorCode is 28 or 31 or 39 or 18 or 1 or 52;
            items.Add(new DiagnosisItem
            {
                Title = $"Sorunlu aygıt: {d.Name}" + (d.Vendor.Length > 0 ? $" ({d.Vendor})" : ""),
                Detail = d.ErrorText + "  Windows bu aygıtı USB'de GÖRÜYOR ama kullanamıyor." +
                         (d.IsPrinterRelated ? "" : "  Yeni taktığınız yazıcı tanınmadıysa büyük olasılıkla bu kayıttır."),
                Steps = driver
                    ? DriverSteps
                    : d.ErrorCode == 22
                        ? "Aygıt Yöneticisi'ni açın, aygıta sağ tıklayıp 'Aygıtı etkinleştir' seçin."
                        : "1) Kabloyu çıkarın, 10 saniye bekleyip kasanın arkasındaki başka bir porta takın.\n" +
                          "2) Başka bir USB kablosu deneyin (kod 43 çoğunlukla kablo ya da port kaynaklıdır).\n" +
                          "3) USB Aygıtları bölümünde bu aygıtın kartındaki 'Aygıtı Kaldır ve Yeniden Tanıt' düğmesine basın.\n" +
                          "4) Düzelmezse üreticinin sürücüsünü kurun.",
                BadgeKind = "bad",
                Image = "usb"
            });
        }

        var working = related.Where(d => !d.HasProblem).ToList();
        if (working.Count > 0)
        {
            bool queueExists = real.Count > 0;
            items.Add(new DiagnosisItem
            {
                Title = "USB'de yazıcı aygıtı görünüyor: " + string.Join(", ", working.Select(d => d.Vendor.Length > 0 ? $"{d.Vendor} {d.Name}" : d.Name).Distinct().Take(3)),
                Detail = "Kablo ve port çalışıyor; Windows yazıcının donanımını tanıdı.",
                Steps = queueExists
                    ? ""
                    : "Aygıt görünüyor ama yazıcı olarak kurulmamış:\n" +
                      "1) 'Yazıcı Ekle Sihirbazı' düğmesine basın; yazıcı listede çıkarsa seçin.\n" +
                      "2) Çıkmazsa 'İstediğim yazıcı listede yok' > 'Yerel yazıcı ekle' > mevcut bağlantı noktası olarak USB001 (USB için sanal yazıcı bağlantı noktası) seçin ve üreticinin sürücüsünü gösterin.\n" +
                      "3) En sağlıklısı üreticinin kurulum paketini çalıştırmaktır.",
                BadgeKind = queueExists ? "ok" : "warn",
                Image = "usb"
            });
        }

        if (related.Count == 0 && broken.Count == 0)
        {
            items.Add(new DiagnosisItem
            {
                Title = "USB'de hiçbir yazıcı aygıtı görünmüyor",
                Detail = "Windows'a ne tanınan bir yazıcı ne de tanınmayan (sorunlu) bir USB aygıtı ulaşıyor. Bu durumda sorun sürücüde DEĞİL, " +
                         "bilgisayarla yazıcı arasındaki fiziksel bağlantıdadır: kablo, port ya da yazıcının kendisi. Sürücü kurmak bu aşamada işe yaramaz.",
                Steps = UsbPhysicalSteps,
                BadgeKind = real.Any(p => !p.IsNetwork) ? "off" : "bad",
                Image = "usb"
            });
        }

        // --- 5) Son hatalar
        var errors = await GetRecentErrorsAsync(3, 7);
        if (errors.Count > 0)
        {
            items.Add(new DiagnosisItem
            {
                Title = "Son 7 günde yazdırma hatası kaydı var",
                Detail = string.Join("\n\n", errors.Select(e => $"{e.Label}\n{e.Value}")),
                Steps = "Hata metinleri Windows'un kendi kayıtlarıdır. Aynı hata tekrarlanıyorsa sürücüyü üreticinin güncel sürümüyle yeniden kurun.",
                BadgeKind = "warn",
                Image = "rapor"
            });
        }

        int Rank(string kind) => kind switch { "bad" => 0, "warn" => 1, "off" => 2, _ => 3 };
        return items.OrderBy(i => Rank(i.BadgeKind)).ToList();
    }
}
