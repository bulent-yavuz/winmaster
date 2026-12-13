using System.IO;
using System.Management;
using Microsoft.Win32;
using WinMasterPro.Models;

namespace WinMasterPro.Services;

/// <summary>Genel Bakış ekranı için sistem özeti ve hızlı sağlık taraması.</summary>
public sealed class SystemInfoService
{
    private readonly CrashDetectiveService _crashes;
    private readonly RestorePointService _restore;

    public SystemInfoService(CrashDetectiveService crashes, RestorePointService restore)
    {
        _crashes = crashes;
        _restore = restore;
    }

    /// <summary>Geçerli Windows yapı numarası (ör. 22631).</summary>
    public static int CurrentBuild
    {
        get
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                using var key = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", false);
                return int.TryParse(key?.GetValue("CurrentBuild")?.ToString(), out var b) ? b : Environment.OSVersion.Version.Build;
            }
            catch
            {
                return Environment.OSVersion.Version.Build;
            }
        }
    }

    private static string Wmi(string scope, string query, string property)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(scope, query);
            using var results = searcher.Get();
            var values = new List<string>();
            foreach (ManagementBaseObject item in results)
            {
                using (item)
                {
                    var v = item[property]?.ToString()?.Trim();
                    if (!string.IsNullOrEmpty(v)) values.Add(v);
                }
            }
            return string.Join(" + ", values.Distinct());
        }
        catch
        {
            return "";
        }
    }

    public Task<List<InfoPair>> GetSummaryAsync()
    {
        return Task.Run(() =>
        {
            var list = new List<InfoPair>();

            string product = "Windows", display = "", build = "", ubr = "";
            try
            {
                using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                using var key = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", false);
                product = key?.GetValue("ProductName")?.ToString() ?? product;
                display = key?.GetValue("DisplayVersion")?.ToString() ?? "";
                build = key?.GetValue("CurrentBuild")?.ToString() ?? "";
                ubr = key?.GetValue("UBR")?.ToString() ?? "";
            }
            catch
            {
                // varsayılanlarla devam
            }

            // Windows 11, kayıt defterinde hâlâ "Windows 10" ürün adını taşır.
            if (int.TryParse(build, out var b) && b >= 22000) product = product.Replace("Windows 10", "Windows 11");

            list.Add(new InfoPair("İşletim Sistemi", $"{product} {display}".Trim()));
            list.Add(new InfoPair("Yapı", ubr.Length > 0 ? $"{build}.{ubr}" : build));
            list.Add(new InfoPair("Bilgisayar", $"{Environment.MachineName}  ({Environment.UserName})"));

            var maker = Wmi(@"root\cimv2", "SELECT Manufacturer FROM Win32_ComputerSystem", "Manufacturer");
            var model = Wmi(@"root\cimv2", "SELECT Model FROM Win32_ComputerSystem", "Model");
            if ((maker + model).Length > 0) list.Add(new InfoPair("Model", $"{maker} {model}".Trim()));

            var cpu = Wmi(@"root\cimv2", "SELECT Name FROM Win32_Processor", "Name");
            list.Add(new InfoPair("İşlemci", cpu.Length > 0 ? $"{cpu}  ({Environment.ProcessorCount} iş parçacığı)" : $"{Environment.ProcessorCount} iş parçacığı"));

            var (totalKb, freeKb) = Memory();
            if (totalKb > 0)
                list.Add(new InfoPair("Bellek", $"{Format.Bytes(totalKb * 1024)} toplam, {Format.Bytes(freeKb * 1024)} boş"));

            var gpu = Wmi(@"root\cimv2", "SELECT Name FROM Win32_VideoController", "Name");
            if (gpu.Length > 0) list.Add(new InfoPair("Ekran Kartı", gpu));

            try
            {
                foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
                {
                    list.Add(new InfoPair($"Disk {drive.Name.TrimEnd('\\')}",
                        $"{Format.Bytes(drive.AvailableFreeSpace)} boş / {Format.Bytes(drive.TotalSize)}"));
                }
            }
            catch
            {
                // disk bilgisi okunamadı
            }

            var up = TimeSpan.FromMilliseconds(Environment.TickCount64);
            list.Add(new InfoPair("Çalışma Süresi", $"{(int)up.TotalDays} gün {up.Hours} saat {up.Minutes} dk"));
            return list;
        });
    }

    private static (long TotalKb, long FreeKb) Memory()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\cimv2",
                "SELECT TotalVisibleMemorySize, FreePhysicalMemory FROM Win32_OperatingSystem");
            using var results = searcher.Get();
            foreach (ManagementBaseObject item in results)
            {
                using (item)
                {
                    return (Convert.ToInt64(item["TotalVisibleMemorySize"]), Convert.ToInt64(item["FreePhysicalMemory"]));
                }
            }
        }
        catch
        {
            // WMI kullanılamıyor
        }
        return (0, 0);
    }

    /// <summary>Birkaç saniyede biten, salt okunur sağlık denetimi.</summary>
    public async Task<List<HealthItem>> RunHealthScanAsync(CancellationToken ct = default)
    {
        var items = new List<HealthItem>();

        await Task.Run(() =>
        {
            // --- Disk alanı
            try
            {
                var system = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\");
                double pct = 100.0 * system.AvailableFreeSpace / system.TotalSize;
                items.Add(new HealthItem
                {
                    Title = "Sistem diski boş alanı",
                    Detail = $"{system.Name} sürücüsünde {Format.Bytes(system.AvailableFreeSpace)} boş (%{pct:0}).",
                    Level = pct < 8 ? HealthLevel.Critical : pct < 15 ? HealthLevel.Warning : HealthLevel.Ok
                });
            }
            catch
            {
                // yoksay
            }

            // --- Bellek
            var (totalKb, freeKb) = Memory();
            if (totalKb > 0)
            {
                double used = 100.0 * (totalKb - freeKb) / totalKb;
                items.Add(new HealthItem
                {
                    Title = "Bellek kullanımı",
                    Detail = $"Şu an belleğin %{used:0}'i kullanılıyor ({Format.Bytes(freeKb * 1024)} boş).",
                    Level = used > 92 ? HealthLevel.Critical : used > 80 ? HealthLevel.Warning : HealthLevel.Ok
                });
            }

            // --- Çalışma süresi
            var up = TimeSpan.FromMilliseconds(Environment.TickCount64);
            items.Add(new HealthItem
            {
                Title = "Çalışma süresi",
                Detail = up.TotalDays >= 7
                    ? $"Bilgisayar {(int)up.TotalDays} gündür yeniden başlatılmadı. (Hızlı Başlatma açıksa 'Kapat' bu sayacı sıfırlamaz.) Yeniden başlatma önerilir."
                    : $"Son yeniden başlatmadan bu yana {(int)up.TotalDays} gün {up.Hours} saat geçti.",
                Level = up.TotalDays >= 14 ? HealthLevel.Warning : up.TotalDays >= 7 ? HealthLevel.Info : HealthLevel.Ok
            });

            // --- Bekleyen yeniden başlatma
            var pending = PendingRebootReasons();
            items.Add(new HealthItem
            {
                Title = "Bekleyen yeniden başlatma",
                Detail = pending.Count > 0
                    ? "Yeniden başlatma bekleniyor: " + string.Join(", ", pending) + "."
                    : "Bekleyen yeniden başlatma yok.",
                Level = pending.Count > 0 ? HealthLevel.Warning : HealthLevel.Ok
            });

            // --- Disk SMART
            try
            {
                using var searcher = new ManagementObjectSearcher(@"root\wmi",
                    "SELECT InstanceName, PredictFailure FROM MSStorageDriver_FailurePredictStatus");
                using var results = searcher.Get();
                int total = 0, failing = 0;
                foreach (ManagementBaseObject item in results)
                {
                    using (item)
                    {
                        total++;
                        if (Convert.ToBoolean(item["PredictFailure"])) failing++;
                    }
                }

                if (total > 0)
                {
                    items.Add(new HealthItem
                    {
                        Title = "Disk sağlığı (SMART)",
                        Detail = failing > 0
                            ? $"{failing} disk arıza öngörüsü bildiriyor. Verilerinizi HEMEN yedekleyin."
                            : $"{total} diskte arıza öngörüsü yok.",
                        Level = failing > 0 ? HealthLevel.Critical : HealthLevel.Ok
                    });
                }
            }
            catch
            {
                // NVMe / sanal disklerde bu sınıf bulunmayabilir
            }

            // --- Defender
            try
            {
                using var searcher = new ManagementObjectSearcher(@"root\Microsoft\Windows\Defender",
                    "SELECT RealTimeProtectionEnabled, AntivirusSignatureAge FROM MSFT_MpComputerStatus");
                using var results = searcher.Get();
                foreach (ManagementBaseObject item in results)
                {
                    using (item)
                    {
                        bool realtime = Convert.ToBoolean(item["RealTimeProtectionEnabled"]);
                        int age = Convert.ToInt32(item["AntivirusSignatureAge"]);
                        items.Add(new HealthItem
                        {
                            Title = "Microsoft Defender",
                            Detail = realtime
                                ? $"Gerçek zamanlı koruma açık; imzalar {age} günlük."
                                : "Gerçek zamanlı koruma kapalı (başka bir antivirüs kurulu olabilir).",
                            Level = !realtime ? HealthLevel.Info : age > 7 ? HealthLevel.Warning : HealthLevel.Ok
                        });
                    }
                    break;
                }
            }
            catch
            {
                // Defender WMI sağlayıcısı yok
            }

            // --- Sistem Koruması
            bool protection = _restore.IsProtectionEnabled();
            items.Add(new HealthItem
            {
                Title = "Sistem Koruması",
                Detail = protection
                    ? "Sistem Geri Yükleme açık."
                    : "Sistem Geri Yükleme kapalı görünüyor; ayar değiştirmeden önce açmanız önerilir.",
                Level = protection ? HealthLevel.Ok : HealthLevel.Warning
            });
        }, ct);

        // --- Son 7 gündeki çökmeler
        try
        {
            var crashes = await _crashes.GetRecentAsync(500, 7, ct);
            var top = CrashDetectiveService.Summarize(crashes).FirstOrDefault();
            items.Add(new HealthItem
            {
                Title = "Program çökmeleri (son 7 gün)",
                Detail = crashes.Count == 0
                    ? "Son 7 günde çöken ya da donan program kaydı yok."
                    : $"{crashes.Count} çökme/donma kaydı var. En sık: {top?.AppName} ({top?.Count} kez). Ayrıntı için Onarım Merkezi sekmesine bakın.",
                Level = crashes.Count >= 15 ? HealthLevel.Critical : crashes.Count >= 4 ? HealthLevel.Warning : HealthLevel.Ok
            });
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            items.Add(new HealthItem
            {
                Title = "Program çökmeleri",
                Detail = "Olay günlüğü okunamadı: " + ex.Message,
                Level = HealthLevel.Info
            });
        }

        return items;
    }

    private static List<string> PendingRebootReasons()
    {
        var reasons = new List<string>();
        try
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);

            using (var k = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending"))
                if (k != null) reasons.Add("bileşen servisi (CBS)");

            using (var k = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired"))
                if (k != null) reasons.Add("Windows Update");

            using (var k = root.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager"))
                if (k?.GetValue("PendingFileRenameOperations") is string[] ops && ops.Length > 0)
                    reasons.Add("dosya yeniden adlandırma işlemleri");
        }
        catch
        {
            // yoksay
        }
        return reasons;
    }
}
