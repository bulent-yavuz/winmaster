using CommunityToolkit.Mvvm.ComponentModel;

namespace WinMasterPro.Models;

/// <summary>Gereksiz dosya taramasında bulunan tek öğe (dosya ya da boş klasör).</summary>
public partial class JunkItem : ObservableObject
{
    public string Path { get; init; } = "";
    public long Size { get; init; }
    public DateTime Modified { get; init; }
    public bool IsFolder { get; init; }
    public string Category { get; init; } = "";
    public string Reason { get; init; } = "";

    [ObservableProperty]
    private bool _isSelected = true;

    public string FileName => System.IO.Path.GetFileName(Path);
    public string Folder => System.IO.Path.GetDirectoryName(Path) ?? "";
    public string Summary => (IsFolder ? "Klasör" : Services.Format.Bytes(Size)) + $"  •  {Modified:dd.MM.yyyy}  •  {Folder}";
}

/// <summary>Dosya düzenleyicinin önerdiği tek taşıma.</summary>
public sealed class OrganizeMove
{
    public string Source { get; init; } = "";
    public string Target { get; init; } = "";
    public string Category { get; init; } = "";
    public long Size { get; init; }

    public string FileName => System.IO.Path.GetFileName(Source);
}

/// <summary>Düzenleyicide bir hedef klasör ve oraya gidecek dosyalar (önizleme).</summary>
public sealed class OrganizeGroup
{
    public string Name { get; init; } = "";
    public string Image { get; init; } = "gezgin";
    public List<OrganizeMove> Moves { get; init; } = new();
    public string Subtitle => $"{Moves.Count} dosya  •  {Services.Format.Bytes(Moves.Sum(m => m.Size))}";
}

/// <summary>Uygulanan bir düzenlemenin kaydı; "Geri Al" bu kayıttan çalışır.</summary>
public sealed class OrganizeRecord
{
    public DateTime Date { get; set; }
    public string Root { get; set; } = "";
    public List<string[]> Moves { get; set; } = new();          // [eski yol, yeni yol]
    public List<string> CreatedFolders { get; set; } = new();
}

/// <summary>Kalıcı olarak yok edilecekler listesindeki tek öğe.</summary>
public partial class ShredItem : ObservableObject
{
    public string Path { get; init; } = "";
    public bool IsFolder { get; init; }
    public long Size { get; init; }
    public int FileCount { get; init; } = 1;

    [ObservableProperty]
    private string _state = "Bekliyor";

    public string FileName => System.IO.Path.GetFileName(Path.TrimEnd('\\'));
    public string Summary => (IsFolder ? $"Klasör  •  {FileCount} dosya  •  " : "") + Services.Format.Bytes(Size) + "  •  " + (System.IO.Path.GetDirectoryName(Path) ?? "");
    public string Image => IsFolder ? "gezgin" : "parcalayici";
}

/// <summary>Bilgisayarda kurulu bir program.</summary>
public sealed class InstalledProgram
{
    public string Name { get; init; } = "";
    public string Version { get; init; } = "";
    public string Publisher { get; init; } = "";
    public DateTime? InstallDate { get; init; }
    public long SizeBytes { get; init; }
    public string InstallLocation { get; init; } = "";
    public string UninstallCommand { get; init; } = "";
    public string Architecture { get; init; } = "";
    public string Scope { get; init; } = "";
    public bool IsSystemComponent { get; init; }
    public string HelpLink { get; init; } = "";

    // Sınıflandırma
    public string Category { get; set; } = "Diğer Programlar";
    public string Image { get; set; } = "uygulama";
    public string Purpose { get; set; } = "";

    public bool IsRunning { get; set; }

    public string VersionText => Version.Length > 0 ? Version : "sürüm bilgisi yok";
    public string InstallDateText => InstallDate is { } d ? d.ToString("dd.MM.yyyy") : "bilinmiyor";
    public string SizeText => SizeBytes > 0 ? Services.Format.Bytes(SizeBytes) : "bilinmiyor";
    public string Summary => $"Sürüm {VersionText}" + (Publisher.Length > 0 ? $"  •  {Publisher}" : "") + (InstallDate != null ? $"  •  {InstallDateText}" : "") + (SizeBytes > 0 ? $"  •  {SizeText}" : "");
    public bool CanUninstall => UninstallCommand.Length > 0;
    public bool HasLocation => InstallLocation.Length > 0;

    public string BadgeText => IsRunning ? "Çalışıyor" : IsSystemComponent ? "Sistem bileşeni" : Architecture;
    public string BadgeKind => IsRunning ? "ok" : "off";
}
