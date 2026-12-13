using System.Diagnostics;
using System.IO;
using System.Management;
using System.ServiceProcess;
using WinMasterPro.Models;

namespace WinMasterPro.Services;

/// <summary>
/// Çalışan programlar (bellek ve işlemci kullanımıyla), Windows servisleri (durdur / başlat / başlangıç türü) ve
/// kapatma zamanlayıcısı. Servis başlangıç türü değişmeden önce kayıt defteri yedeği alınır.
/// </summary>
public sealed class ProcessService
{
    /// <summary>Sonlandırılırsa Windows'un çökeceği ya da oturumun kapanacağı süreçler.</summary>
    private static readonly HashSet<string> Critical = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "Registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "svchost", "fontdrvhost", "dwm",
        "Memory Compression", "Secure System", "MsMpEng", "sihost", "LsaIso", "WinMasterPro"
    };

    /// <summary>Durdurulması ya da kapatılması Windows'u açılmaz / kullanılmaz hâle getirebilecek servisler.</summary>
    private static readonly HashSet<string> ProtectedServices = new(StringComparer.OrdinalIgnoreCase)
    {
        "RpcSs", "DcomLaunch", "RpcEptMapper", "LSM", "Winmgmt", "EventLog", "PlugPlay", "Power", "ProfSvc", "SamSs", "Schedule", "BFE", "mpssvc",
        "WinDefend", "CryptSvc", "gpsvc", "CoreMessagingRegistrar", "SystemEventsBroker", "BrokerInfrastructure", "UserManager", "Dhcp", "Dnscache",
        "nsi", "LanmanWorkstation", "TrustedInstaller", "StateRepository", "AppXSvc", "Audiosrv", "AudioEndpointBuilder", "Themes", "SENS",
        "NlaSvc", "netprofm", "DeviceInstall", "TimeBrokerSvc", "SecurityHealthService", "wscsvc", "KeyIso", "VaultSvc", "msiserver"
    };

    /// <summary>Çoğu bilgisayarda kapatılması sorun çıkarmayan servisler ve ne zaman DOKUNULMAMASI gerektiği.</summary>
    private static readonly Dictionary<string, string> Advisories = new(StringComparer.OrdinalIgnoreCase)
    {
        ["DiagTrack"] = "Kullanım ve tanılama verilerini Microsoft'a gönderir. Kapatmak bilgisayarın çalışmasını etkilemez.",
        ["dmwappushservice"] = "Telemetri iletimine yardımcı olur. Kapatılabilir.",
        ["Fax"] = "Faks gönderip almak içindir. Faks modemi kullanmıyorsanız kapatılabilir.",
        ["MapsBroker"] = "Çevrimdışı haritaları indirir. Haritalar uygulamasını kullanmıyorsanız kapatılabilir.",
        ["RetailDemo"] = "Mağaza tanıtım kipi içindir. Kapatılabilir.",
        ["RemoteRegistry"] = "Kayıt defterine ağdan erişim sağlar. Şirket ağında uzaktan yönetim yoksa kapatılması güvenlik açısından önerilir.",
        ["XblAuthManager"] = "Xbox Live oturumu. Xbox uygulaması ya da Game Pass kullanmıyorsanız kapatılabilir.",
        ["XblGameSave"] = "Xbox oyun kayıtlarını eşitler. Xbox oyunları oynamıyorsanız kapatılabilir.",
        ["XboxNetApiSvc"] = "Xbox ağ servisi. Xbox oyunları oynamıyorsanız kapatılabilir.",
        ["XboxGipSvc"] = "Xbox aksesuarlarını yönetir. Xbox oyun kolu kullanmıyorsanız kapatılabilir.",
        ["WSearch"] = "Dosya ve e-posta araması için dizin oluşturur. Kapatılırsa Başlat ve Outlook araması yavaşlar; yalnızca çok yavaş, eski diskli bilgisayarlarda kapatmayı düşünün.",
        ["SysMain"] = "Sık kullanılan programları belleğe önceden yükler. SSD'li bilgisayarda açık kalsın; eski sabit diskte disk sürekli %100 çalışıyorsa kapatmak rahatlatabilir.",
        ["WerSvc"] = "Çöken programların hata raporlarını gönderir. Kapatılabilir.",
        ["PhoneSvc"] = "Telefon Bağlantısı uygulamasına hizmet eder. Kullanmıyorsanız kapatılabilir.",
        ["lfsvc"] = "Konum servisi. Konum kullanan uygulamanız yoksa kapatılabilir.",
        ["WbioSrvc"] = "Parmak izi ve yüz tanıma. Windows Hello kullanmıyorsanız kapatılabilir; kullanıyorsanız DOKUNMAYIN.",
        ["TabletInputService"] = "Dokunmatik klavye ve el yazısı. Dokunmatik ekran yoksa kapatılabilir.",
        ["Spooler"] = "Yazdırma kuyruğu. Yazıcı ya da PDF'e yazdırma kullanıyorsanız DOKUNMAYIN; hiç yazdırmayan bilgisayarda kapatılabilir.",
        ["bthserv"] = "Bluetooth. Bluetooth aygıtı (kulaklık, fare) kullanmıyorsanız kapatılabilir.",
        ["WMPNetworkSvc"] = "Media Player kitaplığını ağda paylaşır. Kapatılabilir.",
        ["SharedAccess"] = "İnternet Bağlantı Paylaşımı. Bilgisayarı kablosuz erişim noktası olarak kullanmıyorsanız kapatılabilir."
    };

    private readonly RegistryTweakService _registry;
    private readonly Dictionary<string, (string Description, string Company)> _versionCache = new(StringComparer.OrdinalIgnoreCase);

    public ProcessService(RegistryTweakService registry)
    {
        _registry = registry;
    }

    // ================================================================== SÜREÇLER

    /// <summary>Çalışan programları okur; işlemci yüzdesi için iki ölçüm arasında kısa süre bekler.</summary>
    public async Task<List<ProcessGroupInfo>> GetProcessesAsync(CancellationToken ct = default)
    {
        var first = new Dictionary<int, TimeSpan>();
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                first[p.Id] = p.TotalProcessorTime;
            }
            catch
            {
                // korumalı süreç
            }
            finally
            {
                p.Dispose();
            }
        }

        var watch = Stopwatch.StartNew();
        await Task.Delay(700, ct);

        return await Task.Run(() =>
        {
            double elapsed = watch.Elapsed.TotalMilliseconds * Environment.ProcessorCount;
            var windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var rows = new List<(string Name, int Id, long Memory, double Cpu, string Path, DateTime? Start)>();

            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    double cpu = 0;
                    string path = "";
                    DateTime? start = null;
                    try
                    {
                        if (first.TryGetValue(p.Id, out var before)) cpu = Math.Max(0, (p.TotalProcessorTime - before).TotalMilliseconds / elapsed * 100);
                        path = p.MainModule?.FileName ?? "";
                        start = p.StartTime;
                    }
                    catch
                    {
                        // yetki yetmedi; ad ve bellek yine de gösterilir
                    }
                    if (p.Id != 0) rows.Add((p.ProcessName, p.Id, p.WorkingSet64, cpu, path, start));
                }
                catch
                {
                    // süreç bu arada kapandı
                }
                finally
                {
                    p.Dispose();
                }
            }

            return rows.GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase).Select(g =>
            {
                var path = g.Select(r => r.Path).FirstOrDefault(x => x.Length > 0) ?? "";
                var (description, company) = Describe(path);
                return new ProcessGroupInfo
                {
                    Name = g.Key, Path = path, Description = description, Company = company, Count = g.Count(),
                    MemoryBytes = g.Sum(r => r.Memory), CpuPercent = Math.Min(100, g.Sum(r => r.Cpu)),
                    Started = g.Min(r => r.Start), Ids = g.Select(r => r.Id).ToList(),
                    IsCritical = Critical.Contains(g.Key),
                    IsWindows = path.Length == 0 || path.StartsWith(windowsDir, StringComparison.OrdinalIgnoreCase)
                };
            }).OrderByDescending(g => g.MemoryBytes).ToList();
        }, ct);
    }

    private (string Description, string Company) Describe(string path)
    {
        if (path.Length == 0) return ("", "");
        lock (_versionCache)
        {
            if (_versionCache.TryGetValue(path, out var cached)) return cached;
            (string, string) result = ("", "");
            try
            {
                var info = FileVersionInfo.GetVersionInfo(path);
                result = (info.FileDescription?.Trim() ?? "", info.CompanyName?.Trim() ?? "");
            }
            catch
            {
                // sürüm bilgisi yok
            }
            return _versionCache[path] = result;
        }
    }

    /// <summary>Programın tüm süreçlerini sonlandırır; kapatılamayanların sayısını döndürür.</summary>
    public int Kill(ProcessGroupInfo group)
    {
        if (group.IsCritical) throw new InvalidOperationException("Bu bir sistem süreci; sonlandırılırsa Windows çöker ya da oturum kapanır.");
        int failed = 0;
        foreach (var id in group.Ids)
        {
            try
            {
                using var process = Process.GetProcessById(id);
                process.Kill();
            }
            catch (ArgumentException)
            {
                // zaten kapanmış
            }
            catch
            {
                failed++;
            }
        }
        return failed;
    }

    // ================================================================== SERVİSLER

    public static string StateText(string wmiState) => wmiState switch
    {
        "Running" => "Çalışıyor", "Stopped" => "Durmuş", "Paused" => "Duraklatılmış",
        "Start Pending" => "Başlatılıyor", "Stop Pending" => "Durduruluyor", _ => wmiState
    };

    public static string StartTypeText(string mode, bool delayed) => mode switch
    {
        "Auto" => delayed ? "Otomatik (gecikmeli)" : "Otomatik", "Manual" => "Elle", "Disabled" => "Devre dışı",
        "Boot" => "Önyükleme", "System" => "Sistem", _ => mode
    };

    public const string GroupOptional = "Kapatılması Düşünülebilecek Servisler", GroupThirdParty = "Sonradan Kurulan Programların Servisleri",
        GroupRunning = "Windows Servisleri - Çalışan", GroupStopped = "Windows Servisleri - Durmuş";

    public Task<List<ServiceItemInfo>> GetServicesAsync()
    {
        return Task.Run(() =>
        {
            var list = new List<ServiceItemInfo>();
            var windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            using var searcher = new ManagementObjectSearcher("SELECT Name, DisplayName, Description, PathName, StartName, StartMode, State, DelayedAutoStart FROM Win32_Service");
            foreach (ManagementBaseObject service in searcher.Get())
            {
                using (service)
                {
                    string Text(string name) => service[name]?.ToString()?.Trim() ?? "";
                    var name = Text("Name");
                    var path = Text("PathName");
                    bool microsoft = path.Length == 0 || path.Contains(windowsDir, StringComparison.OrdinalIgnoreCase);
                    Advisories.TryGetValue(name.Split('_')[0], out var advice); // kullanıcıya özel servis adlarında "_1a2b3" eki olur

                    var item = new ServiceItemInfo
                    {
                        Name = name, DisplayName = Text("DisplayName"), Description = Text("Description"), PathName = path, Account = Text("StartName"),
                        IsMicrosoft = microsoft, IsProtected = ProtectedServices.Contains(name), Advice = advice ?? "",
                        State = StateText(Text("State")), StartType = StartTypeText(Text("StartMode"), service["DelayedAutoStart"] is true)
                    };
                    item.Group = Classify(item);
                    list.Add(item);
                }
            }
            return list.OrderBy(s => s.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
        });
    }

    public static string Classify(ServiceItemInfo item) =>
        item.HasAdvice && item.StartType != "Devre dışı" ? GroupOptional
        : !item.IsMicrosoft ? GroupThirdParty
        : item.IsRunning ? GroupRunning : GroupStopped;

    private static void Refresh(ServiceItemInfo item)
    {
        using var searcher = new ManagementObjectSearcher($"SELECT StartMode, State, DelayedAutoStart FROM Win32_Service WHERE Name = '{item.Name.Replace("'", "''")}'");
        foreach (ManagementBaseObject service in searcher.Get())
        {
            using (service)
            {
                item.State = StateText(service["State"]?.ToString() ?? "");
                item.StartType = StartTypeText(service["StartMode"]?.ToString() ?? "", service["DelayedAutoStart"] is true);
            }
        }
    }

    public Task SetRunningAsync(ServiceItemInfo item, bool run)
    {
        return Task.Run(() =>
        {
            if (!run && item.IsProtected) throw new InvalidOperationException("Bu servis Windows'un çalışması için gerekli; durdurulamaz.");
            using (var controller = new ServiceController(item.Name))
            {
                if (run && controller.Status != ServiceControllerStatus.Running)
                {
                    controller.Start();
                    controller.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(20));
                }
                else if (!run && controller.Status != ServiceControllerStatus.Stopped)
                {
                    controller.Stop();
                    controller.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(20));
                }
            }
            Refresh(item);
        });
    }

    /// <summary>Başlangıç türünü değiştirir: auto, delayed-auto, demand (elle) ya da disabled. Önce yedek alır.</summary>
    public async Task SetStartTypeAsync(ServiceItemInfo item, string scMode)
    {
        if (item.IsProtected) throw new InvalidOperationException("Bu servis Windows'un çalışması için gerekli; başlangıç türü değiştirilemez.");
        var key = @"SYSTEM\CurrentControlSet\Services\" + item.Name;
        _registry.CreateBackup(new[] { ("HKLM", key, "Start"), ("HKLM", key, "DelayedAutostart") },
            $"Servis başlangıç türü değiştirildi: {item.Title} ({item.StartType} -> {scMode})", "servis_" + item.Name);

        var (code, output) = await ProcessRunner.CaptureAsync("sc.exe", $"config \"{item.Name}\" start= {scMode}");
        if (code != 0) throw new InvalidOperationException($"sc config başarısız oldu (kod {code}): {output.Trim()}");
        await Task.Run(() => Refresh(item));
    }

    // ================================================================== KAPATMA ZAMANLAYICISI

    public static async Task ScheduleShutdownAsync(int minutes, bool restart)
    {
        var (code, output) = await ProcessRunner.CaptureAsync("shutdown.exe", $"{(restart ? "/r" : "/s")} /t {minutes * 60}");
        if (code != 0) throw new InvalidOperationException(output.Trim().Length > 0 ? output.Trim() : "Zamanlayıcı kurulamadı (zaten kurulu bir zamanlayıcı olabilir).");
    }

    public static async Task<bool> CancelShutdownAsync() => (await ProcessRunner.CaptureAsync("shutdown.exe", "/a")).ExitCode == 0;
}
