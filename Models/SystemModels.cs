using CommunityToolkit.Mvvm.ComponentModel;

namespace WinMasterPro.Models;

/// <summary>Fiziksel bir disk (SSD / HDD) ve sağlık bilgileri.</summary>
public sealed class PhysicalDiskInfo
{
    public string Name { get; init; } = "";
    public string MediaType { get; init; } = "";
    public string BusType { get; init; } = "";
    public long SizeBytes { get; init; }
    public string Health { get; init; } = "";
    public string Serial { get; init; } = "";
    public string Firmware { get; init; } = "";
    public int? TemperatureC { get; init; }
    public int? WearPercent { get; init; }
    public long? PowerOnHours { get; init; }
    public long? ReadErrors { get; init; }
    public long? WriteErrors { get; init; }
    public string BadgeKind { get; init; } = "ok";
    public string Advice { get; init; } = "";
    public List<InfoPair> Details { get; init; } = new();

    public string Image => "disk";
    public string Title => Name;
    public string Subtitle => $"{MediaType}  •  {BusType}  •  {Services.Format.Bytes(SizeBytes)}" +
                              (TemperatureC is { } t ? $"  •  {t} °C" : "") + (PowerOnHours is { } h ? $"  •  {h:N0} saat çalışmış" : "");
    public string BadgeText => Health;
}

/// <summary>Bir sürücü harfi (C:, D:...) ve doluluk durumu.</summary>
public sealed class VolumeInfo
{
    public string Root { get; init; } = "";
    public string Label { get; init; } = "";
    public string FileSystem { get; init; } = "";
    public string Kind { get; init; } = "";
    public long TotalBytes { get; init; }
    public long FreeBytes { get; init; }

    public double UsedPercent => TotalBytes > 0 ? 100.0 * (TotalBytes - FreeBytes) / TotalBytes : 0;
    public string Title => $"{Root}  {Label}".Trim();
    public string Subtitle => $"{Kind}  •  {FileSystem}  •  {Services.Format.Bytes(FreeBytes)} boş / {Services.Format.Bytes(TotalBytes)}";
    public string BadgeText => $"%{UsedPercent:0} dolu";
    public string BadgeKind => UsedPercent >= 95 ? "bad" : UsedPercent >= 85 ? "warn" : "ok";
}

/// <summary>Yer analizi sonucundaki bir klasör ya da dosya.</summary>
public sealed class FolderSizeItem
{
    public string Path { get; init; } = "";
    public string Name { get; init; } = "";
    public bool IsFolder { get; init; }
    public long SizeBytes { get; init; }
    public int FileCount { get; init; }
    public double Percent { get; set; }
    public bool Inaccessible { get; init; }

    public string SizeText => Services.Format.Bytes(SizeBytes);
    public string Summary => (IsFolder ? $"{FileCount:N0} dosya" : "dosya") + $"  •  %{Percent:0.0}" + (Inaccessible ? "  •  bir bölümü okunamadı" : "");
    public string Image => IsFolder ? "gezgin" : "buyuk_dosya";
}

/// <summary>Çalışan bir program (aynı adlı süreçler tek satırda toplanır).</summary>
public sealed class ProcessGroupInfo
{
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public string Company { get; init; } = "";
    public string Path { get; init; } = "";
    public int Count { get; init; }
    public long MemoryBytes { get; init; }
    public double CpuPercent { get; init; }
    public DateTime? Started { get; init; }
    public List<int> Ids { get; init; } = new();
    public bool IsCritical { get; init; }
    public bool IsWindows { get; init; }

    public string Title => Description.Length > 0 && !Description.Equals(Name, StringComparison.OrdinalIgnoreCase) ? $"{Description}  ({Name})" : Name;
    public string Subtitle => $"{Services.Format.Bytes(MemoryBytes)} bellek  •  işlemci %{CpuPercent:0.0}" + (Count > 1 ? $"  •  {Count} süreç" : "") + (Company.Length > 0 ? $"  •  {Company}" : "");
    public string Image => IsCritical ? "bilgisayar" : IsWindows ? "servis" : "uygulama";
    public string BadgeText => IsCritical ? "Sistem" : CpuPercent >= 25 ? "Yoğun" : MemoryBytes >= 1L << 30 ? "Çok bellek" : "Normal";
    public string BadgeKind => IsCritical ? "off" : CpuPercent >= 25 || MemoryBytes >= 1L << 30 ? "warn" : "ok";
    public bool CanKill => !IsCritical;
    public bool HasPath => Path.Length > 0;
    public string StartedText => Started is { } s ? s.ToString("dd.MM.yyyy HH:mm") : "bilinmiyor";
}

/// <summary>Bir Windows servisi.</summary>
public partial class ServiceItemInfo : ObservableObject
{
    public string Name { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string Description { get; init; } = "";
    public string PathName { get; init; } = "";
    public string Account { get; init; } = "";
    public bool IsMicrosoft { get; init; }
    public bool IsProtected { get; init; }
    public string Advice { get; init; } = "";
    public string Group { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Subtitle), nameof(BadgeText), nameof(BadgeKind), nameof(IsRunning))]
    private string _state = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Subtitle))]
    private string _startType = "";

    public bool IsRunning => State == "Çalışıyor";
    public string Title => DisplayName.Length > 0 ? DisplayName : Name;
    public string Subtitle => $"{Name}  •  Başlangıç: {StartType}";
    public string Image => "servis";
    public string BadgeText => State;
    public string BadgeKind => IsRunning ? "ok" : "off";
    public bool HasAdvice => Advice.Length > 0;
    public bool CanChange => !IsProtected;
}
