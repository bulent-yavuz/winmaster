using System.IO;
using System.Management;
using WinMasterPro.Models;

namespace WinMasterPro.Services;

/// <summary>
/// Disk sağlığı (SSD / HDD: durum, sıcaklık, yıpranma, çalışma saati), sürücülerin doluluğu ve
/// "yerimi ne dolduruyor" analizi. Sağlık bilgisi Windows'un depolama yönetimi arayüzünden okunur.
/// </summary>
public sealed class DiskService
{
    public Task<List<PhysicalDiskInfo>> GetPhysicalDisksAsync()
    {
        return Task.Run(() =>
        {
            var list = new List<PhysicalDiskInfo>();
            try
            {
                var scope = new ManagementScope(@"\\.\root\Microsoft\Windows\Storage");
                scope.Connect();
                using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT * FROM MSFT_PhysicalDisk"));
                foreach (ManagementObject disk in searcher.Get())
                {
                    using (disk)
                    {
                        long? Number(ManagementBaseObject o, string name)
                        {
                            try
                            {
                                return o[name] == null ? null : Convert.ToInt64(o[name]);
                            }
                            catch
                            {
                                return null;
                            }
                        }

                        int? temperature = null, wear = null;
                        long? hours = null, readErrors = null, writeErrors = null;
                        try
                        {
                            foreach (ManagementObject counter in disk.GetRelated("MSFT_StorageReliabilityCounter"))
                            {
                                using (counter)
                                {
                                    var t = Number(counter, "Temperature");
                                    if (t is > 0 and < 120) temperature = (int)t;
                                    var w = Number(counter, "Wear");
                                    if (w is >= 0 and <= 100) wear = (int)w;
                                    hours = Number(counter, "PowerOnHours");
                                    readErrors = Number(counter, "ReadErrorsUncorrected");
                                    writeErrors = Number(counter, "WriteErrorsUncorrected");
                                }
                            }
                        }
                        catch
                        {
                            // bazı USB ve RAID diskleri güvenilirlik sayaçlarını vermez
                        }

                        list.Add(Build(
                            disk["FriendlyName"]?.ToString()?.Trim() ?? "Disk",
                            (int)(Number(disk, "MediaType") ?? 0), (int)(Number(disk, "BusType") ?? 0),
                            Number(disk, "Size") ?? 0, (int)(Number(disk, "HealthStatus") ?? 5),
                            disk["SerialNumber"]?.ToString()?.Trim() ?? "", disk["FirmwareVersion"]?.ToString()?.Trim() ?? "",
                            temperature, wear, hours, readErrors, writeErrors));
                    }
                }
            }
            catch
            {
                // depolama arayüzü yok (çok eski Windows); liste boş döner
            }
            return list.OrderBy(d => d.Name).ToList();
        });
    }

    /// <summary>Ham değerlerden değerlendirme üretir (birim testlerinde doğrudan çağrılır).</summary>
    public static PhysicalDiskInfo Build(string name, int mediaType, int busType, long size, int healthStatus, string serial, string firmware,
        int? temperature, int? wear, long? hours, long? readErrors, long? writeErrors)
    {
        string media = mediaType switch { 3 => "Sabit disk (HDD)", 4 => "SSD", 5 => "SCM", _ => "Tür bildirilmiyor" };
        string bus = busType switch { 17 => "NVMe", 11 => "SATA", 7 => "USB", 10 => "SAS", 8 => "RAID", 12 => "SD kart", 13 => "MMC", 3 => "ATA", _ => "Diğer bağlantı" };
        string health = healthStatus switch { 0 => "Sağlıklı", 1 => "Uyarı", 2 => "Arızalı", _ => "Bilinmiyor" };

        var problems = new List<string>();
        string kind = "ok";
        void Raise(string level, string text)
        {
            problems.Add(text);
            if (level == "bad" || kind == "ok") kind = level;
        }

        if (healthStatus == 2) Raise("bad", "Windows bu diski ARIZALI olarak bildiriyor. Hemen yedek alın ve diski değiştirin.");
        else if (healthStatus == 1) Raise("warn", "Windows bu disk için UYARI veriyor; disk bozulmaya başlamış olabilir. Önemli dosyalarınızı yedekleyin.");
        if (readErrors is > 0 || writeErrors is > 0)
            Raise("bad", $"Düzeltilemeyen okuma/yazma hatası kaydedilmiş ({readErrors ?? 0} okuma, {writeErrors ?? 0} yazma). Disk veri kaybettirebilir; yedek alın.");
        if (wear is >= 90) Raise("bad", $"SSD ömrünün %{wear} kadarı tükenmiş. Yakında değiştirilmesi gerekir.");
        else if (wear is >= 70) Raise("warn", $"SSD ömrünün %{wear} kadarı kullanılmış. Yedeklerinizi düzenli tutun.");
        if (temperature is >= 65) Raise("bad", $"Disk çok sıcak ({temperature} °C). Havalandırmayı ve fanları kontrol edin; sıcaklık disk ömrünü kısaltır.");
        else if (temperature is >= 55) Raise("warn", $"Disk sıcak çalışıyor ({temperature} °C). Kasa içindeki hava akışını kontrol edin.");
        if (mediaType == 3 && hours is >= 40000) Raise("warn", $"Bu sabit disk {hours:N0} saattir çalışıyor (yaklaşık {hours / 8760.0:0.#} yıl). Mekanik diskler bu yaştan sonra daha sık arızalanır; yedeksiz bırakmayın.");
        if (healthStatus > 2 && problems.Count == 0) kind = "off";

        var details = new List<InfoPair> { new("Tür", media), new("Bağlantı", bus), new("Kapasite", Format.Bytes(size)), new("Windows'un bildirdiği durum", health) };
        if (temperature != null) details.Add(new("Sıcaklık", temperature + " °C"));
        if (wear != null) details.Add(new("Yıpranma (kullanılan ömür)", "%" + wear));
        if (hours != null) details.Add(new("Toplam çalışma süresi", $"{hours:N0} saat (yaklaşık {hours / 8760.0:0.#} yıl)"));
        if (readErrors != null) details.Add(new("Düzeltilemeyen okuma hatası", readErrors.ToString()!));
        if (writeErrors != null) details.Add(new("Düzeltilemeyen yazma hatası", writeErrors.ToString()!));
        if (serial.Length > 0) details.Add(new("Seri numarası", serial));
        if (firmware.Length > 0) details.Add(new("Yazılım sürümü", firmware));

        return new PhysicalDiskInfo
        {
            Name = name, MediaType = media, BusType = bus, SizeBytes = size, Health = health, Serial = serial, Firmware = firmware,
            TemperatureC = temperature, WearPercent = wear, PowerOnHours = hours, ReadErrors = readErrors, WriteErrors = writeErrors,
            BadgeKind = kind, Details = details,
            Advice = problems.Count > 0
                ? string.Join("\n", problems)
                : temperature == null && wear == null && hours == null
                    ? "Bu disk ayrıntılı sağlık sayaçlarını bildirmiyor (USB ve RAID disklerde olağandır). Windows'un bildirdiği genel durum yukarıdadır."
                    : "Disk sağlıklı görünüyor. Yine de tek kopya dosya bırakmayın; her disk habersiz arızalanabilir."
        };
    }

    public List<VolumeInfo> GetVolumes()
    {
        var list = new List<VolumeInfo>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (!drive.IsReady) continue;
                list.Add(new VolumeInfo
                {
                    Root = drive.Name.TrimEnd('\\'), Label = drive.VolumeLabel, FileSystem = drive.DriveFormat,
                    Kind = drive.DriveType switch
                    {
                        DriveType.Fixed => "Yerel disk", DriveType.Removable => "Çıkarılabilir", DriveType.Network => "Ağ sürücüsü",
                        DriveType.CDRom => "CD / DVD", _ => "Diğer"
                    },
                    TotalBytes = drive.TotalSize, FreeBytes = drive.TotalFreeSpace
                });
            }
            catch
            {
                // okunamayan sürücü atlanır
            }
        }
        return list;
    }

    /// <summary>
    /// Bir klasörün doğrudan içindeki klasör ve dosyaları, alt klasörleriyle birlikte kapladıkları yere göre sıralar.
    /// Bağlantı noktalarına (junction, sembolik bağ) girilmez; aynı veri iki kez sayılmaz.
    /// </summary>
    public Task<List<FolderSizeItem>> AnalyzeAsync(string root, IProgress<string>? progress, CancellationToken ct)
    {
        return Task.Run(() =>
        {
            var items = new List<FolderSizeItem>();
            long scanned = 0;

            (long Size, int Files, bool Denied) Measure(string dir)
            {
                ct.ThrowIfCancellationRequested();
                long size = 0;
                int files = 0;
                bool denied = false;
                try
                {
                    foreach (var file in new DirectoryInfo(dir).EnumerateFiles())
                    {
                        try
                        {
                            size += file.Length;
                            files++;
                        }
                        catch
                        {
                            denied = true;
                        }
                    }
                    if ((scanned += files) % 4000 < files) progress?.Report($"Ölçülüyor: {scanned:N0} dosya  •  {dir}");

                    foreach (var sub in new DirectoryInfo(dir).EnumerateDirectories())
                    {
                        if ((sub.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        var inner = Measure(sub.FullName);
                        size += inner.Size;
                        files += inner.Files;
                        denied |= inner.Denied;
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                    denied = true; // erişim yok
                }
                return (size, files, denied);
            }

            var top = new DirectoryInfo(root);
            foreach (var dir in top.EnumerateDirectories())
            {
                if ((dir.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                var (size, files, denied) = Measure(dir.FullName);
                items.Add(new FolderSizeItem { Path = dir.FullName, Name = dir.Name, IsFolder = true, SizeBytes = size, FileCount = files, Inaccessible = denied });
            }
            foreach (var file in top.EnumerateFiles())
            {
                try
                {
                    items.Add(new FolderSizeItem { Path = file.FullName, Name = file.Name, SizeBytes = file.Length, FileCount = 1 });
                }
                catch
                {
                    // dosya okunamadı
                }
            }

            long total = Math.Max(1, items.Sum(i => i.SizeBytes));
            foreach (var item in items) item.Percent = 100.0 * item.SizeBytes / total;
            return items.OrderByDescending(i => i.SizeBytes).ToList();
        }, ct);
    }

    public static RepairAction Optimize(string drive) => new()
    {
        Id = "disk_optimize", Category = "Disk", Image = "disk",
        Title = $"{drive} Sürücüsünü İyileştir",
        Description = "SSD'de TRIM çalıştırır, sabit diskte birleştirme yapar (Windows hangisinin gerektiğini kendisi seçer).",
        Duration = "1-30 dk",
        Steps = new[] { new RepairStep("defrag.exe", $"{drive} /O /U", IgnoreExitCode: true) }
    };

    public static RepairAction Check(string drive) => new()
    {
        Id = "disk_check", Category = "Disk", Image = "disk",
        Title = $"{drive} Sürücüsünde Hata Taraması",
        Description = "Dosya sistemini bilgisayarı yeniden başlatmadan tarar; bulunan sorunları bir sonraki açılışta onarılmak üzere işaretler.",
        Duration = "2-10 dk",
        Steps = new[] { new RepairStep("chkdsk.exe", $"{drive} /scan", IgnoreExitCode: true) }
    };
}
