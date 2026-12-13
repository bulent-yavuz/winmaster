using System.IO;
using System.Management;
using System.Net;
using System.Text;
using WinMasterPro.Models;

namespace WinMasterPro.Services;

/// <summary>Rapordaki bir bölüm: iki sütunlu bilgi listesi ya da başlıklı tablo.</summary>
public sealed class ReportSection
{
    public string Title { get; init; } = "";
    public string Image { get; init; } = "rapor";
    public string Note { get; init; } = "";
    public List<InfoPair> Pairs { get; init; } = new();
    public string[] Headers { get; init; } = Array.Empty<string>();
    public List<string[]> Rows { get; init; } = new();

    public bool IsTable => Headers.Length > 0;

    /// <summary>Ekranda gösterim: tablolar da "ilk sütun / kalanı" biçiminde iki sütuna indirgenir.</summary>
    public IReadOnlyList<InfoPair> DisplayPairs => IsTable
        ? Rows.Select(r => new InfoPair(r[0], string.Join("  •  ", r.Skip(1).Where(c => !string.IsNullOrWhiteSpace(c))))).ToList()
        : Pairs;
    public string Subtitle => IsTable ? $"{Rows.Count} satır" : $"{Pairs.Count} bilgi";
}

/// <summary>
/// Bilgisayarın tam dökümü: donanım (işlemci, bellek modülleri, anakart, ekran kartı), Windows ve lisans durumu,
/// diskler, ağ, güvenlik denetimi, sorunlu aygıtlar ve kurulu programlar. Tek bir HTML dosyası olarak kaydedilir;
/// dosya başka bir bilgisayarda da açılır ve yazdırılabilir. Hiçbir yere gönderilmez.
/// </summary>
public sealed class ReportService
{
    private readonly DiskService _disks;
    private readonly NetworkInfoService _network;
    private readonly SecurityAuditService _audit;
    private readonly DeviceService _devices;
    private readonly InstalledProgramsService _programs;

    public ReportService(DiskService disks, NetworkInfoService network, SecurityAuditService audit,
        DeviceService devices, InstalledProgramsService programs)
    {
        _disks = disks;
        _network = network;
        _audit = audit;
        _devices = devices;
        _programs = programs;
    }

    private static IEnumerable<Dictionary<string, string>> Query(string wql, string scope = @"root\cimv2")
    {
        var rows = new List<Dictionary<string, string>>();
        try
        {
            using var searcher = new ManagementObjectSearcher(scope, wql);
            foreach (ManagementBaseObject item in searcher.Get())
            {
                using (item)
                {
                    var row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var property in item.Properties) row[property.Name] = property.Value?.ToString()?.Trim() ?? "";
                    rows.Add(row);
                }
            }
        }
        catch
        {
            // sınıf yok ya da erişilemedi
        }
        return rows;
    }

    private static string WmiDate(string raw)
    {
        try
        {
            return raw.Length >= 14 ? ManagementDateTimeConverter.ToDateTime(raw).ToString("dd.MM.yyyy HH:mm") : "";
        }
        catch
        {
            return "";
        }
    }

    private static void Add(List<InfoPair> list, string label, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value)) list.Add(new InfoPair(label, value.Trim()));
    }

    /// <summary>Tüm bölümleri toplar. Bir bölüm okunamazsa atlanır, rapor yine de çıkar.</summary>
    public async Task<List<ReportSection>> CollectAsync(IProgress<string>? progress, CancellationToken ct)
    {
        var sections = new List<ReportSection>();

        async Task Section(string step, Func<Task<ReportSection?>> build)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(step + "...");
            try
            {
                if (await build() is { } section && (section.Pairs.Count > 0 || section.Rows.Count > 0)) sections.Add(section);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // bu bölüm okunamadı
            }
        }

        await Section("Bilgisayar ve Windows okunuyor", () => Task.Run<ReportSection?>(() =>
        {
            var pairs = new List<InfoPair>();
            Add(pairs, "Bilgisayar adı", Environment.MachineName);
            Add(pairs, "Kullanıcı", Environment.UserDomainName + "\\" + Environment.UserName);
            foreach (var cs in Query("SELECT Manufacturer, Model, SystemType, Domain FROM Win32_ComputerSystem"))
            {
                Add(pairs, "Üretici", cs["Manufacturer"]);
                Add(pairs, "Model", cs["Model"]);
                Add(pairs, "Sistem türü", cs["SystemType"]);
                Add(pairs, "Çalışma grubu / etki alanı", cs["Domain"]);
            }
            foreach (var bios in Query("SELECT SerialNumber, SMBIOSBIOSVersion, ReleaseDate, Manufacturer FROM Win32_BIOS"))
            {
                Add(pairs, "Seri numarası", bios["SerialNumber"]);
                Add(pairs, "BIOS", $"{bios["Manufacturer"]} {bios["SMBIOSBIOSVersion"]}".Trim());
                Add(pairs, "BIOS tarihi", WmiDate(bios["ReleaseDate"]).Split(' ')[0]);
            }
            foreach (var os in Query("SELECT Caption, Version, BuildNumber, OSArchitecture, InstallDate, LastBootUpTime, RegisteredUser FROM Win32_OperatingSystem"))
            {
                Add(pairs, "İşletim sistemi", $"{os["Caption"]} ({os["OSArchitecture"]})");
                Add(pairs, "Sürüm", $"{os["Version"]} (yapı {os["BuildNumber"]})");
                Add(pairs, "Windows kurulum tarihi", WmiDate(os["InstallDate"]));
                Add(pairs, "Son açılış", WmiDate(os["LastBootUpTime"]));
                Add(pairs, "Kayıtlı kullanıcı", os["RegisteredUser"]);
            }
            foreach (var license in Query("SELECT Description, LicenseStatus, PartialProductKey FROM SoftwareLicensingProduct " +
                                          "WHERE PartialProductKey IS NOT NULL AND ApplicationID = '55c92734-d682-4d71-983e-d6ec3f16059f'"))
            {
                Add(pairs, "Windows etkinleştirme", license["LicenseStatus"] switch
                {
                    "1" => "Etkinleştirilmiş (lisanslı)", "0" => "LİSANSSIZ", "2" or "3" => "Ek süre içinde (henüz etkinleştirilmemiş)",
                    "5" => "Bildirim kipinde (etkinleştirme başarısız)", _ => "Durum kodu " + license["LicenseStatus"]
                });
                Add(pairs, "Lisans türü", LicenseChannel(license["Description"]));
                Add(pairs, "Ürün anahtarının son 5 hanesi", license["PartialProductKey"]);
                break;
            }
            return new ReportSection { Title = "Bilgisayar ve Windows", Image = "bilgisayar", Pairs = pairs };
        }, ct));

        await Section("Donanım okunuyor", () => Task.Run<ReportSection?>(() =>
        {
            var pairs = new List<InfoPair>();
            foreach (var cpu in Query("SELECT Name, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed FROM Win32_Processor"))
                Add(pairs, "İşlemci", $"{cpu["Name"]}  •  {cpu["NumberOfCores"]} çekirdek / {cpu["NumberOfLogicalProcessors"]} iş parçacığı  •  {cpu["MaxClockSpeed"]} MHz");
            foreach (var board in Query("SELECT Manufacturer, Product FROM Win32_BaseBoard"))
                Add(pairs, "Anakart", $"{board["Manufacturer"]} {board["Product"]}".Trim());

            long total = 0;
            int slot = 0;
            foreach (var ram in Query("SELECT Capacity, Speed, Manufacturer, PartNumber, DeviceLocator FROM Win32_PhysicalMemory"))
            {
                long.TryParse(ram["Capacity"], out var capacity);
                total += capacity;
                Add(pairs, $"Bellek modülü {++slot}", $"{Format.Bytes(capacity)}  •  {ram["Speed"]} MHz  •  {ram["Manufacturer"]} {ram["PartNumber"]}  •  {ram["DeviceLocator"]}");
            }
            if (total > 0) pairs.Insert(Math.Min(2, pairs.Count), new InfoPair("Toplam bellek", $"{Format.Bytes(total)} ({slot} modül)"));
            foreach (var memory in Query("SELECT MemoryDevices FROM Win32_PhysicalMemoryArray"))
                Add(pairs, "Bellek yuvası sayısı", memory["MemoryDevices"]);

            foreach (var gpu in Query("SELECT Name, AdapterRAM, DriverVersion, CurrentHorizontalResolution, CurrentVerticalResolution, CurrentRefreshRate FROM Win32_VideoController"))
            {
                var resolution = gpu["CurrentHorizontalResolution"].Length > 0 ? $"  •  {gpu["CurrentHorizontalResolution"]} x {gpu["CurrentVerticalResolution"]} @ {gpu["CurrentRefreshRate"]} Hz" : "";
                Add(pairs, "Ekran kartı", $"{gpu["Name"]}  •  sürücü {gpu["DriverVersion"]}{resolution}");
            }
            foreach (var sound in Query("SELECT Name FROM Win32_SoundDevice")) Add(pairs, "Ses aygıtı", sound["Name"]);
            return new ReportSection { Title = "Donanım", Image = "islemci", Pairs = pairs };
        }, ct));

        await Section("Diskler okunuyor", async () =>
        {
            var rows = new List<string[]>();
            foreach (var disk in await _disks.GetPhysicalDisksAsync())
                rows.Add(new[] { disk.Name, disk.MediaType + " / " + disk.BusType, Format.Bytes(disk.SizeBytes), disk.Health,
                    disk.TemperatureC is { } t ? t + " °C" : "-", disk.PowerOnHours is { } h ? $"{h:N0} saat" : "-", disk.Serial });
            return new ReportSection { Title = "Fiziksel Diskler", Image = "disk", Headers = new[] { "Disk", "Tür", "Kapasite", "Durum", "Sıcaklık", "Çalışma", "Seri no" }, Rows = rows };
        });

        await Section("Sürücüler okunuyor", () => Task.FromResult<ReportSection?>(new ReportSection
        {
            Title = "Sürücüler ve Doluluk", Image = "disk", Headers = new[] { "Sürücü", "Etiket", "Tür", "Dosya sistemi", "Toplam", "Boş", "Doluluk" },
            Rows = _disks.GetVolumes().Select(v => new[] { v.Root, v.Label, v.Kind, v.FileSystem, Format.Bytes(v.TotalBytes), Format.Bytes(v.FreeBytes), $"%{v.UsedPercent:0}" }).ToList()
        }));

        await Section("Ağ bağdaştırıcıları okunuyor", () => Task.Run<ReportSection?>(() => new ReportSection
        {
            Title = "Ağ Bağdaştırıcıları", Image = "ag", Headers = new[] { "Ad", "Tür", "Durum", "IP adresi", "Ağ geçidi", "DNS", "MAC", "Hız" },
            Rows = _network.GetAdapters().Where(a => a.IsUp || !a.IsVirtual)
                .Select(a => new[] { a.Name, a.TypeText, a.IsUp ? "Bağlı" : "Bağlı değil", a.IPv4, a.Gateway, a.Dns, a.Mac, a.SpeedText }).ToList()
        }, ct));

        await Section("Güvenlik denetleniyor", async () =>
        {
            var items = await _audit.RunAsync(ct);
            return new ReportSection
            {
                Title = "Güvenlik Denetimi", Image = "kalkan", Note = $"Güvenlik puanı: {SecurityAuditService.Score(items)} / 100",
                Headers = new[] { "Durum", "Konu", "Bulgu", "Ayrıntı" },
                Rows = items.Select(i => new[] { i.BadgeText, i.Category, i.Title, i.Detail }).ToList()
            };
        });

        await Section("Aygıtlar denetleniyor", async () =>
        {
            var devices = await _devices.GetDevicesAsync();
            var problems = _devices.Diagnose(devices).Where(d => d.BadgeKind is "bad" or "warn").ToList();
            return new ReportSection
            {
                Title = "Sorunlu Aygıtlar ve Sürücüler", Image = "surucu", Note = $"{devices.Count} aygıt denetlendi, {problems.Count} bulgu.",
                Headers = new[] { "Durum", "Bulgu", "Ayrıntı" },
                Rows = problems.Count > 0 ? problems.Select(p => new[] { p.BadgeText, p.Title, p.Detail }).ToList()
                    : new List<string[]> { new[] { "İYİ", "Sorunlu aygıt bulunamadı", "" } }
            };
        });

        await Section("Kurulu programlar okunuyor", async () =>
        {
            var programs = (await _programs.GetProgramsAsync(ct)).Where(p => !p.IsSystemComponent).ToList();
            return new ReportSection
            {
                Title = "Kurulu Programlar", Image = "program", Note = $"{programs.Count} program.",
                Headers = new[] { "Program", "Sürüm", "Yayıncı", "Kategori", "Kurulum" },
                Rows = programs.Select(p => new[] { p.Name, p.Version, p.Publisher, p.Category, p.InstallDate?.ToString("dd.MM.yyyy") ?? "" }).ToList()
            };
        });

        return sections;
    }

    public static string LicenseChannel(string description)
    {
        var text = description.ToUpperInvariant();
        return text.Contains("OEM") ? "OEM (bilgisayarla birlikte gelen; anakarta bağlıdır)"
            : text.Contains("RETAIL") ? "Perakende (başka bilgisayara taşınabilir)"
            : text.Contains("VOLUME") ? "Toplu lisans (kurum lisansı)"
            : description;
    }

    // ================================================================== HTML

    private static string E(string? text) => WebUtility.HtmlEncode(text ?? "");

    /// <summary>Bölümlerden tek dosyalık, yazdırılabilir bir HTML rapor üretir.</summary>
    public static string BuildHtml(IReadOnlyList<ReportSection> sections, string machine, DateTime date)
    {
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html>\n<html lang=\"tr\"><head><meta charset=\"utf-8\"><title>Sistem Raporu - ").Append(E(machine)).Append("</title>\n<style>\n")
            .Append("body{font-family:Segoe UI,Arial,sans-serif;margin:28px;color:#1d2330;background:#f4f6fa;font-size:14px}\n")
            .Append("h1{margin:0 0 4px;font-size:26px}h2{margin:0 0 10px;font-size:17px;color:#1f4fa3}\n")
            .Append(".meta{color:#5b6475;margin-bottom:20px}section{background:#fff;border:1px solid #dde2ec;border-radius:10px;padding:16px 18px;margin-bottom:16px;break-inside:avoid}\n")
            .Append("table{border-collapse:collapse;width:100%}th,td{text-align:left;padding:6px 10px;border-bottom:1px solid #e8ebf2;vertical-align:top}\n")
            .Append("th{background:#eef2f9;font-weight:600}td.l{width:260px;color:#5b6475}.note{color:#5b6475;margin:-4px 0 10px}\n")
            .Append(".bad{color:#b3261e;font-weight:700}.warn{color:#a15c00;font-weight:700}.ok{color:#1b7a3d;font-weight:700}\n")
            .Append("nav a{margin-right:14px;color:#1f4fa3;text-decoration:none}nav{margin-bottom:18px}\n")
            .Append("@media print{body{background:#fff;margin:10mm}section{border:none;padding:0}nav{display:none}}\n</style></head><body>\n")
            .Append("<h1>Sistem Raporu</h1><div class=\"meta\">").Append(E(machine)).Append("  &bull;  ").Append(date.ToString("dd.MM.yyyy HH:mm"))
            .Append("  &bull;  WinMaster Pro</div>\n<nav>");
        for (int i = 0; i < sections.Count; i++) sb.Append("<a href=\"#s").Append(i).Append("\">").Append(E(sections[i].Title)).Append("</a>");
        sb.Append("</nav>\n");

        for (int i = 0; i < sections.Count; i++)
        {
            var section = sections[i];
            sb.Append("<section id=\"s").Append(i).Append("\"><h2>").Append(E(section.Title)).Append("</h2>\n");
            if (section.Note.Length > 0) sb.Append("<div class=\"note\">").Append(E(section.Note)).Append("</div>\n");
            sb.Append("<table>");
            if (section.IsTable)
            {
                sb.Append("<tr>");
                foreach (var header in section.Headers) sb.Append("<th>").Append(E(header)).Append("</th>");
                sb.Append("</tr>\n");
                foreach (var row in section.Rows)
                {
                    sb.Append("<tr>");
                    for (int c = 0; c < row.Length; c++)
                    {
                        var css = c == 0 ? row[c] switch { "SORUN" or "Arızalı" => " class=\"bad\"", "UYARI" or "Uyarı" => " class=\"warn\"", "İYİ" => " class=\"ok\"", _ => "" } : "";
                        sb.Append("<td").Append(css).Append('>').Append(E(row[c])).Append("</td>");
                    }
                    sb.Append("</tr>\n");
                }
            }
            else
            {
                foreach (var pair in section.Pairs)
                    sb.Append("<tr><td class=\"l\">").Append(E(pair.Label)).Append("</td><td>").Append(E(pair.Value)).Append("</td></tr>\n");
            }
            sb.Append("</table></section>\n");
        }
        return sb.Append("</body></html>\n").ToString();
    }

    /// <summary>Raporu Masaüstü'ne kaydeder; dosya yolunu döndürür.</summary>
    public static string Save(IReadOnlyList<ReportSection> sections)
    {
        var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            $"Sistem-Raporu-{Environment.MachineName}-{DateTime.Now:yyyyMMdd-HHmm}.html");
        File.WriteAllText(file, BuildHtml(sections, Environment.MachineName, DateTime.Now), new UTF8Encoding(true));
        return file;
    }
}
